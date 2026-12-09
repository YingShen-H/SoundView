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
    bool IsMediaPlayerFeatureEnabled = false,
    bool IsAutoCollapseEnabled = false,
    IReadOnlyDictionary<string, bool>? DeviceGroupExpansionStates = null,
    bool IsWindowBackdropEnabled = true,
    int PanelBlurRadius = 28,
    BackdropMaterialMode BackdropMaterialMode = BackdropMaterialMode.Acrylic,
    VolumeTrackStyle VolumeTrackStyle = VolumeTrackStyle.Classic)
{
    public static RouteConfiguration CreateDefault()
    {
        return new RouteConfiguration(TimeSpan.FromMilliseconds(650), [], [], false, false);
    }
}
