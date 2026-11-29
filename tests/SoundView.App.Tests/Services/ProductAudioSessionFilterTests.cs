using SoundView.App.Services;
using SoundView.Core.Models;
using SoundView.Platform.Audio;

namespace SoundView.App.Tests.Services;

public sealed class ProductAudioSessionFilterTests
{
    private const string BaseDirectory = @"C:\Apps\AutoFollow";
    private const string MainExecutable = @"C:\Apps\AutoFollow\AudioRoute.App.exe";

    [Theory]
    [InlineData(@"C:\Apps\AutoFollow\AF Media\SoundView.exe")]
    [InlineData(@"C:\Apps\AutoFollow\AF Media\AF Media.exe")]
    [InlineData(@"C:\Apps\AutoFollow\AudioRoute.App.exe")]
    [InlineData(@"C:\Apps\AutoFollow\MediaBar\AudioRoute.App.exe")]
    [InlineData(@"C:\Apps\AutoFollow\MediaBar\AFMedia.exe")]
    [InlineData(@"c:\apps\autofollow\mediabar\audioroute.app.EXE")]
    public void ProductExecutablesAreRecognizedAsOwned(string candidatePath)
    {
        Assert.True(ProductAudioSessionFilter.IsOwnedExecutablePath(
            candidatePath,
            BaseDirectory,
            MainExecutable));
    }

    [Theory]
    [InlineData(@"C:\OtherApp\AudioRoute.App.exe")]
    [InlineData(@"C:\Apps\AutoFollow\MediaBar\Music.exe")]
    [InlineData(null)]
    [InlineData("")]
    public void UnrelatedOrUnknownExecutablesRemainVisible(string? candidatePath)
    {
        Assert.False(ProductAudioSessionFilter.IsOwnedExecutablePath(
            candidatePath,
            BaseDirectory,
            MainExecutable));
    }

    [Fact]
    public void ConsolidatedRenamedHostAndManagedMediaSessionsAreFilteredByTheirOwnPaths()
    {
        const string applicationDirectory = @"C:\Apps\AUTO FOLLOW\app";
        const string processPath = @"C:\Apps\AUTO FOLLOW\SoundView.exe";
        Assert.True(ProductAudioSessionFilter.IsOwnedExecutablePath(processPath, applicationDirectory, processPath));
        Assert.True(ProductAudioSessionFilter.IsOwnedExecutablePath(
            @"C:\Apps\AUTO FOLLOW\app\AF Media\SoundView.exe", applicationDirectory, processPath));
        Assert.False(ProductAudioSessionFilter.IsOwnedExecutablePath(
            @"C:\Apps\AUTO FOLLOW-test\app\AF Media\SoundView.exe", applicationDirectory, processPath));
        Assert.True(ProductAudioSessionFilter.IsOwnedExecutablePath(
            @"C:\Apps\AUTO FOLLOW\app\AF Media\AF Media.exe", applicationDirectory, processPath));
        Assert.False(ProductAudioSessionFilter.IsOwnedExecutablePath(
            @"C:\Apps\AUTO FOLLOW-test\app\AF Media\AF Media.exe", applicationDirectory, processPath));
    }

    [Fact]
    public void RuntimeFilterRemovesCurrentHostButKeepsOtherApplications()
    {
        var ownSession = new AudioSessionInfo(
            new AppIdentity("exe:testhost", "AUTO FOLLOW", Environment.ProcessPath, null),
            "endpoint:default",
            1f,
            false);
        var musicSession = new AudioSessionInfo(
            new AppIdentity("exe:music", "Music", @"C:\Apps\Music\Music.exe", null),
            "endpoint:default",
            0.5f,
            false);

        var filtered = ProductAudioSessionFilter.RemoveOwnedSessions(
            [ownSession, musicSession]);

        Assert.Equal([musicSession], filtered);
    }
}
