using SoundView.Core.Models;

namespace SoundView.Platform.Audio;

public sealed record AudioSessionInfo(
    AppIdentity App,
    string? OutputDeviceId,
    float Volume,
    bool IsMuted);
