using SoundView.Core.Geometry;

namespace SoundView.Contracts;

public interface IWindowTracker
{
    ScreenRect? TryGetMainWindowRect(int processId);

    MainWindowSnapshot GetMainWindowSnapshot(int processId);

    /// <summary>
    /// 单次 EnumWindows 批量解析多个进程的主窗口状态，供刷新循环避免每应用一遍全量遍历。
    /// Resolves main-window states for many processes with a single EnumWindows pass so the
    /// refresh loop stops paying one full window walk per application.
    /// </summary>
    IReadOnlyDictionary<int, MainWindowSnapshot> GetMainWindowSnapshots(IReadOnlyCollection<int> processIds);
}

public enum MainWindowStatus
{
    NotFound,
    Minimized,
    Visible
}

public readonly record struct MainWindowSnapshot(
    MainWindowStatus Status,
    ScreenRect? Bounds);
