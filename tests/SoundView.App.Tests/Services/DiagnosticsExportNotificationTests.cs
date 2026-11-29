using SoundView.App.Services;

namespace SoundView.App.Tests.Services;

public sealed class DiagnosticsExportNotificationTests
{
    [Fact]
    public void SuccessMessageIncludesTheGeneratedLogPath()
    {
        const string path = @"F:\音频自动切换\AUTO-FOLLOW-test\logs\exports\soundview-diagnostics.log";

        var message = DiagnosticsExportNotification.FormatSuccessMessage(path);

        Assert.Equal($"日志已生成，已保存到：{path}", message);
    }

    [Fact]
    public void FailureMessageExplainsThatTheExportDidNotComplete()
    {
        Assert.Equal(
            "日志生成失败，请稍后重试。",
            DiagnosticsExportNotification.FormatFailureMessage());
    }
}
