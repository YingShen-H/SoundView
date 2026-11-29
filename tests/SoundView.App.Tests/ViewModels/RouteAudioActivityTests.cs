using SoundView.App.ViewModels;
using SoundView.Platform.Audio;

namespace SoundView.App.Tests.ViewModels;

public sealed class RouteAudioActivityTests
{
    [Fact]
    public void EachAppAndDeviceUsesItsOwnPeakWithoutWritingVolume()
    {
        var writes = 0;
        using var panel = new RoutePanelViewModel(startRefreshTimer: false);
        panel.Groups.Clear();
        var music = Row("exe:music", () => writes++);
        var browser = Row("exe:browser", () => writes++);
        var group = Group([music, browser], () => writes++);
        panel.Groups.Add(group);

        panel.ApplyAudioLevels(Snapshot(0.09f, 0.64f), TimeSpan.FromMilliseconds(33));

        Assert.True(music.AudioLevel > group.AudioLevel);
        Assert.True(group.AudioLevel > 0d);
        Assert.Equal(0d, browser.AudioLevel);
        Assert.Equal(100d, music.VolumePercent);
        Assert.Equal(100d, group.MasterVolumePercent);
        Assert.Equal(0, writes);

        // No sample for a vanished session: fade out instead of freezing the last level.
        panel.ApplyAudioLevels(AudioLevelSnapshot.Empty, TimeSpan.FromSeconds(1));
        Assert.InRange(music.AudioLevel, 0d, 0.003d);
    }

    [Fact]
    public void MutedAppAndMutedDeviceCannotKeepActivityVisible()
    {
        using var panel = new RoutePanelViewModel(startRefreshTimer: false);
        panel.Groups.Clear();
        var music = Row("exe:music", () => { });
        var group = Group([music], () => { });
        panel.Groups.Add(group);
        var snapshot = Snapshot(1f, 1f);

        panel.ApplyAudioLevels(snapshot, TimeSpan.FromMilliseconds(33));
        Assert.True(music.AudioLevel > 0d);
        music.IsMuted = true;
        Assert.Equal(0d, music.AudioLevel);
        panel.ApplyAudioLevels(snapshot, TimeSpan.FromMilliseconds(33));
        Assert.Equal(0d, music.AudioLevel);

        music.IsMuted = false;
        panel.ApplyAudioLevels(snapshot, TimeSpan.FromMilliseconds(33));
        Assert.True(music.AudioLevel > 0d);
        group.ApplySnapshot(100d, isMuted: true);
        Assert.Equal(0d, group.AudioLevel);
        Assert.Equal(0d, music.AudioLevel);
        panel.ApplyAudioLevels(snapshot, TimeSpan.FromMilliseconds(33));
        Assert.Equal(0d, group.AudioLevel);
        Assert.Equal(0d, music.AudioLevel);
    }

    [Fact]
    public void ZeroVolumeAndHidingImmediatelyClearActivity()
    {
        using var panel = new RoutePanelViewModel(startRefreshTimer: false);
        panel.Groups.Clear();
        var music = Row("exe:music", () => { });
        var group = Group([music], () => { });
        panel.Groups.Add(group);
        panel.ApplyAudioLevels(Snapshot(1f, 1f), TimeSpan.FromMilliseconds(33));
        music.VolumePercent = 0d;
        Assert.Equal(0d, music.AudioLevel);
        music.VolumePercent = 100d;
        panel.ApplyAudioLevels(Snapshot(1f, 1f), TimeSpan.FromMilliseconds(33));
        panel.SetPanelVisible(false);
        Assert.Equal(0d, group.AudioLevel);
        Assert.Equal(0d, music.AudioLevel);
    }

    private static RouteAppRowViewModel Row(string id, Action write) => new(
        id, id, "", 0, 0, [], _ => { }, _ => { }, _ => write(), _ => { }, 100d, false);

    private static RouteDeviceGroupViewModel Group(IEnumerable<RouteAppRowViewModel> apps, Action write) => new(
        "endpoint:speakers", "Speakers", apps, 100d, false, true, _ => write(), _ => { }, _ => { });

    private static AudioLevelSnapshot Snapshot(float devicePeak, float musicPeak) => new(
        new Dictionary<string, float> { ["endpoint:speakers"] = devicePeak },
        new Dictionary<string, float> { ["exe:music"] = musicPeak });
}
