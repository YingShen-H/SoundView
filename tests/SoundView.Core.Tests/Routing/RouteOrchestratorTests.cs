using SoundView.Core.Configuration;
using SoundView.Core.Models;
using SoundView.Core.Routing;

namespace SoundView.Core.Tests.Routing;

public sealed class RouteOrchestratorTests
{
    [Fact]
    public async Task RefreshAsync_LeavesFollowSystemAppInFollowSystemState()
    {
        var edge = new AppIdentity("exe:edge", "Edge", @"C:\Edge\msedge.exe", null);
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(650),
            [new AppRouteSettings(edge, AppRouteMode.FollowSystem, null, null, null)],
            []);
        var orchestrator = new RouteOrchestrator(new SuccessfulRouteApplier());

        var states = await orchestrator.RefreshAsync(configuration, CancellationToken.None);

        var state = Assert.Single(states);
        Assert.Equal(edge, state.Identity);
        Assert.Equal("跟随系统", state.StatusText);
    }

    [Fact]
    public async Task RefreshAsync_CancelsPendingSwitchWhenMainWindowIsUnavailable()
    {
        var app = new AppIdentity("exe:davinci", "DaVinci Resolve", @"C:\Resolve.exe", null);
        var applyAt = DateTimeOffset.Parse("2026-08-31T04:00:00.650Z");
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(650),
            [new AppRouteSettings(app, AppRouteMode.Auto, null, null, null)],
            []);
        var previousStates = new Dictionary<string, RuntimeRouteState>
        {
            [app.StableId] = new RuntimeRouteState(app, "device:realtek", "monitor:2", "device:sony", applyAt, "等待切换到：device:sony")
        };
        var dominantMonitors = new Dictionary<string, MonitorInfo?>();
        var orchestrator = new RouteOrchestrator(new SuccessfulRouteApplier());

        var states = await orchestrator.RefreshAsync(
            configuration,
            previousStates,
            dominantMonitors,
            DateTimeOffset.Parse("2026-08-31T04:00:00.200Z"),
            CancellationToken.None);

        var state = Assert.Single(states);
        Assert.Equal("device:realtek", state.CurrentOutputDeviceId);
        Assert.Null(state.PendingOutputDeviceId);
        Assert.Null(state.PendingSwitchAt);
        Assert.Contains("已取消", state.StatusText);
    }

    [Fact]
    public async Task RefreshAsync_AppliesExpiredPendingSwitch()
    {
        var app = new AppIdentity("exe:game", "Game", @"C:\Game.exe", null);
        var applyAt = DateTimeOffset.Parse("2026-08-31T04:00:00.650Z");
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(650),
            [new AppRouteSettings(app, AppRouteMode.Auto, null, null, null)],
            [new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true)]);
        var previousStates = new Dictionary<string, RuntimeRouteState>
        {
            [app.StableId] = new RuntimeRouteState(app, "device:realtek", "monitor:2", "device:sony", applyAt, "等待切换到：device:sony")
        };
        var dominantMonitors = new Dictionary<string, MonitorInfo?>
        {
            [app.StableId] = monitor
        };
        var orchestrator = new RouteOrchestrator(new SuccessfulRouteApplier());

        var states = await orchestrator.RefreshAsync(
            configuration,
            previousStates,
            dominantMonitors,
            applyAt,
            CancellationToken.None);

        var state = Assert.Single(states);
        Assert.Equal("device:sony", state.CurrentOutputDeviceId);
        Assert.Equal("monitor:2", state.DominantMonitorId);
        Assert.Null(state.PendingOutputDeviceId);
        Assert.Null(state.PendingSwitchAt);
    }

    [Fact]
    public async Task RefreshAsync_DefaultUnsupportedRouteApplier_DoesNotChangeCurrentOutput()
    {
        var app = new AppIdentity("exe:game", "Game", @"C:\Game.exe", null);
        var applyAt = DateTimeOffset.Parse("2026-08-31T04:00:00.650Z");
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(650),
            [new AppRouteSettings(app, AppRouteMode.Auto, null, null, null)],
            [new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true)]);
        var previousStates = new Dictionary<string, RuntimeRouteState>
        {
            [app.StableId] = new RuntimeRouteState(app, "device:realtek", "monitor:2", "device:sony", applyAt, "等待切换到：device:sony")
        };
        var dominantMonitors = new Dictionary<string, MonitorInfo?>
        {
            [app.StableId] = monitor
        };
        var orchestrator = new RouteOrchestrator();

        var states = await orchestrator.RefreshAsync(
            configuration,
            previousStates,
            dominantMonitors,
            applyAt,
            CancellationToken.None);

        var state = Assert.Single(states);
        Assert.Equal("device:realtek", state.CurrentOutputDeviceId);
        Assert.Null(state.PendingSwitchAt);
        Assert.Contains("未实现", state.StatusText);
    }

    [Fact]
    public async Task RefreshAsync_AutoModeOnUnmappedMonitorWithUnsupportedApplier_PreservesCurrentOutput()
    {
        var app = new AppIdentity("exe:game", "Game", @"C:\Game.exe", null);
        var monitor = new MonitorInfo("monitor:3", "Unmapped", 3840, 0, 5760, 1080, false);
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(650),
            [new AppRouteSettings(app, AppRouteMode.Auto, null, null, null)],
            []);
        var previousStates = new Dictionary<string, RuntimeRouteState>
        {
            [app.StableId] = new RuntimeRouteState(app, "device:sony", "monitor:2", null, null, "自动 · 已跟随显示器 2")
        };
        var dominantMonitors = new Dictionary<string, MonitorInfo?>
        {
            [app.StableId] = monitor
        };
        var orchestrator = new RouteOrchestrator();

        var states = await orchestrator.RefreshAsync(
            configuration,
            previousStates,
            dominantMonitors,
            DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        var state = Assert.Single(states);
        Assert.Equal("device:sony", state.CurrentOutputDeviceId);
        Assert.Null(state.PendingOutputDeviceId);
        Assert.Null(state.PendingSwitchAt);
        Assert.Contains("未实现", state.StatusText);
    }

    [Fact]
    public async Task RefreshAsync_AutoModeOnUnmappedMonitorWithSuccessfulApplier_ClearsCurrentOutputForSystemDefaultGrouping()
    {
        var app = new AppIdentity("exe:game", "Game", @"C:\Game.exe", null);
        var monitor = new MonitorInfo("monitor:3", "Unmapped", 3840, 0, 5760, 1080, false);
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(650),
            [new AppRouteSettings(app, AppRouteMode.Auto, null, null, null)],
            []);
        var previousStates = new Dictionary<string, RuntimeRouteState>
        {
            [app.StableId] = new RuntimeRouteState(app, "device:sony", "monitor:2", null, null, "自动 · 已跟随显示器 2")
        };
        var dominantMonitors = new Dictionary<string, MonitorInfo?>
        {
            [app.StableId] = monitor
        };
        var orchestrator = new RouteOrchestrator(new SuccessfulRouteApplier());

        var states = await orchestrator.RefreshAsync(
            configuration,
            previousStates,
            dominantMonitors,
            DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        var state = Assert.Single(states);
        Assert.Null(state.CurrentOutputDeviceId);
        Assert.Contains("跟随系统", state.StatusText);
    }

    [Fact]
    public async Task RefreshAsync_ApplySwitchFailureDoesNotRetryOnNextRefresh()
    {
        var app = new AppIdentity("exe:game", "Game", @"C:\Game.exe", null);
        var applyAt = DateTimeOffset.Parse("2026-08-31T04:00:00.650Z");
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(650),
            [new AppRouteSettings(app, AppRouteMode.Auto, null, null, null)],
            [new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true)]);
        var orchestrator = new RouteOrchestrator();

        var failedStates = await orchestrator.RefreshAsync(
            configuration,
            new Dictionary<string, RuntimeRouteState>
            {
                [app.StableId] = new RuntimeRouteState(app, "device:realtek", "monitor:2", "device:sony", applyAt, "等待切换到：device:sony")
            },
            new Dictionary<string, MonitorInfo?> { [app.StableId] = monitor },
            applyAt,
            CancellationToken.None);
        var failedState = Assert.Single(failedStates);
        Assert.Equal("device:realtek", failedState.CurrentOutputDeviceId);
        Assert.Equal("device:sony", failedState.PendingOutputDeviceId);
        Assert.Null(failedState.PendingSwitchAt);
        Assert.Contains("未实现", failedState.StatusText);

        var nextStates = await orchestrator.RefreshAsync(
            configuration,
            new Dictionary<string, MonitorInfo?> { [app.StableId] = monitor },
            applyAt.AddMilliseconds(500),
            CancellationToken.None);

        var nextState = Assert.Single(nextStates);
        Assert.Equal("device:realtek", nextState.CurrentOutputDeviceId);
        Assert.Equal("device:sony", nextState.PendingOutputDeviceId);
        Assert.Null(nextState.PendingSwitchAt);
        Assert.Contains("未实现", nextState.StatusText);
    }

    [Fact]
    public async Task RefreshAsync_ProductionEntryUsesStoredStateToCancelPendingSwitch()
    {
        var app = new AppIdentity("exe:game", "Game", @"C:\Game.exe", null);
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(650),
            [new AppRouteSettings(app, AppRouteMode.Auto, null, null, "device:realtek")],
            [new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true)]);
        var orchestrator = new RouteOrchestrator();

        var pendingStates = await orchestrator.RefreshAsync(
            configuration,
            new Dictionary<string, RuntimeRouteState>(),
            new Dictionary<string, MonitorInfo?> { [app.StableId] = monitor },
            DateTimeOffset.Parse("2026-08-31T04:00:00.000Z"),
            CancellationToken.None);
        Assert.NotNull(Assert.Single(pendingStates).PendingSwitchAt);

        var cancelledStates = await orchestrator.RefreshAsync(configuration, CancellationToken.None);

        var cancelledState = Assert.Single(cancelledStates);
        Assert.Null(cancelledState.PendingOutputDeviceId);
        Assert.Null(cancelledState.PendingSwitchAt);
        Assert.Contains("已取消", cancelledState.StatusText);
    }

    [Fact]
    public async Task RefreshAsync_MonitorSnapshotEntryCreatesThenCancelsPendingSwitch()
    {
        var app = new AppIdentity("exe:player", "Player", @"C:\Player.exe", null);
        var monitor = new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false);
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(650),
            [new AppRouteSettings(app, AppRouteMode.Auto, null, null, "device:realtek")],
            [new MonitorDeviceMapping("monitor:2", "Right", "device:sony", true)]);
        var orchestrator = new RouteOrchestrator();

        var pendingStates = await orchestrator.RefreshAsync(
            configuration,
            new Dictionary<string, MonitorInfo?> { [app.StableId] = monitor },
            DateTimeOffset.Parse("2026-08-31T04:00:00.000Z"),
            CancellationToken.None);

        var pendingState = Assert.Single(pendingStates);
        Assert.Equal("device:sony", pendingState.PendingOutputDeviceId);
        Assert.NotNull(pendingState.PendingSwitchAt);

        var cancelledStates = await orchestrator.RefreshAsync(
            configuration,
            new Dictionary<string, MonitorInfo?>(),
            DateTimeOffset.Parse("2026-08-31T04:00:00.200Z"),
            CancellationToken.None);

        var cancelledState = Assert.Single(cancelledStates);
        Assert.Null(cancelledState.PendingOutputDeviceId);
        Assert.Null(cancelledState.PendingSwitchAt);
        Assert.Contains("已取消", cancelledState.StatusText);
    }

    private sealed class SuccessfulRouteApplier : IRouteApplier
    {
        public Task<RouteApplyResult> ApplyAsync(
            AppIdentity app,
            string? deviceId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(RouteApplyResult.Success());
        }
    }
}
