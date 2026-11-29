using System.Runtime.InteropServices;
using SoundView.Platform.Audio;

namespace SoundView.Platform.Tests.Audio;

public sealed class WindowsAudioLevelMeterTests
{
    [Fact]
    public void AggregatesAllSessionsAcrossDevicesWithoutAddingTheirPeaks()
    {
        var source = new FakeSource();
        source.Devices["speakers"] = new FakeDevice(0.7f,
            new FakeSession("browser-1", "exe:chrome", 0.2f),
            new FakeSession("browser-2", "exe:chrome", 0.7f),
            new FakeSession("player", "exe:player", 0.4f));
        source.Devices["headphones"] = new FakeDevice(0.9f,
            new FakeSession("browser-3", "exe:chrome", 0.9f));
        using var meter = new WindowsAudioLevelMeter(() => source, () => 0);

        var snapshot = meter.Read();

        Assert.Equal(0.7f, snapshot.DevicePeaks["speakers"]);
        Assert.Equal(0.9f, snapshot.DevicePeaks["headphones"]);
        Assert.Equal(0.9f, snapshot.AppPeaks["exe:chrome"]);
        Assert.Equal(0.4f, snapshot.AppPeaks["exe:player"]);
    }

    [Fact]
    public void PollsLivePeaksWithoutReenumeratingCatalogEveryFrame()
    {
        long clock = 0;
        var session = new FakeSession("session", "exe:player", 0.2f);
        var device = new FakeDevice(0.3f, session);
        var source = new FakeSource();
        source.Devices["speakers"] = device;
        using var meter = new WindowsAudioLevelMeter(() => source, () => clock);
        Assert.Equal(0.2f, meter.Read().AppPeaks["exe:player"]);

        session.Peak = 0.8f;
        clock = 33;
        Assert.Equal(0.8f, meter.Read().AppPeaks["exe:player"]);
        Assert.Equal(1, source.Enumerations);
        Assert.Equal(1, device.SessionEnumerations);

        var newcomer = new FakeSession("new", "exe:new", 0.6f);
        device.Sessions = [new FakeSession("session", "exe:player", 0.1f), newcomer];
        clock = 1000;
        var next = meter.Read();
        Assert.Equal(0.8f, next.AppPeaks["exe:player"]);
        Assert.Equal(0.6f, next.AppPeaks["exe:new"]);
        Assert.True(device.Sessions[0].Disposed); // Duplicate acquisition released.
        Assert.False(session.Disposed); // The original meter handle was reused.
        Assert.Equal(2, source.Enumerations);
    }

    [Fact]
    public void SilentDeviceSuppressesItsAppsButNotAnotherDevicesSameApp()
    {
        var first = new FakeDevice(0.9f, new FakeSession("one", "exe:player", 0.9f)) { IsSilent = true };
        var second = new FakeDevice(0.3f, new FakeSession("two", "exe:player", 0.3f));
        var source = new FakeSource();
        source.Devices["muted"] = first;
        source.Devices["audible"] = second;
        using var meter = new WindowsAudioLevelMeter(() => source, () => 0);

        var snapshot = meter.Read();

        Assert.Equal(0f, snapshot.DevicePeaks["muted"]);
        Assert.Equal(0.3f, snapshot.AppPeaks["exe:player"]);
        second.IsSilent = true;
        Assert.Equal(0f, meter.Read().AppPeaks["exe:player"]);
    }

    [Fact]
    public void FailedSessionIsReleasedAndOthersContinueUntilItCanBeRediscovered()
    {
        long clock = 0;
        var failed = new FakeSession("failed", "exe:failed", 0.9f) { Failure = new COMException() };
        var good = new FakeSession("good", "exe:good", 0.6f);
        var device = new FakeDevice(0.6f, failed, good);
        var source = new FakeSource();
        source.Devices["speakers"] = device;
        using var meter = new WindowsAudioLevelMeter(() => source, () => clock);

        var first = meter.Read();
        Assert.False(first.AppPeaks.ContainsKey("exe:failed"));
        Assert.Equal(0.6f, first.AppPeaks["exe:good"]);
        Assert.True(failed.Disposed);

        device.Sessions = [new FakeSession("recovered", "exe:failed", 0.5f), new FakeSession("good", "exe:good", 0.1f)];
        clock = 1000;
        Assert.Equal(0.5f, meter.Read().AppPeaks["exe:failed"]);
    }

    [Fact]
    public void FailedDeviceIsReleasedAndDoesNotHideOtherDevices()
    {
        var failedSession = new FakeSession("failed", "exe:failed", 0.9f);
        var failedDevice = new FakeDevice(0.9f, failedSession) { Failure = new COMException() };
        var source = new FakeSource();
        source.Devices["failed"] = failedDevice;
        source.Devices["healthy"] = new FakeDevice(0.4f, new FakeSession("good", "exe:good", 0.4f));
        using var meter = new WindowsAudioLevelMeter(() => source, () => 0);

        var snapshot = meter.Read();

        Assert.Single(snapshot.DevicePeaks);
        Assert.Equal(0.4f, snapshot.AppPeaks["exe:good"]);
        Assert.True(failedDevice.Disposed);
        Assert.True(failedSession.Disposed);
    }

    [Fact]
    public void AudioServiceFailureReleasesOldSourceAndReconnects()
    {
        long clock = 0;
        var first = new FakeSource();
        var oldSession = new FakeSession("old", "exe:old", 0.2f);
        var oldDevice = new FakeDevice(0.2f, oldSession);
        first.Devices["old"] = oldDevice;
        var second = new FakeSource();
        second.Devices["new"] = new FakeDevice(0.7f, new FakeSession("new", "exe:new", 0.7f));
        var sources = new Queue<FakeSource>([first, second]);
        using var meter = new WindowsAudioLevelMeter(() => sources.Dequeue(), () => clock);
        meter.Read();
        first.Failure = new COMException();
        clock = 1000;

        Assert.Empty(meter.Read().AppPeaks);
        Assert.True(first.Disposed);
        Assert.True(oldDevice.Disposed);
        Assert.True(oldSession.Disposed);
        clock = 2000;
        Assert.Equal(0.7f, meter.Read().AppPeaks["exe:new"]);
    }

    [Fact]
    public void ResetReleasesHandlesAndReopensImmediatelyEvenBeforeCatalogInterval()
    {
        var first = new FakeSource();
        var session = new FakeSession("session", "exe:player", 0.5f);
        var device = new FakeDevice(0.5f, session);
        first.Devices["speakers"] = device;
        var second = new FakeSource();
        var sources = new Queue<FakeSource>([first, second]);
        using var meter = new WindowsAudioLevelMeter(() => sources.Dequeue(), () => 0);
        meter.Read();

        meter.Reset();

        Assert.True(first.Disposed);
        Assert.True(device.Disposed);
        Assert.True(session.Disposed);
        Assert.Empty(meter.Read().DevicePeaks);
        Assert.Equal(1, second.Enumerations);
        meter.Dispose();
        Assert.True(second.Disposed);
        Assert.Throws<ObjectDisposedException>(() => meter.Read());
    }

    [Fact]
    public void DeviceChangeReleasesOldSessionsAndDiscoversNewEndpoint()
    {
        long clock = 0;
        var oldSession = new FakeSession("old", "exe:player", 0.2f);
        var oldDevice = new FakeDevice(0.2f, oldSession);
        var source = new FakeSource();
        source.Devices["old-output"] = oldDevice;
        using var meter = new WindowsAudioLevelMeter(() => source, () => clock);
        meter.Read();

        source.Devices.Clear();
        source.Devices["new-output"] = new FakeDevice(0.8f, new FakeSession("new", "exe:player", 0.8f));
        clock = 1000;
        var snapshot = meter.Read();

        Assert.False(snapshot.DevicePeaks.ContainsKey("old-output"));
        Assert.Equal(0.8f, snapshot.DevicePeaks["new-output"]);
        Assert.Equal(0.8f, snapshot.AppPeaks["exe:player"]);
        Assert.True(oldDevice.Disposed);
        Assert.True(oldSession.Disposed);
    }

    [Theory]
    [InlineData("Chrome", "exe:chrome")]
    [InlineData("Player.exe", "exe:player")]
    [InlineData("AudioRoute.App", "exe:audioroute.app")]
    public void AppIdMatchesCurrentRouterExecutableNaming(string name, string expected)
    {
        Assert.Equal(expected, WindowsAudioLevelMeter.GetAppId(name));
    }

    [Fact]
    public void SanitizesInvalidNativePeakValues()
    {
        Assert.Equal(0f, WindowsAudioLevelMeter.NormalizePeak(float.NaN));
        Assert.Equal(0f, WindowsAudioLevelMeter.NormalizePeak(float.PositiveInfinity));
        Assert.Equal(0f, WindowsAudioLevelMeter.NormalizePeak(-0.3f));
        Assert.Equal(1f, WindowsAudioLevelMeter.NormalizePeak(1.5f));
    }

    private sealed class FakeSource : IAudioLevelSource
    {
        public Dictionary<string, FakeDevice> Devices { get; } = new(StringComparer.Ordinal);
        public int Enumerations { get; private set; }
        public bool Disposed { get; private set; }
        public Exception? Failure { get; set; }

        public IReadOnlyList<string> GetDeviceIds()
        {
            Enumerations++;
            if (Failure is not null) throw Failure;
            return Devices.Keys.ToArray();
        }

        public IAudioLevelDevice OpenDevice(string deviceId) => Devices[deviceId];
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeDevice(float peak, params FakeSession[] sessions) : IAudioLevelDevice
    {
        public bool IsSilent { get; set; }
        public FakeSession[] Sessions { get; set; } = sessions;
        public int SessionEnumerations { get; private set; }
        public bool Disposed { get; private set; }
        public Exception? Failure { get; set; }

        public AudioDeviceLevel Read()
        {
            if (Failure is not null) throw Failure;
            return new(peak, IsSilent);
        }

        public IReadOnlyList<IAudioLevelSession> OpenSessions()
        {
            SessionEnumerations++;
            return Sessions;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeSession(string instanceId, string appId, float peak) : IAudioLevelSession
    {
        public string InstanceId { get; } = instanceId;
        public string AppId { get; } = appId;
        public float Peak { get; set; } = peak;
        public Exception? Failure { get; set; }
        public bool Disposed { get; private set; }

        public float ReadPeak()
        {
            if (Failure is not null) throw Failure;
            return Peak;
        }

        public void Dispose() => Disposed = true;
    }
}
