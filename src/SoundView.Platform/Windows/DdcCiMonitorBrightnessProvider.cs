using System.Runtime.InteropServices;

namespace SoundView.Platform.Windows;

internal sealed record DdcBrightnessReading(
    double Percent,
    uint Minimum,
    uint Maximum);

internal static class DdcVcpBrightnessConversion
{
    public static DdcBrightnessReading ToReading(uint current, uint maximum) =>
        new(
            BrightnessRangeConversion.ToPercent(0, maximum, current),
            0,
            maximum);

    public static uint FromPercent(double percent, uint maximum) =>
        BrightnessRangeConversion.FromPercent(percent, 0, maximum);
}

internal static class DdcBrightnessFallback
{
    public static bool TryRead(
        Func<DdcBrightnessReading?> highLevelRead,
        Func<DdcBrightnessReading?> vcpRead,
        out DdcBrightnessReading? reading)
    {
        reading = highLevelRead() ?? vcpRead();
        return reading is not null;
    }

    public static bool Write(
        Func<bool> highLevelWrite,
        Func<bool> vcpWrite) =>
        highLevelWrite() || vcpWrite();
}

internal sealed class DdcCiMonitorBrightnessProvider
{
    private readonly Action<string>? _diagnostics;

    public DdcCiMonitorBrightnessProvider(Action<string>? diagnostics = null)
    {
        _diagnostics = diagnostics;
    }

    public bool TryRead(
        nint monitorHandle,
        out DdcBrightnessReading? reading,
        Action<string>? diagnostics = null)
    {
        var report = diagnostics ?? _diagnostics;
        reading = null;
        if (!TryGetPhysicalMonitors(monitorHandle, out var physicalMonitors, report))
        {
            return false;
        }

        bool succeeded;
        try
        {
            DdcBrightnessReading? highLevelReading = null;
            foreach (var monitor in physicalMonitors)
            {
                uint minimum = 0;
                uint current = 0;
                uint maximum = 0;
                if (!TryDdcOperation("GetMonitorBrightness", () => NativeMethods.GetMonitorBrightness(
                    monitor.Handle,
                    out minimum,
                    out current,
                    out maximum), report))
                {
                    continue;
                }

                try
                {
                    highLevelReading = new DdcBrightnessReading(
                        BrightnessRangeConversion.ToPercent(minimum, maximum, current),
                        minimum,
                        maximum);
                    break;
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Some monitors report a VCP range that cannot be normalized.
                }
            }

            succeeded = DdcBrightnessFallback.TryRead(
                () => highLevelReading,
                () =>
                {
                    foreach (var monitor in physicalMonitors)
                    {
                        uint current = 0;
                        uint maximum = 0;
                        if (TryDdcOperation("GetVCPFeatureAndVCPFeatureReply", () => NativeMethods.GetVCPFeatureAndVCPFeatureReply(
                            monitor.Handle,
                            NativeMethods.VcpBrightnessCode,
                            out _,
                            out current,
                            out maximum), report))
                        {
                            try
                            {
                                return DdcVcpBrightnessConversion.ToReading(current, maximum);
                            }
                            catch (ArgumentOutOfRangeException)
                            {
                                // Some monitors report an invalid VCP range.
                            }
                        }
                    }

                    return null;
                },
                out reading);
        }
        finally
        {
            DestroyPhysicalMonitors(physicalMonitors);
        }

        return succeeded;
    }

    public bool TrySet(nint monitorHandle, double percent, Action<string>? diagnostics = null)
    {
        var report = diagnostics ?? _diagnostics;
        if (!TryGetPhysicalMonitors(monitorHandle, out var physicalMonitors, report))
        {
            return false;
        }

        try
        {
            foreach (var monitor in physicalMonitors)
            {
                uint minimum = 0;
                uint maximum = 0;
                uint current = 0;
                if (!TryDdcOperation("GetMonitorBrightness", () => NativeMethods.GetMonitorBrightness(
                    monitor.Handle,
                    out minimum,
                    out current,
                    out maximum), report)
                    || minimum >= maximum)
                {
                    continue;
                }

                if (DdcBrightnessFallback.Write(
                    () => TryDdcOperation("SetMonitorBrightness", () => NativeMethods.SetMonitorBrightness(
                        monitor.Handle,
                        BrightnessRangeConversion.FromPercent(percent, minimum, maximum)), report),
                    () => TrySetVcp(monitor.Handle, percent, report)))
                {
                    return true;
                }
            }

            foreach (var monitor in physicalMonitors)
            {
                uint maximum = 0;
                uint current = 0;
                if (TryDdcOperation("GetVCPFeatureAndVCPFeatureReply", () => NativeMethods.GetVCPFeatureAndVCPFeatureReply(
                        monitor.Handle,
                        NativeMethods.VcpBrightnessCode,
                        out _,
                        out current,
                        out maximum), report)
                    && maximum > 0
                    && TryDdcOperation("SetVCPFeature", () => NativeMethods.SetVCPFeature(
                        monitor.Handle,
                        NativeMethods.VcpBrightnessCode,
                        DdcVcpBrightnessConversion.FromPercent(percent, maximum)), report))
                {
                    return true;
                }
            }
        }
        finally
        {
            DestroyPhysicalMonitors(physicalMonitors);
        }

        return false;
    }

    private bool TrySetVcp(nint monitorHandle, double percent, Action<string>? diagnostics)
    {
        uint maximum = 0;
        uint current = 0;
        if (!TryDdcOperation("GetVCPFeatureAndVCPFeatureReply", () => NativeMethods.GetVCPFeatureAndVCPFeatureReply(
                monitorHandle,
                NativeMethods.VcpBrightnessCode,
                out _,
                out current,
                out maximum), diagnostics)
            || maximum == 0)
        {
            return false;
        }

        return TryDdcOperation("SetVCPFeature", () => NativeMethods.SetVCPFeature(
            monitorHandle,
            NativeMethods.VcpBrightnessCode,
            DdcVcpBrightnessConversion.FromPercent(percent, maximum)), diagnostics);
    }

    private bool TryDdcOperation(
        string operationName,
        Func<bool> operation,
        Action<string>? diagnostics = null)
    {
        var attempts = 0;
        var failures = 0;
        var lastError = 0u;
        var succeeded = DdcCiRetry.TryOperation(
            operation,
            () => unchecked((uint)Marshal.GetLastPInvokeError()),
            Thread.Sleep,
            (attempt, succeeded, errorCode) =>
            {
                attempts = attempt;
                if (!succeeded)
                {
                    failures++;
                    lastError = errorCode;
                }
            });
        if (failures > 0)
        {
            ReportDiagnostic(diagnostics ?? _diagnostics,
                $"Operation={operationName};Attempts={attempts};Failures={failures};Outcome={(succeeded ? "success-after-retry" : "failure")};LastWin32Error=0x{lastError:X8}");
        }

        return succeeded;
    }

    private static bool TryGetPhysicalMonitors(
        nint monitorHandle,
        out NativeMethods.PhysicalMonitor[] monitors,
        Action<string>? diagnostics)
    {
        monitors = [];
        if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(monitorHandle, out var count))
        {
            ReportDiagnostic(diagnostics,
                $"Operation=GetNumberOfPhysicalMonitorsFromHMONITOR;Outcome=failure;Win32Error=0x{unchecked((uint)Marshal.GetLastPInvokeError()):X8}");
            return false;
        }

        if (count == 0 || count > 32)
        {
            ReportDiagnostic(diagnostics,
                $"Operation=GetNumberOfPhysicalMonitorsFromHMONITOR;Outcome=failure;PhysicalMonitorCount={count}");
            return false;
        }

        var result = new NativeMethods.PhysicalMonitor[count];
        if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(monitorHandle, count, result))
        {
            ReportDiagnostic(diagnostics,
                $"Operation=GetPhysicalMonitorsFromHMONITOR;Outcome=failure;Count={count};Win32Error=0x{unchecked((uint)Marshal.GetLastPInvokeError()):X8}");
            return false;
        }

        monitors = result;
        return true;
    }

    private static void ReportDiagnostic(Action<string>? diagnostics, string details)
    {
        try
        {
            diagnostics?.Invoke(details);
        }
        catch
        {
            // Diagnostics must not change brightness control behavior.
        }
    }

    private static void DestroyPhysicalMonitors(IEnumerable<NativeMethods.PhysicalMonitor> monitors)
    {
        foreach (var monitor in monitors)
        {
            if (monitor.Handle != nint.Zero)
            {
                NativeMethods.DestroyPhysicalMonitor(monitor.Handle);
            }
        }
    }
}
