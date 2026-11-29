namespace SoundView.Core.Routing;

public enum RouteDecisionKind
{
    NoChange,
    FollowSystem,
    CancelPendingSwitch,
    StartPendingSwitch,
    ApplySwitch
}

public sealed record RouteDecision(
    RouteDecisionKind Kind,
    string? TargetDeviceId,
    DateTimeOffset? ApplyAt,
    string StatusText);
