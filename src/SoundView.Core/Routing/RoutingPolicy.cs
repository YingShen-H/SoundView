using SoundView.Core.Models;

namespace SoundView.Core.Routing;

public static class RoutingPolicy
{
    public static RouteDecision Evaluate(
        AppRouteSettings settings,
        RuntimeRouteState state,
        MonitorInfo? dominantMonitor,
        MonitorDeviceMapping? mapping,
        DateTimeOffset now,
        TimeSpan defaultDelay)
    {
        if (settings.Mode == AppRouteMode.FollowSystem)
        {
            return new RouteDecision(RouteDecisionKind.FollowSystem, null, null, "跟随系统");
        }

        if (settings.Mode == AppRouteMode.Manual)
        {
            if (string.IsNullOrWhiteSpace(settings.ManualDeviceId))
            {
                return new RouteDecision(RouteDecisionKind.NoChange, state.CurrentOutputDeviceId, null, "手动 · 未选择输出设备");
            }

            var kind = string.Equals(state.CurrentOutputDeviceId, settings.ManualDeviceId, StringComparison.Ordinal)
                ? RouteDecisionKind.NoChange
                : RouteDecisionKind.ApplySwitch;

            return new RouteDecision(kind, settings.ManualDeviceId, null, "手动");
        }

        if (dominantMonitor is null)
        {
            if (state.PendingOutputDeviceId is not null || state.PendingSwitchAt is not null)
            {
                return new RouteDecision(RouteDecisionKind.CancelPendingSwitch, state.CurrentOutputDeviceId, null, "未监测到窗口，已取消待切换");
            }

            return new RouteDecision(RouteDecisionKind.NoChange, state.CurrentOutputDeviceId, state.PendingSwitchAt, "未监测到窗口");
        }

        if (mapping is null || string.IsNullOrWhiteSpace(mapping.OutputDeviceId))
        {
            return new RouteDecision(RouteDecisionKind.FollowSystem, null, null, "自动 · 当前屏幕未绑定，跟随系统");
        }

        var targetDeviceId = mapping.OutputDeviceId;

        if (string.Equals(state.CurrentOutputDeviceId, targetDeviceId, StringComparison.Ordinal))
        {
            return new RouteDecision(RouteDecisionKind.NoChange, targetDeviceId, null, $"自动 已跟随 {GetMonitorNumber(dominantMonitor)}");
        }

        if (string.Equals(state.PendingOutputDeviceId, targetDeviceId, StringComparison.Ordinal))
        {
            if (state.PendingSwitchAt is { } pendingSwitchAt)
            {
                if (now >= pendingSwitchAt)
                {
                    return new RouteDecision(RouteDecisionKind.ApplySwitch, targetDeviceId, null, $"自动 已切换到 {GetMonitorNumber(dominantMonitor)}");
                }

                return new RouteDecision(RouteDecisionKind.NoChange, targetDeviceId, pendingSwitchAt, "等待切换");
            }

            return new RouteDecision(RouteDecisionKind.NoChange, targetDeviceId, null, state.StatusText);
        }

        var delay = settings.AutoSwitchDelayOverride ?? defaultDelay;
        var applyAt = now.Add(delay);
        return new RouteDecision(RouteDecisionKind.StartPendingSwitch, targetDeviceId, applyAt, "等待切换");
    }

    private static string GetMonitorNumber(MonitorInfo monitor)
    {
        var number = GetTrailingDigits(monitor.Id);
        if (number is not null)
        {
            return number;
        }

        return GetTrailingDigits(monitor.DisplayName) ?? monitor.DisplayName;
    }

    private static string? GetTrailingDigits(string value)
    {
        var end = value.Length;
        var start = end;
        while (start > 0 && char.IsDigit(value[start - 1]))
        {
            start--;
        }

        return start == end ? null : value[start..end];
    }
}
