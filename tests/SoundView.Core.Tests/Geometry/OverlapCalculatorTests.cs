using SoundView.Core.Geometry;
using SoundView.Core.Models;

namespace SoundView.Core.Tests.Geometry;

public sealed class OverlapCalculatorTests
{
    [Fact]
    public void FindDominantMonitor_ReturnsMonitorWithLargestIntersection()
    {
        var monitors = new[]
        {
            new MonitorInfo("monitor:1", "Left", 0, 0, 1920, 1080, true),
            new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false)
        };
        var window = new ScreenRect(1600, 100, 3000, 900);

        var dominant = OverlapCalculator.FindDominantMonitor(window, monitors);

        Assert.NotNull(dominant);
        Assert.Equal("monitor:2", dominant.Id);
    }

    [Fact]
    public void FindDominantMonitor_ReturnsNullWhenWindowIsOffScreen()
    {
        var monitors = new[]
        {
            new MonitorInfo("monitor:1", "Main", 0, 0, 1920, 1080, true)
        };
        var window = new ScreenRect(3000, 100, 3400, 500);

        var dominant = OverlapCalculator.FindDominantMonitor(window, monitors);

        Assert.Null(dominant);
    }

    [Fact]
    public void Intersect_ReturnsNullForTouchingEdges()
    {
        var first = new ScreenRect(0, 0, 100, 100);
        var second = new ScreenRect(100, 0, 200, 100);

        Assert.Null(OverlapCalculator.Intersect(first, second));
    }
}
