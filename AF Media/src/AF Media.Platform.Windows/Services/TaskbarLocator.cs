using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using AFMedia.Interop;
using MonitorNativeMethods = SoundView.Platform.Windows.NativeMethods;

namespace AFMedia.Services;

/// <summary>
/// Locates Explorer taskbars on a resolved GDI display device.
/// </summary>
public static class TaskbarLocator
{
    private const uint MonitorDefaultToNull = 0;

    public static IReadOnlyList<nint> EnumerateTaskbars()
    {
        var taskbars = new List<nint>();
        NativeMethods.EnumWindows((window, _) =>
        {
            var className = new StringBuilder(64);
            if (NativeMethods.GetClassName(window, className, className.Capacity) > 0 &&
                className.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            {
                taskbars.Add(window);
            }

            return true;
        }, nint.Zero);
        return taskbars;
    }

    public static nint FindTaskbarHwnd(string? deviceName)
    {
        var monitor = FindMonitorHandle(deviceName);
        return monitor == nint.Zero
            ? nint.Zero
            : FindTaskbarForMonitor(monitor, EnumerateTaskbars(), GetWindowMonitor);
    }

    public static nint FindMonitorHandle(string? deviceName) =>
        TryGetMonitor(deviceName, out var monitor, out _) ? monitor : nint.Zero;

    public static bool TryGetMonitor(string? deviceName, out nint monitor, out NativeMethods.MonitorInfoEx info)
    {
        monitor = nint.Zero;
        info = default;
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return false;
        }

        var match = nint.Zero;
        var matchedInfo = default(NativeMethods.MonitorInfoEx);
        MonitorNativeMethods.EnumDisplayMonitors(nint.Zero, nint.Zero,
            (nint candidate, nint _, ref MonitorNativeMethods.Rect _, nint _) =>
            {
                var candidateInfo = NativeMethods.MonitorInfoEx.Create();
                if (!NativeMethods.GetMonitorInfo(candidate, ref candidateInfo) ||
                    !StringComparer.OrdinalIgnoreCase.Equals(candidateInfo.DeviceName, deviceName))
                {
                    return true;
                }

                match = candidate;
                matchedInfo = candidateInfo;
                return false;
            }, nint.Zero);

        monitor = match;
        info = matchedInfo;
        return monitor != nint.Zero;
    }

    public static int GetDisplayNumber(string deviceName)
    {
        const string displayPrefix = @"\\.\DISPLAY";
        return deviceName.StartsWith(displayPrefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(deviceName.AsSpan(displayPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number
                : 0;
    }

    public static (NativeMethods.Rect Bounds, double Scale)? GetMonitorWorkArea(string? deviceName)
    {
        if (!TryGetMonitor(deviceName, out var monitor, out var info) ||
            info.WorkArea.Width <= 0 || info.WorkArea.Height <= 0)
        {
            return null;
        }

        var scale = GetScaleFactorForMonitor(monitor, out var percent) == 0 && percent > 0
            ? percent / 100d
            : 1d;
        return (info.WorkArea, scale);
    }

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetScaleFactorForMonitor(nint monitor, out int scale);

    internal static nint FindTaskbarForMonitor(nint monitor, IReadOnlyList<nint> taskbars, Func<nint, nint> getWindowMonitor)
    {
        if (monitor == nint.Zero)
        {
            return nint.Zero;
        }

        foreach (var taskbar in taskbars)
        {
            if (getWindowMonitor(taskbar) == monitor)
            {
                return taskbar;
            }
        }

        return nint.Zero;
    }

    internal static nint GetWindowMonitor(nint window) => window == nint.Zero
        ? nint.Zero
        : NativeMethods.MonitorFromWindow(window, MonitorDefaultToNull);

    internal static string? GetWindowMonitorDeviceName(nint window)
    {
        var monitor = GetWindowMonitor(window);
        var info = NativeMethods.MonitorInfoEx.Create();
        return monitor != nint.Zero && NativeMethods.GetMonitorInfo(monitor, ref info) ? info.DeviceName : null;
    }
}
