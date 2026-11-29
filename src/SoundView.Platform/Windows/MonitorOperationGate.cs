namespace SoundView.Platform.Windows;

internal sealed class MonitorOperationGate
{
    private readonly object _sync = new();
    private readonly HashSet<string> _activeMonitorIds = new(StringComparer.Ordinal);

    public Task RunAsync(string monitorId, Func<Task> operation)
    {
        if (!TryEnter(monitorId))
        {
            return Task.FromException(new InvalidOperationException("该屏幕上一条亮度写入仍未完成。"));
        }

        return RunAndReleaseAsync(monitorId, operation);
    }

    public bool TryEnter(string monitorId)
    {
        lock (_sync)
        {
            return _activeMonitorIds.Add(monitorId);
        }
    }

    public void Exit(string monitorId)
    {
        lock (_sync)
        {
            _activeMonitorIds.Remove(monitorId);
        }
    }

    private async Task RunAndReleaseAsync(string monitorId, Func<Task> operation)
    {
        try
        {
            await operation().ConfigureAwait(false);
        }
        finally
        {
            Exit(monitorId);
        }
    }
}
