namespace AFMedia.Services;

/// <summary>Renews a smart-cooling temperature lease independently of the WPF dispatcher.</summary>
internal sealed class CoolerTemperatureUpdateLoop : IDisposable
{
    private readonly Func<bool> _isActive;
    private readonly Func<int?> _readTemperature;
    private readonly Func<int, Task<bool>> _sendTemperature;
    private readonly Action<string> _report;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _cancellation = new();
    private Task? _worker;
    private int _lastTemperature = -1;
    private long _lastSampleReportAt;
    private long _lastUnavailableReportAt;
    private long _lastSendFailureReportAt;
    private bool _temperatureUnavailable;
    private int _pendingImmediateTick = 1;
    private int _disposed;

    internal CoolerTemperatureUpdateLoop(
        Func<bool> isActive,
        Func<int?> readTemperature,
        Func<int, Task<bool>> sendTemperature,
        Action<string> report,
        TimeSpan? interval = null)
    {
        _isActive = isActive;
        _readTemperature = readTemperature;
        _sendTemperature = sendTemperature;
        _report = report;
        _interval = interval ?? TimeSpan.FromSeconds(2);
    }

    internal void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _worker ??= Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (true)
            {
                if (Interlocked.Exchange(ref _pendingImmediateTick, 0) == 0 &&
                    !await timer.WaitForNextTickAsync(_cancellation.Token).ConfigureAwait(false)) break;
                if (_isActive())
                {
                    var temperature = _readTemperature();
                    if (temperature is >= 0 and <= 125)
                    {
                        if (_temperatureUnavailable)
                        {
                            _temperatureUnavailable = false;
                            _report($"temperature-restored: Celsius={temperature}");
                        }
                        try
                        {
                            var sent = await _sendTemperature(temperature.Value).ConfigureAwait(false);
                            if (sent)
                            {
                                var report = DescribeSampleChange(temperature.Value, Environment.TickCount64);
                                _lastTemperature = temperature.Value;
                                if (!string.IsNullOrEmpty(report)) _report(report);
                            }
                            else ReportFailure(ref _lastSendFailureReportAt, "temperature-send-failed");
                        }
                        catch (Exception exception)
                        {
                            ReportFailure(ref _lastSendFailureReportAt, $"temperature-send-error: {exception.Message}");
                        }
                    }
                    else
                    {
                        ReportFailure(ref _lastUnavailableReportAt, "temperature-unavailable");
                        _temperatureUnavailable = true;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
    }

    private string DescribeSampleChange(int? temperature, long now)
    {
        var shouldReport = _lastTemperature < 0 || Math.Abs(temperature!.Value - _lastTemperature) >= 5 ||
            now - Interlocked.Read(ref _lastSampleReportAt) >= 15_000;
        if (!shouldReport) return string.Empty;
        Interlocked.Exchange(ref _lastSampleReportAt, now);
        Interlocked.Exchange(ref _lastSendFailureReportAt, 0);
        return $"temperature-update-sent: Celsius={temperature}; IntervalMs={_interval.TotalMilliseconds:0}";
    }

    private void ReportFailure(ref long lastReportedAt, string details)
    {
        var now = Environment.TickCount64;
        if (Interlocked.Read(ref lastReportedAt) == 0 || now - Interlocked.Read(ref lastReportedAt) >= 15_000)
        {
            Interlocked.Exchange(ref lastReportedAt, now);
            _report(details);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cancellation.Cancel();
        if (_worker is { } worker)
        {
            try { worker.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }
        _cancellation.Dispose();
    }
}
