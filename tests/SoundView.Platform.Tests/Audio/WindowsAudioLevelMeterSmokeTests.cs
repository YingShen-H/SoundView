using SoundView.Platform.Audio;

namespace SoundView.Platform.Tests.Audio;

public sealed class WindowsAudioLevelMeterSmokeTests
{
    [Fact]
    public async Task NativeMetersCanCoexistWithExistingRouterOnTheSameThread()
    {
        await Task.Run(async () =>
        {
            using var meter = new WindowsAudioLevelMeter();
            meter.Read();
            var router = new CoreAudioRouter();
            await router.GetOutputDevicesAsync(CancellationToken.None);
            await router.GetSessionsAsync(CancellationToken.None);
            meter.Reset();
            meter.Read();
            await router.GetSessionsAsync(CancellationToken.None);
        });
    }

    [Fact]
    public async Task NativeBackendCanOpenThisDesktopsEndpointAndSessionInterfaces()
    {
        await Task.Run(() =>
        {
            using var source = new CoreAudioLevelSource();
            foreach (var deviceId in source.GetDeviceIds())
            {
                using var device = source.OpenDevice(deviceId);
                var level = device.Read();
                Assert.InRange(level.Peak, 0f, 1f);
                var sessions = device.OpenSessions();
                try
                {
                    foreach (var session in sessions)
                    {
                        Assert.StartsWith("exe:", session.AppId);
                        Assert.False(string.IsNullOrWhiteSpace(session.InstanceId));
                        Assert.InRange(session.ReadPeak(), 0f, 1f);
                    }
                }
                finally
                {
                    foreach (var session in sessions) session.Dispose();
                }
            }
        });
    }

    [Fact]
    public async Task CanPollThenReleaseAndReopenNativeReadOnlyMetersOnThisDesktop()
    {
        await Task.Run(() =>
        {
            using var meter = new WindowsAudioLevelMeter();
            for (var index = 0; index < 10; index++)
            {
                var snapshot = meter.Read();
                Assert.All(snapshot.DevicePeaks.Values, value => Assert.InRange(value, 0f, 1f));
                Assert.All(snapshot.AppPeaks.Values, value => Assert.InRange(value, 0f, 1f));
            }

            meter.Reset();
            var reopened = meter.Read();
            Assert.All(reopened.DevicePeaks.Values, value => Assert.InRange(value, 0f, 1f));
        });
    }
}
