namespace SoundView.App.Services;

/// <summary>
/// 识别设置页标题区域的隐藏诊断导出手势：单次长按十秒后松开。
/// </summary>
internal sealed class DiagnosticsGestureRecognizer
{
    private static readonly TimeSpan RequiredHold = TimeSpan.FromSeconds(10);
    private DateTimeOffset? _pressedAt;
    private bool _exportReady;

    internal bool IsExportReady => _exportReady;

    internal void ProcessDown(DateTimeOffset timestamp)
    {
        _pressedAt ??= timestamp;
    }

    internal void ProcessUp(DateTimeOffset timestamp)
    {
        if (_pressedAt is not { } pressedAt)
        {
            Reset();
            return;
        }

        var duration = timestamp - pressedAt;
        Reset();
        if (duration > RequiredHold)
        {
            _exportReady = true;
        }
    }

    internal bool ConsumeExportRequest()
    {
        if (!_exportReady)
        {
            return false;
        }

        _exportReady = false;
        return true;
    }

    private void Reset()
    {
        _pressedAt = null;
    }
}
