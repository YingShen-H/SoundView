using SoundView.App.Services;
using Windows.Graphics;

namespace SoundView.App.Tests.Services;

public sealed class PanelDpiGeometryTests
{
    [Theory]
    [InlineData(96u, 520, 640)]
    [InlineData(120u, 650, 800)]
    [InlineData(144u, 780, 960)]
    [InlineData(192u, 1040, 1280)]
    [InlineData(0u, 520, 640)]
    public void LogicalPanelSizeUsesTheTargetDisplayDpi(uint dpi, int width, int height)
    {
        var size = PanelDpiGeometry.CalculatePanelSize(new SizeInt32(520, 640), 260, null, dpi, 8);

        Assert.Equal(new SizeInt32(width, height), size);
    }

    [Theory]
    [InlineData(261, 120u, 327)]
    [InlineData(1, 144u, 2)]
    [InlineData(8, 144u, 12)]
    [InlineData(520, 0u, 520)]
    public void FractionalPixelsRoundUpToAvoidClipping(int logical, uint dpi, int expected)
    {
        Assert.Equal(expected, PanelDpiGeometry.ToPixels(logical, dpi));
    }

    [Theory]
    [InlineData(96u, 520, 684)]
    [InlineData(120u, 650, 680)]
    [InlineData(144u, 780, 676)]
    public void TallPanelsFitTheWorkAreaWithScaledMargins(uint dpi, int width, int height)
    {
        var size = PanelDpiGeometry.CalculatePanelSize(
            new SizeInt32(520, 900), 260, new RectInt32(0, 0, 1920, 700), dpi, 8);

        Assert.Equal(new SizeInt32(width, height), size);
    }

    [Fact]
    public void MinimumHeightIsAlsoScaled()
    {
        var size = PanelDpiGeometry.CalculatePanelSize(new SizeInt32(520, 100), 260, null, 144, 8);

        Assert.Equal(new SizeInt32(780, 390), size);
    }

    [Fact]
    public void SmallDisplaysTakePrecedenceOverTheMinimumPanelHeight()
    {
        var size = PanelDpiGeometry.CalculatePanelSize(
            new SizeInt32(520, 640), 260, new RectInt32(-640, -250, 640, 250), 144, 8);

        Assert.Equal(new SizeInt32(616, 226), size);
    }

    [Fact]
    public void WorkAreaCoordinatesDoNotChangePanelSize()
    {
        var size = PanelDpiGeometry.CalculatePanelSize(
            new SizeInt32(520, 640), 260, new RectInt32(-2560, -1440, 2560, 1440), 144, 8);

        Assert.Equal(new SizeInt32(780, 960), size);
    }

    [Fact]
    public void DegenerateWorkAreaNeverCreatesAnInvalidWindowSize()
    {
        var size = PanelDpiGeometry.CalculatePanelSize(
            new SizeInt32(520, 640), 260, new RectInt32(0, 0, 8, 8), 192, 8);

        Assert.Equal(new SizeInt32(1, 1), size);
    }
}
