namespace SoundView.App.Services;

internal static class DiagnosticsExportNotification
{
    internal static string FormatSuccessMessage(string exportPath) =>
        $"日志已生成，已保存到：{exportPath}";

    internal static string FormatFailureMessage() =>
        "日志生成失败，请稍后重试。";
}
