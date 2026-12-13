using Windows.Graphics;

namespace SoundView.App.Tests.Services;

public sealed class SnapshotViewportGeometryTests
{
    [Fact]
    public void ShortPanelCapturesEnoughDesktopForRowsThatArriveAfterReopen()
    {
        var capture = SnapshotViewportGeometry.GetCaptureRegion(
            new RectInt32(1400, 866, 520, 166), new RectInt32(0, 0, 1920, 1040));

        AssertRect(capture, 1400, 0, 520, 1040);
    }

    [Fact]
    public void CaptureStaysOnTheSelectedMonitorWithNegativeDesktopCoordinates()
    {
        var capture = SnapshotViewportGeometry.GetCaptureRegion(
            new RectInt32(-800, -240, 520, 166), new RectInt32(-2560, -1440, 2560, 1400));

        AssertRect(capture, -800, -1440, 520, 1400);
    }

    [Fact]
    public void MissingDisplayInformationRetainsTheRequestedRegion()
    {
        var capture = SnapshotViewportGeometry.GetCaptureRegion(new RectInt32(100, 200, 520, 366), null);

        AssertRect(capture, 100, 200, 520, 366);
    }

    [Fact]
    public void RequestedPixelsOutsideTheWorkAreaAreNotDiscarded()
    {
        var capture = SnapshotViewportGeometry.GetCaptureRegion(
            new RectInt32(500, -20, 520, 1080), new RectInt32(0, 0, 1920, 1040));

        AssertRect(capture, 500, -20, 520, 1080);
    }

    [Theory]
    [InlineData(866, 166, -866)] // Short route before its rows refresh.
    [InlineData(666, 366, -666)] // Same bottom edge after content grows.
    [InlineData(100, 366, -100)] // Widget below the top taskbar: bottom edge also changes.
    public void ViewportAlwaysShowsTheDesktopPixelsAtItsOwnScreenCoordinates(int y, int height, int expectedTop)
    {
        var image = SnapshotViewportGeometry.GetImageRect(
            new RectInt32(1400, 0, 520, 1040), new RectInt32(1400, y, 520, height), 96);

        Assert.Equal(0, image.X);
        Assert.Equal(expectedTop, image.Y);
        Assert.Equal(520, image.Width);
        Assert.Equal(1040, image.Height);
    }

    [Fact]
    public void MixedDpiMappingPreservesOnePhysicalPixelPerDesktopPixelOnBothAxes()
    {
        var image = SnapshotViewportGeometry.GetImageRect(
            new RectInt32(-800, -1440, 780, 1400), new RectInt32(-770, -700, 780, 549), 144);

        Assert.Equal(-20, image.X);
        Assert.Equal(-493.333333, image.Y, 4);
        Assert.Equal(520, image.Width);
        Assert.Equal(933.333333, image.Height, 4);
    }

    [Fact]
    public void FullMonitorStripCaptureCoversRouteToSettingsExpansionWithoutRecapture()
    {
        var outerBounds = new RectInt32(0, 0, 2560, 1600);
        var routeRect = new RectInt32(1563, 1052, 720, 464);
        var settingsRect = new RectInt32(1563, 367, 720, 1149);
        var capture = SnapshotViewportGeometry.GetCaptureRegion(routeRect, outerBounds);

        Assert.True(SnapshotViewportGeometry.Contains(capture, routeRect));
        Assert.True(SnapshotViewportGeometry.Contains(capture, settingsRect));
        Assert.False(SnapshotViewportGeometry.Contains(capture, new RectInt32(1463, 367, 820, 1149)));
    }

    private static void AssertRect(RectInt32 actual, int x, int y, int width, int height)
    {
        Assert.Equal(x, actual.X);
        Assert.Equal(y, actual.Y);
        Assert.Equal(width, actual.Width);
        Assert.Equal(height, actual.Height);
    }
}
