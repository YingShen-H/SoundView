using AFMedia.Interop;
using AFMedia.Models;

namespace AFMedia.Services;

/// <summary>
/// Reads the edge and orientation of the selected Explorer taskbar.
/// </summary>
public static class TaskbarEdgeService
{
    public static bool? TryResolveCurrentVerticalLayout(string? deviceName) =>
        TryResolveCurrentVerticalLayout(TaskbarLocator.FindTaskbarHwnd(deviceName));

    public static LayoutEdge? TryResolveCurrent(string? deviceName) =>
        TryResolveCurrent(TaskbarLocator.FindTaskbarHwnd(deviceName));

    public static LayoutEdge? TryResolveCurrent(nint taskbar)
    {
        if (!TryGetTaskbarRect(taskbar, out var taskbarRect))
        {
            return null;
        }

        var monitor = TaskbarLocator.GetWindowMonitor(taskbar);
        var monitorInfo = NativeMethods.MonitorInfo.Create();
        return monitor == nint.Zero || !NativeMethods.GetMonitorInfo(monitor, ref monitorInfo)
            ? null
            : Resolve(taskbarRect, monitorInfo.Monitor);
    }

    public static bool? TryResolveCurrentVerticalLayout(nint taskbar) => TryGetTaskbarRect(taskbar, out var rect)
        ? rect.Height > rect.Width
        : null;

    public static LayoutEdge Resolve(NativeMethods.Rect taskbar, NativeMethods.Rect monitor)
    {
        if (taskbar.Height > taskbar.Width)
        {
            return Math.Abs(taskbar.Right - monitor.Right) <= Math.Abs(taskbar.Left - monitor.Left)
                ? LayoutEdge.Right
                : LayoutEdge.Left;
        }

        return Math.Abs(taskbar.Top - monitor.Top) <= Math.Abs(taskbar.Bottom - monitor.Bottom)
            ? LayoutEdge.Top
            : LayoutEdge.Bottom;
    }

    public static bool IsAvailable(WindowHostMode hostMode, LayoutEdge edge, LayoutEdge? taskbarEdge) =>
        hostMode == WindowHostMode.Floating || taskbarEdge != edge;

    private static bool TryGetTaskbarRect(nint taskbar, out NativeMethods.Rect rect)
    {
        rect = default;
        return taskbar != nint.Zero && NativeMethods.GetWindowRect(taskbar, out rect) &&
            rect.Width > 0 && rect.Height > 0;
    }
}
