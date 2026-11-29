using SoundView.Core.Configuration;
using SoundView.Core.Models;

namespace SoundView.Core.Tests.Configuration;

public sealed class BrightnessDeltaCalculatorTests
{
    [Fact]
    public void CalculateAverage_UsesOnlySupportedFreshValues()
    {
        var monitors = new[]
        {
            new MonitorBrightnessState("a", "A", 40, true, true, null),
            new MonitorBrightnessState("b", "B", 70, true, true, null),
            new MonitorBrightnessState("c", "C", 90, false, false, "不可调"),
            new MonitorBrightnessState("d", "D", 20, true, false, "读取失败"),
        };

        Assert.Equal(55, BrightnessDeltaCalculator.CalculateAverage(monitors));
    }

    [Fact]
    public void CalculateAverage_ReturnsNullWhenNoFreshSupportedValueExists()
    {
        var monitors = new[]
        {
            new MonitorBrightnessState("a", "A", null, false, false, "不可调"),
            new MonitorBrightnessState("b", "B", 30, true, false, "读取失败"),
        };

        Assert.Null(BrightnessDeltaCalculator.CalculateAverage(monitors));
    }

    [Theory]
    [InlineData(10, 50, 80, 100)]
    [InlineData(-20, 20, 50, 80)]
    [InlineData(30, 70, 100, 100)]
    public void ApplyDelta_PreservesDifferencesAndClampsToZeroToOneHundred(
        double delta,
        double expectedA,
        double expectedB,
        double expectedC)
    {
        var startValues = new Dictionary<string, double>
        {
            ["a"] = 40,
            ["b"] = 70,
            ["c"] = 100,
        };

        var updated = BrightnessDeltaCalculator.ApplyDelta(
            startValues,
            delta,
            new HashSet<string>(["a", "b", "c"]));

        Assert.Equal(expectedA, updated["a"]);
        Assert.Equal(expectedB, updated["b"]);
        Assert.Equal(expectedC, updated["c"]);
    }

    [Fact]
    public void ApplyDelta_ExcludesDisconnectedAndNewlyConnectedMonitors()
    {
        var startValues = new Dictionary<string, double>
        {
            ["still-connected"] = 40,
            ["removed"] = 60,
        };

        var updated = BrightnessDeltaCalculator.ApplyDelta(
            startValues,
            10,
            new HashSet<string>(["still-connected", "new-monitor"]));

        Assert.Equal(new Dictionary<string, double> { ["still-connected"] = 50 }, updated);
    }
}
