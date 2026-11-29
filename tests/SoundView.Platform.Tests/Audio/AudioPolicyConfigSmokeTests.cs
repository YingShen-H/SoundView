using SoundView.Platform.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SoundView.Platform.Tests.Audio;

public sealed class AudioPolicyConfigSmokeTests
{
    [Fact]
    public void CanSetAndClearOutputOverrideForTestProcess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        {
            return;
        }

        using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using var output = new WasapiOut(endpoint, AudioClientShareMode.Shared, false, 100);
        output.Init(new SilenceProvider(WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)));
        output.Play();

        var interop = new WindowsCoreAudioInterop();
        Assert.True(SpinWait.SpinUntil(
            () => interop.GetSessions().Any(session => session.ProcessId == (uint)Environment.ProcessId),
            TimeSpan.FromSeconds(2)));

        var policy = new WindowsAudioPolicyConfig();
        var overrideSet = false;
        try
        {
            policy.SetPersistedDefaultAudioEndpoint((uint)Environment.ProcessId, endpoint.ID);
            overrideSet = true;
        }
        finally
        {
            if (overrideSet)
            {
                policy.SetPersistedDefaultAudioEndpoint((uint)Environment.ProcessId, null);
            }
        }
    }
}
