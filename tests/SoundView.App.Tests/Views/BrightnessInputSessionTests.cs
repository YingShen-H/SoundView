using SoundView.App.ViewModels;
using SoundView.App.Views;
using SoundView.Core.Models;

namespace SoundView.App.Tests.Views;

public sealed class BrightnessInputSessionTests
{
    [Fact]
    public void MasterInputForwardsValuesOnlyDuringAnActiveSession()
    {
        var session = new BrightnessInputSession();

        Assert.False(session.IsMasterActive);
        Assert.False(session.TryMarkMasterValueForwarded());

        session.BeginMaster();

        Assert.True(session.IsMasterActive);
        Assert.True(session.TryMarkMasterValueForwarded());
        Assert.False(session.TryMarkMasterValueForwarded());

        session.EndMaster();

        Assert.False(session.IsMasterActive);
        Assert.False(session.TryMarkMasterValueForwarded());
    }

    [Fact]
    public void MonitorInputSessionsRemainIndependent()
    {
        var session = new BrightnessInputSession();
        var first = new object();
        var second = new object();

        session.BeginMonitor(first);

        Assert.True(session.IsMonitorActive(first));
        Assert.False(session.IsMonitorActive(second));
        Assert.True(session.TryMarkMonitorValueForwarded(first));
        Assert.False(session.TryMarkMonitorValueForwarded(first));

        session.EndMonitor(first);

        Assert.False(session.IsMonitorActive(first));
        Assert.False(session.TryMarkMonitorValueForwarded(first));
    }

    [Fact]
    public void MonitorSliderResolvesItsBoundItemFromTagWhenDataContextIsUnset()
    {
        var monitor = new MonitorBrightnessViewModel(
            new MonitorBrightnessState("monitor-1", "S72M", 40, true, true, null),
            (_, _) => { });

        Assert.Same(monitor, RoutePanelView.ResolveMonitorBrightness(monitor, null));
        Assert.Same(monitor, RoutePanelView.ResolveMonitorBrightness(null, monitor));
    }
}
