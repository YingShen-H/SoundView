namespace SoundView.Core.Models;

public sealed record MonitorInfo(
    string Id,
    string DisplayName,
    int Left,
    int Top,
    int Right,
    int Bottom,
    bool IsPrimary,
    MonitorHardwareIdentity? HardwareIdentity = null);
