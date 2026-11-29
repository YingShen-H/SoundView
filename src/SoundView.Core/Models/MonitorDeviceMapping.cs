namespace SoundView.Core.Models;

public sealed record MonitorDeviceMapping(
    string MonitorId,
    string MonitorName,
    string? OutputDeviceId,
    bool IsPresent,
    string? SavedOutputDeviceName = null,
    MonitorHardwareIdentity? HardwareIdentity = null,
    bool RequiresConfirmation = false);
