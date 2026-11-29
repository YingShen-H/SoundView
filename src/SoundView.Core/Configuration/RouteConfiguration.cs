using SoundView.Core.Models;

namespace SoundView.Core.Configuration;

public enum BackdropMaterialMode
{
    Acrylic = 0,
    FrostedGlass = 1,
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
    BackdropMaterialMode BackdropMaterialMode = BackdropMaterialMode.Acrylic)
{
    public static RouteConfiguration CreateDefault()
    {
        return new RouteConfiguration(TimeSpan.FromMilliseconds(650), [], [], false, false);
    }
}
