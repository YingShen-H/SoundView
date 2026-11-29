using SoundView.Core.Configuration;
using SoundView.Core.Models;

namespace SoundView.Core.Routing;

public sealed class RouteOrchestrator
{
    private readonly Dictionary<string, RuntimeRouteState> _runtimeStates = new(StringComparer.Ordinal);
    private readonly IRouteApplier _routeApplier;

    public RouteOrchestrator()
        : this(new UnsupportedRouteApplier())
    {
    }

    public RouteOrchestrator(IRouteApplier routeApplier)
    {
        _routeApplier = routeApplier;
    }

    public Task<IReadOnlyList<RuntimeRouteState>> RefreshAsync(
        RouteConfiguration configuration,
        CancellationToken cancellationToken)
    {
        return RefreshAsync(
            configuration,
            new Dictionary<string, MonitorInfo?>(),
            DateTimeOffset.Now,
            cancellationToken);
    }

    public Task<IReadOnlyList<RuntimeRouteState>> RefreshAsync(
        RouteConfiguration configuration,
        IReadOnlyDictionary<string, MonitorInfo?> dominantMonitorsByApp,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        return RefreshAsync(
            configuration,
            _runtimeStates,
            dominantMonitorsByApp,
            now,
            cancellationToken);
    }

    public async Task<IReadOnlyList<RuntimeRouteState>> RefreshAsync(
        RouteConfiguration configuration,
        IReadOnlyDictionary<string, RuntimeRouteState> previousStates,
        IReadOnlyDictionary<string, MonitorInfo?> dominantMonitorsByApp,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var states = new List<RuntimeRouteState>();

        foreach (var settings in configuration.Apps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var previousState = previousStates.TryGetValue(settings.Identity.StableId, out var state)
                ? state
                : new RuntimeRouteState(settings.Identity, settings.LastOutputDeviceId, null, null, null, "");
            var dominantMonitor = dominantMonitorsByApp.TryGetValue(settings.Identity.StableId, out var monitor)
                ? monitor
                : null;
            var mapping = dominantMonitor is null
                ? null
                : configuration.MonitorMappings.FirstOrDefault(item =>
                    item.IsPresent && string.Equals(item.MonitorId, dominantMonitor.Id, StringComparison.Ordinal));
            var decision = RoutingPolicy.Evaluate(
                settings,
                previousState,
                dominantMonitor,
                mapping,
                now,
                configuration.DefaultSwitchDelay);

            states.Add(await ApplyDecisionAsync(
                settings.Identity,
                previousState,
                dominantMonitor,
                decision,
                cancellationToken));
        }

        var stateArray = states.ToArray();

        _runtimeStates.Clear();
        foreach (var state in stateArray)
        {
            _runtimeStates[state.Identity.StableId] = state;
        }

        return stateArray;
    }

    private async Task<RuntimeRouteState> ApplyDecisionAsync(
        AppIdentity identity,
        RuntimeRouteState previousState,
        MonitorInfo? dominantMonitor,
        RouteDecision decision,
        CancellationToken cancellationToken)
    {
        if (decision.Kind == RouteDecisionKind.FollowSystem && previousState.CurrentOutputDeviceId is not null)
        {
            var result = await _routeApplier.ApplyAsync(identity, null, cancellationToken);
            if (!result.Succeeded)
            {
                return previousState with
                {
                    Identity = identity,
                    DominantMonitorId = dominantMonitor?.Id,
                    PendingOutputDeviceId = null,
                    PendingSwitchAt = null,
                    StatusText = result.ErrorMessage ?? "音频路由未应用"
                };
            }
        }

        if (decision.Kind == RouteDecisionKind.ApplySwitch)
        {
            var result = await _routeApplier.ApplyAsync(identity, decision.TargetDeviceId, cancellationToken);
            if (!result.Succeeded)
            {
                return previousState with
                {
                    Identity = identity,
                    DominantMonitorId = dominantMonitor?.Id,
                    PendingOutputDeviceId = decision.TargetDeviceId,
                    PendingSwitchAt = null,
                    StatusText = result.ErrorMessage ?? "音频路由未应用"
                };
            }
        }

        return ApplyDecision(identity, previousState, dominantMonitor, decision);
    }

    private static RuntimeRouteState ApplyDecision(
        AppIdentity identity,
        RuntimeRouteState previousState,
        MonitorInfo? dominantMonitor,
        RouteDecision decision)
    {
        return decision.Kind switch
        {
            RouteDecisionKind.FollowSystem => previousState with
            {
                Identity = identity,
                CurrentOutputDeviceId = null,
                DominantMonitorId = dominantMonitor?.Id,
                PendingOutputDeviceId = null,
                PendingSwitchAt = null,
                StatusText = decision.StatusText
            },
            RouteDecisionKind.CancelPendingSwitch => previousState with
            {
                Identity = identity,
                DominantMonitorId = dominantMonitor?.Id,
                PendingOutputDeviceId = null,
                PendingSwitchAt = null,
                StatusText = decision.StatusText
            },
            RouteDecisionKind.StartPendingSwitch => previousState with
            {
                Identity = identity,
                DominantMonitorId = dominantMonitor?.Id,
                PendingOutputDeviceId = decision.TargetDeviceId,
                PendingSwitchAt = decision.ApplyAt,
                StatusText = decision.StatusText
            },
            RouteDecisionKind.ApplySwitch => previousState with
            {
                Identity = identity,
                CurrentOutputDeviceId = decision.TargetDeviceId,
                DominantMonitorId = dominantMonitor?.Id,
                PendingOutputDeviceId = null,
                PendingSwitchAt = null,
                StatusText = decision.StatusText
            },
            RouteDecisionKind.NoChange => previousState with
            {
                Identity = identity,
                DominantMonitorId = dominantMonitor?.Id,
                PendingOutputDeviceId = GetPreservedPendingOutputDeviceId(previousState, decision),
                PendingSwitchAt = decision.ApplyAt,
                StatusText = decision.StatusText
            },
            _ => previousState with
            {
                Identity = identity,
                DominantMonitorId = dominantMonitor?.Id,
                PendingOutputDeviceId = decision.ApplyAt is null ? null : decision.TargetDeviceId,
                PendingSwitchAt = decision.ApplyAt,
                StatusText = decision.StatusText
            }
        };
    }

    private static string? GetPreservedPendingOutputDeviceId(
        RuntimeRouteState previousState,
        RouteDecision decision)
    {
        if (decision.ApplyAt is not null)
        {
            return decision.TargetDeviceId;
        }

        return string.Equals(previousState.PendingOutputDeviceId, decision.TargetDeviceId, StringComparison.Ordinal)
            ? previousState.PendingOutputDeviceId
            : null;
    }

    private sealed class UnsupportedRouteApplier : IRouteApplier
    {
        public Task<RouteApplyResult> ApplyAsync(
            AppIdentity app,
            string? deviceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(RouteApplyResult.Failure("音频路由后端未实现，未切换真实输出设备"));
        }
    }
}
