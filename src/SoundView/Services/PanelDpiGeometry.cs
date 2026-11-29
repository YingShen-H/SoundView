using Windows.Graphics;

namespace SoundView.App.Services;

internal static class PanelDpiGeometry
{
    // XAML measures in DIPs; AppWindow and monitor bounds use physical pixels.
    // Rounding up keeps the last row from being clipped at fractional scale factors.
    internal static int ToPixels(int logicalPixels, uint dpi) =>
        (int)Math.Ceiling(logicalPixels * ((dpi == 0 ? 96u : dpi) / 96d));

    internal static SizeInt32 CalculatePanelSize(
        SizeInt32 desiredLogicalSize,
        int minimumLogicalHeight,
        RectInt32? workArea,
        uint dpi,
        int logicalMargin)
    {
        var width = ToPixels(desiredLogicalSize.Width, dpi);
        var height = ToPixels(Math.Max(minimumLogicalHeight, desiredLogicalSize.Height), dpi);
        if (workArea is { } bounds)
        {
            var margin = ToPixels(Math.Max(0, logicalMargin), dpi);
            width = Math.Min(width, bounds.Width - margin * 2);
            height = Math.Min(height, bounds.Height - margin * 2);
        }

        return new SizeInt32(Math.Max(1, width), Math.Max(1, height));
    }
}
