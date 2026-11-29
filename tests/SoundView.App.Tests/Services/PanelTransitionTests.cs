using SoundView.App.Services;
using Windows.Graphics;

namespace SoundView.App.Tests.Services;

/// <summary>
/// 面板过渡的曲线与插值：这里锁死的是“端点精确、单调不回头、底边不动、可中途改目标”
/// 这几条肉眼最容易看出问题的性质。
/// These tests pin down what is visible to the eye in the panel transition: exact
/// endpoints, a monotone curve, a stationary bottom edge and interruptible retargeting.
/// </summary>
public sealed class PanelTransitionTests
{
    private static readonly RectInt32 RouteRect = new(-1381, 543, 520, 468);
    private static readonly RectInt32 SettingsRect = new(-1381, 371, 520, 640);

    [Fact]
    public void EasePinsBothEndpointsExactly()
    {
        Assert.Equal(0d, PanelTransition.Ease(0));
        Assert.Equal(1d, PanelTransition.Ease(1));
    }

    [Fact]
    public void EaseClampsOutOfRangeAndUndefinedInput()
    {
        Assert.Equal(0d, PanelTransition.Ease(-0.4));
        Assert.Equal(1d, PanelTransition.Ease(1.7));
        Assert.Equal(0d, PanelTransition.Ease(double.NaN));
        Assert.Equal(0d, PanelTransition.Ease(double.NegativeInfinity));
        Assert.Equal(1d, PanelTransition.Ease(double.PositiveInfinity));
    }

    [Fact]
    public void EaseRisesMonotonicallyWithoutOvershooting()
    {
        var previous = -1d;
        for (var step = 0; step <= 100; step++)
        {
            var eased = PanelTransition.Ease(step / 100d);
            Assert.True(eased >= previous, $"eased value went backwards at step {step}");
            Assert.InRange(eased, 0d, 1d);
            previous = eased;
        }
    }

    [Fact]
    public void ElasticEasePinsEndpointsWithSmallSettlingOvershoot()
    {
        Assert.Equal(0d, PanelTransition.EaseElastic(0));
        Assert.Equal(1d, PanelTransition.EaseElastic(1));

        var maximum = Enumerable
            .Range(0, 101)
            .Select(step => PanelTransition.EaseElastic(step / 100d))
            .Max();

        Assert.True(maximum > 1d);
        Assert.InRange(maximum, 1d, 1.02d);
    }

    [Fact]
    public void VisibilityClosingEaseIsSmoothAndMonotone()
    {
        Assert.Equal(0d, PanelTransition.EaseVisibilityClosing(0));
        Assert.Equal(1d, PanelTransition.EaseVisibilityClosing(1));
        Assert.InRange(PanelTransition.EaseVisibilityClosing(0.5), 0.49, 0.51);

        var previous = -1d;
        for (var step = 0; step <= 100; step++)
        {
            var eased = PanelTransition.EaseVisibilityClosing(step / 100d);
            Assert.True(eased >= previous, $"closing ease went backwards at step {step}");
            Assert.InRange(eased, 0d, 1d);
            previous = eased;
        }
    }

    [Fact]
    public void VisibilityClosingDurationIsShorterThanOpeningDuration()
    {
        Assert.True(PanelTransition.VisibilityClosingDuration < PanelTransition.VisibilityMotionDuration);
        Assert.Equal(220, PanelTransition.VisibilityClosingDuration.TotalMilliseconds);
    }

    [Fact]
    public void VisibilityClosingDurationShortensForShortSafeTargetTravel()
    {
        var current = new RectInt32(0, 400, 520, 640);
        var safeTarget = new RectInt32(0, 440, 520, 640);

        var duration = PanelTransition.CalculateVisibilityClosingDuration(current, safeTarget);

        Assert.True(duration < PanelTransition.VisibilityClosingDuration);
        Assert.Equal(80, duration.TotalMilliseconds);
    }

    [Fact]
    public void VisibilityClosingDurationKeepsTheReferenceDurationForLongTravel()
    {
        var current = new RectInt32(0, 400, 520, 640);
        var target = new RectInt32(0, 880, 520, 640);

        var duration = PanelTransition.CalculateVisibilityClosingDuration(current, target);

        Assert.Equal(220, duration.TotalMilliseconds);
    }

    [Fact]
    public void SettingsExpansionUsesASeparateSlowerDuration()
    {
        Assert.True(PanelTransition.SettingsExpansionDuration > PanelTransition.MotionDuration);
        Assert.Equal(760, PanelTransition.SettingsExpansionDuration.TotalMilliseconds);
    }

    [Fact]
    public void ElasticGrowthStartsSlowAndSettlesWithSmallRebound()
    {
        Assert.Equal(0d, PanelTransition.EaseElasticGrow(0));
        Assert.Equal(1d, PanelTransition.EaseElasticGrow(1));
        Assert.InRange(PanelTransition.EaseElasticGrow(0.25), 0.15, 0.16);
        Assert.InRange(PanelTransition.EaseElasticGrow(0.5), 0.49, 0.51);

        var maximum = Enumerable
            .Range(0, 101)
            .Select(step => PanelTransition.EaseElasticGrow(step / 100d))
            .Max();
        Assert.True(maximum > 1d);
        Assert.InRange(maximum, 1d, 1.04d);
    }

    [Fact]
    public void InterpolateReturnsTheEndpointsUntouched()
    {
        AssertRect(RouteRect, PanelTransition.Interpolate(RouteRect, SettingsRect, 0));
        AssertRect(SettingsRect, PanelTransition.Interpolate(RouteRect, SettingsRect, 1));
    }

    [Fact]
    public void InterpolateLeavesTheHorizontalAnchorAlone()
    {
        var middle = PanelTransition.Interpolate(RouteRect, SettingsRect, 0.5);

        Assert.Equal(RouteRect.X, middle.X);
        Assert.Equal(RouteRect.Width, middle.Width);
    }

    [Fact]
    public void InterpolateKeepsTheBottomEdgeAnchoredWhileOnlyTheHeightChanges()
    {
        var bottom = RouteRect.Y + RouteRect.Height;
        Assert.Equal(bottom, SettingsRect.Y + SettingsRect.Height);

        for (var step = 1; step < 10; step++)
        {
            var frame = PanelTransition.Interpolate(RouteRect, SettingsRect, step / 10d);
            Assert.InRange(frame.Height, RouteRect.Height, SettingsRect.Height);

            // 每根轴各自取整，底边允许有一像素的舍入偏差。
            // Both axes round independently, so the bottom edge may drift by one pixel.
            Assert.True(
                Math.Abs((frame.Y + frame.Height) - bottom) <= 1,
                $"bottom edge drifted to {frame.Y + frame.Height} at step {step}");
        }
    }

    private static void AssertRect(RectInt32 expected, RectInt32 actual)
    {
        Assert.Equal(expected.X, actual.X);
        Assert.Equal(expected.Y, actual.Y);
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
    }
}
