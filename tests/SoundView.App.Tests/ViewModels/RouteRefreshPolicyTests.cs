using SoundView.App.ViewModels;
using SoundView.Core.Configuration;
using SoundView.Core.Models;

namespace SoundView.App.Tests.ViewModels;

public sealed class RouteRefreshPolicyTests
{
    [Fact]
    public void HidingPanelPreservesRoutingCadenceAndOnlyTracksAutomaticApps()
    {
        static AppRouteSettings App(AppRouteMode mode) => new(
            new AppIdentity(mode.ToString(), mode.ToString(), Environment.ProcessPath, null), mode, null, null, null);
        var configuration = RouteConfiguration.CreateDefault() with
        {
            Apps = [App(AppRouteMode.Auto), App(AppRouteMode.Manual), App(AppRouteMode.FollowSystem)]
        };

        var hidden = RoutePanelViewModel.CreateWindowCandidates(configuration, includeUiDetails: false);
        var visible = RoutePanelViewModel.CreateWindowCandidates(configuration, includeUiDetails: true);

        Assert.Equal(500, RoutePanelViewModel.RouteRefreshMilliseconds);
        Assert.Contains(hidden, item => item.ProcessId == Environment.ProcessId);
        Assert.All(hidden, item => Assert.Equal(nameof(AppRouteMode.Auto), item.Identity.StableId));
        Assert.Equal(3, visible.Select(item => item.Identity.StableId).Distinct().Count());
        Assert.Empty(RoutePanelViewModel.CreateWindowCandidates(configuration with
        {
            Apps = [App(AppRouteMode.Manual), App(AppRouteMode.FollowSystem)]
        }, includeUiDetails: false));
    }
}
