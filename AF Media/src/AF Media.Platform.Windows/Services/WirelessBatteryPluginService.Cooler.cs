using System.Text.Json;
using AFMedia.Models;

namespace AFMedia.Services;

public sealed partial class WirelessBatteryPluginService
{
    private sealed record GearRequest(long Id, int Gear, int Rpm, int? Temperature, TaskCompletionSource<bool> Completion);
    private readonly Dictionary<string, GearRequest> _pendingGears = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _lastFanReports = new(StringComparer.OrdinalIgnoreCase);
    private long _nextGearRequest;
    private Timer? _fanExpiry;
    private readonly FlydigiSpaceStationClient _flydigiClient = new();
    private int _flydigiOperation;

    // The host can still be paired with a previous, independently installed worker.
    internal static WirelessDeviceBatteryInfo MergeDevice(WirelessDeviceBatteryInfo row, WirelessDeviceBatteryInfo? previous)
    {
        if (!row.IsCooler && !(row.Key.StartsWith("bt:", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(row.Name?.Replace(" ", ""), "FlyDigiBS2PRO", StringComparison.OrdinalIgnoreCase))) return row;

        var same = previous is { IsCooler: true } && string.Equals(row.Key, previous.Key, StringComparison.OrdinalIgnoreCase);
        var fan = row.Connected && !row.Asleep && same ? previous!.Cooler : null;
        return row with
        {
            Kind = "cooler", Cooler = fan, Percent = null, Level = null, Detail = null, MeasuredAt = null,
            Connected = fan is not null, Asleep = false, Full = false, Charging = false, SupportsVibration = false,
            Stats = null, History12h = null, Dpi = null, Buds = null
        };
    }

    public Task<bool> SelectCoolerGearAsync(string key, int gear, int expectedRpm) =>
        ChangeCoolerModeAsync(key, gear, expectedRpm, null, null);

    public Task<bool> DisableCoolerSmartAsync(string key, int preferredGear) =>
        ChangeCoolerModeAsync(key, 0, 0, null, preferredGear);

    public Task<bool> EnableCoolerSmartAsync(string key, int temperature) =>
        ChangeCoolerModeAsync(key, 0, 0, temperature, null);

    public async Task<FlydigiModeRead> ReadFlydigiSmartModeAsync(string key)
    {
        if (!IsBs2ProKey(key)) return new(false, null, false);
        try
        {
            var reading = await _flydigiClient.ReadSmartModeAsync().WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            DiagnosticsLogService.Write("wireless-cooler-official-mode-read-result", details: $"key={key}; success={reading.Success}; mode={reading.Mode?.ToString() ?? "fixed"}; custom={reading.CustomAvailable}");
            if (reading.SavedCustomConfig is { Length: > 0 } config)
                SaveFlydigiCustomConfig(key, config);
            ApplyFlydigiMode(key, reading);
            return reading;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("wireless-cooler-official-mode-read", exception, key);
            ApplyFlydigiMode(key, new(false, null, false));
            return new(false, null, false);
        }
    }

    public async Task<bool> SelectFlydigiSmartModeAsync(string key, int mode)
    {
        if (!IsBs2ProKey(key) || mode is < 0 or > 2 || Interlocked.CompareExchange(ref _flydigiOperation, 1, 0) != 0)
            return false;
        try
        {
            var cached = LoadFlydigiCustomConfig(key);
            var reading = await _flydigiClient.SelectSmartModeAsync(mode, cached).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            DiagnosticsLogService.Write("wireless-cooler-official-mode-change-result", details: $"key={key}; requested={mode}; success={reading.Success}; mode={reading.Mode?.ToString() ?? "fixed"}");
            if (reading.SavedCustomConfig is { Length: > 0 } config)
                SaveFlydigiCustomConfig(key, config);
            ApplyFlydigiMode(key, reading);
            return reading.Success && reading.Mode == mode;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("wireless-cooler-official-mode-change", exception, $"key={key}; mode={mode}");
            return false;
        }
        finally { Volatile.Write(ref _flydigiOperation, 0); }
    }

    public async Task<bool> SelectFixedCoolerModeAsync(string key)
    {
        if (!IsBs2ProKey(key) || Interlocked.CompareExchange(ref _flydigiOperation, 1, 0) != 0)
            return false;
        try
        {
            var reading = await _flydigiClient.SetFixedModeAsync(LoadFlydigiCustomConfig(key))
                .WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            DiagnosticsLogService.Write("wireless-cooler-official-fixed-mode-change-result", details: $"key={key}; success={reading.Success}; mode={reading.Mode?.ToString() ?? "fixed"}");
            if (reading.SavedCustomConfig is { Length: > 0 } config)
                SaveFlydigiCustomConfig(key, config);
            ApplyFlydigiMode(key, reading);
            return reading.Success && reading.Mode is null;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("wireless-cooler-official-fixed-mode-change", exception, key);
            return false;
        }
        finally { Volatile.Write(ref _flydigiOperation, 0); }
    }

    private static bool IsBs2ProKey(string key) => key.StartsWith("bt:", StringComparison.OrdinalIgnoreCase);

    private void ApplyFlydigiMode(string key, FlydigiModeRead reading)
    {
        lock (_gate)
        {
            if (_disposed || !_snapshot.IsRunning) return;
            var mode = reading.Success ? reading.Mode : null;
            var next = _snapshot.WithFlydigiMode(key, mode, reading.CustomAvailable, !reading.Success);
            if (ReferenceEquals(next, _snapshot)) return;
            UpdateSnapshotLocked(next);
        }
    }

    private byte[]? LoadFlydigiCustomConfig(string key)
    {
        lock (_gate)
        {
            var configs = _settings.FlydigiCustomCoolingConfigs;
            if (configs is null || !configs.TryGetValue(key, out var encoded)) return null;
            try { return Convert.FromBase64String(encoded); }
            catch (FormatException exception)
            {
                DiagnosticsLogService.Write("wireless-cooler-custom-curve-cache-invalid", exception, key);
                return null;
            }
        }
    }

    private void SaveFlydigiCustomConfig(string key, byte[] config)
    {
        if (config.Length is <= 0 or > 65_536) return;
        lock (_gate)
        {
            if (_disposed) return;
            var configs = new Dictionary<string, string>(_settings.FlydigiCustomCoolingConfigs, StringComparer.OrdinalIgnoreCase)
            {
                [key] = Convert.ToBase64String(config)
            };
            _settings = (_settings with { FlydigiCustomCoolingConfigs = configs }).Normalize();
            SaveSettingsToDiskLocked(_settingsFilePathProvider(), _settings);
        }
    }

    public bool HasManagedCoolers
    {
        get { lock (_gate) return _snapshot.Devices.Any(d => d.Cooler is { IsSmart: true, SmartManaged: true }); }
    }

    public async Task<bool> UpdateCoolerTemperatureAsync(int temperature)
    {
        if (temperature is < 0 or > 125) return false;
        string[] keys;
        lock (_gate)
            keys = _snapshot.Devices.Where(d => d.Cooler is { IsSmart: true, SmartManaged: true }).Select(d => d.Key).ToArray();
        if (keys.Length == 0) return false;
        var expiresMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 4500;
        var sent = true;
        foreach (var key in keys)
            sent &= await SendStdinCommandAsync(JsonSerializer.Serialize(new { cmd = "cooler_temperature", key, temperature, expiresMs }), false)
                .ConfigureAwait(false);
        return sent;
    }

    private async Task<bool> ChangeCoolerModeAsync(string key, int gear, int expectedRpm, int? temperature, int? preferredGear)
    {
        GearRequest request;
        lock (_gate)
        {
            var fan = FindFanLocked(key);
            if (_disposed || !_snapshot.IsRunning || fan is null || _pendingGears.ContainsKey(key) ||
                !_lastFanReports.TryGetValue(key, out var last) || Environment.TickCount64 - last > 3000) return false;
            if (gear == 0
                ? preferredGear is { } back ? !fan.CanSelect(back) : !fan.CanToggleSmart || fan.IsSmart || temperature is not (>= 0 and <= 125)
                : !fan.CanSelect(gear) || fan.Presets[gear - 1] != expectedRpm) return false;
            var requestGear = gear == 0 && preferredGear is { } chosen ? chosen : gear;
            var requestRpm = gear == 0 && preferredGear is { } selected ? fan.Presets[selected - 1] : expectedRpm;
            request = new(++_nextGearRequest, requestGear, requestRpm, temperature,
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
            _pendingGears.Add(key, request);
        }
        try
        {
            var expiresMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 4000;
            var payload = gear == 0 && temperature is { } temp
                ? JsonSerializer.Serialize(new { cmd = "enable_cooler_smart", key, temperature = temp, requestId = request.Id, expiresMs })
                : gear == 0
                    ? JsonSerializer.Serialize(new { cmd = "disable_cooler_smart", key, gear = preferredGear, requestId = request.Id, expiresMs })
                    : JsonSerializer.Serialize(new { cmd = "set_cooler_gear", key, gear, expectedRpm, requestId = request.Id, expiresMs });
            if (!await SendStdinCommandAsync(payload, false).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false)) return false;
            return await request.Completion.Task.WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false);
        }
        catch (TimeoutException) { return false; }
        finally
        {
            lock (_gate)
            {
                if (_pendingGears.GetValueOrDefault(key) == request) _pendingGears.Remove(key);
            }
        }
    }

    private WirelessCoolerInfo? FindFanLocked(string key) => _snapshot.Devices.FirstOrDefault(d =>
        d.IsCooler && d.Connected && string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase))?.Cooler;

    private void HandleCoolerMessage(object sender, PluginSnapshotPayload message)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(sender, _process) || !_snapshot.IsRunning) return;
            var key = message.CoolerKey!;
            if (message.RequestId is { } id)
            {
                if (_pendingGears.TryGetValue(key, out var pending) && pending.Id == id)
                {
                    var fan = FindFanLocked(key);
                    var confirmed = message.Confirmed && (pending.Temperature.HasValue
                        ? fan is { IsSmart: true, SmartManaged: true, TargetRpm: > 0 }
                        : fan?.Matches(pending.Gear, pending.Rpm) == true);
                    pending.Completion.TrySetResult(confirmed);
                }
                return;
            }
            var next = _snapshot.WithCooler(key, message.Cooler);
            if (ReferenceEquals(next, _snapshot)) return;
            if (message.Cooler is { Valid: true })
            {
                _lastFanReports[key] = Environment.TickCount64;
                _fanExpiry ??= new Timer(ExpireFanReports, null, 1000, 1000);
            }
            else DropFanLocked(key);
            UpdateSnapshotLocked(next with { CoolerUpdate = true });
        }
    }

    private void ExpireFanReports(object? state)
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var key in _lastFanReports.Where(e => Environment.TickCount64 - e.Value > 4000).Select(e => e.Key).ToArray())
            {
                DropFanLocked(key);
                UpdateSnapshotLocked(_snapshot.WithCooler(key, null) with { CoolerUpdate = true });
            }
        }
    }

    private void DropFanLocked(string key)
    {
        _lastFanReports.Remove(key);
        if (_pendingGears.Remove(key, out var req)) req.Completion.TrySetResult(false);
        if (_lastFanReports.Count == 0)
        {
            _fanExpiry?.Dispose();
            _fanExpiry = null;
        }
    }

    private void DropCoolerLocked(string key)
    {
        DropFanLocked(key);
        _snapshot = _snapshot.WithCooler(key, null);
    }

    private void PruneCoolersLocked(WirelessDeviceBatteryInfo[] devices)
    {
        foreach (var key in _lastFanReports.Keys.ToArray())
            if (!devices.Any(d => d.Cooler is not null && string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase)))
                DropFanLocked(key);
    }

    private void ResetCoolersLocked()
    {
        foreach (var key in _lastFanReports.Keys.ToArray())
        {
            DropFanLocked(key);
            _snapshot = _snapshot.WithCooler(key, null);
        }
        _snapshot = _snapshot with { CoolerUpdate = false };
    }
}
