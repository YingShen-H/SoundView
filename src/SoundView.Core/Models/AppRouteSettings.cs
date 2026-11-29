namespace SoundView.Core.Models;

public sealed record AppRouteSettings(
    AppIdentity Identity,
    AppRouteMode Mode,
    string? ManualDeviceId,
    TimeSpan? AutoSwitchDelayOverride,
    string? LastOutputDeviceId);
