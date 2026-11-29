using SoundView.Core.Models;

namespace SoundView.Platform.Audio;

public interface IAudioRouter
{
    Task<IReadOnlyList<AudioDeviceInfo>> GetOutputDevicesAsync(CancellationToken cancellationToken);

    Task<string?> GetOutputDeviceDisplayNameAsync(
        string deviceId,
        CancellationToken cancellationToken);

    Task<float> GetOutputDeviceVolumeAsync(string deviceId, CancellationToken cancellationToken);

    Task<bool> GetOutputDeviceMutedAsync(string deviceId, CancellationToken cancellationToken);

    /// <summary>
    /// includeVolumeDetails=false 时跳过每会话的音量/静音读取（仅路由场景使用），
    /// 供隐藏态刷新循环降低 COM 轮询开销。
    /// includeVolumeDetails=false skips per-session volume/mute reads (routing-only
    /// use), letting the hidden-state refresh loop cut COM polling cost.
    /// </summary>
    Task<IReadOnlyList<AudioSessionInfo>> GetSessionsAsync(
        CancellationToken cancellationToken,
        bool includeVolumeDetails = true);

    Task<AudioSessionInfo?> GetSessionAsync(AppIdentity app, CancellationToken cancellationToken);

    Task SetAppVolumeAsync(AppIdentity app, float volume, CancellationToken cancellationToken);

    Task SetOutputDeviceVolumeAsync(string deviceId, float volume, CancellationToken cancellationToken);

    Task SetOutputDeviceMutedAsync(string deviceId, bool muted, CancellationToken cancellationToken);

    Task SetDefaultOutputDeviceAsync(string deviceId, CancellationToken cancellationToken);

    Task SetAppMutedAsync(AppIdentity app, bool muted, CancellationToken cancellationToken);

    Task SetAppOutputDeviceAsync(AppIdentity app, string? deviceId, CancellationToken cancellationToken);
}
