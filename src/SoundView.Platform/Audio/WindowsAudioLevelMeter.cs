using System.Runtime.InteropServices;

namespace SoundView.Platform.Audio;

/// <summary>
/// Poll from a serial background loop. Native meter handles are reused between
/// reads; only the device/session catalog is refreshed once per second.
/// Reset releases the handles while the panel is hidden, without disabling routing.
/// </summary>
public sealed class WindowsAudioLevelMeter : IAudioLevelMeter
{
    private const long CatalogRefreshMilliseconds = 1000;
    private readonly object _gate = new();
    private readonly Func<IAudioLevelSource> _sourceFactory;
    private readonly Func<long> _clock;
    private readonly Dictionary<string, MeterDevice> _devices = new(StringComparer.Ordinal);
    private IAudioLevelSource? _source;
    private long? _lastCatalogRefresh;
    private bool _disposed;

    public WindowsAudioLevelMeter()
        : this(() => new CoreAudioLevelSource(), () => Environment.TickCount64)
    {
    }

    internal WindowsAudioLevelMeter(Func<IAudioLevelSource> sourceFactory, Func<long> clock)
    {
        _sourceFactory = sourceFactory;
        _clock = clock;
    }

    public AudioLevelSnapshot Read()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var now = _clock();
            if (_lastCatalogRefresh is not { } last || now - last >= CatalogRefreshMilliseconds)
            {
                _lastCatalogRefresh = now;
                RefreshCatalog();
            }

            if (_devices.Count == 0)
            {
                return AudioLevelSnapshot.Empty;
            }

            var devicePeaks = new Dictionary<string, float>(StringComparer.Ordinal);
            var appPeaks = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var (deviceId, device) in _devices.ToArray())
            {
                AudioDeviceLevel level;
                try
                {
                    level = device.Handle.Read();
                }
                catch (Exception exception) when (IsUnavailable(exception))
                {
                    RemoveDevice(deviceId);
                    continue;
                }

                devicePeaks[deviceId] = level.IsSilent ? 0f : NormalizePeak(level.Peak);
                foreach (var (instanceId, session) in device.Sessions.ToArray())
                {
                    try
                    {
                        // Still validate muted-device sessions so expired handles are dropped.
                        var peak = NormalizePeak(session.ReadPeak());
                        if (level.IsSilent)
                        {
                            peak = 0f;
                        }

                        appPeaks[session.AppId] = Math.Max(appPeaks.GetValueOrDefault(session.AppId), peak);
                    }
                    catch (Exception exception) when (IsUnavailable(exception))
                    {
                        device.Sessions.Remove(instanceId);
                        Release(session);
                    }
                }
            }

            return new AudioLevelSnapshot(devicePeaks, appPeaks);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            Clear();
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

            Clear();
            _disposed = true;
        }
    }

    private void RefreshCatalog()
    {
        IReadOnlyList<string> deviceIds;
        try
        {
            _source ??= _sourceFactory();
            deviceIds = _source.GetDeviceIds();
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            // The audio service can restart. Drop its enumerator and reconnect on
            // the next catalog tick rather than keeping a disconnected COM proxy.
            ClearHandles();
            return;
        }

        var present = deviceIds.ToHashSet(StringComparer.Ordinal);
        foreach (var staleId in _devices.Keys.Where(id => !present.Contains(id)).ToArray())
        {
            RemoveDevice(staleId);
        }

        foreach (var deviceId in deviceIds)
        {
            if (!_devices.TryGetValue(deviceId, out var device))
            {
                try
                {
                    device = new MeterDevice(_source!.OpenDevice(deviceId));
                    _devices.Add(deviceId, device);
                }
                catch (Exception exception) when (IsUnavailable(exception))
                {
                    continue;
                }
            }

            IReadOnlyList<IAudioLevelSession> sessions;
            try
            {
                sessions = device.Handle.OpenSessions();
            }
            catch (Exception exception) when (IsUnavailable(exception))
            {
                // A transient enumeration failure must not blank healthy meters.
                continue;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var session in sessions)
            {
                seen.Add(session.InstanceId);
                if (device.Sessions.ContainsKey(session.InstanceId))
                {
                    Release(session);
                }
                else
                {
                    device.Sessions.Add(session.InstanceId, session);
                }
            }

            foreach (var staleId in device.Sessions.Keys.Where(id => !seen.Contains(id)).ToArray())
            {
                var stale = device.Sessions[staleId];
                device.Sessions.Remove(staleId);
                Release(stale);
            }
        }
    }

    private void RemoveDevice(string deviceId)
    {
        var device = _devices[deviceId];
        _devices.Remove(deviceId);
        foreach (var session in device.Sessions.Values)
        {
            Release(session);
        }

        Release(device.Handle);
    }

    private void Clear()
    {
        ClearHandles();
        _lastCatalogRefresh = null;
    }

    private void ClearHandles()
    {
        foreach (var id in _devices.Keys.ToArray())
        {
            RemoveDevice(id);
        }

        if (_source is not null)
        {
            Release(_source);
            _source = null;
        }
    }

    internal static float NormalizePeak(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;

    internal static string? GetAppId(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        // Process.ProcessName already omits .exe; preserve internal dots, e.g.
        // SoundView.App, exactly as the existing CoreAudioRouter does.
        var name = System.IO.Path.GetFileName(processName);
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return $"exe:{name.ToLowerInvariant()}";
    }

    internal static bool IsUnavailable(Exception exception) => exception is
        COMException or InvalidCastException or InvalidOperationException or ArgumentException or NotSupportedException or
        System.ComponentModel.Win32Exception or System.Security.SecurityException;

    private static void Release(IDisposable handle)
    {
        try
        {
            handle.Dispose();
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            // Losing one endpoint must not stop releasing the other handles.
        }
    }

    private sealed class MeterDevice(IAudioLevelDevice handle)
    {
        public IAudioLevelDevice Handle { get; } = handle;

        public Dictionary<string, IAudioLevelSession> Sessions { get; } = new(StringComparer.Ordinal);
    }
}

internal readonly record struct AudioDeviceLevel(float Peak, bool IsSilent);

internal interface IAudioLevelSource : IDisposable
{
    IReadOnlyList<string> GetDeviceIds();

    IAudioLevelDevice OpenDevice(string deviceId);
}

internal interface IAudioLevelDevice : IDisposable
{
    AudioDeviceLevel Read();

    IReadOnlyList<IAudioLevelSession> OpenSessions();
}

internal interface IAudioLevelSession : IDisposable
{
    string InstanceId { get; }

    string AppId { get; }

    float ReadPeak();
}
