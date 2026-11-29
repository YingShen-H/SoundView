using System.Diagnostics;
using SoundView.Platform.Audio;

namespace SoundView.App.Services;

/// <summary>
/// Keeps Core Audio metering off the UI thread. There is one worker and one
/// replaceable snapshot, so a slow UI cannot build up audio work or callbacks.
/// </summary>
internal sealed class AudioActivityMonitor : IDisposable
{
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Func<IAudioLevelMeter> _createMeter;
    private readonly TimeSpan _interval;
    private readonly Action<string, string?>? _diagnostics;
    private Thread? _worker;
    private AudioLevelSnapshot _latest = AudioLevelSnapshot.Empty;
    private bool _running;
    private bool _disposed;
    private long _generation;
    private bool _signalReported;
    private bool _firstReadReported;

    public AudioActivityMonitor(
        Func<IAudioLevelMeter>? createMeter = null,
        TimeSpan? interval = null,
        Action<string, string?>? diagnostics = null)
    {
        _createMeter = createMeter ?? (() => new WindowsAudioLevelMeter());
        _interval = interval ?? TimeSpan.FromMilliseconds(33);
        _diagnostics = diagnostics;
        if (_interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval));
        }
    }

    public AudioLevelSnapshot Latest => Volatile.Read(ref _latest);

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _running)
            {
                return;
            }

            _running = true;
            _generation++;
            _signalReported = false;
            _firstReadReported = false;
            Volatile.Write(ref _latest, AudioLevelSnapshot.Empty);
            if (_worker is null)
            {
                _worker = new Thread(SampleLoop)
                {
                    IsBackground = true,
                    Name = "SoundView audio activity"
                };
                _worker.SetApartmentState(ApartmentState.MTA);
                _worker.Start();
            }

            _wake.Set();
        }

        Report("audio-activity-started", $"IntervalMs={_interval.TotalMilliseconds:F0}");
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_disposed || !_running)
            {
                return;
            }

            _running = false;
            _generation++;
            _signalReported = false;
            _firstReadReported = false;
            Volatile.Write(ref _latest, AudioLevelSnapshot.Empty);
            _wake.Set();
        }

        Report("audio-activity-stopped", null);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _running = false;
            _generation++;
            Volatile.Write(ref _latest, AudioLevelSnapshot.Empty);
            if (_worker is null)
            {
                _wake.Dispose();
            }
            else
            {
                _wake.Set();
            }
        }
    }

    private void SampleLoop()
    {
        Report("audio-activity-worker-started", $"Thread={Environment.CurrentManagedThreadId}");
        IAudioLevelMeter? meter = null;
        long meterGeneration = -1;
        try
        {
            while (true)
            {
                bool running;
                long generation;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        break;
                    }

                    running = _running;
                    generation = _generation;
                }

                if (meter is not null && (!running || generation != meterGeneration))
                {
                    DisposeMeter(ref meter);
                }

                if (!running)
                {
                    _wake.WaitOne();
                    continue;
                }

                var nextReadDelay = _interval;
                try
                {
                    if (meter is null)
                    {
                        Report("audio-activity-meter-creating", null);
                        meter = _createMeter();
                        Report("audio-activity-meter-created", meter.GetType().FullName);
                    }
                    meterGeneration = generation;
                    var snapshot = meter.Read();
                    if (!_firstReadReported)
                    {
                        _firstReadReported = true;
                        Report(
                            "audio-activity-first-read",
                            $"Devices={snapshot.DevicePeaks.Count};Apps={snapshot.AppPeaks.Count};Peak={GetPeak(snapshot):F3}");
                    }
                    if (!_signalReported && HasSignal(snapshot))
                    {
                        _signalReported = true;
                        Report(
                            "audio-activity-signal",
                            $"Devices={snapshot.DevicePeaks.Count};Apps={snapshot.AppPeaks.Count};Peak={GetPeak(snapshot):F3}");
                    }
                    lock (_gate)
                    {
                        // A completed read from before hide/reopen must never be
                        // published into the new visible generation.
                        if (!_disposed && _running && generation == _generation)
                        {
                            Volatile.Write(ref _latest, snapshot);
                        }
                    }
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Audio activity read failed: {exception.Message}");
                    Report("audio-activity-read-failed", exception.Message);
                    lock (_gate)
                    {
                        if (generation == _generation)
                        {
                            Volatile.Write(ref _latest, AudioLevelSnapshot.Empty);
                        }
                    }

                    DisposeMeter(ref meter);
                    nextReadDelay = TimeSpan.FromMilliseconds(250);
                }

                _wake.WaitOne(nextReadDelay);
            }
        }
        finally
        {
            DisposeMeter(ref meter);
            _wake.Dispose();
        }
    }

    private void Report(string category, string? details)
    {
        try
        {
            _diagnostics?.Invoke(category, details);
        }
        catch
        {
            // Diagnostics must never stop the sampling worker.
        }
    }

    private static bool HasSignal(AudioLevelSnapshot snapshot) =>
        snapshot.DevicePeaks.Values.Any(value => value > 0.02f)
        || snapshot.AppPeaks.Values.Any(value => value > 0.02f);

    private static float GetPeak(AudioLevelSnapshot snapshot) =>
        snapshot.DevicePeaks.Values
            .Concat(snapshot.AppPeaks.Values)
            .DefaultIfEmpty()
            .Max();

    private static void DisposeMeter(ref IAudioLevelMeter? meter)
    {
        var previous = meter;
        meter = null;
        try
        {
            previous?.Dispose();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Audio activity cleanup failed: {exception.Message}");
        }
    }
}
