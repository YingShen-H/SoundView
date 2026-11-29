namespace SoundView.Core.Models;

public sealed record RuntimeRouteState(
    AppIdentity Identity,
    string? CurrentOutputDeviceId,
    string? DominantMonitorId,
    string? PendingOutputDeviceId,
    DateTimeOffset? PendingSwitchAt,
    string StatusText);
