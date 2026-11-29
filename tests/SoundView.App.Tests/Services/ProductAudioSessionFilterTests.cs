using SoundView.App.Services;
using SoundView.Core.Models;
using SoundView.Platform.Audio;
namespace SoundView.App.Tests.Services;
public sealed class ProductAudioSessionFilterTests
{
    [Theory]
    [InlineData(@"C:\Apps\SoundView\AF Media\SoundView.exe")]
    public void CurrentProductExecutablesAreRecognizedAsOwned(string candidatePath) =>
        Assert.True(ProductAudioSessionFilter.IsOwnedExecutablePath(candidatePath, @"C:\Apps\SoundView", @"C:\Apps\SoundView\SoundView.exe"));
    [Theory]
    [InlineData(@"C:\Apps\SoundView\MediaBar\AudioRoute.App.exe")]
    public void OtherOrOldExecutablePathsRemainUnowned(string? candidatePath) =>
        Assert.False(ProductAudioSessionFilter.IsOwnedExecutablePath(candidatePath, @"C:\Apps\SoundView", @"C:\Apps\SoundView\SoundView.exe"));
    [Fact]
    public void RuntimeFilterRemovesCurrentHostButKeepsOtherApplications()
    {
        var own = new AudioSessionInfo(new AppIdentity("exe:testhost", "SoundView", Environment.ProcessPath, null), "endpoint:default", 1f, false);
        var music = new AudioSessionInfo(new AppIdentity("exe:music", "Music", @"C:\Apps\Music\Music.exe", null), "endpoint:default", .5f, false);
        Assert.Equal([music], ProductAudioSessionFilter.RemoveOwnedSessions([own, music]));
    }
}
