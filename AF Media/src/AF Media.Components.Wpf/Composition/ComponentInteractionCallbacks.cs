using AFMedia.Components.BuiltIn.Playback;

namespace AFMedia.Components.Wpf.Composition;

public sealed record ComponentInteractionCallbacks(
    Action<object?>? SourceRequested = null,
    Action<PlaybackCommandKind, object?>? CommandRequested = null,
    Action<object?>? OutputDeviceRequested = null,
    Action<object?>? VolumeRequested = null,
    Action<int, object?>? OutputDeviceWheelRequested = null,
    Action<int, object?>? VolumeWheelRequested = null,
    Action<bool, object?>? VolumeHoverRequested = null,
    Action? MetricsRequested = null,
    Action<object?>? InputDeviceRequested = null,
    Action<int, object?>? InputDeviceWheelRequested = null,
    Action<bool, object?>? InputDeviceHoverRequested = null,
    Action<object?>? WirelessBatteryRequested = null,
    Action<bool, object?>? WirelessBatteryHoverRequested = null,
    Action<string, object?>? WirelessBatteryContextMenuRequested = null);
