using SoundView.App.Services;

namespace SoundView.App.Tests.Services;

public sealed class DiagnosticsGestureRecognizerTests
{
    [Fact]
    public void ExactlyTenSecondTitleHoldDoesNotRequestAnExport()
    {
        var recognizer = new DiagnosticsGestureRecognizer();
        var start = DateTimeOffset.UnixEpoch;

        recognizer.ProcessDown(start);
        recognizer.ProcessUp(start.AddSeconds(10));

        Assert.False(recognizer.IsExportReady);
    }

    [Fact]
    public void HoldLongerThanTenSecondsRequestsOneExport()
    {
        var recognizer = new DiagnosticsGestureRecognizer();
        var start = DateTimeOffset.UnixEpoch;

        recognizer.ProcessDown(start);
        recognizer.ProcessUp(start.AddSeconds(10).AddMilliseconds(1));

        Assert.True(recognizer.IsExportReady);
        Assert.True(recognizer.ConsumeExportRequest());
        Assert.False(recognizer.IsExportReady);
        Assert.False(recognizer.ConsumeExportRequest());
    }

    [Fact]
    public void ShortHoldDoesNotRequestAnExport()
    {
        var recognizer = new DiagnosticsGestureRecognizer();
        var start = DateTimeOffset.UnixEpoch;

        recognizer.ProcessDown(start);
        recognizer.ProcessUp(start.AddSeconds(9.999));

        Assert.False(recognizer.IsExportReady);
    }

    [Fact]
    public void ASecondPressAfterReleaseStartsANewHold()
    {
        var recognizer = new DiagnosticsGestureRecognizer();
        var start = DateTimeOffset.UnixEpoch;

        recognizer.ProcessDown(start);
        recognizer.ProcessUp(start.AddSeconds(5));
        recognizer.ProcessDown(start.AddSeconds(6));
        recognizer.ProcessUp(start.AddSeconds(16).AddMilliseconds(1));

        Assert.True(recognizer.IsExportReady);
    }
}
