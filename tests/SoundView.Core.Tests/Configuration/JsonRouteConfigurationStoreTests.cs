using SoundView.Core.Configuration;
using SoundView.Core.Models;

namespace SoundView.Core.Tests.Configuration;

public sealed class JsonRouteConfigurationStoreTests
{
    [Fact]
    public async Task SaveAndLoadAsync_PreservesAppModesAndMappings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        var store = new JsonRouteConfigurationStore(path);
        var configuration = new RouteConfiguration(
            DefaultSwitchDelay: TimeSpan.FromMilliseconds(650),
            Apps:
            [
                new AppRouteSettings(
                    Identity: new AppIdentity("exe:edge", "Edge", @"C:\Program Files\Edge\msedge.exe", null),
                    Mode: AppRouteMode.FollowSystem,
                    ManualDeviceId: null,
                    AutoSwitchDelayOverride: null,
                    LastOutputDeviceId: "device:realtek")
            ],
            MonitorMappings:
            [
                new MonitorDeviceMapping("monitor:1", "Dell U2720Q", "device:realtek", true, "扬声器 Realtek")
            ],
            IsMediaPlayerFeatureEnabled: false,
            IsAutoCollapseEnabled: false,
            DeviceGroupExpansionStates: new Dictionary<string, bool>
            {
                ["device:realtek"] = false,
                ["device:headphones"] = true,
            },
            IsWindowBackdropEnabled: false,
            PanelBlurRadius: 42,
            BackdropMaterialMode: BackdropMaterialMode.FrostedGlass,
            VolumeTrackStyle: VolumeTrackStyle.Classic,
            PanelWidth: 620,
            IsRouteHeaderHidden: true);

        await store.SaveAsync(configuration, CancellationToken.None);
        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromMilliseconds(650), loaded.DefaultSwitchDelay);
        Assert.Equal(AppRouteMode.FollowSystem, loaded.Apps.Single().Mode);
        Assert.Equal("device:realtek", loaded.MonitorMappings.Single().OutputDeviceId);
        Assert.Equal("扬声器 Realtek", loaded.MonitorMappings.Single().SavedOutputDeviceName);
        Assert.False(loaded.IsMediaPlayerFeatureEnabled);
        Assert.False(loaded.IsAutoCollapseEnabled);
        Assert.Equal(VolumeTrackStyle.Classic, loaded.VolumeTrackStyle);
        Assert.Equal(620, loaded.PanelWidth);
        Assert.True(loaded.IsRouteHeaderHidden);
        Assert.False(loaded.IsWindowBackdropEnabled);
        Assert.Equal(42, loaded.PanelBlurRadius);
        Assert.Equal(BackdropMaterialMode.FrostedGlass, loaded.BackdropMaterialMode);
        Assert.False(loaded.DeviceGroupExpansionStates!["device:realtek"]);
        Assert.True(loaded.DeviceGroupExpansionStates["device:headphones"]);
    }

    /// <summary>
    /// 背板开关是后加字段：旧配置文件里没有它，反序列化必须落回默认值 true，
    /// 否则老用户升级后背景模糊会静默丢失。
    /// The backdrop flag was added later; legacy files do not contain it and must fall
    /// back to the default true, otherwise existing users silently lose the effect.
    /// </summary>
    [Fact]
    public async Task LoadAsync_LegacyFileWithoutBackdropFlagKeepsBackdropEnabled()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "defaultSwitchDelay": "00:00:00.6500000",
              "apps": [],
              "monitorMappings": [],
              "isMediaPlayerFeatureEnabled": true,
              "isAutoCollapseEnabled": false
            }
            """,
            CancellationToken.None);
        var store = new JsonRouteConfigurationStore(path);

        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.True(loaded.IsWindowBackdropEnabled);
        Assert.Equal(20, loaded.PanelBlurRadius);
        Assert.Equal(520, loaded.PanelWidth);
        Assert.False(loaded.IsRouteHeaderHidden);
        Assert.Equal(BackdropMaterialMode.FrostedGlass, loaded.BackdropMaterialMode);
        Assert.True(loaded.IsMediaPlayerFeatureEnabled);
    }

    [Fact]
    public async Task LoadAsync_MissingFileReturnsFirstLaunchDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        var store = new JsonRouteConfigurationStore(path);

        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromMilliseconds(200), loaded.DefaultSwitchDelay);
        Assert.True(loaded.IsMediaPlayerFeatureEnabled);
        Assert.True(loaded.IsAutoCollapseEnabled);
        Assert.Equal(20, loaded.PanelBlurRadius);
        Assert.Equal(BackdropMaterialMode.FrostedGlass, loaded.BackdropMaterialMode);
        Assert.Equal(VolumeTrackStyle.MicroMeter, loaded.VolumeTrackStyle);
    }

    [Fact]
    public async Task LoadAsync_MalformedFileReturnsDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, "{not-json", CancellationToken.None);
        var store = new JsonRouteConfigurationStore(path);

        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(RouteConfiguration.CreateDefault(), loaded);
    }
}
