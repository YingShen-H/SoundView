using SoundView.App.Services;
using SoundView.Platform.Audio;

namespace SoundView.App.Tests.Services;

public sealed class AudioActivityMonitorTests
{
    [Fact]
    public async Task DisposeDuringReadRejectsLateSampleAndCannotBeRestarted()
    {
        using var enteredRead = new ManualResetEventSlim();
        using var releaseRead = new ManualResetEventSlim();
        var meter = new FakeMeter(() =>
        {
            enteredRead.Set();
            releaseRead.Wait(TimeSpan.FromSeconds(3));
            return Snapshot(1f);
        });
        using var monitor = new AudioActivityMonitor(() => meter, TimeSpan.FromMilliseconds(5));
        try
        {
            monitor.Start();
            await WaitForAsync(() => enteredRead.IsSet);
            monitor.Dispose();
            monitor.Dispose();
            monitor.Start();
            releaseRead.Set();
            await WaitForAsync(() => Volatile.Read(ref meter.DisposeCount) == 1);

            Assert.Empty(monitor.Latest.AppPeaks);
            Assert.Equal(1, Volatile.Read(ref meter.ReadCount));
            Assert.Equal(meter.ReadThreadId, meter.DisposeThreadId);
        }
        finally
        {
            releaseRead.Set();
        }
    }

    [Fact]
    public async Task HiddenMonitorReleasesMeterAndStopsReadingUntilRestarted()
    {
        var meters = new List<FakeMeter>();
        using var monitor = new AudioActivityMonitor(() =>
        {
            var meter = new FakeMeter(() => Snapshot(0.45f));
            lock (meters)
            {
                meters.Add(meter);
            }

            return meter;
        }, TimeSpan.FromMilliseconds(5));

        monitor.Start();
        await WaitForAsync(() => monitor.Latest.AppPeaks.ContainsKey("exe:music"));
        monitor.Stop();
        Assert.Empty(monitor.Latest.AppPeaks);
        FakeMeter first;
        lock (meters)
        {
            first = Assert.Single(meters);
        }

        await WaitForAsync(() => Volatile.Read(ref first.DisposeCount) == 1);
        var readsWhileStopped = Volatile.Read(ref first.ReadCount);
        await Task.Delay(60);
        Assert.Equal(readsWhileStopped, Volatile.Read(ref first.ReadCount));
        Assert.Equal(first.ReadThreadId, first.DisposeThreadId);

        monitor.Start();
        await WaitForAsync(() => monitor.Latest.AppPeaks.ContainsKey("exe:music"));
        lock (meters)
        {
            Assert.Equal(2, meters.Count);
        }
    }

    [Fact]
    public async Task ReopenDiscardsReadThatWasInFlightBeforeHide()
    {
        using var enteredOldRead = new ManualResetEventSlim();
        using var releaseOldRead = new ManualResetEventSlim();
        using var enteredNewRead = new ManualResetEventSlim();
        using var releaseNewRead = new ManualResetEventSlim();
        var created = 0;
        using var monitor = new AudioActivityMonitor(() =>
        {
            var generation = Interlocked.Increment(ref created);
            return new FakeMeter(() =>
            {
                if (generation == 1)
                {
                    enteredOldRead.Set();
                    releaseOldRead.Wait(TimeSpan.FromSeconds(3));
                    return Snapshot(1f);
                }

                enteredNewRead.Set();
                releaseNewRead.Wait(TimeSpan.FromSeconds(3));
                return Snapshot(0.2f);
            });
        }, TimeSpan.FromMilliseconds(5));

        try
        {
            monitor.Start();
            await WaitForAsync(() => enteredOldRead.IsSet);
            monitor.Stop();
            monitor.Start();
            releaseOldRead.Set();
            await WaitForAsync(() => enteredNewRead.IsSet);
            Assert.Empty(monitor.Latest.AppPeaks);

            releaseNewRead.Set();
            await WaitForAsync(() => monitor.Latest.AppPeaks.ContainsKey("exe:music"));
            Assert.Equal(0.2f, monitor.Latest.AppPeaks["exe:music"]);
        }
        finally
        {
            releaseOldRead.Set();
            releaseNewRead.Set();
        }
    }

    [Fact]
    public async Task ReadFailureClearsStaleActivityAndRecreatesMeter()
    {
        var reads = 0;
        var created = 0;
        using var recover = new ManualResetEventSlim();
        using var monitor = new AudioActivityMonitor(() =>
        {
            var generation = Interlocked.Increment(ref created);
            return new FakeMeter(() =>
            {
                if (generation == 1)
                {
                    if (Interlocked.Increment(ref reads) > 1)
                    {
                        throw new InvalidOperationException("Device disconnected");
                    }

                    return Snapshot(0.7f);
                }

                recover.Wait(TimeSpan.FromSeconds(3));
                return Snapshot(0.3f);
            });
        }, TimeSpan.FromMilliseconds(15));

        try
        {
            monitor.Start();
            await WaitForAsync(() => Volatile.Read(ref created) >= 2);
            Assert.Empty(monitor.Latest.AppPeaks);
            recover.Set();
            await WaitForAsync(() => monitor.Latest.AppPeaks.ContainsKey("exe:music"));
            Assert.Equal(0.3f, monitor.Latest.AppPeaks["exe:music"]);
        }
        finally
        {
            recover.Set();
        }
    }

    [Fact]
    public async Task ReadFailureAndLiveSignalAreReportedToDiagnostics()
    {
        var diagnostics = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var reads = 0;
        using var monitor = new AudioActivityMonitor(
            () => new FakeMeter(() =>
            {
                if (Interlocked.Increment(ref reads) == 1)
                {
                    throw new InvalidOperationException("Device disconnected");
                }

                return Snapshot(0.7f);
            }),
            TimeSpan.FromMilliseconds(5),
            (category, _) => diagnostics.Enqueue(category));

        monitor.Start();

        await WaitForAsync(() => diagnostics.Contains("audio-activity-read-failed"));
        await WaitForAsync(() => diagnostics.Contains("audio-activity-signal"));
        Assert.Contains("audio-activity-first-read", diagnostics);
    }

    private static AudioLevelSnapshot Snapshot(float peak) => new(
        new Dictionary<string, float> { ["endpoint:speakers"] = peak },
        new Dictionary<string, float> { ["exe:music"] = peak });

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(3);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < timeout, "The audio worker did not reach the expected state.");
            await Task.Delay(5);
        }
    }

    private sealed class FakeMeter(Func<AudioLevelSnapshot> read) : IAudioLevelMeter
    {
        public int ReadCount;
        public int DisposeCount;
        public int ReadThreadId;
        public int DisposeThreadId;

        public AudioLevelSnapshot Read()
        {
            ReadThreadId = Environment.CurrentManagedThreadId;
            Interlocked.Increment(ref ReadCount);
            return read();
        }

        public void Reset()
        {
        }

        public void Dispose()
        {
            DisposeThreadId = Environment.CurrentManagedThreadId;
            Interlocked.Increment(ref DisposeCount);
        }
    }
}
