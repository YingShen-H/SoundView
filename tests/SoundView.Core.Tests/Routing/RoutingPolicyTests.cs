using SoundView.Core.Models;
using SoundView.Core.Routing;

namespace SoundView.Core.Tests.Routing;

public sealed class RoutingPolicyTests
{
    private static readonly AppIdentity App = new("exe:davinci", "DaVinci Resolve", @"C:\Apps\Resolve.exe", null);

    [Fact]
    public void Evaluate_FollowSystemMode_DoesNotTakeOverRouting()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.FollowSystem, null, null, null);
        var state = new RuntimeRouteState(App, "device:realtek", "monitor:1", null, null, "");
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var mapping = new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true);

        var decision = RoutingPolicy.Evaluate(settings, state, monitor, mapping, DateTimeOffset.UnixEpoch, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.FollowSystem, decision.Kind);
        Assert.Null(decision.TargetDeviceId);
        Assert.Null(decision.ApplyAt);
    }

    [Fact]
    public void Evaluate_ManualModeWithDifferentDevice_AppliesManualChoice()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Manual, "device:sony", null, null);
        var state = new RuntimeRouteState(App, "device:realtek", "monitor:1", null, null, "");

        var decision = RoutingPolicy.Evaluate(settings, state, null, null, DateTimeOffset.UnixEpoch, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.ApplySwitch, decision.Kind);
        Assert.Equal("device:sony", decision.TargetDeviceId);
    }

    [Fact]
    public void Evaluate_ManualModeWithSameDevice_DoesNotSwitch()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Manual, "device:sony", null, null);
        var state = new RuntimeRouteState(App, "device:sony", "monitor:1", null, null, "");

        var decision = RoutingPolicy.Evaluate(settings, state, null, null, DateTimeOffset.UnixEpoch, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.NoChange, decision.Kind);
        Assert.Equal("device:sony", decision.TargetDeviceId);
    }

    [Fact]
    public void Evaluate_AutoModeOnMappedMonitor_StartsPendingSwitch()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Auto, null, null, "device:realtek");
        var state = new RuntimeRouteState(App, "device:realtek", "monitor:1", null, null, "");
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var mapping = new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true);
        var now = DateTimeOffset.Parse("2026-08-31T04:00:00Z");

        var decision = RoutingPolicy.Evaluate(settings, state, monitor, mapping, now, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.StartPendingSwitch, decision.Kind);
        Assert.Equal("device:sony", decision.TargetDeviceId);
        Assert.Equal(now.AddMilliseconds(650), decision.ApplyAt);
        Assert.Equal("等待切换", decision.StatusText);
    }

    [Fact]
    public void Evaluate_AutoModePendingTargetAfterDelay_AppliesSwitch()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Auto, null, null, "device:realtek");
        var applyAt = DateTimeOffset.Parse("2026-08-31T04:00:00.650Z");
        var state = new RuntimeRouteState(App, "device:realtek", "monitor:2", "device:sony", applyAt, "");
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var mapping = new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true);

        var decision = RoutingPolicy.Evaluate(settings, state, monitor, mapping, applyAt, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.ApplySwitch, decision.Kind);
        Assert.Equal("device:sony", decision.TargetDeviceId);
        Assert.Null(decision.ApplyAt);
        Assert.Equal("自动 已切换到 2", decision.StatusText);
    }

    [Fact]
    public void Evaluate_AutoModeOnMappedMonitor_UsesCompactFollowStatus()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Auto, null, null, "device:sony");
        var state = new RuntimeRouteState(App, "device:sony", "monitor:1", null, null, "");
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var mapping = new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true);

        var decision = RoutingPolicy.Evaluate(
            settings,
            state,
            monitor,
            mapping,
            DateTimeOffset.UnixEpoch,
            TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.NoChange, decision.Kind);
        Assert.Equal("自动 已跟随 2", decision.StatusText);
    }

    [Fact]
    public void Evaluate_AutoModeWithSamePendingTarget_PreservesPendingSwitch()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Auto, null, null, "device:realtek");
        var applyAt = DateTimeOffset.Parse("2026-08-31T04:00:00.650Z");
        var now = DateTimeOffset.Parse("2026-08-31T04:00:00.200Z");
        var state = new RuntimeRouteState(App, "device:realtek", "monitor:1", "device:sony", applyAt, "");
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var mapping = new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true);

        var decision = RoutingPolicy.Evaluate(settings, state, monitor, mapping, now, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.NoChange, decision.Kind);
        Assert.Equal("device:sony", decision.TargetDeviceId);
        Assert.Equal(applyAt, decision.ApplyAt);
        Assert.Equal("等待切换", decision.StatusText);
    }

    [Fact]
    public void Evaluate_AutoModeWithDifferentPendingTarget_RestartsPendingSwitch()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Auto, null, null, "device:realtek");
        var originalApplyAt = DateTimeOffset.Parse("2026-08-31T04:00:00.650Z");
        var now = DateTimeOffset.Parse("2026-08-31T04:00:00.200Z");
        var state = new RuntimeRouteState(App, "device:realtek", "monitor:1", "device:sony", originalApplyAt, "");
        var monitor = new MonitorInfo("monitor:3", "TV", 3840, 0, 5760, 1080, false);
        var mapping = new MonitorDeviceMapping("monitor:3", "TV", "device:hdmi", true);

        var decision = RoutingPolicy.Evaluate(settings, state, monitor, mapping, now, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.StartPendingSwitch, decision.Kind);
        Assert.Equal("device:hdmi", decision.TargetDeviceId);
        Assert.Equal(now.AddMilliseconds(650), decision.ApplyAt);
    }

    [Fact]
    public void Evaluate_AutoModeOnUnmappedMonitor_FollowsSystem()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Auto, null, null, "device:realtek");
        var state = new RuntimeRouteState(App, "device:realtek", "monitor:1", null, null, "");
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var mapping = new MonitorDeviceMapping("monitor:2", "Right", null, true);

        var decision = RoutingPolicy.Evaluate(settings, state, monitor, mapping, DateTimeOffset.UnixEpoch, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.FollowSystem, decision.Kind);
        Assert.Null(decision.TargetDeviceId);
        Assert.Contains("未绑定", decision.StatusText);
    }

    [Fact]
    public void Evaluate_AutoModeWithoutDominantMonitor_PreservesCurrentRoute()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Auto, null, null, "device:realtek");
        var state = new RuntimeRouteState(App, "device:realtek", null, null, null, "");

        var decision = RoutingPolicy.Evaluate(settings, state, null, null, DateTimeOffset.UnixEpoch, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.NoChange, decision.Kind);
        Assert.Equal("device:realtek", decision.TargetDeviceId);
        Assert.Equal("未监测到窗口", decision.StatusText);
    }

    [Fact]
    public void Evaluate_AutoModeWithoutDominantMonitor_CancelsPendingSwitch()
    {
        var settings = new AppRouteSettings(App, AppRouteMode.Auto, null, null, "device:realtek");
        var applyAt = DateTimeOffset.Parse("2026-08-31T04:00:00.650Z");
        var state = new RuntimeRouteState(App, "device:realtek", "monitor:2", "device:sony", applyAt, "");

        var decision = RoutingPolicy.Evaluate(settings, state, null, null, DateTimeOffset.UnixEpoch, TimeSpan.FromMilliseconds(650));

        Assert.Equal(RouteDecisionKind.CancelPendingSwitch, decision.Kind);
        Assert.Equal("device:realtek", decision.TargetDeviceId);
        Assert.Null(decision.ApplyAt);
        Assert.Equal("未监测到窗口，已取消待切换", decision.StatusText);
    }
}
