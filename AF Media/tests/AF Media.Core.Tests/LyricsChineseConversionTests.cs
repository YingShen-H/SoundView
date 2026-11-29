using Lyricify.Lyrics.Helpers.General;
using Lyricify.Lyrics.Parsers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LyricsChineseConversionTests
{
    [TestMethod]
    public void LyricsAssemblyDoesNotRequireUnverifiedChineseConverterBinary()
    {
        var dependencies = typeof(ChineseHelper).Assembly.GetReferencedAssemblies();
        Assert.IsFalse(dependencies.Any(reference => reference.Name == "ChineseConverter"),
            "The distributed lyrics assembly must use Windows conversion without the CHTCHSConv binary.");
    }

    [TestMethod]
    [DataRow("音乐让我们流下眼泪", "音樂讓我們流下眼淚")]
    [DataRow("音乐 🎵 ABC 123\r\n爱", "音樂 🎵 ABC 123\r\n愛")]
    [DataRow("爱\0音乐", "愛\0音樂")]
    [DataRow("", "")]
    [DataRow(null, "")]
    public void SimplifiedLyricsConvertWithoutLosingOtherCharacters(string? text, string expected)
    {
        Assert.AreEqual(expected, ChineseHelper.S2T(text!));
    }

    [TestMethod]
    [DataRow("音樂讓我們流下眼淚", "音乐让我们流下眼泪")]
    [DataRow("音樂 🎵 ABC 123\r\n愛", "音乐 🎵 ABC 123\r\n爱")]
    [DataRow("愛\0音樂", "爱\0音乐")]
    [DataRow("", "")]
    [DataRow(null, "")]
    public void TraditionalLyricsConvertWithoutLosingOtherCharacters(string? text, string expected)
    {
        Assert.AreEqual(expected, ChineseHelper.T2S(text!));
    }

    [TestMethod]
    public void SearchHelpersKeepReferenceAndForcedConversionBehavior()
    {
        var text = "音乐与爱";
        ChineseHelper.S2T(ref text);
        Assert.AreEqual("音樂與愛", text);
        ChineseHelper.T2S(ref text);
        Assert.AreEqual("音乐与爱", text);
        Assert.AreEqual("音樂與愛", "音乐与爱".ToTC(force: true));
        Assert.AreEqual("音乐与爱", "音樂與愛".ToSC(force: true));
    }

    [TestMethod]
    public void LongLyricsDoNotTruncateOrShareNativeBuffers()
    {
        var input = string.Concat(Enumerable.Repeat("音乐 🎵\0爱\n", 10000));
        var expected = string.Concat(Enumerable.Repeat("音樂 🎵\0愛\n", 10000));
        Parallel.For(0, 8, _ => Assert.AreEqual(expected, ChineseHelper.S2T(input)));
    }

    [TestMethod]
    public void LyricsParsingAndCrossScriptSongMatchingRemainAvailable()
    {
        var lyrics = LrcParser.Parse("[00:01.00]音乐与爱\n[00:02.50]音樂與愛\n");
        Assert.IsNotNull(lyrics.Lines);
        Assert.AreEqual(2, lyrics.Lines.Count);
        Assert.AreEqual(1000, lyrics.Lines[0].StartTime);
        Assert.AreEqual("音乐与爱", lyrics.Lines[0].Text);
        Assert.AreEqual(2500, lyrics.Lines[1].StartTime);
        Assert.AreEqual("音樂與愛", lyrics.Lines[1].Text);
        Assert.AreEqual(CompareHelper.NameMatchType.Perfect, CompareHelper.CompareName("音乐与爱", "音樂與愛"));
    }
}
