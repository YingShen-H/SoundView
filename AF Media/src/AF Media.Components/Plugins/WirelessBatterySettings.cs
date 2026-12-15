using AFMedia.Components.Abstractions;

namespace AFMedia.Components.Plugins;

public enum WirelessBatteryMatchMode
{
    ByCategory = 0,
    SpecificDevice = 1
}

public enum WirelessBatteryDisplayMode
{
    IconAndPercent = 0,
    IconOnly = 1,
    PercentOnly = 2
}

public enum WirelessBatteryIconStyle
{
    Plain = 0,
    Ring = 1,
    Bar = 2
}

public enum WirelessDeviceCategory
{
    Any = 0,
    Mouse = 1,
    Headset = 2,
    Earbuds = 3,
    Keyboard = 4,
    Gamepad = 5,
    Speaker = 6,
    Microphone = 7,
    Phone = 8
}

public sealed record WirelessBatterySettings(
    WirelessBatteryMatchMode MatchMode = WirelessBatteryMatchMode.ByCategory,
    WirelessDeviceCategory DeviceCategory = WirelessDeviceCategory.Any,
    string? TargetDeviceKey = null,
    string? TargetDeviceName = null,
    WirelessBatteryDisplayMode DisplayMode = WirelessBatteryDisplayMode.IconAndPercent,
    int FontSizeDip = 11,
    int FontWeight = 600,
    WirelessBatteryIconStyle IconStyle = WirelessBatteryIconStyle.Plain,
    bool AutoRotate = false,
    int RotationSeconds = WirelessBatterySettings.DefaultRotationSeconds,
    string[]? ExcludedDeviceKeys = null) : IComponentSettings
{
    public const int MinimumRotationSeconds = 3;
    public const int MaximumRotationSeconds = 60;
    public const int DefaultRotationSeconds = 10;

    public int RotationSeconds
    {
        get;
        init => field = NormalizeRotationSeconds(value);
    } = NormalizeRotationSeconds(RotationSeconds);

    public static int NormalizeRotationSeconds(int seconds) =>
        Math.Clamp(seconds, MinimumRotationSeconds, MaximumRotationSeconds);

    public string TypeId => ComponentTypeIds.WirelessBattery;
}
