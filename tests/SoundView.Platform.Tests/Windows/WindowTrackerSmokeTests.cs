using SoundView.Platform.Windows;

namespace SoundView.Platform.Tests.Windows;

public sealed class WindowTrackerSmokeTests
{
    [Fact]
    public void TryGetMainWindowRect_ForTestHost_DoesNotThrow()
    {
        var tracker = new WindowTracker();
        var exception = Record.Exception(() => tracker.TryGetMainWindowRect(Environment.ProcessId));

        Assert.Null(exception);
    }
}
