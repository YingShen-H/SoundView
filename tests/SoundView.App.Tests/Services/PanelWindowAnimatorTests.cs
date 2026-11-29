using SoundView.App.Services;
using Windows.Graphics;

namespace SoundView.App.Tests.Services;

/// <summary>
/// 动画状态机的行为：起手一帧就是起点（不能先闪目标）、逐帧走中间值、到点精确落在目标，
/// 以及中途改目标时从当前帧续接而不是跳回起点。
/// Behaviour of the animation state machine: the first frame is the origin, ticks walk
/// intermediate values, the last frame lands exactly on the target, and a mid-flight
/// retarget continues from the current frame instead of jumping back to the origin.
/// </summary>
public sealed class PanelWindowAnimatorTests
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(250);
    private static readonly RectInt32 RouteRect = new(-1381, 543, 520, 468);
    private static readonly RectInt32 SettingsRect = new(-1381, 371, 520, 640);

    [Fact]
    public void StartAppliesTheOriginFrameImmediately()
    {
        var (animator, clock, frames) = CreateAnimator();

        animator.Start(RouteRect, SettingsRect);

        Assert.True(animator.IsRunning);
        var frame = Assert.Single(frames);
        AssertRect(RouteRect, frame.Rect);
        Assert.Equal(0d, frame.Progress);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public void TickWalksIntermediateFramesAndLandsExactlyOnTheTarget()
    {
        var (animator, clock, frames) = CreateAnimator();
        animator.Start(RouteRect, SettingsRect);

        clock.Elapsed = TimeSpan.FromMilliseconds(125);
        Assert.True(animator.Tick());

        var middle = frames[^1];
        Assert.True(middle.Progress > 0d && middle.Progress < 1d);
        Assert.True(
            middle.Rect.Height > RouteRect.Height && middle.Rect.Height < SettingsRect.Height,
            $"height {middle.Rect.Height} did not land between the two endpoints");
        Assert.True(
            middle.Rect.Y < RouteRect.Y && middle.Rect.Y > SettingsRect.Y,
            $"y {middle.Rect.Y} did not climb towards the taller panel");

        clock.Elapsed = Duration;
        Assert.False(animator.Tick());

        var last = frames[^1];
        Assert.Equal(1d, last.Progress);
        AssertRect(SettingsRect, last.Rect);
        Assert.False(animator.IsRunning);
    }

    [Fact]
    public void RetargetMidFlightResumesFromTheCurrentFrame()
    {
        var (animator, clock, frames) = CreateAnimator();
        animator.Start(RouteRect, SettingsRect);

        clock.Elapsed = TimeSpan.FromMilliseconds(125);
        animator.Tick();
        var midway = animator.Current;

        clock.Elapsed = TimeSpan.FromMilliseconds(130);
        animator.Start(midway, RouteRect);

        var restarted = frames[^1];
        AssertRect(midway, restarted.Rect);
        Assert.Equal(0d, restarted.Progress);
        Assert.True(animator.IsRunning);
        AssertRect(RouteRect, animator.Target);

        clock.Elapsed = TimeSpan.FromMilliseconds(380);
        Assert.False(animator.Tick());
        AssertRect(RouteRect, frames[^1].Rect);
    }

    [Fact]
    public void TickDoesNothingOnceTheMotionIsFinished()
    {
        var (animator, clock, frames) = CreateAnimator();
        animator.Start(RouteRect, SettingsRect);

        clock.Elapsed = Duration;
        Assert.False(animator.Tick());

        var written = frames.Count;
        clock.Elapsed = TimeSpan.FromMilliseconds(500);
        Assert.False(animator.Tick());
        Assert.Equal(written, frames.Count);
    }

    [Fact]
    public void CancelStopsTheMotionWithoutWritingAnotherFrame()
    {
        var (animator, clock, frames) = CreateAnimator();
        animator.Start(RouteRect, SettingsRect);
        var written = frames.Count;

        animator.Cancel();

        Assert.False(animator.IsRunning);
        clock.Elapsed = Duration;
        Assert.False(animator.Tick());
        Assert.Equal(written, frames.Count);
    }

    [Fact]
    public void ZeroDurationLandsOnTheTargetOnTheFirstTick()
    {
        var clock = new FakeClock();
        var frames = new List<PanelFrame>();
        var animator = new PanelWindowAnimator(
            (rect, progress) => frames.Add(new PanelFrame(rect, progress)),
            TimeSpan.Zero,
            () => clock.Elapsed);

        animator.Start(RouteRect, SettingsRect);
        Assert.False(animator.Tick());
        AssertRect(SettingsRect, frames[^1].Rect);
    }

    [Fact]
    public void CustomDurationIsUsedForVisibilityMotion()
    {
        var (animator, clock, frames) = CreateAnimator();
        var visibilityDuration = TimeSpan.FromMilliseconds(300);

        animator.Start(RouteRect, SettingsRect, visibilityDuration);

        clock.Elapsed = TimeSpan.FromMilliseconds(250);
        Assert.True(animator.Tick());
        Assert.InRange(frames[^1].Progress, 0d, 1d);

        clock.Elapsed = visibilityDuration;
        Assert.False(animator.Tick());
        Assert.Equal(1d, frames[^1].Progress);
        AssertRect(SettingsRect, frames[^1].Rect);
    }

    private static (PanelWindowAnimator Animator, FakeClock Clock, List<PanelFrame> Frames)
        CreateAnimator()
    {
        var clock = new FakeClock();
        var frames = new List<PanelFrame>();
        var animator = new PanelWindowAnimator(
            (rect, progress) => frames.Add(new PanelFrame(rect, progress)),
            Duration,
            () => clock.Elapsed);
        return (animator, clock, frames);
    }

    private static void AssertRect(RectInt32 expected, RectInt32 actual)
    {
        Assert.Equal(expected.X, actual.X);
        Assert.Equal(expected.Y, actual.Y);
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
    }

    private readonly record struct PanelFrame(RectInt32 Rect, double Progress);

    private sealed class FakeClock
    {
        public TimeSpan Elapsed { get; set; }
    }
}
