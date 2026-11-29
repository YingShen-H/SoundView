using AFMedia.Services;
using AFMedia.Services.Lyrics;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LyricsFeatureTests
{
    [TestMethod]
    public void LrcParserFindsCurrentAndNextLinesAroundPlaybackPosition()
    {
        var lines = LrcParser.Parse("[00:01.00]first\n[00:03.50]second\n[00:07.00]third");

        Assert.HasCount(3, lines);
        Assert.AreEqual(-1, LrcParser.FindIndex(lines, TimeSpan.FromMilliseconds(999)));
        Assert.AreEqual(0, LrcParser.FindIndex(lines, TimeSpan.FromSeconds(2)));
        Assert.AreEqual(1, LrcParser.FindIndex(lines, TimeSpan.FromSeconds(3.5)));
        Assert.AreEqual("third", lines[2].Text);
    }

    [TestMethod]
    [DataRow("Spotify.exe", "Spotify")]
    [DataRow("QQMusic.exe", "QQ音乐")]
    [DataRow("cloudmusic.exe", "网易云音乐")]
    [DataRow("Netease.CloudMusic", "Cloud Music")]
    public void SupportedMediaSourcesAreEligibleForLyrics(string sourceId, string sourceName)
    {
        Assert.IsTrue(MediaSessionService.SupportsLyricsSource(sourceId, sourceName));
    }

    [TestMethod]
    [DataRow("msedge.exe", "Microsoft Edge")]
    [DataRow("vlc.exe", "VLC")]
    [DataRow("foobar2000.exe", "foobar2000")]
    public void OtherMediaSourcesDoNotTriggerLyricsLookup(string sourceId, string sourceName)
    {
        Assert.IsFalse(MediaSessionService.SupportsLyricsSource(sourceId, sourceName));
    }
}
