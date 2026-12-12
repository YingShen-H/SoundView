using SoundView.App.Services;
using Windows.Graphics;

namespace SoundView.App.Tests.Services;

public sealed class HeaderBackdropContrastServiceTests
{
    [Fact]
    public void ShouldUseLightForeground_SwitchesOnDarkAndLightGlassSamples()
    {
        var darkGlassLuminance = HeaderBackdropContrastService.CalculatePerceivedLuminance(33, 33, 33);
        var lightGlassLuminance = HeaderBackdropContrastService.CalculatePerceivedLuminance(177, 206, 215);

        Assert.True(HeaderBackdropContrastService.ShouldUseLightForeground(
            darkGlassLuminance,
            currentUseLightForeground: false));
        Assert.False(HeaderBackdropContrastService.ShouldUseLightForeground(
            lightGlassLuminance,
            currentUseLightForeground: true));
    }

    [Fact]
    public void ShouldUseLightForeground_PreservesCurrentStateWithinHysteresisBand()
    {
        const double borderlineLuminance = 0.47;

        Assert.True(HeaderBackdropContrastService.ShouldUseLightForeground(
            borderlineLuminance,
            currentUseLightForeground: true));
        Assert.False(HeaderBackdropContrastService.ShouldUseLightForeground(
            borderlineLuminance,
            currentUseLightForeground: false));
    }

    [Fact]
    public void ComputeZoneAverageLuminance_DistinguishesSplitLeftDarkRightLightStrip()
    {
        const int width = 480;
        const int height = 5;
        const int stride = width * 4;
        var buffer = new byte[stride * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * stride) + (x * 4);
                var isLeftDark = x < width / 2;
                buffer[offset] = isLeftDark ? (byte)33 : (byte)215;     // B
                buffer[offset + 1] = isLeftDark ? (byte)33 : (byte)206; // G
                buffer[offset + 2] = isLeftDark ? (byte)33 : (byte)177; // R
                buffer[offset + 3] = 255;                               // A
            }
        }

        var leftRange = HeaderBackdropContrastService.GetZoneHorizontalRange(width, 96, isRightZone: false);
        var rightRange = HeaderBackdropContrastService.GetZoneHorizontalRange(width, 96, isRightZone: true);

        var leftLum = HeaderBackdropContrastService.ComputeZoneAverageLuminance(
            buffer,
            stride,
            height,
            leftRange.StartX,
            leftRange.EndX);
        var rightLum = HeaderBackdropContrastService.ComputeZoneAverageLuminance(
            buffer,
            stride,
            height,
            rightRange.StartX,
            rightRange.EndX);

        Assert.True(HeaderBackdropContrastService.ShouldUseLightForeground(leftLum, false));
        Assert.False(HeaderBackdropContrastService.ShouldUseLightForeground(rightLum, true));
    }

    [Fact]
    public void GetSampleStripBounds_StaysWithinTopHeaderPadding()
    {
        var windowBounds = new RectInt32(100, 200, 520, 640);
        var strip = HeaderBackdropContrastService.GetSampleStripBounds(windowBounds, 96);

        Assert.Equal(116, strip.X);
        Assert.Equal(207, strip.Y);
        Assert.Equal(488, strip.Width);
        Assert.Equal(5, strip.Height);
    }
}