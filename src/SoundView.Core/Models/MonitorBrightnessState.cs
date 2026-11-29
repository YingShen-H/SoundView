namespace SoundView.Core.Models;

public sealed record MonitorBrightnessState(
    string Id,
    string DisplayName,
    double? Percent,
    bool IsSupported,
    bool HasFreshValue,
    string? StatusMessage);
