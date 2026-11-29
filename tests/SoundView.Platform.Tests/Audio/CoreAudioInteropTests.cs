using SoundView.Platform.Audio;

namespace SoundView.Platform.Tests.Audio;

public sealed class CoreAudioInteropTests
{
    [Theory]
    [InlineData("Spotify.exe", "spotify", true)]
    [InlineData("SPOTIFY.EXE", "Spotify", true)]
    [InlineData("Discord.exe", "spotify", false)]
    public void ProcessIdentityMatchesExecutableNameCaseInsensitively(
        string executableName,
        string processName,
        bool expected)
    {
        Assert.Equal(expected, CoreAudioInterop.ProcessMatches(executableName, processName));
    }

    [Theory]
    [InlineData(-0.5f, 0f)]
    [InlineData(0.35f, 0.35f)]
    [InlineData(1.5f, 1f)]
    public void VolumeIsClampedToAudioScalarRange(float value, float expected)
    {
        Assert.Equal(expected, CoreAudioInterop.ClampVolume(value));
    }
}
