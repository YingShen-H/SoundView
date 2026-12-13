using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace SoundView.App.Services;

/// <summary>
/// Samples the desktop/glass luminance in the top header padding strip so header text and
/// icons automatically switch between dark (#0F172A) and light (#F8FAFC) foregrounds without
/// adding card backgrounds or reducing glass transparency.
/// </summary>
internal static class HeaderBackdropContrastService
{
    internal const double DarkBackgroundLuminanceThreshold = 0.44;
    internal const double LightBackgroundLuminanceThreshold = 0.50;
    internal const double PureWhiteOptimizationMinLuminance = 0.48;
    internal const double PureWhiteOptimizationMaxLuminance = 0.76;
    internal const double PureWhiteEnterLuminanceThreshold = 0.68;
    internal const double PureWhiteExitLuminanceThreshold = 0.60;

    internal static double CalculatePerceivedLuminance(byte r, byte g, byte b) =>
        (0.2126 * (r / 255.0)) + (0.7152 * (g / 255.0)) + (0.0722 * (b / 255.0));

    internal static bool ShouldUseLightForeground(double luminance, bool currentUseLightForeground)
    {
        var threshold = currentUseLightForeground
            ? LightBackgroundLuminanceThreshold
            : DarkBackgroundLuminanceThreshold;
        return luminance < threshold;
    }

    internal static bool ShouldUsePureWhiteOptimization(
        double surfaceLuminance,
        bool currentUsePureWhiteOptimization)
    {
        var threshold = currentUsePureWhiteOptimization
            ? PureWhiteExitLuminanceThreshold
            : PureWhiteEnterLuminanceThreshold;
        return surfaceLuminance >= threshold;
    }

    internal static double CalculatePureWhiteContrastFactor(double surfaceLuminance)
    {
        if (surfaceLuminance <= PureWhiteOptimizationMinLuminance)
        {
            return 0.0;
        }

        if (surfaceLuminance >= PureWhiteOptimizationMaxLuminance)
        {
            return 1.0;
        }

        var normalized = (surfaceLuminance - PureWhiteOptimizationMinLuminance)
            / (PureWhiteOptimizationMaxLuminance - PureWhiteOptimizationMinLuminance);
        return Math.Round(normalized * 4.0) / 4.0;
    }

    internal static RectInt32 GetSampleStripBounds(RectInt32 windowBounds, uint dpi)
    {
        var horizontalInset = PanelDpiGeometry.ToPixels(16, dpi);
        var topInset = PanelDpiGeometry.ToPixels(7, dpi);
        var stripHeight = Math.Max(2, PanelDpiGeometry.ToPixels(5, dpi));
        var stripWidth = Math.Max(1, windowBounds.Width - (horizontalInset * 2));
        var x = windowBounds.X + Math.Min(horizontalInset, Math.Max(0, windowBounds.Width - 1));
        var y = windowBounds.Y + Math.Min(topInset, Math.Max(0, windowBounds.Height - stripHeight));
        return new RectInt32(x, y, stripWidth, stripHeight);
    }

    internal static RectInt32 GetBodyMarginSampleBounds(
        RectInt32 windowBounds,
        uint dpi,
        bool isRightMargin)
    {
        var sampleWidth = Math.Max(2, PanelDpiGeometry.ToPixels(4, dpi));
        var sampleHeight = Math.Max(4, PanelDpiGeometry.ToPixels(24, dpi));
        var edgeOffset = PanelDpiGeometry.ToPixels(5, dpi);
        var x = isRightMargin
            ? windowBounds.X + Math.Max(0, windowBounds.Width - edgeOffset - sampleWidth)
            : windowBounds.X + Math.Min(edgeOffset, Math.Max(0, windowBounds.Width - sampleWidth));
        var y = windowBounds.Y + Math.Max(0, (windowBounds.Height - sampleHeight) / 2);
        return new RectInt32(
            x,
            y,
            Math.Min(sampleWidth, Math.Max(1, windowBounds.Width)),
            Math.Min(sampleHeight, Math.Max(1, windowBounds.Height)));
    }

    internal static (int StartX, int EndX) GetZoneHorizontalRange(
        int stripWidth,
        uint dpi,
        bool isRightZone)
    {
        if (stripWidth <= 0)
        {
            return (0, 0);
        }

        if (isRightZone)
        {
            var rightZoneWidth = Math.Min(stripWidth, Math.Max(8, PanelDpiGeometry.ToPixels(48, dpi)));
            return (stripWidth - rightZoneWidth, stripWidth);
        }

        var leftStart = Math.Min(
            Math.Max(0, stripWidth - 8),
            PanelDpiGeometry.ToPixels(24, dpi));
        var leftWidth = Math.Max(8, PanelDpiGeometry.ToPixels(140, dpi));
        var leftEnd = Math.Min(stripWidth, leftStart + leftWidth);
        if (leftEnd <= leftStart)
        {
            leftStart = 0;
            leftEnd = stripWidth;
        }

        return (leftStart, leftEnd);
    }

    internal static bool TrySampleZones(
        RectInt32 windowBounds,
        uint dpi,
        out double leftLuminance,
        out double rightLuminance)
    {
        return TrySampleZones(
            windowBounds,
            dpi,
            out leftLuminance,
            out rightLuminance,
            out _);
    }

    internal static bool TrySampleZones(
        RectInt32 windowBounds,
        uint dpi,
        out double leftLuminance,
        out double rightLuminance,
        out double surfaceLuminance)
    {
        leftLuminance = 1.0;
        rightLuminance = 1.0;
        surfaceLuminance = 1.0;

        if (windowBounds.Width <= 0 || windowBounds.Height <= 0)
        {
            return false;
        }

        var stripBounds = GetSampleStripBounds(windowBounds, dpi);
        if (stripBounds.Width <= 0 || stripBounds.Height <= 0)
        {
            return false;
        }

        try
        {
            if (DesktopSnapshotService.TrySampleRawRegion(stripBounds, out var rawBuffer, out var rawStride))
            {
                var leftRange = GetZoneHorizontalRange(stripBounds.Width, dpi, isRightZone: false);
                var rightRange = GetZoneHorizontalRange(stripBounds.Width, dpi, isRightZone: true);

                leftLuminance = ComputeZoneAverageLuminance(
                    rawBuffer,
                    rawStride,
                    stripBounds.Height,
                    leftRange.StartX,
                    leftRange.EndX);
                rightLuminance = ComputeZoneAverageLuminance(
                    rawBuffer,
                    rawStride,
                    stripBounds.Height,
                    rightRange.StartX,
                    rightRange.EndX);
                var topAverageLuminance = ComputeZoneAverageLuminance(
                    rawBuffer,
                    rawStride,
                    stripBounds.Height,
                    0,
                    stripBounds.Width);
                surfaceLuminance = TrySampleBodyMarginLuminance(windowBounds, dpi, out var bodyLuminance)
                    ? Math.Max(topAverageLuminance, bodyLuminance)
                    : topAverageLuminance;
                return true;
            }

            using var bitmap = new Bitmap(
                stripBounds.Width,
                stripBounds.Height,
                PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(
                    stripBounds.X,
                    stripBounds.Y,
                    0,
                    0,
                    new Size(stripBounds.Width, stripBounds.Height),
                    CopyPixelOperation.SourceCopy);
            }

            var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var byteCount = Math.Abs(data.Stride) * data.Height;
                var buffer = new byte[byteCount];
                Marshal.Copy(data.Scan0, buffer, 0, byteCount);

                var leftRange = GetZoneHorizontalRange(bitmap.Width, dpi, isRightZone: false);
                var rightRange = GetZoneHorizontalRange(bitmap.Width, dpi, isRightZone: true);

                leftLuminance = ComputeZoneAverageLuminance(
                    buffer,
                    data.Stride,
                    data.Height,
                    leftRange.StartX,
                    leftRange.EndX);
                rightLuminance = ComputeZoneAverageLuminance(
                    buffer,
                    data.Stride,
                    data.Height,
                    rightRange.StartX,
                    rightRange.EndX);
                var topAverageLuminance = ComputeZoneAverageLuminance(
                    buffer,
                    data.Stride,
                    data.Height,
                    0,
                    bitmap.Width);
                surfaceLuminance = TrySampleBodyMarginLuminance(windowBounds, dpi, out var bodyLuminance)
                    ? Math.Max(topAverageLuminance, bodyLuminance)
                    : topAverageLuminance;
                return true;
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }
        catch (Exception exception) when (exception is ExternalException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TrySampleBodyMarginLuminance(
        RectInt32 windowBounds,
        uint dpi,
        out double luminance)
    {
        luminance = 0.0;
        var leftBounds = GetBodyMarginSampleBounds(windowBounds, dpi, isRightMargin: false);
        var rightBounds = GetBodyMarginSampleBounds(windowBounds, dpi, isRightMargin: true);
        var hasLeft = TrySamplePatchLuminance(leftBounds, out var leftMarginLuminance);
        var hasRight = TrySamplePatchLuminance(rightBounds, out var rightMarginLuminance);
        if (!hasLeft && !hasRight)
        {
            return false;
        }

        luminance = hasLeft && hasRight
            ? Math.Max(leftMarginLuminance, rightMarginLuminance)
            : hasLeft
                ? leftMarginLuminance
                : rightMarginLuminance;
        return true;
    }

    private static bool TrySamplePatchLuminance(RectInt32 bounds, out double luminance)
    {
        luminance = 0.0;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return false;
        }

        try
        {
            if (DesktopSnapshotService.TrySampleRawRegion(bounds, out var rawBuffer, out var rawStride))
            {
                luminance = ComputeZoneAverageLuminance(rawBuffer, rawStride, bounds.Height, 0, bounds.Width);
                return true;
            }

            using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(
                    bounds.X,
                    bounds.Y,
                    0,
                    0,
                    new Size(bounds.Width, bounds.Height),
                    CopyPixelOperation.SourceCopy);
            }

            var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var byteCount = Math.Abs(data.Stride) * data.Height;
                var buffer = new byte[byteCount];
                Marshal.Copy(data.Scan0, buffer, 0, byteCount);
                luminance = ComputeZoneAverageLuminance(buffer, data.Stride, data.Height, 0, bitmap.Width);
                return true;
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }
        catch (Exception exception) when (exception is ExternalException or ArgumentException)
        {
            return false;
        }
    }

    internal static double ComputeZoneAverageLuminance(
        byte[] bgraBuffer,
        int stride,
        int height,
        int startX,
        int endX)
    {
        if (height <= 0 || endX <= startX || bgraBuffer.Length == 0)
        {
            return 1.0;
        }

        var sum = 0.0;
        var count = 0;
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * stride;
            for (var x = startX; x < endX; x++)
            {
                var pixelOffset = rowOffset + (x * 4);
                if (pixelOffset + 2 >= bgraBuffer.Length)
                {
                    break;
                }

                var b = bgraBuffer[pixelOffset];
                var g = bgraBuffer[pixelOffset + 1];
                var r = bgraBuffer[pixelOffset + 2];
                sum += CalculatePerceivedLuminance(r, g, b);
                count++;
            }
        }

        return count > 0 ? sum / count : 1.0;
    }
}
