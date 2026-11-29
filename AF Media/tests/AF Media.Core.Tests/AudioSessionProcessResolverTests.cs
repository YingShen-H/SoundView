using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class AudioSessionProcessResolverTests
{
    [TestMethod]
    public void ResolvePrefersActiveSessionForSelectedMediaSource()
    {
        var candidates = new[]
        {
            new AudioSessionProcessCandidate(101, "Spotify", "", IsActive: false),
            new AudioSessionProcessCandidate(202, "Spotify", "", IsActive: true),
            new AudioSessionProcessCandidate(303, "Chrome", "", IsActive: true)
        };

        var result = AudioSessionProcessResolver.Resolve(
            candidates,
            sourceId: "Spotify.exe",
            sourceName: "Spotify",
            unknownSourceName: "Unknown");

        Assert.AreEqual((uint)202, result);
    }

    [TestMethod]
    public void ResolvePrefersSourceIdMatchOverAnActiveDisplayNameMatch()
    {
        var candidates = new[]
        {
            new AudioSessionProcessCandidate(101, "Spotify", "", IsActive: false),
            new AudioSessionProcessCandidate(303, "Chrome", "Spotify", IsActive: true)
        };

        var result = AudioSessionProcessResolver.Resolve(
            candidates,
            sourceId: "Spotify.exe",
            sourceName: "Spotify",
            unknownSourceName: "Unknown");

        Assert.AreEqual((uint)101, result);
    }

    [TestMethod]
    public void ResolveFallsBackToSelectedMediaDisplayName()
    {
        var candidates = new[]
        {
            new AudioSessionProcessCandidate(202, "QQMusic", "QQ Music Player", IsActive: true),
            new AudioSessionProcessCandidate(303, "Chrome", "Browser", IsActive: true)
        };

        var result = AudioSessionProcessResolver.Resolve(
            candidates,
            sourceId: "com.vendor.music",
            sourceName: "QQ Music Player",
            unknownSourceName: "Unknown");

        Assert.AreEqual((uint)202, result);
    }

    [TestMethod]
    public void ResolveReturnsNoProcessWhenSelectedSourceHasNoMatchingAudioSession()
    {
        var candidates = new[]
        {
            new AudioSessionProcessCandidate(303, "Chrome", "Browser", IsActive: true)
        };

        var result = AudioSessionProcessResolver.Resolve(
            candidates,
            sourceId: "Spotify",
            sourceName: "Spotify",
            unknownSourceName: "Unknown");

        Assert.IsNull(result);
    }

    [TestMethod]
    public void ResolveReturnsNoProcessWhenBestMatchIsAmbiguousAcrossActiveProcesses()
    {
        var candidates = new[]
        {
            new AudioSessionProcessCandidate(101, "Chrome", "", IsActive: true),
            new AudioSessionProcessCandidate(202, "Chrome", "", IsActive: true)
        };

        var result = AudioSessionProcessResolver.Resolve(
            candidates,
            sourceId: "Chrome.exe",
            sourceName: "Chrome",
            unknownSourceName: "Unknown");

        Assert.IsNull(result);
    }
}
