using System.Drawing;

namespace SoundView.App.Tests.Services;

public sealed class ProductIconAssetsTests
{
    [Theory]
    [InlineData(96u, 144u, 16)]
    [InlineData(120u, 192u, 20)]
    [InlineData(144u, 96u, 24)]
    [InlineData(192u, 96u, 32)]
    [InlineData(0u, 120u, 20)]
    [InlineData(0u, 0u, 16)]
    public void TraySizeFollowsTaskbarDpiInsteadOfThePopupWindow(uint taskbarDpi, uint windowDpi, int expected) =>
        Assert.Equal(expected, TrayIconService.ResolveTrayIconSize(taskbarDpi, windowDpi));

    [Theory]
    [InlineData(true, 16)]
    [InlineData(true, 20)]
    [InlineData(true, 24)]
    [InlineData(true, 32)]
    [InlineData(false, 16)]
    [InlineData(false, 20)]
    [InlineData(false, 24)]
    [InlineData(false, 32)]
    public void TrayArtworkHasReadableForegroundForEachThemeAndSize(bool lightTaskbar, int size)
    {
        using var stream = typeof(TrayIconService).Assembly.GetManifestResourceStream(
            lightTaskbar ? "SoundView.Assets.Tray.Light.ico" : "SoundView.Assets.Tray.Dark.ico");
        Assert.NotNull(stream);
        using var icon = TrayIconService.LoadPackagedTrayIcon(lightTaskbar, size);
        using var bitmap = icon.ToBitmap();
        Assert.Equal(size, bitmap.Width);
        Assert.Equal(size, bitmap.Height);
        var luminance = new List<double>();
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var pixel = bitmap.GetPixel(x, y);
            if (pixel.A >= 200) luminance.Add((pixel.R + pixel.G + pixel.B) / 3d);
        }
        Assert.NotEmpty(luminance);
        Assert.True(lightTaskbar ? luminance.Average() < 45 : luminance.Average() > 220);
        Assert.Equal(0, bitmap.GetPixel(0, 0).A);
    }
}
