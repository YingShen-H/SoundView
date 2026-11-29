using SoundView.Core.Models;

namespace SoundView.Platform.Audio;

public sealed class CoreAudioRouter : IAudioRouter
{
    private readonly ICoreAudioInterop _interop;

    public CoreAudioRouter()
        : this(new WindowsCoreAudioInterop())
    {
    }

    internal CoreAudioRouter(ICoreAudioInterop interop)
    {
        _interop = interop;
    }

    public Task<IReadOnlyList<AudioDeviceInfo>> GetOutputDevicesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var defaultDeviceId = _interop.GetDefaultOutputDeviceId();
        var devices = _interop.GetOutputEndpoints()
            .Select(endpoint => new AudioDeviceInfo(
                endpoint.Id,
                endpoint.DisplayName,
                string.Equals(endpoint.Id, defaultDeviceId, StringComparison.Ordinal),
                endpoint.IsAvailable))
            .ToArray();

        return Task.FromResult<IReadOnlyList<AudioDeviceInfo>>(devices);
    }

    public Task<string?> GetOutputDeviceDisplayNameAsync(
        string deviceId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_interop.GetOutputEndpointDisplayName(deviceId));
    }

    public Task<IReadOnlyList<AudioSessionInfo>> GetSessionsAsync(
        CancellationToken cancellationToken,
        bool includeVolumeDetails = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sessions = _interop.GetSessions(includeVolumeDetails)
            .Where(session => !session.IsSystemSoundsSession)
            .Select(CreateSessionInfo)
            .ToArray();

        return Task.FromResult<IReadOnlyList<AudioSessionInfo>>(sessions);
    }

    public Task<float> GetOutputDeviceVolumeAsync(string deviceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateOutputDevice(deviceId);
        return Task.FromResult(CoreAudioInterop.ClampVolume(_interop.GetOutputDeviceVolume(deviceId)));
    }

    public Task<bool> GetOutputDeviceMutedAsync(string deviceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateOutputDevice(deviceId);
        return Task.FromResult(_interop.GetOutputDeviceMuted(deviceId));
    }

    public async Task<AudioSessionInfo?> GetSessionAsync(AppIdentity app, CancellationToken cancellationToken)
    {
        var sessions = await GetSessionsAsync(cancellationToken);
        return sessions.FirstOrDefault(session => MatchesApp(session.App, app));
    }

    public Task SetAppVolumeAsync(AppIdentity app, float volume, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var matchingSessions = FindMatchingSessions(app);
        if (matchingSessions.Count == 0)
        {
            throw new NotSupportedException($"No active Core Audio session was found for '{app.DisplayName}'.");
        }

        var normalizedVolume = CoreAudioInterop.ClampVolume(volume);
        foreach (var session in matchingSessions)
        {
            _interop.SetSessionVolume(session.SessionId, normalizedVolume);
        }

        return Task.CompletedTask;
    }

    public Task SetAppMutedAsync(AppIdentity app, bool muted, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var matchingSessions = FindMatchingSessions(app);
        if (matchingSessions.Count == 0)
        {
            throw new NotSupportedException($"No active Core Audio session was found for '{app.DisplayName}'.");
        }

        foreach (var session in matchingSessions)
        {
            _interop.SetSessionMuted(session.SessionId, muted);
        }

        return Task.CompletedTask;
    }

    public Task SetOutputDeviceVolumeAsync(string deviceId, float volume, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateOutputDevice(deviceId);
        _interop.SetOutputDeviceVolume(deviceId, CoreAudioInterop.ClampVolume(volume));
        return Task.CompletedTask;
    }

    public Task SetOutputDeviceMutedAsync(string deviceId, bool muted, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateOutputDevice(deviceId);
        _interop.SetOutputDeviceMuted(deviceId, muted);
        return Task.CompletedTask;
    }

    public Task SetDefaultOutputDeviceAsync(string deviceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateOutputDevice(deviceId);
        _interop.SetDefaultOutputEndpoint(deviceId);
        return Task.CompletedTask;
    }

    public Task SetAppOutputDeviceAsync(AppIdentity app, string? deviceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedDeviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
        if (normalizedDeviceId is not null && !_interop.GetOutputEndpoints().Any(endpoint =>
                endpoint.IsAvailable &&
                string.Equals(endpoint.Id, normalizedDeviceId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new NotSupportedException($"Core Audio output device '{deviceId}' is not available.");
        }

        var processIds = FindMatchingSessions(app)
            .Select(session => session.ProcessId)
            .Distinct()
            .ToArray();
        if (processIds.Length == 0)
        {
            throw new NotSupportedException($"No active Core Audio session was found for '{app.DisplayName}'.");
        }

        foreach (var processId in processIds)
        {
            _interop.SetAppOutputDevice(processId, normalizedDeviceId);
        }

        return Task.CompletedTask;
    }

    private static AudioSessionInfo CreateSessionInfo(CoreAudioSessionSnapshot session)
    {
        var processName = Path.GetFileNameWithoutExtension(session.ProcessName);
        var stableName = string.IsNullOrWhiteSpace(processName) ? session.ProcessName : processName;
        var displayName = ResolveDisplayName(stableName);
        var app = new AppIdentity(
            $"exe:{stableName.ToLowerInvariant()}",
            displayName,
            session.ExecutablePath ?? session.ProcessName,
            null);

        return new AudioSessionInfo(app, session.OutputDeviceId, session.Volume, session.IsMuted);
    }

    private static string ResolveDisplayName(string processName)
    {
        return processName.ToLowerInvariant() switch
        {
            "msedge" => "微软 Edge",
            "msedgewebview2" => "微软 Edge WebView2",
            "qq" => "QQ",
            "weixin" or "wechat" => "微信",
            "musicplug" => "QQ音乐",
            "cloudmusic" => "网易云音乐",
            "qqlive" => "腾讯视频",
            "chrome" => "谷歌 Chrome",
            "firefox" => "火狐浏览器",
            // AF Media 改用与主程序相同的宿主名后，其音频会话按产品名显示，
            // 与主程序自身的会话合并为同一路由条目（类似 QQ 多进程共享一行）。
            // After AF Media adopted the same host image name as the main app, its
            // audio session is shown as the product name and merges with the main
            // app's session into one routing entry (like QQ's shared row).
            "audioroute.app" or "auto follow" or "soundview" => "SoundView",
            "afmediabar" or "af media" => "AF Media",
            _ => processName,
        };
    }

    private List<CoreAudioSessionSnapshot> FindMatchingSessions(AppIdentity requestedApp)
    {
        return _interop.GetSessions()
            .Where(session => !session.IsSystemSoundsSession)
            .Where(session => MatchesApp(CreateSessionInfo(session).App, requestedApp))
            .ToList();
    }

    private void ValidateOutputDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || !_interop.GetOutputEndpoints().Any(endpoint =>
                endpoint.IsAvailable &&
                string.Equals(endpoint.Id, deviceId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new NotSupportedException($"Core Audio output device '{deviceId}' is not available.");
        }
    }

    private static bool MatchesApp(AppIdentity actual, AppIdentity requested)
    {
        if (!string.IsNullOrWhiteSpace(requested.ExecutablePath))
        {
            return CoreAudioInterop.ProcessMatches(actual.ExecutablePath ?? string.Empty, requested.ExecutablePath);
        }

        return string.Equals(actual.StableId, requested.StableId, StringComparison.OrdinalIgnoreCase);
    }
}
