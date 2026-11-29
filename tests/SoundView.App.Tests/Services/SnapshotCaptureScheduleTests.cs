
namespace SoundView.App.Tests.Services;

public sealed class SnapshotCaptureScheduleTests
{
    [Fact]
    public void NativeRecoveryThenFallbackDuringPreparationRequestsExactlyOneNewCapture()
    {
        var schedule = new Schedule();
        Assert.True(schedule.Request(preparing: false));
        schedule.CaptureStarted();
        schedule.Clear(); // Native policy canceled the current capture.
        Assert.False(schedule.Request(preparing: true)); // Fallback returned before it unwound.
        Assert.True(schedule.Complete());
        Assert.False(schedule.Complete());
    }

    [Fact]
    public void CaptureFailureWithoutANewPolicyRequestDoesNotRetry()
    {
        var schedule = new Schedule();
        Assert.True(schedule.Request(preparing: false));
        schedule.CaptureStarted();
        Assert.False(schedule.Complete());
    }

    [Fact]
    public void ReturningToNativeClearsADeferredFallbackRequest()
    {
        var schedule = new Schedule();
        Assert.False(schedule.Request(preparing: true));
        schedule.Clear();
        Assert.False(schedule.Complete());
    }

    [Fact]
    public void AnImageCompletedByTheInflightCaptureSatisfiesTheDeferredRequest()
    {
        var schedule = new Schedule();
        Assert.False(schedule.Request(preparing: true));
        Assert.False(schedule.Complete(hasImage: true));
        Assert.False(schedule.Complete());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void HidingOrDisablingFallbackConsumesTheRequestWithoutLaterResurrection(bool fallback, bool visible)
    {
        var schedule = new Schedule();
        Assert.False(schedule.Request(preparing: true));
        Assert.False(schedule.Complete(fallback: fallback, visible: visible));
        Assert.False(schedule.Complete());
    }

    [Fact]
    public void BeginningTheRequestedCaptureConsumesTheRequestEvenIfCaptureFails()
    {
        var schedule = new Schedule();
        Assert.False(schedule.Request(preparing: true));
        schedule.CaptureStarted();
        Assert.False(schedule.Complete());
    }

    private sealed class Schedule
    {
        private readonly SnapshotCaptureSchedule _schedule = new();
        internal bool Request(bool preparing) => _schedule.Request(preparing, true, false);
        internal bool Complete(bool fallback = true, bool visible = true, bool hasImage = false) =>
            _schedule.CompletePreparation(fallback, visible, hasImage);
        internal void Clear() => _schedule.Clear();
        internal void CaptureStarted() => _schedule.CaptureStarted();
    }
}
