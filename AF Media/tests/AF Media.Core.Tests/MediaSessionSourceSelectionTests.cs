using System.Reflection;
using AFMedia.Adapters;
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

    private static void Publish(MediaSessionService service, string methodName, MediaSnapshot? snapshot) =>
        typeof(MediaSessionService).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(service, [snapshot]);
}
