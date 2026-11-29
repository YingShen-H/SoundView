using System.IO;
using System.Diagnostics;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SoundView.Platform.Audio;

internal interface ICoreAudioInterop
{
    IReadOnlyList<CoreAudioEndpointSnapshot> GetOutputEndpoints();

    string? GetOutputEndpointDisplayName(string deviceId);

    string? GetDefaultOutputDeviceId();

    IReadOnlyList<CoreAudioSessionSnapshot> GetSessions(bool includeVolumeDetails = true);

    float GetOutputDeviceVolume(string deviceId);

    bool GetOutputDeviceMuted(string deviceId);

    void SetSessionVolume(string sessionId, float value);

    void SetSessionMuted(string sessionId, bool value);

    void SetOutputDeviceVolume(string deviceId, float value);

    void SetOutputDeviceMuted(string deviceId, bool value);

    void SetDefaultOutputEndpoint(string deviceId);

    void SetAppOutputDevice(uint processId, string? deviceId);
}

internal sealed record CoreAudioEndpointSnapshot(
    string Id,
    string DisplayName,
    bool IsAvailable);

internal sealed record CoreAudioSessionSnapshot(
    string SessionId,
    uint ProcessId,
    string ProcessName,
    string? OutputDeviceId,
    float Volume,
    bool IsMuted,
    bool IsSystemSoundsSession,
    string? ExecutablePath = null);

internal static class CoreAudioInterop
{
    public static bool ProcessMatches(string executableName, string processName)
    {
        if (string.IsNullOrWhiteSpace(executableName) || string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var executableBaseName = Path.GetFileNameWithoutExtension(executableName);
        var processBaseName = Path.GetFileNameWithoutExtension(processName);

        return string.Equals(executableBaseName, processBaseName, StringComparison.OrdinalIgnoreCase);
    }

    public static float ClampVolume(float value)
    {
        return float.IsNaN(value) ? 0f : Math.Clamp(value, 0f, 1f);
    }

    internal static string? TryGetProcessPath(uint processId)
    {
        var processHandle = NativeMethods.OpenProcess(
            NativeMethods.ProcessQueryLimitedInformation,
            false,
            processId);
        if (processHandle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            var length = (uint)buffer.Capacity;
            return NativeMethods.QueryFullProcessImageName(
                       processHandle,
                       0,
                       buffer,
                       ref length)
                ? buffer.ToString()
                : null;
        }
        finally
        {
            NativeMethods.CloseHandle(processHandle);
        }
    }

    private static class NativeMethods
    {
        internal const uint ProcessQueryLimitedInformation = 0x1000;

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr OpenProcess(
            uint desiredAccess,
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool inheritHandle,
            uint processId);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool QueryFullProcessImageName(
            IntPtr processHandle,
            uint flags,
            StringBuilder executablePath,
            ref uint pathLength);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr handle);
    }
}

internal sealed class WindowsCoreAudioInterop : ICoreAudioInterop
{
    // 刷新循环每 500ms 会多次请求端点/会话/设备（取数、应用器各一次）。
    // 端点列表 1 秒、会话列表 2 秒的 TTL 让真实 COM 枚举降为每 2~4 个周期一次；
    // 设备音量/静音对象缓存 250ms 保证面板可见时的读数基本实时。
    // The refresh loop asks for endpoints/sessions/devices several times per tick
    // (capture, applier). A 1s endpoint TTL and 2s session TTL cut real COM
    // enumerations to once per 2-4 cycles; the 250ms device-object cache keeps
    // panel-visible volume reads near real time.
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan EndpointCacheLifetime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SessionCacheLifetime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ProcessCacheLifetime = TimeSpan.FromSeconds(30);

    private readonly IAudioPolicyConfig _audioPolicyConfig;
    private readonly object _cacheLock = new();
    private IReadOnlyList<CoreAudioEndpointSnapshot>? _endpointCache;
    private DateTimeOffset _endpointCacheAt = DateTimeOffset.MinValue;
    private IReadOnlyList<CoreAudioSessionSnapshot>? _sessionCache;
    private DateTimeOffset _sessionCacheAt = DateTimeOffset.MinValue;
    private bool _sessionCacheIncludesVolumeDetails;
    private readonly Dictionary<string, (MMDevice Device, DateTimeOffset At)> _deviceCache = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, (string ProcessName, string? ExecutablePath, DateTimeOffset At)> _processCache = new();

    public WindowsCoreAudioInterop()
        : this(new WindowsAudioPolicyConfig())
    {
    }

    internal WindowsCoreAudioInterop(IAudioPolicyConfig audioPolicyConfig)
    {
        _audioPolicyConfig = audioPolicyConfig;
    }

    public IReadOnlyList<CoreAudioEndpointSnapshot> GetOutputEndpoints()
    {
        lock (_cacheLock)
        {
            if (_endpointCache is { } cachedEndpoints &&
                DateTimeOffset.UtcNow - _endpointCacheAt < EndpointCacheLifetime)
            {
                return cachedEndpoints;
            }
        }

        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        var endpoints = new List<CoreAudioEndpointSnapshot>(devices.Count);

        for (var index = 0; index < devices.Count; index++)
        {
            using var device = devices[index];
            endpoints.Add(new CoreAudioEndpointSnapshot(device.ID, device.FriendlyName, device.State == DeviceState.Active));
        }

        lock (_cacheLock)
        {
            _endpointCache = endpoints;
            _endpointCacheAt = DateTimeOffset.UtcNow;
        }

        return endpoints;
    }

    public string? GetOutputEndpointDisplayName(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return null;
        }

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(deviceId);
            return string.IsNullOrWhiteSpace(device.FriendlyName)
                ? null
                : device.FriendlyName;
        }
        catch (Exception)
        {
            // A removed endpoint may no longer have a property store. The saved ID
            // remains usable for routing when it comes back, but there is no name to
            // show until Windows exposes the endpoint again.
            return null;
        }
    }

    public string? GetDefaultOutputDeviceId()
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        {
            return null;
        }

        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return device.ID;
    }

    public float GetOutputDeviceVolume(string deviceId)
    {
        var device = GetActiveOutputDevice(deviceId);
        return device.AudioEndpointVolume.MasterVolumeLevelScalar;
    }

    public bool GetOutputDeviceMuted(string deviceId)
    {
        var device = GetActiveOutputDevice(deviceId);
        return device.AudioEndpointVolume.Mute;
    }

    public IReadOnlyList<CoreAudioSessionSnapshot> GetSessions(bool includeVolumeDetails = true)
    {
        lock (_cacheLock)
        {
            if (_sessionCache is { } cachedSessions &&
                DateTimeOffset.UtcNow - _sessionCacheAt < SessionCacheLifetime &&
                CanUseSessionCache(includeVolumeDetails, _sessionCacheIncludesVolumeDetails))
            {
                return cachedSessions;
            }
        }

        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        var sessions = new List<CoreAudioSessionSnapshot>();

        for (var deviceIndex = 0; deviceIndex < devices.Count; deviceIndex++)
        {
            using var device = devices[deviceIndex];
            var deviceSessions = device.AudioSessionManager.Sessions;
            for (var sessionIndex = 0; sessionIndex < deviceSessions.Count; sessionIndex++)
            {
                var session = deviceSessions[sessionIndex];
                using (session)
                {
                    if (session.State == AudioSessionState.AudioSessionStateExpired)
                    {
                        continue;
                    }

                    var processId = (uint)session.GetProcessID;
                    var isSystemSounds = session.IsSystemSoundsSession;
                    if (processId == 0 || isSystemSounds)
                    {
                        continue;
                    }

                    // 进程名与可执行路径按进程号缓存（30 秒），避免每轮对同一批进程反复查询。
                    // Process name and image path are cached per pid (30s) so repeated ticks
                    // stop re-querying the same processes.
                    var (processName, executablePath) = GetProcessInfo(processId);
                    if (processName.Length == 0)
                    {
                        continue;
                    }

                    sessions.Add(new CoreAudioSessionSnapshot(
                        session.GetSessionIdentifier,
                        processId,
                        processName,
                        device.ID,
                        includeVolumeDetails ? CoreAudioInterop.ClampVolume(session.SimpleAudioVolume.Volume) : 0f,
                        includeVolumeDetails && session.SimpleAudioVolume.Mute,
                        false,
                        executablePath));
                }
            }
        }

        lock (_cacheLock)
        {
            _sessionCache = sessions;
            _sessionCacheAt = DateTimeOffset.UtcNow;
            _sessionCacheIncludesVolumeDetails = includeVolumeDetails;
        }

        return sessions;
    }

    /// <summary>
    /// A metadata-only cache contains synthetic zero volume/mute values and must
    /// never satisfy a panel-visible request. A detailed cache can safely serve a
    /// routing-only request because that caller ignores the extra UI fields.
    /// </summary>
    internal static bool CanUseSessionCache(
        bool requestIncludesVolumeDetails,
        bool cacheIncludesVolumeDetails) =>
        !requestIncludesVolumeDetails || cacheIncludesVolumeDetails;

    public void SetSessionVolume(string sessionId, float value)
    {
        var applied = false;
        ForEachSession(session =>
        {
            if (!string.Equals(session.GetSessionIdentifier, sessionId, StringComparison.Ordinal))
            {
                return;
            }

            session.SimpleAudioVolume.Volume = CoreAudioInterop.ClampVolume(value);
            applied = true;
        });

        if (!applied)
        {
            throw new NotSupportedException($"Core Audio session '{sessionId}' is no longer available.");
        }
    }

    public void SetSessionMuted(string sessionId, bool value)
    {
        var applied = false;
        ForEachSession(session =>
        {
            if (!string.Equals(session.GetSessionIdentifier, sessionId, StringComparison.Ordinal))
            {
                return;
            }

            session.SimpleAudioVolume.Mute = value;
            applied = true;
        });

        if (!applied)
        {
            throw new NotSupportedException($"Core Audio session '{sessionId}' is no longer available.");
        }
    }

    public void SetOutputDeviceVolume(string deviceId, float value)
    {
        var device = GetActiveOutputDevice(deviceId);
        device.AudioEndpointVolume.MasterVolumeLevelScalar = CoreAudioInterop.ClampVolume(value);
    }

    public void SetOutputDeviceMuted(string deviceId, bool value)
    {
        var device = GetActiveOutputDevice(deviceId);
        device.AudioEndpointVolume.Mute = value;
    }

    public void SetDefaultOutputEndpoint(string deviceId)
    {
        _audioPolicyConfig.SetDefaultEndpoint(deviceId, AudioPolicyRole.Console);
        _audioPolicyConfig.SetDefaultEndpoint(deviceId, AudioPolicyRole.Multimedia);
        _audioPolicyConfig.SetDefaultEndpoint(deviceId, AudioPolicyRole.Communications);
    }

    public void SetAppOutputDevice(uint processId, string? deviceId)
    {
        _audioPolicyConfig.SetPersistedDefaultAudioEndpoint(processId, deviceId);
    }

    private (string ProcessName, string? ExecutablePath) GetProcessInfo(uint processId)
    {
        lock (_processCache)
        {
            if (_processCache.TryGetValue(processId, out var cached) &&
                DateTimeOffset.UtcNow - cached.At < ProcessCacheLifetime)
            {
                return (cached.ProcessName, cached.ExecutablePath);
            }
        }

        var process = TryGetProcess(processId);
        if (process is null)
        {
            return (string.Empty, null);
        }

        string processName;
        string? executablePath;
        using (process)
        {
            processName = process.ProcessName + ".exe";
            executablePath = CoreAudioInterop.TryGetProcessPath(processId);
        }

        lock (_processCache)
        {
            _processCache[processId] = (processName, executablePath, DateTimeOffset.UtcNow);
        }

        return (processName, executablePath);
    }

    private static void ForEachSession(Action<AudioSessionControl> action)
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);

        for (var deviceIndex = 0; deviceIndex < devices.Count; deviceIndex++)
        {
            using var device = devices[deviceIndex];
            var deviceSessions = device.AudioSessionManager.Sessions;
            for (var sessionIndex = 0; sessionIndex < deviceSessions.Count; sessionIndex++)
            {
                using var session = deviceSessions[sessionIndex];
                if (session.State == AudioSessionState.AudioSessionStateExpired)
                {
                    continue;
                }

                action(session);
            }
        }
    }

    /// <summary>
    /// 返回缓存的设备对象（缓存拥有生命周期，调用方不要释放）；
    /// 设备失效或缓存过期时重新获取并整体替换。
    /// Returns a cache-owned device (callers must not dispose it); stale or invalid
    /// entries are replaced wholesale.
    /// </summary>
    private MMDevice GetActiveOutputDevice(string deviceId)
    {
        lock (_deviceCache)
        {
            if (_deviceCache.TryGetValue(deviceId, out var cached) &&
                DateTimeOffset.UtcNow - cached.At < CacheLifetime)
            {
                try
                {
                    if (cached.Device.State == DeviceState.Active)
                    {
                        return cached.Device;
                    }
                }
                catch (Exception)
                {
                    // 设备刚被移除时读取状态可能抛 COM 异常；按失效处理并重建。
                    // A just-removed device can throw on State access; treat as stale.
                }

                _deviceCache.Remove(deviceId);
                cached.Device.Dispose();
            }
        }

        using var enumerator = new MMDeviceEnumerator();
        var device = enumerator.GetDevice(deviceId);
        if (device.State != DeviceState.Active)
        {
            device.Dispose();
            throw new NotSupportedException($"Core Audio output device '{deviceId}' is not active.");
        }

        lock (_deviceCache)
        {
            if (_deviceCache.TryGetValue(deviceId, out var existing))
            {
                existing.Device.Dispose();
            }

            _deviceCache[deviceId] = (device, DateTimeOffset.UtcNow);
        }

        return device;
    }

    private static Process? TryGetProcess(uint processId)
    {
        try
        {
            return Process.GetProcessById((int)processId);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
