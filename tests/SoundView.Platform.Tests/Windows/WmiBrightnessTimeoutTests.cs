using SoundView.Platform.Windows;

namespace SoundView.Platform.Tests.Windows;

public sealed class WmiBrightnessTimeoutTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public WmiBrightnessTimeoutTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task OptInEmbeddedPanelWriteReadsBackAndRestoresBrightness()
    {
        if (Environment.GetEnvironmentVariable("SOUNDVIEW_WRITE_TEST_PANEL") != "1")
        {
            return;
        }

        var target = Assert.Single(new MonitorEnumerator().GetPhysicalDisplayTargets(), display => display.IsInternal);
        Assert.True(EmbeddedPanelBrightness.TryRead(target, out var original));
        var desired = (byte)(original >= 10 ? original - 2 : original + 2);
        var controller = new WindowsBrightnessController((category, details) =>
        {
            if (category == "brightness-write-completed")
            {
                _output.WriteLine(details ?? string.Empty);
            }
        });
        var before = await controller.GetStatesAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Equal(original, Assert.Single(before, state => state.Id == target.Id).Percent);
        _output.WriteLine($"原始读数：{original}%");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await controller.SetBrightnessAsync(target.Id, desired, timeout.Token).WaitAsync(TimeSpan.FromSeconds(3));
            await AwaitValueAsync(target, desired);
            var after = await controller.GetStatesAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal(desired, Assert.Single(after, state => state.Id == target.Id).Percent);
            _output.WriteLine($"内屏读回：{desired}%");
            foreach (var screen in before.Where(state => state.Id != target.Id && state.HasFreshValue))
            {
                Assert.Equal(screen.Percent, Assert.Single(after, state => state.Id == screen.Id).Percent);
                _output.WriteLine($"外屏 {screen.DisplayName} 保持 {screen.Percent}%");
            }
        }
        finally
        {
            if (!EmbeddedPanelBrightness.TryRead(target, out var current) || current != original)
            {
                Assert.True(EmbeddedPanelBrightness.TrySet(target, original, CancellationToken.None));
            }

            await AwaitValueAsync(target, original);
            _output.WriteLine($"已恢复并读回：{original}%");
        }
    }

    private static async Task AwaitValueAsync(PhysicalDisplayTarget target, byte expected)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(75);
            if (EmbeddedPanelBrightness.TryRead(target, out var value) && value == expected)
            {
                return;
            }
        }

        Assert.True(EmbeddedPanelBrightness.TryRead(target, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task EmbeddedPanelIsReadableWhenManagementServiceStalls()
    {
        var targets = DisplayConfigMonitorMap.GetActiveTargets().Values;
        var embedded = targets.Where(target => target.IsPhysical && target.OutputTechnology is 6 or 11 or 13 or 0x80000000).ToArray();
        if (embedded.Length == 0)
        {
            return;
        }

        Assert.All(embedded, target => Assert.True(target.IsInternal));
        var stalled = new TaskCompletionSource<IReadOnlyDictionary<string, WmiBrightnessReading>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new WindowsBrightnessController(new MonitorEnumerator(), new WmiMonitorBrightnessProvider(() => stalled.Task), new DdcCiMonitorBrightnessProvider());
        try
        {
            var states = await controller.GetStatesAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
            foreach (var target in embedded)
            {
                var id = MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.MonitorDevicePath);
                var state = Assert.Single(states, item => item.Id == id);
                Assert.Equal("内置屏幕", state.DisplayName);
                if (Environment.GetEnvironmentVariable("SOUNDVIEW_VERIFY_INTERNAL_BRIGHTNESS") == "1")
                {
                    Assert.True(state.HasFreshValue && state.Percent.HasValue, state.StatusMessage);
                }
            }
        }
        finally
        {
            stalled.TrySetCanceled();
        }
    }

    [Fact]
    public async Task StalledReadIsSharedAndRecoveryUsesFreshBrightness()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var provider = new WmiMonitorBrightnessProvider(async () =>
        {
            var attempt = Interlocked.Increment(ref calls);
            await release.Task;
            return new Dictionary<string, WmiBrightnessReading> { ["panel"] = new("panel", (byte)(attempt == 1 ? 59 : 43)) };
        });

        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var failure = await Assert.ThrowsAsync<TimeoutException>(() =>
                    provider.ReadCurrentBrightnessAsync(CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(3));
                Assert.Contains("系统亮度查询超时", failure.Message);
            }

            Assert.Equal(1, Volatile.Read(ref calls));
        }
        finally
        {
            release.TrySetResult();
        }

        _ = await provider.ReadCurrentBrightnessAsync(CancellationToken.None);
        var fresh = await provider.ReadCurrentBrightnessAsync(CancellationToken.None);
        Assert.Equal(43, fresh["panel"].CurrentBrightness);
    }
}
