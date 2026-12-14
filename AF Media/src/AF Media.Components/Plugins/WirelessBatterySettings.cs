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
    WirelessBatteryIconStyle IconStyle = WirelessBatteryIconStyle.Plain) : IComponentSettings
{
    public string TypeId => ComponentTypeIds.WirelessBattery;
}
