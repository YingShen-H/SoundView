using SoundView.Contracts;
using SoundView.Core.Models;
using System.Runtime.InteropServices;

namespace SoundView.Platform.Windows;

public sealed class MonitorEnumerator : IMonitorMapper
{
    private static readonly MonitorHardwareIdentityReader HardwareIdentityReader = new();

    public static void InvalidateHardwareIdentityCache() => HardwareIdentityReader.Invalidate();

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var monitors = new List<MonitorInfo>();
        var metadata = HardwareIdentityReader.Read(DisplayConfigMonitorMap.GetActiveTargetPaths());

        NativeMethods.EnumDisplayMonitors(nint.Zero, nint.Zero, (nint monitor, nint hdc, ref NativeMethods.Rect rect, nint data) =>
        {
            var info = new NativeMethods.MonitorInfoEx
            {
                Size = Marshal.SizeOf<NativeMethods.MonitorInfoEx>()
            };

            if (NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                metadata.TryGetValue(info.DeviceName, out var monitorMetadata);
                monitors.Add(new MonitorInfo(
                    Id: info.DeviceName,
                    DisplayName: monitorMetadata?.DisplayName ?? info.DeviceName,
                    Left: info.Monitor.Left,
                    Top: info.Monitor.Top,
                    Right: info.Monitor.Right,
                    Bottom: info.Monitor.Bottom,
                    IsPrimary: (info.Flags & NativeMethods.MonitorInfoFlagPrimary) != 0,
                    HardwareIdentity: monitorMetadata?.HardwareIdentity));
            }

            return true;
        }, nint.Zero);

        return monitors;
    }

    public IReadOnlyList<PhysicalDisplayTarget> GetPhysicalDisplayTargets()
    {
        var targets = new List<PhysicalDisplayTarget>();
        var activeTargets = DisplayConfigMonitorMap.GetActiveTargets();

        NativeMethods.EnumDisplayMonitors(nint.Zero, nint.Zero, (nint monitor, nint hdc, ref NativeMethods.Rect rect, nint data) =>
        {
            var info = new NativeMethods.MonitorInfoEx
            {
                Size = Marshal.SizeOf<NativeMethods.MonitorInfoEx>()
            };

            if (!NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                return true;
            }

            var display = new NativeMethods.DisplayDevice
            {
                Size = Marshal.SizeOf<NativeMethods.DisplayDevice>()
            };
            var hasDevice = NativeMethods.EnumDisplayDevices(info.DeviceName, 0, ref display, 0)
                && (display.StateFlags & NativeMethods.DisplayDeviceActive) != 0
                && (display.StateFlags & NativeMethods.DisplayDeviceMirroringDriver) == 0;
            var deviceId = hasDevice ? display.DeviceId : string.Empty;
            if (activeTargets.TryGetValue(info.DeviceName, out var activeTarget)
                && !activeTarget.IsPhysical)
            {
                return true;
            }

            if (!MonitorDeviceIdentity.IsPhysicalDisplay(deviceId)
                && (activeTarget is null || !activeTarget.IsPhysical))
            {
                return true;
            }

            var stablePath = string.IsNullOrWhiteSpace(activeTarget?.MonitorDevicePath)
                ? deviceId
                : activeTarget.MonitorDevicePath;
            var id = MonitorDeviceIdentity.ResolveStableId(stablePath, null, null, info.DeviceName);
            var displayName = activeTarget?.IsInternal == true
                ? "内置屏幕"
                : string.IsNullOrWhiteSpace(activeTarget?.FriendlyName)
                    ? (string.IsNullOrWhiteSpace(display.DeviceString) ? info.DeviceName : display.DeviceString)
                    : activeTarget.FriendlyName;
            targets.Add(new PhysicalDisplayTarget(
                id,
                activeTarget?.MonitorDevicePath ?? string.Empty,
                stablePath,
                info.DeviceName,
                displayName,
                monitor,
                (info.Flags & NativeMethods.MonitorInfoFlagPrimary) != 0,
                activeTarget?.IsInternal == true));
            return true;
        }, nint.Zero);

        var distinctTargets = targets
            .DistinctBy(target => (target.Id, target.FullDevicePath), EqualityComparer<(string, string)>.Default)
            .ToArray();
        var stableIds = MonitorDeviceIdentity.DisambiguateStableIds(
            distinctTargets.Select(target => (target.Id, target.FullDevicePath)).ToArray());
        return distinctTargets
            .Select((target, index) => target with { Id = stableIds[index] })
            .ToArray();
    }
}

public sealed record PhysicalDisplayTarget(
    string Id,
    string WmiInstancePath,
    string FullDevicePath,
    string SessionDisplayName,
    string DisplayName,
    nint MonitorHandle,
    bool IsPrimary,
    bool IsInternal);
