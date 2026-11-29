using SoundView.Contracts;
using SoundView.Core.Geometry;

namespace SoundView.Platform.Windows;

public sealed class WindowTracker : IWindowTracker
{
    public ScreenRect? TryGetMainWindowRect(int processId)
    {
        var snapshot = GetMainWindowSnapshot(processId);
        return snapshot.Status == MainWindowStatus.Visible ? snapshot.Bounds : null;
    }

    public MainWindowSnapshot GetMainWindowSnapshot(int processId)
    {
        return GetMainWindowSnapshots([processId]).TryGetValue(processId, out var snapshot)
            ? snapshot
            : new MainWindowSnapshot(MainWindowStatus.NotFound, null);
    }

    /// <summary>
    /// 单遍 EnumWindows 批量解析：与逐进程版本语义一致（Z 序下第一个可见、无属主、
    /// 带任务栏按钮的窗口为主窗口；仅有最小化窗口时返回 Minimized）。
    /// Single-pass EnumWindows batch with per-process semantics identical to the
    /// per-process version: the first visible, unowned, taskbar-presentation window in
    /// Z order wins; a pid with only minimized windows resolves to Minimized.
    /// </summary>
    public IReadOnlyDictionary<int, MainWindowSnapshot> GetMainWindowSnapshots(
        IReadOnlyCollection<int> processIds)
    {
        var wanted = new HashSet<uint>();
        foreach (var processId in processIds)
        {
            wanted.Add((uint)processId);
        }

        var visibleWindows = new Dictionary<uint, ScreenRect>();
        var iconicWindows = new HashSet<uint>();

        NativeMethods.EnumWindows((hwnd, lParam) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var windowProcessId);
            if (!wanted.Contains(windowProcessId) || visibleWindows.ContainsKey(windowProcessId))
            {
                return true;
            }

            if (!NativeMethods.IsWindowVisible(hwnd))
            {
                return true;
            }

            if (NativeMethods.GetWindow(hwnd, NativeMethods.GwOwner) != nint.Zero)
            {
                return true;
            }

            var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle).ToInt64();
            var hasTaskbarButton = (exStyle & NativeMethods.WsExToolWindow) == 0
                || (exStyle & NativeMethods.WsExAppWindow) != 0;
            if (!hasTaskbarButton)
            {
                return true;
            }

            if (NativeMethods.IsIconic(hwnd))
            {
                iconicWindows.Add(windowProcessId);
                return true;
            }

            if (NativeMethods.GetWindowRect(hwnd, out var rect))
            {
                visibleWindows[windowProcessId] = new ScreenRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
            }

            return true;
        }, nint.Zero);

        var snapshots = new Dictionary<int, MainWindowSnapshot>();
        foreach (var processId in processIds)
        {
            if (visibleWindows.TryGetValue((uint)processId, out var bounds))
            {
                snapshots[processId] = new MainWindowSnapshot(MainWindowStatus.Visible, bounds);
            }
            else if (iconicWindows.Contains((uint)processId))
            {
                snapshots[processId] = new MainWindowSnapshot(MainWindowStatus.Minimized, null);
            }
            else
            {
                snapshots[processId] = new MainWindowSnapshot(MainWindowStatus.NotFound, null);
            }
        }

        return snapshots;
    }
}
