using SoundView.App.ViewModels;
using SoundView.Contracts;
using SoundView.Core.Models;
using Microsoft.UI.Xaml;

namespace SoundView.App.Tests.ViewModels;

public sealed class RouteBrightnessTests
{
    [Fact]
    public void UserValueInputWritesThroughTheBrightnessViewModel()
    {
        var writes = new List<double>();
        var monitor = new MonitorBrightnessViewModel(
            State("a", 40),
            (_, value) => writes.Add(value));

        monitor.SetUserValue(55);

        Assert.Equal([55d], writes);
        Assert.Equal(55, monitor.Percent);
    }

    [Fact]
    public void SupportedMonitorShowsGreenStateWithoutStatusCopy()
    {
        var monitor = new MonitorBrightnessViewModel(
            State("a", 40),
            (_, _) => { });

        Assert.True(monitor.IsAdjustable);
        Assert.Equal(Visibility.Visible, monitor.AdjustableIndicatorVisibility);
        Assert.Equal(Visibility.Collapsed, monitor.UnavailableIndicatorVisibility);
        Assert.Empty(monitor.DisplayStatusSuffix);
    }

    [Fact]
    public void UnsupportedMonitorShowsRedStateAndItsReason()
    {
        const string reason = "此显示器未提供 WMI 或 DDC/CI 硬件亮度控制";
        var monitor = new MonitorBrightnessViewModel(
            new MonitorBrightnessState("b", "S72M", null, false, false, reason),
            (_, _) => { });

        Assert.False(monitor.IsAdjustable);
        Assert.Equal(Visibility.Collapsed, monitor.AdjustableIndicatorVisibility);
        Assert.Equal(Visibility.Visible, monitor.UnavailableIndicatorVisibility);
        Assert.Equal(reason, monitor.DisplayStatusSuffix);
    }

    [Fact]
    public void BrightnessExpansionVisibilityTracksExpandedState()
    {
        using var panel = CreatePanel(new FakeBrightnessController([]));

        Assert.Equal(Visibility.Collapsed, panel.BrightnessExpandedVisibility);

        panel.IsBrightnessExpanded = true;

        Assert.Equal(Visibility.Visible, panel.BrightnessExpandedVisibility);
    }

    [Fact]
    public async Task ChildAdjustmentWritesOnlySelectedMonitor()
    {
        var controller = new FakeBrightnessController([State("a", 40), State("b", 70)]);
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();

        panel.MonitorBrightness.Single(monitor => monitor.Id == "a").SetUserValue(55);
        await WaitForAsync(() => controller.Writes.Count == 1);

        Assert.Equal([("a", 55d)], controller.Writes);
        Assert.Equal(70, panel.MonitorBrightness.Single(monitor => monitor.Id == "b").Percent);
    }

    [Fact]
    public async Task BindingValueChangesWithoutUserDragDoNotWriteBrightness()
    {
        var controller = new FakeBrightnessController([State("a", 40)]);
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();

        panel.MasterBrightnessValue = 55;

        await Task.Delay(100);

        Assert.Empty(controller.Writes);
        Assert.Equal(55, panel.MasterBrightnessValue);
    }

    [Fact]
    public async Task MasterSliderAppliesEqualDeltaAndPreservesMonitorDifferences()
    {
        var controller = new FakeBrightnessController([State("a", 40), State("b", 70)]);
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();

        panel.BeginMasterBrightnessDrag();
        panel.MasterBrightnessValue = 65;
        panel.EndMasterBrightnessDrag();
        await WaitForAsync(() => controller.Writes.Count == 2);

        Assert.Equal(50, panel.MonitorBrightness.Single(monitor => monitor.Id == "a").Percent);
        Assert.Equal(80, panel.MonitorBrightness.Single(monitor => monitor.Id == "b").Percent);
        Assert.Equal(65, panel.MasterBrightnessValue);
        Assert.Equal(new[] { ("a", 50d), ("b", 80d) }, controller.Writes.OrderBy(write => write.Id));
    }

    [Fact]
    public async Task MasterSliderUsesDragStartSnapshotAndCoalescesRapidChanges()
    {
        var controller = new FakeBrightnessController([State("a", 40), State("b", 70)])
        {
            WriteDelay = TimeSpan.FromMilliseconds(100)
        };
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();

        panel.BeginMasterBrightnessDrag();
        panel.MasterBrightnessValue = 60;
        panel.MasterBrightnessValue = 62;
        panel.EndMasterBrightnessDrag();
        await WaitForAsync(() => controller.Writes.Count == 2);

        Assert.Equal(new[] { ("a", 47d), ("b", 77d) }, controller.Writes.OrderBy(write => write.Id));
    }

    [Fact]
    public async Task NewlyConnectedMonitorDoesNotJoinActiveMasterDrag()
    {
        var controller = new FakeBrightnessController([State("a", 40), State("b", 60)]);
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();
        panel.BeginMasterBrightnessDrag();

        controller.SetStates([State("a", 40), State("b", 60), State("new", 90)]);
        await panel.RefreshBrightnessAsync();
        panel.MasterBrightnessValue = 60;
        panel.EndMasterBrightnessDrag();
        await WaitForAsync(() => controller.Writes.Count == 2);

        Assert.DoesNotContain(controller.Writes, write => write.Id == "new");
        Assert.Equal(90, panel.MonitorBrightness.Single(monitor => monitor.Id == "new").Percent);
    }

    [Fact]
    public async Task ReadbackDoesNotOverwriteValuesDuringMasterDrag()
    {
        var controller = new FakeBrightnessController([State("a", 40), State("b", 70)]);
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();
        panel.BeginMasterBrightnessDrag();
        panel.MasterBrightnessValue = 65;

        await panel.RefreshBrightnessAsync();

        Assert.Equal(65, panel.MasterBrightnessValue);
        Assert.Equal(50, panel.MonitorBrightness.Single(monitor => monitor.Id == "a").Percent);
        Assert.Equal(80, panel.MonitorBrightness.Single(monitor => monitor.Id == "b").Percent);
        panel.EndMasterBrightnessDrag();
    }

    [Fact]
    public async Task FailedMonitorWriteRollsBackOnlyThatMonitor()
    {
        var controller = new FakeBrightnessController([State("a", 40), State("b", 70)])
        {
            FailedIds = new HashSet<string>(["b"], StringComparer.Ordinal)
        };
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();
        panel.BeginMasterBrightnessDrag();
        panel.MasterBrightnessValue = 65;
        panel.EndMasterBrightnessDrag();
        await WaitForAsync(() => panel.MonitorBrightness.All(monitor => !monitor.IsWritePending));

        Assert.Equal(50, panel.MonitorBrightness.Single(monitor => monitor.Id == "a").Percent);
        var failed = panel.MonitorBrightness.Single(monitor => monitor.Id == "b");
        Assert.Equal(70, failed.Percent);
        Assert.Contains("失败", failed.StatusMessage);
    }

    [Fact]
    public async Task TimedOutReadReturnsAndReportsFailureWithoutWaitingForProvider()
    {
        var controller = new FakeBrightnessController([State("a", 40)]);
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();
        controller.HangReads = true;

        try
        {
            await panel.RefreshBrightnessAsync().WaitAsync(TimeSpan.FromMilliseconds(2500));
        }
        finally
        {
            controller.ReleaseHangingRead();
        }

        Assert.Contains("超时", panel.MonitorBrightness.Single().StatusMessage);
    }

    [Fact]
    public async Task TimedOutMonitorWriteReleasesItsQueueWithoutWaitingForProvider()
    {
        var controller = new FakeBrightnessController([State("a", 40)])
        {
            HangWrites = true
        };
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();
        var monitor = panel.MonitorBrightness.Single();

        try
        {
            monitor.SetUserValue(55);
            await WaitForAsync(() => !monitor.IsWritePending);
        }
        finally
        {
            controller.ReleaseHangingWrite();
        }

        Assert.Contains("超时", monitor.StatusMessage);
    }

    [Fact]
    public async Task TimedOutWriteDrainsBeforeLatestTargetAndDoesNotBlockOtherScreens()
    {
        var controller = new FakeBrightnessController([State("a", 59), State("b", 66)])
        {
            HangWrites = true
        };
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();
        var screen = panel.MonitorBrightness.Single(monitor => monitor.Id == "a");
        var other = panel.MonitorBrightness.Single(monitor => monitor.Id == "b");
        try
        {
            screen.SetUserValue(54);
            await WaitForAsync(() => !screen.IsWritePending && screen.StatusMessage.Contains("超时"));
            controller.HangWrites = false;
            await panel.RefreshBrightnessAsync();
            screen.SetUserValue(48);
            other.SetUserValue(61);
            await WaitForAsync(() => !other.IsWritePending);
            screen.SetUserValue(43);
            await Task.Delay(150);
            Assert.Equal([("a", 54d), ("b", 61d)], controller.WriteAttempts);
            Assert.Equal(61, other.Percent);
        }
        finally
        {
            controller.ReleaseHangingWrite();
        }

        await WaitForAsync(() => !screen.IsWritePending && screen.LastConfirmedValue == 43);
        Assert.Equal([("b", 61d), ("a", 54d), ("a", 43d)], controller.Writes);
        Assert.Equal(43, screen.Percent);
        Assert.Empty(screen.DisplayStatusSuffix);
        Assert.Null(screen.RetryTarget);
    }

    [Fact]
    public async Task FailedMonitorWriteIsRetriedOnTheNextRefresh()
    {
        var controller = new FakeBrightnessController([State("a", 40)])
        {
            FailuresRemaining = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["a"] = 2
            }
        };
        using var panel = CreatePanel(controller);
        await panel.RefreshBrightnessAsync();
        var monitor = panel.MonitorBrightness.Single();
        monitor.SetUserValue(55);
        await WaitForAsync(() => !monitor.IsWritePending);

        Assert.Contains("失败", monitor.StatusMessage);
        Assert.Equal(2, controller.WriteAttempts.Count);

        await panel.RefreshBrightnessAsync();
        await WaitForAsync(() => !monitor.IsWritePending && controller.WriteAttempts.Count == 3);

        Assert.Equal(55, monitor.Percent);
        Assert.Equal("可调", monitor.StatusMessage);
        Assert.Equal([("a", 55d)], controller.Writes);
    }

    private static RoutePanelViewModel CreatePanel(FakeBrightnessController controller) =>
        new(controller, startRefreshTimer: false);

    private static MonitorBrightnessState State(string id, double percent) =>
        new(id, id, percent, IsSupported: true, HasFreshValue: true, StatusMessage: null);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!condition())
        {
            if (DateTime.UtcNow >= timeout)
            {
                throw new TimeoutException("亮度控制操作没有在预期时间内完成。");
            }

            await Task.Delay(10);
        }
    }

    private sealed class FakeBrightnessController : IBrightnessController
    {
        private IReadOnlyList<MonitorBrightnessState> _states;
        private readonly object _sync = new();

        public FakeBrightnessController(IReadOnlyList<MonitorBrightnessState> states) => _states = states;

        public List<(string Id, double Percent)> Writes { get; } = [];

        public List<(string Id, double Percent)> WriteAttempts { get; } = [];

        public IReadOnlySet<string> FailedIds { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        public TimeSpan WriteDelay { get; init; }

        public bool HangReads { get; set; }

        public bool HangWrites { get; set; }

        public Dictionary<string, int> FailuresRemaining { get; init; } = new(StringComparer.Ordinal);

        private readonly TaskCompletionSource<IReadOnlyList<MonitorBrightnessState>> _hangingRead =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _hangingWrite =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void SetStates(IReadOnlyList<MonitorBrightnessState> states)
        {
            lock (_sync)
            {
                _states = states;
            }
        }

        public void ReleaseHangingRead()
        {
            lock (_sync)
            {
                _hangingRead.TrySetResult(_states);
            }
        }

        public void ReleaseHangingWrite() => _hangingWrite.TrySetResult();

        public Task<IReadOnlyList<MonitorBrightnessState>> GetStatesAsync(CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                return HangReads ? _hangingRead.Task : Task.FromResult(_states);
            }
        }

        public async Task SetBrightnessAsync(string monitorId, double percent, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                WriteAttempts.Add((monitorId, percent));
            }

            if (WriteDelay > TimeSpan.Zero)
            {
                await Task.Delay(WriteDelay, cancellationToken);
            }

            if (HangWrites)
            {
                await _hangingWrite.Task;
            }

            lock (_sync)
            {
                if (FailuresRemaining.TryGetValue(monitorId, out var remaining) && remaining > 0)
                {
                    FailuresRemaining[monitorId] = remaining - 1;
                    throw new InvalidOperationException("模拟亮度写入失败");
                }
            }

            if (FailedIds.Contains(monitorId))
            {
                throw new InvalidOperationException("模拟亮度写入失败");
            }

            lock (_sync)
            {
                Writes.Add((monitorId, percent));
                _states = _states
                    .Select(state => state.Id == monitorId
                        ? state with { Percent = percent, HasFreshValue = true, StatusMessage = null }
                        : state)
                    .ToArray();
            }
        }
    }
}
