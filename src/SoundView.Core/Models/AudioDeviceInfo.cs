namespace SoundView.Core.Models;

public sealed record AudioDeviceInfo(
    string Id,
    string DisplayName,
    bool IsSystemDefault,
    bool IsAvailable);
