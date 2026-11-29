using SoundView.Core.Models;
using SoundView.Platform.Audio;

namespace SoundView.Platform.Tests.Audio;

public sealed class CoreAudioControlTests
{
    private static readonly AppIdentity App =
        new("exe:spotify", "Spotify", @"C:\Apps\Spotify.exe", null);

    [Fact]
    public async Task SetAppVolumeClampsValuesBeforeCallingCoreAudio()
    {
        var interop = new RecordingCoreAudioInterop();
        var router = new CoreAudioRouter(interop);

        await router.SetAppVolumeAsync(App, 1.5f, CancellationToken.None);

        Assert.Equal(1f, interop.LastVolume);
    }

    [Fact]
    public async Task SetOutputDeviceVolumeClampsValuesBeforeCallingCoreAudio()
    {
        var interop = new RecordingCoreAudioInterop();
        var router = new CoreAudioRouter(interop);

        await router.SetOutputDeviceVolumeAsync("endpoint:default", 1.5f, CancellationToken.None);

        Assert.Equal(1f, interop.LastDeviceVolume);
        Assert.Equal("endpoint:default", interop.LastDeviceId);
    }

    [Fact]
    public async Task GetOutputDeviceVolumeReadsMatchingEndpointVolume()
    {
        var interop = new RecordingCoreAudioInterop
        {
            DeviceVolumes = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
            {
                ["endpoint:default"] = 0.65f
            }
        };
        var router = new CoreAudioRouter(interop);

        var volume = await router.GetOutputDeviceVolumeAsync("endpoint:default", CancellationToken.None);

        Assert.Equal(0.65f, volume);
    }

    [Fact]
    public async Task SetOutputDeviceMutedForwardsStateToMatchingEndpoint()
    {
        var interop = new RecordingCoreAudioInterop();
        var router = new CoreAudioRouter(interop);

        await router.SetOutputDeviceMutedAsync("endpoint:default", true, CancellationToken.None);

        Assert.True(interop.LastDeviceMuted);
        Assert.Equal("endpoint:default", interop.LastDeviceId);
    }

    [Fact]
    public async Task SetDefaultOutputDeviceForwardsEndpointAfterValidation()
    {
        var interop = new RecordingCoreAudioInterop();
        var router = new CoreAudioRouter(interop);

        await router.SetDefaultOutputDeviceAsync("endpoint:default", CancellationToken.None);

        Assert.Equal("endpoint:default", interop.LastDefaultEndpoint);
    }

    [Fact]
    public async Task SetDefaultOutputDeviceRejectsUnknownEndpoint()
    {
        var interop = new RecordingCoreAudioInterop();
        var router = new CoreAudioRouter(interop);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => router.SetDefaultOutputDeviceAsync("endpoint:missing", CancellationToken.None));

        Assert.Null(interop.LastDefaultEndpoint);
    }

    [Fact]
    public async Task SetAppMutedForwardsStateToMatchingSession()
    {
        var interop = new RecordingCoreAudioInterop();
        var router = new CoreAudioRouter(interop);

        await router.SetAppMutedAsync(App, true, CancellationToken.None);

        Assert.True(interop.LastMuted);
        Assert.Equal("session:spotify", interop.LastSessionId);
    }

    [Fact]
    public async Task SetAppVolumeWithoutMatchingSessionReturnsRecoverableError()
    {
        var router = new CoreAudioRouter(new RecordingCoreAudioInterop { Sessions = [] });
        var unknownApp = new AppIdentity("exe:unknown", "Unknown", @"C:\Apps\Unknown.exe", null);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => router.SetAppVolumeAsync(unknownApp, 0.5f, CancellationToken.None));

        Assert.Contains("session", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SetAppOutputDeviceRoutesEveryDistinctMatchingProcess()
    {
        var interop = new RecordingCoreAudioInterop
        {
            Endpoints = [new CoreAudioEndpointSnapshot("endpoint:headphones", "Headphones", true)],
            Sessions =
            [
                CreateSession("session:spotify:1", 42, "Spotify.exe"),
                CreateSession("session:spotify:2", 42, "Spotify.exe"),
                CreateSession("session:spotify:3", 84, "Spotify.exe"),
                CreateSession("session:browser", 99, "Browser.exe"),
            ],
        };
        var router = new CoreAudioRouter(interop);

        await router.SetAppOutputDeviceAsync(App, "endpoint:headphones", CancellationToken.None);

        Assert.Equal(
            [(42u, "endpoint:headphones"), (84u, "endpoint:headphones")],
            interop.OutputRoutes);
    }

    [Fact]
    public async Task SetAppOutputDeviceRejectsUnknownEndpoint()
    {
        var interop = new RecordingCoreAudioInterop();
        var router = new CoreAudioRouter(interop);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => router.SetAppOutputDeviceAsync(App, "endpoint:missing", CancellationToken.None));

        Assert.Contains("device", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(interop.OutputRoutes);
    }

    [Fact]
    public async Task SetAppOutputDeviceWithoutMatchingSessionReturnsRecoverableError()
    {
        var interop = new RecordingCoreAudioInterop
        {
            Endpoints = [new CoreAudioEndpointSnapshot("endpoint:headphones", "Headphones", true)],
            Sessions = [],
        };
        var router = new CoreAudioRouter(interop);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => router.SetAppOutputDeviceAsync(App, "endpoint:headphones", CancellationToken.None));

        Assert.Contains("session", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(interop.OutputRoutes);
    }

    [Fact]
    public async Task SetAppOutputDeviceWithNullEndpointClearsAppOverride()
    {
        var interop = new RecordingCoreAudioInterop();
        var router = new CoreAudioRouter(interop);

        await router.SetAppOutputDeviceAsync(App, null, CancellationToken.None);

        Assert.Equal([(42u, (string?)null)], interop.OutputRoutes);
    }

    private static CoreAudioSessionSnapshot CreateSession(string sessionId, uint processId, string processName)
    {
        return new CoreAudioSessionSnapshot(
            sessionId,
            processId,
            processName,
            "endpoint:default",
            0.5f,
            false,
            false);
    }

    private sealed class RecordingCoreAudioInterop : ICoreAudioInterop
    {
        public string? LastSessionId { get; private set; }

        public float LastVolume { get; private set; }

        public bool LastMuted { get; private set; }

        public float LastDeviceVolume { get; private set; }

        public string? LastDeviceId { get; private set; }

        public bool LastDeviceMuted { get; private set; }

        public string? LastDefaultEndpoint { get; private set; }

        public List<(uint ProcessId, string? DeviceId)> OutputRoutes { get; } = [];

        public string? DefaultOutputDeviceId { get; init; }

        public IReadOnlyList<CoreAudioEndpointSnapshot> Endpoints { get; init; } =
        [new CoreAudioEndpointSnapshot("endpoint:default", "扬声器 Realtek", true)];

        public IReadOnlyList<CoreAudioSessionSnapshot> Sessions { get; init; } =
        [new CoreAudioSessionSnapshot(
            "session:spotify",
            42,
            "Spotify.exe",
            "endpoint:default",
            0.5f,
            false,
            false)];

        public IReadOnlyDictionary<string, float> DeviceVolumes { get; init; } =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
            {
                ["endpoint:default"] = 0.5f
            };

        public IReadOnlyDictionary<string, bool> DeviceMutes { get; init; } =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["endpoint:default"] = false
            };

        public IReadOnlyList<CoreAudioEndpointSnapshot> GetOutputEndpoints() => Endpoints;

        public string? GetOutputEndpointDisplayName(string deviceId) =>
            Endpoints.FirstOrDefault(endpoint =>
                string.Equals(endpoint.Id, deviceId, StringComparison.OrdinalIgnoreCase))?.DisplayName;

        public string? GetDefaultOutputDeviceId() => DefaultOutputDeviceId;

        public IReadOnlyList<CoreAudioSessionSnapshot> GetSessions(bool includeVolumeDetails = true) => Sessions;

        public float GetOutputDeviceVolume(string deviceId)
        {
            LastDeviceId = deviceId;
            return DeviceVolumes[deviceId];
        }

        public bool GetOutputDeviceMuted(string deviceId)
        {
            LastDeviceId = deviceId;
            return DeviceMutes[deviceId];
        }

        public void SetSessionVolume(string sessionId, float value)
        {
            LastSessionId = sessionId;
            LastVolume = value;
        }

        public void SetSessionMuted(string sessionId, bool value)
        {
            LastSessionId = sessionId;
            LastMuted = value;
        }

        public void SetOutputDeviceVolume(string deviceId, float value)
        {
            LastDeviceId = deviceId;
            LastDeviceVolume = value;
        }

        public void SetOutputDeviceMuted(string deviceId, bool value)
        {
            LastDeviceId = deviceId;
            LastDeviceMuted = value;
        }

        public void SetDefaultOutputEndpoint(string deviceId)
        {
            LastDefaultEndpoint = deviceId;
        }

        public void SetAppOutputDevice(uint processId, string? deviceId)
        {
            OutputRoutes.Add((processId, deviceId));
        }
    }
}
