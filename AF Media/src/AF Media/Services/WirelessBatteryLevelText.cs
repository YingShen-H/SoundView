using AFMedia.Models;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Services;

internal static class WirelessBatteryLevelText
{
    internal static bool IsUnreadable(WirelessDeviceBatteryInfo? device) =>
        device is { IsCooler: false, Percent: null, Connected: true, Asleep: false } &&
        string.IsNullOrWhiteSpace(device.Level);

    internal static string Format(WirelessDeviceBatteryInfo? device, bool compact = false)
    {
        if (!IsUnreadable(device)) return device?.LevelText ?? string.Empty;
        return Loc.Get(compact
            ? "Main.Plugin.WirelessBatteryUnknownShort"
            : "Main.Plugin.WirelessBatteryUnreadable");
    }
}
