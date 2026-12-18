using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Collections.Concurrent;
using AFMedia.Interop;
using AFMedia.Models;

namespace AFMedia.Services;

/// <summary>
/// Hosts the external wireless-device-battery plugin process (SoundView.exe)
/// only when installed and enabled, streaming JSONL device battery snapshots.
/// </summary>
public sealed partial class WirelessBatteryPluginService : IDisposable
{
    public const string PluginId = "wireless-device-battery";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly PluginCatalogService _catalog;
    private readonly Func<string> _settingsFilePathProvider;
    private readonly Func<string, Task<bool>>? _historyForgetHandler;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Dictionary<string, KnownWirelessDeviceItem> _knownDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _lowBatteryNotifiedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<bool>> _pendingHistoryForgetRequests = new();
    private long _nextHistoryForgetRequestId;
    private Win32JobObject? _jobObject;
    private Process? _process;
    // Keep full readings for smart cooling and for immediate restoration of ignored devices.
    private WirelessDeviceBatterySnapshot _snapshot = WirelessDeviceBatterySnapshot.Empty;
    private WirelessBatteryPluginSettings _settings;
    private DateTimeOffset _retryAfter = DateTimeOffset.MinValue;
    private bool _started;
    private bool _disposed;

    public WirelessBatteryPluginService(
        PluginCatalogService? catalog = null,
        Func<string>? settingsFilePathProvider = null,
        Func<string, Task<bool>>? historyForgetHandler = null)
    {
        _catalog = catalog ?? PluginCatalogService.Shared;
        _settingsFilePathProvider = settingsFilePathProvider ?? (() => ConfigurationDataPathService.WirelessBatterySettingsFilePath);
        _historyForgetHandler = historyForgetHandler;
        _settings = LoadSettingsFromDisk(_settingsFilePathProvider());
        RememberIgnoredDevicesLocked(_settings);
        _catalog.CatalogChanged += Catalog_OnCatalogChanged;
        _catalog.BeforePluginUninstalling += Catalog_OnBeforePluginUninstalling;
    }

    public event EventHandler<WirelessDeviceBatterySnapshot>? SnapshotChanged;
    public event EventHandler<WirelessBatteryPluginSettings>? SettingsChanged;
    public event EventHandler<WirelessBatteryLowAlertEventArgs>? LowBatteryAlertTriggered;

    public WirelessDeviceBatterySnapshot CurrentSnapshot
    {
        get
        {
            lock (_gate)
            {
                return VisibleSnapshot(_snapshot, _settings);
            }
        }
    }

    public WirelessBatteryPluginSettings CurrentSettings
    {
        get
        {
            lock (_gate)
            {
                return _settings;
            }
        }
    }

    private static WirelessDeviceBatterySnapshot VisibleSnapshot(
        WirelessDeviceBatterySnapshot snapshot, WirelessBatteryPluginSettings settings) =>
        settings.IgnoredDevices is not { Count: > 0 }
            ? snapshot
            : snapshot with { Devices = snapshot.Devices.Where(device => !settings.IsIgnored(device.Key)).ToArray() };

    private static KnownWirelessDeviceItem ToKnownDevice(WirelessDeviceBatteryInfo device) =>
        new(device.Key, string.IsNullOrWhiteSpace(device.Name) ? device.Key : device.Name,
            device.Via, device.Kind, device.Connected || device.Asleep);

    private void RememberIgnoredDevicesLocked(WirelessBatteryPluginSettings settings)
    {
        if (settings.IgnoredDevices is null) return;
        foreach (var (key, device) in settings.IgnoredDevices)
            _knownDevices.TryAdd(key, new KnownWirelessDeviceItem(key, device.Name, device.Via, device.Kind, false));
    }

    public IReadOnlyList<KnownWirelessDeviceItem> GetKnownDevices() => GetDevices(ignored: false);

    public IReadOnlyList<KnownWirelessDeviceItem> GetIgnoredDevices() => GetDevices(ignored: true);

    private IReadOnlyList<KnownWirelessDeviceItem> GetDevices(bool ignored)
    {
        lock (_gate)
        {
            // History preserves identity; only the latest live poll decides presence.
            var present = _snapshot.Devices.Where(device => device.Connected || device.Asleep)
                .Select(device => device.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var devices = ignored
                ? _settings.IgnoredDevices!.Select(pair => new KnownWirelessDeviceItem(
                    pair.Key, pair.Value.Name, pair.Value.Via, pair.Value.Kind, false))
                : _snapshot.Devices.Select(ToKnownDevice).Concat(_knownDevices.Values);
            return devices
                .DistinctBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                .Where(item => ignored || !_settings.IsIgnored(item.Key))
                .Select(item => item with { IsCurrentlyPresent = present.Contains(item.Key) })
                .OrderByDescending(item => item.IsCurrentlyPresent)
                .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
    }

    public void EnsureStarted()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _started = true;
            SyncProcessStateLocked(forceRestart: false);
        }
    }

    public Task RequestRefreshAsync(bool rescan = false) =>
        SendStdinCommandAsync(rescan ? "rescan" : "poll", ensureStarted: true);

    public async Task<bool> SetDpiAsync(string deviceKey, int slot, int value, bool edit = false)
    {
        if (string.IsNullOrWhiteSpace(deviceKey))
        {
            return false;
        }

        var payload = JsonSerializer.Serialize(new
        {
            cmd = "set_dpi",
            key = deviceKey,
            slot,
            value,
            mode = edit ? "edit" : "switch"
        });
        return await SendStdinCommandAsync(payload, ensureStarted: false).ConfigureAwait(false);
    }

    public async Task ClearHistoryAsync(string? deviceKey = null)
    {
        var payload = JsonSerializer.Serialize(new
        {
            cmd = "clear_history",
            key = string.IsNullOrWhiteSpace(deviceKey) ? null : deviceKey
        });
        await SendStdinCommandAsync(payload, ensureStarted: false).ConfigureAwait(false);
    }

    private async Task<bool> ForgetDeviceHistoryAsync(string deviceKey)
    {
        var requestId = Interlocked.Increment(ref _nextHistoryForgetRequestId);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pendingHistoryForgetRequests.TryAdd(requestId, completion)) return false;
        try
        {
            var payload = JsonSerializer.Serialize(new { cmd = "forget_device", key = deviceKey, requestId });
            if (!await SendStdinCommandAsync(payload, ensureStarted: true).ConfigureAwait(false)) return false;
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            DiagnosticsLogService.Write("wireless-battery-forget-device-history-timeout", exception, deviceKey);
            return false;
        }
        finally { _pendingHistoryForgetRequests.TryRemove(requestId, out _); }
    }

    public Task ForgetDeviceAsync(string deviceKey) => SetIgnoredAsync(deviceKey, ignored: true);

    public async Task RemoveDevicePermanentlyAsync(string deviceKey, Func<Task>? removeLayoutBindings = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        deviceKey = deviceKey.Trim();
        lock (_gate)
        {
            if (_disposed || !_settings.IsIgnored(deviceKey)) return;
        }

        deviceKey = GetCanonicalIgnoredKey(deviceKey);

        var historyRemoved = _historyForgetHandler is { } handler
            ? await handler(deviceKey).ConfigureAwait(false)
            : await ForgetDeviceHistoryAsync(deviceKey).ConfigureAwait(false);
        if (!historyRemoved)
            throw new IOException($"Battery history for {deviceKey} was not confirmed as removed.");

        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WirelessBatteryPluginService));
            if (!_settings.IsIgnored(deviceKey)) return;
        }

        if (removeLayoutBindings is not null)
            await removeLayoutBindings().ConfigureAwait(false);

        WirelessBatteryPluginSettings settingsToSave;
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WirelessBatteryPluginService));
            if (!_settings.IsIgnored(deviceKey)) return;
            settingsToSave = CreateSettingsWithoutDevice(_settings, deviceKey);
            if (!SaveSettingsToDiskLocked(_settingsFilePathProvider(), settingsToSave))
                throw new IOException($"Device settings for {deviceKey} could not be saved.");
            _settings = settingsToSave;
            foreach (var key in _knownDevices.Keys.Where(key => IsSameDeviceIdentity(key, deviceKey)).ToArray())
                _knownDevices.Remove(key);
            _lowBatteryNotifiedKeys.RemoveWhere(key => IsSameDeviceIdentity(key, deviceKey));
            DropCoolerLocked(deviceKey);
            UpdateSnapshotLocked(_snapshot with
            {
                Devices = _snapshot.Devices.Where(device =>
                    !IsSameDeviceIdentity(device.Key, deviceKey)).ToArray()
            });
        }

        var settingsHandler = SettingsChanged;
        if (settingsHandler is not null)
            _ = Task.Run(() => settingsHandler(this, settingsToSave));
    }

    private string GetCanonicalIgnoredKey(string deviceKey)
    {
        lock (_gate)
            return _settings.IgnoredDevices!.Keys.FirstOrDefault(key =>
                string.Equals(key, deviceKey, StringComparison.OrdinalIgnoreCase)) ?? deviceKey;
    }

    private static bool IsSameDeviceIdentity(string candidate, string key) =>
        string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase) ||
        candidate.Length > key.Length && candidate.StartsWith(key, StringComparison.OrdinalIgnoreCase) &&
        candidate[key.Length] == '#';

    private static WirelessBatteryPluginSettings CreateSettingsWithoutDevice(
        WirelessBatteryPluginSettings previous, string deviceKey)
    {
        var preferences = previous.DevicePreferences is null
            ? new Dictionary<string, WirelessDeviceUserPreferences>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, WirelessDeviceUserPreferences>(previous.DevicePreferences, StringComparer.OrdinalIgnoreCase);
        foreach (var key in preferences.Keys.Where(key => IsSameDeviceIdentity(key, deviceKey)).ToArray())
            preferences.Remove(key);
        var ignored = new Dictionary<string, IgnoredWirelessDevice>(previous.IgnoredDevices!, StringComparer.OrdinalIgnoreCase);
        ignored.Remove(deviceKey);
        var cardOrder = previous.CardDeviceOrder!.Where(key => !IsSameDeviceIdentity(key, deviceKey)).ToArray();
        var unpinned = previous.UnpinnedCardDeviceKeys!.Where(key => !IsSameDeviceIdentity(key, deviceKey)).ToArray();
        var coolingConfigs = previous.FlydigiCustomCoolingConfigs
            .Where(pair => !IsSameDeviceIdentity(pair.Key, deviceKey))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        return (previous with
        {
            DevicePreferences = preferences,
            IgnoredDevices = ignored,
            CardDeviceOrder = cardOrder,
            UnpinnedCardDeviceKeys = unpinned,
            FlydigiCustomCoolingConfigs = coolingConfigs
        }).Normalize();
    }

    public Task RestoreDeviceAsync(string deviceKey) => SetIgnoredAsync(deviceKey, ignored: false);

    private Task SetIgnoredAsync(string deviceKey, bool ignored)
    {
        if (string.IsNullOrWhiteSpace(deviceKey)) return Task.CompletedTask;
        deviceKey = deviceKey.Trim();
        lock (_gate)
        {
            if (_disposed || _settings.IsIgnored(deviceKey) == ignored) return Task.CompletedTask;
            var devices = new Dictionary<string, IgnoredWirelessDevice>(
                _settings.IgnoredDevices!, StringComparer.OrdinalIgnoreCase);
            if (ignored)
            {
                var live = _snapshot.Devices.FirstOrDefault(device =>
                    string.Equals(device.Key, deviceKey, StringComparison.OrdinalIgnoreCase));
                var known = live is null ? _knownDevices.GetValueOrDefault(deviceKey) : ToKnownDevice(live);
                if (known is null) return Task.CompletedTask;
                devices[known.Key] = new IgnoredWirelessDevice(known.Name, known.Via, known.Kind);
            }
            else
            {
                devices.Remove(deviceKey);
            }
            UpdateSettings(_settings with { IgnoredDevices = devices });
        }

        // A rescan is useful only for a running worker. Starting one here would clear
        // the last readings, including those shown by a preview-only service.
        return ignored ? Task.CompletedTask : SendStdinCommandAsync("rescan", ensureStarted: false);
    }

    public WirelessBatteryPluginSettings UpdateSettings(WirelessBatteryPluginSettings nextSettings)
    {
        ArgumentNullException.ThrowIfNull(nextSettings);
        var normalized = nextSettings.Normalize();
        string? configJson = null;
        lock (_gate)
        {
            if (_disposed)
            {
                return _settings;
            }

            var previous = _settings.IgnoredDevices ?? new Dictionary<string, IgnoredWirelessDevice>(StringComparer.OrdinalIgnoreCase);
            _settings = normalized;
            SaveSettingsToDiskLocked(_settingsFilePathProvider(), normalized);
            if (previous.Count != normalized.IgnoredDevices!.Count || previous.Keys.Any(key => !normalized.IsIgnored(key)))
            {
                RememberIgnoredDevicesLocked(normalized);
                _lowBatteryNotifiedKeys.RemoveWhere(normalized.IsIgnored);
                UpdateSnapshotLocked(_snapshot with { CoolerUpdate = false });
            }
            configJson = BuildConfigCommandJson(normalized);
        }

        var handler = SettingsChanged;
        if (handler is not null)
        {
            _ = Task.Run(() => handler(this, normalized));
        }

        if (!string.IsNullOrWhiteSpace(configJson))
        {
            _ = SendStdinCommandAsync(configJson, ensureStarted: false);
        }

        return normalized;
    }

    public WirelessBatteryPluginSettings UpdateDevicePreferences(
        string deviceKey,
        Func<WirelessDeviceUserPreferences, WirelessDeviceUserPreferences> updater)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        ArgumentNullException.ThrowIfNull(updater);

        lock (_gate)
        {
            var map = _settings.DevicePreferences is null
                ? new Dictionary<string, WirelessDeviceUserPreferences>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, WirelessDeviceUserPreferences>(_settings.DevicePreferences, StringComparer.OrdinalIgnoreCase);
            var current = map.TryGetValue(deviceKey, out var existing) && existing is not null
                ? existing
                : new WirelessDeviceUserPreferences();
            var nextPref = updater(current);
            if (nextPref.IsDefault)
            {
                map.Remove(deviceKey);
            }
            else
            {
                map[deviceKey] = nextPref;
            }

            return UpdateSettings(_settings with { DevicePreferences = map });
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _catalog.CatalogChanged -= Catalog_OnCatalogChanged;
            _catalog.BeforePluginUninstalling -= Catalog_OnBeforePluginUninstalling;
            StopProcessLocked();
            _jobObject?.Dispose();
            _jobObject = null;
        }
    }

    private void Catalog_OnCatalogChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || !_started)
            {
                return;
            }

            _retryAfter = DateTimeOffset.MinValue;
            SyncProcessStateLocked(forceRestart: false);
        }
    }

    private Task Catalog_OnBeforePluginUninstalling(string pluginId)
    {
        if (!string.Equals(pluginId, PluginId, StringComparison.OrdinalIgnoreCase))
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            StopProcessLocked();
            UpdateSnapshotLocked(WirelessDeviceBatterySnapshot.Empty);
        }

        return Task.CompletedTask;
    }

    private void SyncProcessStateLocked(bool forceRestart)
    {
        var plugin = _catalog.FindPlugin(PluginId);
        if (plugin is null || !plugin.IsEnabled || !File.Exists(plugin.ExecutablePath))
        {
            StopProcessLocked();
            UpdateSnapshotLocked(new WirelessDeviceBatterySnapshot(
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                [],
                plugin is not null,
                plugin?.IsEnabled ?? false,
                false,
                null));
            return;
        }

        if (forceRestart)
        {
            StopProcessLocked();
        }

        if (_process is { HasExited: false })
        {
            return;
        }

        if (_process is not null)
        {
            _process.Dispose();
            _process = null;
        }

        if (DateTimeOffset.UtcNow < _retryAfter)
        {
            return;
        }

        try
        {
            _jobObject ??= new Win32JobObject();
            var currentSettings = _settings;
            var pollMs = Math.Clamp(currentSettings.PollIntervalSeconds * 1000, 5_000, 300_000);
            var keepAsleepSec = Math.Max(0, currentSettings.KeepAsleepHours) * 3600L;
            var settingsDir = Path.GetDirectoryName(_settingsFilePathProvider()) ?? plugin.InstallDirectory;
            var pluginDataDir = Path.Combine(settingsDir, "wireless-battery-data");
            var startInfo = new ProcessStartInfo
            {
                FileName = plugin.ExecutablePath,
                WorkingDirectory = plugin.InstallDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            startInfo.ArgumentList.Add("--daemon");
            startInfo.ArgumentList.Add("--parent-pid");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--interval-ms");
            startInfo.ArgumentList.Add(pollMs.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--data-dir");
            startInfo.ArgumentList.Add(pluginDataDir);
            startInfo.ArgumentList.Add("--keep-asleep-sec");
            startInfo.ArgumentList.Add(keepAsleepSec.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--history-enabled");
            startInfo.ArgumentList.Add(currentSettings.EnableHistoryAndForecast ? "true" : "false");
            startInfo.ArgumentList.Add("--vibrate");
            startInfo.ArgumentList.Add(currentSettings.VibrateOnLowBattery ? "true" : "false");
            startInfo.ArgumentList.Add("--low-threshold");
            startInfo.ArgumentList.Add(currentSettings.DefaultLowThreshold.ToString(CultureInfo.InvariantCulture));

            var process = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };
            process.OutputDataReceived += Process_OnOutputDataReceived;
            process.ErrorDataReceived += Process_OnErrorDataReceived;
            process.Exited += Process_OnExited;

            if (!process.Start())
            {
                process.Dispose();
                _retryAfter = DateTimeOffset.UtcNow.AddSeconds(15);
                UpdateSnapshotLocked(WirelessDeviceBatterySnapshot.Empty with
                {
                    IsPluginInstalled = true,
                    IsPluginEnabled = true,
                    IsRunning = false,
                    LastError = "Failed to start plugin process."
                });
                return;
            }

            _jobObject.AssignProcess(process);
            _process = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (currentSettings.DevicePreferences is { Count: > 0 })
            {
                var initConfig = BuildConfigCommandJson(currentSettings);
                _ = SendStdinCommandAsync(initConfig, ensureStarted: false);
            }

            // A new process has no live readings until its first poll. Keep known
            // identities for the editor, but never offer stale devices for placement.
            UpdateSnapshotLocked(WirelessDeviceBatterySnapshot.Empty with
            {
                IsPluginInstalled = true,
                IsPluginEnabled = true,
                IsRunning = true,
                LastError = null
            });
            DiagnosticsLogService.Write(
                "wireless-battery-plugin-started",
                details: $"PID={process.Id};Exe={plugin.ExecutablePath}");
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            _retryAfter = DateTimeOffset.UtcNow.AddSeconds(15);
            DiagnosticsLogService.Write("wireless-battery-plugin-start-failed", exception);
            UpdateSnapshotLocked(WirelessDeviceBatterySnapshot.Empty with
            {
                IsPluginInstalled = true,
                IsPluginEnabled = true,
                IsRunning = false,
                LastError = exception.Message
            });
        }
    }

    private void Process_OnOutputDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data))
        {
            return;
        }

        try
        {
            var payload = JsonSerializer.Deserialize<PluginSnapshotPayload>(e.Data, JsonOptions);
            if (payload is null)
            {
                return;
            }

            if (payload.RequestId is { } requestId && payload.DeviceForget is { } confirmed)
            {
                if (_pendingHistoryForgetRequests.TryGetValue(requestId, out var completion))
                    completion.TrySetResult(confirmed);
                return;
            }

            if (!string.IsNullOrWhiteSpace(payload.CoolerKey))
            {
                HandleCoolerMessage(sender, payload);
                return;
            }
            if (payload.Devices is null) return;

            // Receivers can report the same physical device through multiple interfaces.
            var devices = payload.Devices
                .Where(device => device is not null && !string.IsNullOrWhiteSpace(device.Key))
                .DistinctBy(device => device.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            List<WirelessBatteryLowAlertEventArgs>? lowAlerts = null;
            lock (_gate)
            {
                if (_disposed || !ReferenceEquals(sender, _process))
                {
                    return;
                }

                for (var i = 0; i < devices.Length; i++)
                {
                    var device = devices[i];
                    var previous = _snapshot.Devices.FirstOrDefault(d => d.IsCooler &&
                        string.Equals(device.Key, d.Key, StringComparison.OrdinalIgnoreCase));
                    devices[i] = device = MergeDevice(device, previous);
                    _knownDevices[device.Key] = ToKnownDevice(device);

                    var alert = CheckLowBatteryAlertLocked(device, _settings);
                    if (alert is not null)
                    {
                        lowAlerts ??= [];
                        lowAlerts.Add(alert);
                    }
                }

                PruneCoolersLocked(devices);
                UpdateSnapshotLocked(new WirelessDeviceBatterySnapshot(
                    payload.Timestamp,
                    devices,
                    IsPluginInstalled: true,
                    IsPluginEnabled: true,
                    IsRunning: true,
                    LastError: null));
            }

            if (lowAlerts is not null)
            {
                var alertHandler = LowBatteryAlertTriggered;
                if (alertHandler is not null)
                {
                    foreach (var alert in lowAlerts)
                    {
                        _ = Task.Run(() =>
                        {
                            if (!CurrentSettings.IsIgnored(alert.Device.Key)) alertHandler(this, alert);
                        });
                    }
                }
            }
        }
        catch (JsonException exception)
        {
            DiagnosticsLogService.Write("wireless-battery-parse-failed", exception);
        }
    }

    private void Process_OnErrorDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(e.Data))
        {
            DiagnosticsLogService.Write("wireless-battery-stderr", details: e.Data);
        }
    }

    private void Process_OnExited(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || _process is null || !ReferenceEquals(sender, _process))
            {
                return;
            }

            ResetCoolersLocked();
            var exitCode = 0;
            try { exitCode = _process.ExitCode; } catch { }
            _process.Dispose();
            _process = null;

            var plugin = _catalog.FindPlugin(PluginId);
            if (plugin is { IsEnabled: true })
            {
                _retryAfter = DateTimeOffset.UtcNow.AddSeconds(10);
                DiagnosticsLogService.Write("wireless-battery-plugin-exited", details: $"ExitCode={exitCode}");
                UpdateSnapshotLocked(WirelessDeviceBatterySnapshot.Empty with
                {
                    IsPluginInstalled = true,
                    IsPluginEnabled = true,
                    LastError = exitCode == 0 ? null : $"Exited ({exitCode})"
                });
            }
        }
    }

    private void StopProcessLocked()
    {
        ResetCoolersLocked();
        if (_process is null)
        {
            return;
        }

        var process = _process;
        _process = null;
        try
        {
            process.OutputDataReceived -= Process_OnOutputDataReceived;
            process.ErrorDataReceived -= Process_OnErrorDataReceived;
            process.Exited -= Process_OnExited;
            if (!process.HasExited)
            {
                try
                {
                    process.StandardInput.WriteLine("exit");
                    process.StandardInput.Flush();
                    process.StandardInput.Close();
                }
                catch
                {
                    // Ignore broken pipe during exit.
                }

                if (!process.WaitForExit(1200))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(1000);
                }
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            DiagnosticsLogService.Write("wireless-battery-stop-failed", exception);
        }
        finally
        {
            process.Dispose();
        }
    }

    private void UpdateSnapshotLocked(WirelessDeviceBatterySnapshot next)
    {
        _snapshot = next;
        var handler = SnapshotChanged;
        if (handler is not null)
        {
            var visible = VisibleSnapshot(next, _settings);
            _ = Task.Run(() => handler(this, visible));
        }
    }

    private WirelessBatteryLowAlertEventArgs? CheckLowBatteryAlertLocked(
        WirelessDeviceBatteryInfo device,
        WirelessBatteryPluginSettings settings)
    {
        if (settings.IsIgnored(device.Key) || !device.Connected || device.Asleep || device.Percent is not { } percent)
        {
            return null;
        }

        var threshold = settings.ResolveLowThreshold(device.Key);
        if (device.Charging || device.Full || percent >= Math.Min(100, threshold + 5))
        {
            _lowBatteryNotifiedKeys.Remove(device.Key);
            return null;
        }

        if (settings.LowBatteryNotification &&
            percent is >= 0 &&
            percent <= threshold &&
            _lowBatteryNotifiedKeys.Add(device.Key))
        {
            return new WirelessBatteryLowAlertEventArgs(
                device,
                settings.ResolveDisplayName(device),
                threshold);
        }

        return null;
    }

    private async Task<bool> SendStdinCommandAsync(string line, bool ensureStarted)
    {
        Process? activeProcess;
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            if (ensureStarted)
            {
                _started = true;
                SyncProcessStateLocked(forceRestart: false);
            }

            activeProcess = _process;
        }

        if (activeProcess is null)
        {
            return false;
        }

        // Hover, hot-plug and quick settings can post commands in the same frame.
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (activeProcess.HasExited)
            {
                return false;
            }
            var input = activeProcess.StandardInput;
            await input.WriteLineAsync(line).ConfigureAwait(false);
            await input.FlushAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException)
        {
            DiagnosticsLogService.Write("wireless-battery-stdin-write-failed", exception);
            return false;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static string BuildConfigCommandJson(WirelessBatteryPluginSettings settings)
    {
        var deviceThresholds = new Dictionary<string, int>(StringComparer.Ordinal);
        if (settings.DevicePreferences is not null)
        {
            foreach (var (key, pref) in settings.DevicePreferences)
            {
                if (pref.LowBatteryThreshold is { } th)
                {
                    deviceThresholds[key] = th;
                }
            }
        }

        return JsonSerializer.Serialize(new
        {
            cmd = "config",
            intervalMs = Math.Clamp(settings.PollIntervalSeconds * 1000, 5_000, 300_000),
            keepAsleepSec = Math.Max(0, settings.KeepAsleepHours) * 3600L,
            historyEnabled = settings.EnableHistoryAndForecast,
            vibrateOnLowBattery = settings.VibrateOnLowBattery,
            globalThreshold = settings.DefaultLowThreshold,
            deviceThresholds
        });
    }

    private static WirelessBatteryPluginSettings LoadSettingsFromDisk(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return WirelessBatteryPluginSettings.Default.Normalize();
            }

            var json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<WirelessBatteryPluginSettings>(json, JsonOptions);
            return (loaded ?? WirelessBatteryPluginSettings.Default).Normalize();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            DiagnosticsLogService.Write("wireless-battery-settings-load-failed", exception, path);
            return WirelessBatteryPluginSettings.Default.Normalize();
        }
    }

    private static bool SaveSettingsToDiskLocked(string path, WirelessBatteryPluginSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, WriteJsonOptions));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DiagnosticsLogService.Write("wireless-battery-settings-save-failed", exception, path);
            return false;
        }
    }

    private sealed class PluginSnapshotPayload
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("pluginId")]
        public string? PluginId { get; set; }

        [JsonPropertyName("timestamp")]
        public long Timestamp { get; set; }

        public string? CoolerKey { get; set; }
        public WirelessCoolerInfo? Cooler { get; set; }
        public long? RequestId { get; set; }
        public bool Confirmed { get; set; }
        public bool? DeviceForget { get; set; }

        [JsonPropertyName("devices")]
        public List<WirelessDeviceBatteryInfo>? Devices { get; set; }
    }
}
