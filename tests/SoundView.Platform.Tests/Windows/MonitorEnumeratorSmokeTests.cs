using SoundView.Platform.Windows;

namespace SoundView.Platform.Tests.Windows;

public sealed class MonitorEnumeratorSmokeTests
{
    [Fact]
    public void GetMonitors_ReturnsAtLeastOneMonitor()
    {
        var monitors = new MonitorEnumerator().GetMonitors();

        Assert.NotEmpty(monitors);
        Assert.Contains(monitors, monitor => monitor.Right > monitor.Left && monitor.Bottom > monitor.Top);
    }
}
