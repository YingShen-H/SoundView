using SoundView.App;
using Windows.Graphics;

namespace SoundView.App.Tests;

public sealed class MainWindowTests
{
    [Fact]
    public void DeactivationFromAnotherProcessCollapses()
    {
        Assert.True(MainWindow.ShouldCollapseForDeactivation(200, 100));
    }

    [Fact]
    public void DeactivationToAnOwnedPopupDoesNotCollapse()
    {
        Assert.False(MainWindow.ShouldCollapseForDeactivation(100, 100));
    }

    [Fact]
    public void DeactivationWithoutForegroundWindowCollapses()
    {
        Assert.True(MainWindow.ShouldCollapseForDeactivation(0, 100));
    }

    [Fact]
    public void TrayClickDoesNotCollapseDuringTheClickDispatch()
    {
        Assert.False(MainWindow.ShouldCollapseForDeactivation(200, 100, trayClickInProgress: true));
    }

    [Fact]
    public void ExternalToggleShowsOnlyWhenRouteWindowIsHidden()
    {
        Assert.True(MainWindow.ShouldShowForExternalToggle(isHiddenToTray: true));
        Assert.False(MainWindow.ShouldShowForExternalToggle(isHiddenToTray: false));
    }

    [Fact]
    public void ParkedPanelSitsBelowTheVirtualDesktop()
    {
        var parked = MainWindow.CalculateParkedPosition(new RectInt32(-2560, 0, 5120, 1440));

        Assert.Equal(-2560, parked.X);
        Assert.Equal(11440, parked.Y);
    }

    [Fact]
    public void ParkedPanelNeverOverlapsTheVirtualDesktop()
    {
        var virtualDesktop = new RectInt32(0, 0, 3840, 1080);

        var parked = MainWindow.CalculateParkedPosition(virtualDesktop);

        // 窗口顶边落在虚拟桌面下边缘之外，所以不论窗口多高都完全在屏幕外。
        // The window's top edge sits past the virtual desktop's bottom edge, so no window
        // height can bring any part of it back on screen.
        Assert.True(parked.Y >= virtualDesktop.Y + virtualDesktop.Height);
        Assert.InRange(parked.X, virtualDesktop.X, virtualDesktop.X + virtualDesktop.Width - 1);
    }

    [Fact]
    public void DismissalTargetMovesPanelBehindBottomTaskbar()
    {
        var current = new RectInt32(1300, 500, 520, 468);
        var taskbar = new RectInt32(0, 968, 1920, 48);

        var target = MainWindow.CalculateTaskbarDismissalTarget(current, taskbar);

        // The whole window must stay above the bottom edge of this display while
        // the close animation is running. The final off-screen park happens after
        // the animation, so its intermediate frame cannot enter a monitor below it.
        Assert.Equal(new RectInt32(1300, 548, 520, 468), target);
        Assert.Equal(taskbar.Y + taskbar.Height, target.Y + target.Height);
    }

    [Fact]
    public void DismissalTargetMovesPanelBehindTopTaskbar()
    {
        var current = new RectInt32(1300, 60, 520, 468);
        var taskbar = new RectInt32(0, 0, 1920, 48);

        var target = MainWindow.CalculateTaskbarDismissalTarget(current, taskbar);

        Assert.Equal(new RectInt32(1300, 0, 520, 468), target);
        Assert.Equal(taskbar.Y, target.Y);
    }

    [Fact]
    public void DismissalTargetMovesPanelBehindRightTaskbar()
    {
        var current = new RectInt32(900, 400, 520, 468);
        var taskbar = new RectInt32(1420, 0, 500, 1080);

        var target = MainWindow.CalculateTaskbarDismissalTarget(current, taskbar);

        Assert.Equal(new RectInt32(1400, 400, 520, 468), target);
        Assert.Equal(taskbar.X + taskbar.Width, target.X + target.Width);
    }

    [Fact]
    public void DismissalTargetMovesPanelBehindLeftTaskbar()
    {
        var current = new RectInt32(100, 400, 520, 468);
        var taskbar = new RectInt32(0, 0, 80, 1080);

        var target = MainWindow.CalculateTaskbarDismissalTarget(current, taskbar);

        Assert.Equal(new RectInt32(0, 400, 520, 468), target);
        Assert.Equal(taskbar.X, target.X);
    }

    [Fact]
    public void DismissalTargetUsesShortFallbackWhenPanelIsNotAdjacentToTaskbar()
    {
        var current = new RectInt32(1300, 500, 520, 468);
        var taskbar = new RectInt32(0, 0, 100, 48);

        var target = MainWindow.CalculateTaskbarDismissalTarget(current, taskbar);

        Assert.Equal(new RectInt32(1300, 524, 520, 468), target);
    }

    [Fact]
    public void DismissalTargetIsClampedToTheCurrentDisplay()
    {
        var target = MainWindow.ConstrainRectToBounds(
            new RectInt32(1300, 968, 520, 468),
            new RectInt32(0, 0, 1920, 1080));

        Assert.Equal(new RectInt32(1300, 612, 520, 468), target);
        Assert.True(target.Y >= 0);
        Assert.True(target.Y + target.Height <= 1080);
    }

    [Fact]
    public void MediaWidgetPopupIsCenteredAboveTheWidget()
    {
        var position = MainWindow.CalculateMediaWidgetPopupPosition(
            new RectInt32(760, 1040, 400, 48),
            new SizeInt32(520, 600),
            new RectInt32(0, 0, 1920, 1080),
            8);

        Assert.Equal(700, position.X);
        Assert.Equal(432, position.Y);
    }

    [Fact]
    public void MediaWidgetPopupStaysInsideItsDisplayWorkArea()
    {
        var position = MainWindow.CalculateMediaWidgetPopupPosition(
            new RectInt32(1920, 10, 200, 40),
            new SizeInt32(520, 640),
            new RectInt32(1920, 0, 1280, 1024),
            8);

        Assert.Equal(1920, position.X);
        Assert.Equal(58, position.Y);
    }

    [Fact]
    public void SettingsPanelUsesRoutePageCoordinatesWhenOpenedFromLeftAfMedia()
    {
        var workArea = new RectInt32(0, 0, 2560, 1528);
        var anchorBounds = new RectInt32(12, 1537, 648, 60);
        var routeSize = new SizeInt32(720, 464);
        var settingsSize = new SizeInt32(720, 960);
        var routePosition = MainWindow.CalculateMediaWidgetPopupPosition(
            anchorBounds,
            routeSize,
            workArea,
            margin: 12);
        var baseRect = new RectInt32(routePosition.X, routePosition.Y, routeSize.Width, routeSize.Height);

        var settingsRect = MainWindow.CalculateAnchoredPanelRect(
            baseRect,
            settingsSize,
            workArea,
            maxPanelWidthPixels: 1020);

        Assert.Equal(baseRect.X, settingsRect.X);
        Assert.Equal(baseRect.X + baseRect.Width, settingsRect.X + settingsRect.Width);
        Assert.Equal(baseRect.Y + baseRect.Height, settingsRect.Y + settingsRect.Height);
    }

    [Fact]
    public void LeftAnchoredPanelGrowsRightwardWhileKeepingRouteLeftEdge()
    {
        var workArea = new RectInt32(0, 0, 2560, 1528);
        var baseRect = new RectInt32(0, 1061, 720, 464);

        Assert.True(MainWindow.ShouldAnchorLeftEdge(baseRect, workArea, maxPanelWidthPixels: 1020));

        var widenedSettingsRect = MainWindow.CalculateAnchoredPanelRect(
            baseRect,
            new SizeInt32(900, 960),
            workArea,
            maxPanelWidthPixels: 1020);
        var widenedRouteRect = MainWindow.CalculateAnchoredPanelRect(
            baseRect,
            new SizeInt32(900, 464),
            workArea,
            maxPanelWidthPixels: 1020);

        Assert.Equal(0, widenedSettingsRect.X);
        Assert.Equal(widenedSettingsRect.X, widenedRouteRect.X);
        Assert.Equal(widenedSettingsRect.Y + widenedSettingsRect.Height, widenedRouteRect.Y + widenedRouteRect.Height);
    }

    [Fact]
    public void RightAnchoredPanelGrowsLeftwardWhileKeepingRouteRightEdge()
    {
        var workArea = new RectInt32(0, 0, 2560, 1528);
        var baseRect = new RectInt32(1828, 1052, 720, 464);

        Assert.False(MainWindow.ShouldAnchorLeftEdge(baseRect, workArea, maxPanelWidthPixels: 1020));

        var settingsRect = MainWindow.CalculateAnchoredPanelRect(
            baseRect,
            new SizeInt32(720, 960),
            workArea,
            maxPanelWidthPixels: 1020);
        var widenedSettingsRect = MainWindow.CalculateAnchoredPanelRect(
            baseRect,
            new SizeInt32(900, 960),
            workArea,
            maxPanelWidthPixels: 1020);

        Assert.Equal(baseRect.X, settingsRect.X);
        Assert.Equal(baseRect.X + baseRect.Width, widenedSettingsRect.X + widenedSettingsRect.Width);
    }

    [Fact]
    public void MediaWidgetWindowSelectionPrefersTheWindowUnderThePointer()
    {
        var selected = AfMediaProcessHost.SelectWidgetBounds(
            [
                new RectInt32(100, 100, 900, 700),
                new RectInt32(2100, 1388, 420, 44),
            ],
            new PointInt32(2200, 1400));

        Assert.Equal(new RectInt32(2100, 1388, 420, 44), selected);
    }

    [Fact]
    public void SharedWidgetBoundsConvertsScreenRect()
    {
        var bounds = AfMediaProcessHost.NormalizeSharedWidgetBounds(
            1800,
            1390,
            2220,
            1434);

        Assert.Equal(new RectInt32(1800, 1390, 420, 44), bounds);
    }

    [Fact]
    public void SharedWidgetBoundsRejectsInvertedRect()
    {
        Assert.Null(AfMediaProcessHost.NormalizeSharedWidgetBounds(
            100,
            100,
            100,
            144));
    }
}
