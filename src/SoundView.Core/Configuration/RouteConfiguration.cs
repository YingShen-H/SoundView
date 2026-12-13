using SoundView.Core.Models;

namespace SoundView.Core.Configuration;

public enum BackdropMaterialMode
{
    Acrylic = 0,
    FrostedGlass = 1,
}

public enum VolumeTrackStyle
{
    Classic = 0,
    MicroMeter = 1,
    SegmentedLed = 2,
}

public sealed record RouteConfiguration(
    TimeSpan DefaultSwitchDelay,
    IReadOnlyList<AppRouteSettings> Apps,
    IReadOnlyList<MonitorDeviceMapping> MonitorMappings,
    bool IsMediaPlayerFeatureEnabled = true,
    bool IsAutoCollapseEnabled = true,
    IReadOnlyDictionary<string, bool>? DeviceGroupExpansionStates = null,
    bool IsWindowBackdropEnabled = true,
    int PanelBlurRadius = RouteConfiguration.DefaultPanelBlurRadius,
    BackdropMaterialMode BackdropMaterialMode = RouteConfiguration.DefaultBackdropMaterialMode,
    VolumeTrackStyle VolumeTrackStyle = RouteConfiguration.DefaultVolumeTrackStyle,
    int PanelWidth = RouteConfiguration.DefaultPanelWidth,
    bool IsRouteHeaderHidden = false)
{
    public const int DefaultSwitchDelayMilliseconds = 200;
    public const int DefaultPanelBlurRadius = 20;
    public const BackdropMaterialMode DefaultBackdropMaterialMode = BackdropMaterialMode.FrostedGlass;
    public const int MinimumPanelWidth = 480;
    public const int DefaultPanelWidth = 520;
    public const int MaximumPanelWidth = 680;
    public const VolumeTrackStyle DefaultVolumeTrackStyle = VolumeTrackStyle.MicroMeter;

    public static RouteConfiguration CreateDefault()
    {
        return new RouteConfiguration(TimeSpan.FromMilliseconds(DefaultSwitchDelayMilliseconds), [], []);
    }
}
