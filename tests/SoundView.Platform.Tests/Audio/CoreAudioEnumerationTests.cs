using SoundView.Core.Models;
using SoundView.Platform.Audio;

namespace SoundView.Platform.Tests.Audio;

public sealed class CoreAudioEnumerationTests
{
    [Fact]
    public async Task GetOutputDevicesMapsActiveEndpointsAndDefaultDevice()
    {
        var router = new CoreAudioRouter(new FakeCoreAudioInterop
        {
            DefaultOutputDeviceId = "endpoint:default",
            Endpoints =
            [
                new CoreAudioEndpointSnapshot("endpoint:default", "扬声器 Realtek", true),
                new CoreAudioEndpointSnapshot("endpoint:headphones", "耳机 Sony", true)
            ]
        });

        var devices = await router.GetOutputDevicesAsync(CancellationToken.None);

        Assert.Equal(2, devices.Count);
        Assert.True(devices.Single(device => device.Id == "endpoint:default").IsSystemDefault);
        Assert.False(devices.Single(device => device.Id == "endpoint:headphones").IsSystemDefault);
    }

    [Fact]
    public async Task GetOutputDeviceDisplayNameReadsFriendlyNameForSavedEndpoint()
    {
        var router = new CoreAudioRouter(new FakeCoreAudioInterop
        {
            Endpoints =
            [
                new CoreAudioEndpointSnapshot(
                    "endpoint:disconnected",
                    "显示器音箱 (NVIDIA High Definition Audio)",
                    false)
            ]
        });

        var displayName = await router.GetOutputDeviceDisplayNameAsync(
            "endpoint:disconnected",
            CancellationToken.None);

        Assert.Equal("显示器音箱 (NVIDIA High Definition Audio)", displayName);
    }

    [Fact]
    public async Task GetSessionsMapsProcessBackedAudioSessions()
    {
        var router = new CoreAudioRouter(new FakeCoreAudioInterop
        {
            Sessions =
            [
                new CoreAudioSessionSnapshot(
                    "session:spotify",
                    42,
                    "Spotify.exe",
                    "endpoint:headphones",
                    0.65f,
                    false,
                    false)
            ]
        });

        var sessions = await router.GetSessionsAsync(CancellationToken.None);

        var session = Assert.Single(sessions);
        Assert.Equal("Spotify", session.App.DisplayName);
        Assert.Equal(@"spotify.exe", session.App.ExecutablePath, ignoreCase: true);
        Assert.Equal("endpoint:headphones", session.OutputDeviceId);
        Assert.Equal(0.65f, session.Volume);
    }

    [Fact]
    public async Task GetSessionsUsesChineseDisplayNameAndFullExecutablePath()
    {
        var router = new CoreAudioRouter(new FakeCoreAudioInterop
        {
            Sessions =
            [
                new CoreAudioSessionSnapshot(
                    "session:weixin",
                    42,
                    "Weixin.exe",
                    "endpoint:headphones",
                    0.65f,
                    false,
                    false,
                    @"D:\WX\Weixin\Weixin.exe")
            ]
        });

        var session = Assert.Single(await router.GetSessionsAsync(CancellationToken.None));

        Assert.Equal("微信", session.App.DisplayName);
        Assert.Equal(@"D:\WX\Weixin\Weixin.exe", session.App.ExecutablePath);
    }

    [Fact]
    public async Task GetSessionsReturnsEmptyWhenNoAudioSessionExists()
    {
        var router = new CoreAudioRouter(new FakeCoreAudioInterop());

        var sessions = await router.GetSessionsAsync(CancellationToken.None);

        Assert.NotNull(sessions);
        Assert.Empty(sessions);
    }

    [Fact]
    public async Task GetSessionMatchesConfiguredApplicationByExecutablePath()
    {
        var router = new CoreAudioRouter(new FakeCoreAudioInterop
        {
            Sessions =
            [
                new CoreAudioSessionSnapshot(
                    "session:spotify",
                    42,
                    "Spotify.exe",
                    "endpoint:headphones",
                    0.65f,
                    false,
                    false)
            ]
        });
        var app = new AppIdentity("exe:spotify", "Spotify", @"C:\Apps\Spotify.exe", null);

        var session = await router.GetSessionAsync(app, CancellationToken.None);

        Assert.NotNull(session);
        Assert.Equal("endpoint:headphones", session.OutputDeviceId);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void SessionCacheNeverUsesRoutingOnlyValuesForVisibleVolumeControls(
        bool requestIncludesVolumeDetails,
        bool cacheIncludesVolumeDetails,
        bool expected)
    {
        Assert.Equal(
            expected,
            WindowsCoreAudioInterop.CanUseSessionCache(
                requestIncludesVolumeDetails,
                cacheIncludesVolumeDetails));
    }

    private sealed class FakeCoreAudioInterop : ICoreAudioInterop
    {
        public string? DefaultOutputDeviceId { get; init; }

        public IReadOnlyList<CoreAudioEndpointSnapshot> Endpoints { get; init; } = [];

        public IReadOnlyList<CoreAudioSessionSnapshot> Sessions { get; init; } = [];

        public IReadOnlyList<CoreAudioEndpointSnapshot> GetOutputEndpoints() => Endpoints;

        public string? GetOutputEndpointDisplayName(string deviceId) =>
            Endpoints.FirstOrDefault(endpoint =>
                string.Equals(endpoint.Id, deviceId, StringComparison.OrdinalIgnoreCase))?.DisplayName;

        public string? GetDefaultOutputDeviceId() => DefaultOutputDeviceId;

        public IReadOnlyList<CoreAudioSessionSnapshot> GetSessions(bool includeVolumeDetails = true) => Sessions;

        public float GetOutputDeviceVolume(string deviceId) => 1f;

        public bool GetOutputDeviceMuted(string deviceId) => false;

        public void SetSessionVolume(string sessionId, float value)
        {
        }

        public void SetSessionMuted(string sessionId, bool value)
        {
        }

        public void SetOutputDeviceVolume(string deviceId, float value)
        {
        }

        public void SetOutputDeviceMuted(string deviceId, bool value)
        {
        }

        public void SetDefaultOutputEndpoint(string deviceId)
        {
        }

        public void SetAppOutputDevice(uint processId, string? deviceId)
        {
        }
    }
}
