using System.Reflection;
using AFMedia.Adapters;
using Media = AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.Wpf.BuiltIn.Lyrics;
using AFMedia.Controls;
using AFMedia.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class MediaSessionSourceSelectionTests
{
    [TestMethod]
    public void SelectedSessionTakesPriorityOverPlayingNetEaseRegardlessOfPublishOrder()
    {
        using var service = new MediaSessionService(new WpfArtworkDecoder(), WpfStringLocalizer.Instance);
        var netEase = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            IsPlaying = true,
            SourceId = "cloudmusic",
            Title = "NetEase song"
        };
        var edge = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            SourceId = "MSEdge",
            Title = "Paused video"
        };
        var snapshots = new List<MediaSnapshot>();
        service.SnapshotChanged += (_, snapshot) => snapshots.Add(snapshot);

        Publish(service, "PublishMemorySnapshot", netEase);
        typeof(MediaSessionService).GetField("_selectionIsManual", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(service, true);
        Publish(service, "Publish", edge);
        Publish(service, "PublishMemorySnapshot", netEase with { Position = 1 });
        Publish(service, "Publish", edge with { Position = 3 });

        CollectionAssert.AreEqual(
            new[] { netEase, edge, edge with { Position = 3 } },
            snapshots);
        Assert.AreEqual(edge.SourceId, service.SelectedSourceId);
    }

    [TestMethod]
    public void AutomaticSelectionDisplaysPlayingNetEaseWhenTheWindowsSessionIsPaused()
    {
        using var service = new MediaSessionService(new WpfArtworkDecoder(), WpfStringLocalizer.Instance);
        var edge = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "MSEdge" };
        var netEase = edge with { IsPlaying = true, SourceId = "cloudmusic" };

        Publish(service, "Publish", edge);
        Publish(service, "PublishMemorySnapshot", netEase);
        Assert.AreEqual(netEase.SourceId, service.SelectedSourceId);

        Publish(service, "Publish", edge with { IsPlaying = true });
        Assert.AreEqual(edge.SourceId, service.SelectedSourceId);
    }

    [TestMethod]
    public void NetEaseMetadataEnrichesItsOwnSessionAndRemainsAvailableAsFallback()
    {
        using var service = new MediaSessionService(new WpfArtworkDecoder(), WpfStringLocalizer.Instance);
        var netEaseSession = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            SourceId = "cloudmusic.exe",
            Title = "Windows title"
        };
        var memory = netEaseSession with { SourceId = "cloudmusic", Title = "Full title" };
        var snapshots = new List<MediaSnapshot>();
        service.SnapshotChanged += (_, snapshot) => snapshots.Add(snapshot);

        Publish(service, "Publish", netEaseSession);
        Publish(service, "PublishMemorySnapshot", memory);
        Publish(service, "Publish", MediaSnapshot.Disconnected);
        Publish(service, "PublishMemorySnapshot", null);

        CollectionAssert.AreEqual(
            new[] { netEaseSession, memory, MediaSnapshot.Disconnected },
            snapshots);
    }

    [STATestMethod]
    public void NetEasePauseFreezesLyricsUntilSeekOrResumeDespiteLatePlayingSamples()
    {
        using var service = new MediaSessionService(new WpfArtworkDecoder(), WpfStringLocalizer.Instance);
        var session = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, SourceId = "cloudmusic.exe", Title = "测试曲目",
            Position = 4, HasTimelinePosition = true
        };
        var lyrics = new LyricsResult("测试", "[00:00.00]第一行\n[00:08.00]第二行", null);
        var player = session with { SourceId = "cloudmusic", Lyrics = lyrics, HasTimelinePosition = false };
        var displayed = MediaSnapshot.Disconnected;
        using var surface = new ComponentLayoutSurface();
        var viewModel = new LyricsViewModel("lyrics", new Media.LyricsSettings(
            DisplayMode: Media.LyricsDisplayMode.FloatingThreeLine, Transition: Media.LyricsTransitionKind.SlideUp));
        var refresh = typeof(ComponentLayoutSurface).GetMethod("RefreshLyricsView", BindingFlags.Instance | BindingFlags.NonPublic)!;
        service.SnapshotChanged += (_, snapshot) =>
        {
            displayed = snapshot;
            surface.SetMediaSnapshot(snapshot);
            refresh.Invoke(surface, [viewModel]);
        };

        Publish(service, "Publish", session);
        Publish(service, "PublishMemorySnapshot", player);
        Assert.IsTrue(displayed.IsPlaying);
        var paused = session with { IsPlaying = false, Position = 4.1 };
        Publish(service, "Publish", paused);
        Assert.IsFalse(displayed.IsPlaying, "来自同一播放器的旧进度不能吞掉暂停事件。");
        Assert.AreSame(lyrics, displayed.Lyrics);
        Assert.AreEqual(4.1, displayed.Position);

        Publish(service, "PublishMemorySnapshot", player with { Position = 9 });
        Assert.IsFalse(displayed.IsPlaying);
        Assert.AreEqual(4.1, displayed.Position, "暂停期间迟到的播放进度不能触发换句。");
        typeof(ComponentLayoutSurface).GetField("_mediaSnapshotReceivedTick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(surface, Environment.TickCount64 - 20_000);
        refresh.Invoke(surface, [viewModel]);
        Assert.AreEqual("第一行", viewModel.PrimaryText);
        Assert.AreEqual(4.1 / 8, viewModel.GetLineProgress(long.MaxValue), 0.001);
        Assert.AreEqual(-52.5, viewModel.GetHorizontalOffset(100, 200, long.MaxValue), 0.001);
        Publish(service, "Publish", paused with { Position = 12 });
        Assert.AreEqual(12d, displayed.Position, "暂停期间仍能拖动到另一句。");
        Assert.IsFalse(displayed.IsPlaying);
        Assert.AreEqual("第二行", viewModel.PrimaryText);
        Publish(service, "Publish", paused with { Position = 0 });
        Assert.AreEqual(0d, displayed.Position, "有时间轴时，拖回开头是有效位置。");
        Assert.AreEqual("第一行", viewModel.PrimaryText);
        Publish(service, "PublishMemorySnapshot", player with { Position = 12 });
        Publish(service, "Publish", session with { Position = 12 });
        Assert.IsTrue(displayed.IsPlaying);
        Assert.AreEqual(12d, displayed.Position);
        Assert.IsTrue(viewModel.IsPlaying);
    }

    [TestMethod]
    public void NetEasePauseWithoutWindowsTimelineKeepsTheLastPositionAndAcceptsPausedSeeks()
    {
        using var service = new MediaSessionService(new WpfArtworkDecoder(), WpfStringLocalizer.Instance);
        var session = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "cloudmusic.exe", Title = "测试曲目"
        };
        var player = session with { IsPlaying = true, SourceId = "cloudmusic", Position = 42 };
        var displayed = MediaSnapshot.Disconnected;
        service.SnapshotChanged += (_, snapshot) => displayed = snapshot;

        Publish(service, "PublishMemorySnapshot", player);
        Publish(service, "Publish", session);
        Publish(service, "PublishMemorySnapshot", player with { Position = 43 });
        Assert.IsFalse(displayed.IsPlaying);
        Assert.AreEqual(42d, displayed.Position, "空时间轴不能把歌词重置到开头或放任它继续滚动。");
        Publish(service, "PublishMemorySnapshot", player with { IsPlaying = false, Position = 8 });
        Assert.AreEqual(8d, displayed.Position);
        Assert.IsFalse(displayed.IsPlaying);

        Publish(service, "Publish", session with { IsPlaying = true });
        Publish(service, "PublishMemorySnapshot", player with { Position = 8.2 });
        Assert.IsTrue(displayed.IsPlaying);
        Assert.AreEqual(8.2, displayed.Position);
        Publish(service, "PublishMemorySnapshot", player with { IsPlaying = false, Position = 58.081 });
        Publish(service, "Publish", session);
        Assert.IsFalse(displayed.IsPlaying);
        Assert.AreEqual(58.081, displayed.Position);

        Publish(service, "PublishMemorySnapshot", player with { Title = "下一首", Position = 0 });
        Assert.AreEqual(0d, displayed.Position, "切歌后不能沿用上一首的暂停位置。");
        Assert.IsFalse(displayed.IsPlaying);
    }

    private static void Publish(MediaSessionService service, string methodName, MediaSnapshot? snapshot) =>
        typeof(MediaSessionService).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(service, [snapshot]);
}
