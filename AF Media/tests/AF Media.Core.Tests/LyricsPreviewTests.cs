using System.Reflection;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.Wpf.BuiltIn.Lyrics;
using AFMedia.Models;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LyricsPreviewTests
{
    [STATestMethod]
    [DataRow(false, "current", "next")]
    [DataRow(true, "next", "")]
    public void PreviewStaysOnTwoLinesWhileRuntimeAdvances(
        bool advancePlaybackPosition, string expectedCurrent, string expectedNext)
    {
        var type = typeof(SettingsWindow).Assembly.GetType(
            "AFMedia.Controls.ComponentLayoutSurface", throwOnError: true)!;
        using var surface = (IDisposable)Activator.CreateInstance(
            type, BindingFlags.Instance | BindingFlags.NonPublic, null, [null, null], null)!;
        var snapshot = new MediaSnapshot(
            true, true, true, true, true, "title", "artist", "design-preview", "preview", null,
            new LyricsResult("Preview", "[00:00.00]current\n[00:08.00]next", null), 1);
        var setSnapshot = type.GetMethod("SetMediaSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var refresh = type.GetMethod("RefreshLyricsView", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var receivedTick = type.GetField("_mediaSnapshotReceivedTick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var viewModel = new LyricsViewModel("lyrics", new LyricsSettings());
        setSnapshot.Invoke(surface, [snapshot, advancePlaybackPosition]);
        refresh.Invoke(surface, [viewModel]);
        Assert.AreEqual("current", viewModel.PrimaryText);
        Assert.AreEqual("next", viewModel.SecondaryText);
        Assert.AreEqual(advancePlaybackPosition, viewModel.ScrollEnabled,
            "Editor snapshots must freeze horizontal scrolling as well as lyric line changes.");

        // Simulate time beyond the final sample line without blocking the test thread.
        receivedTick.SetValue(surface, Environment.TickCount64 - 20_000);
        refresh.Invoke(surface, [viewModel]);
        Assert.AreEqual(expectedCurrent, viewModel.PrimaryText);
        Assert.AreEqual(expectedNext, viewModel.SecondaryText);

        setSnapshot.Invoke(surface, [snapshot with { Position = 9 }, advancePlaybackPosition]);
        refresh.Invoke(surface, [viewModel]);
        Assert.AreEqual("next", viewModel.PrimaryText,
            "An explicit playback position update must still select the corresponding lyric.");

        setSnapshot.Invoke(surface, [snapshot with { Position = 4.1, IsPlaying = false }, advancePlaybackPosition]);
        refresh.Invoke(surface, [viewModel]);
        Assert.AreEqual(advancePlaybackPosition ? -52.5d : 0d,
            viewModel.GetHorizontalOffset(100, 200, Environment.TickCount64), 0.001,
            "Scrolling must use this line's eight-second timestamp interval and freeze in previews.");
    }
}
