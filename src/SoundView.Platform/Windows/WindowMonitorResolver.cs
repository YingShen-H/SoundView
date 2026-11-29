using SoundView.Contracts;
using SoundView.Core.Geometry;
using SoundView.Core.Models;

namespace SoundView.Platform.Windows;

public sealed record WindowCandidate(AppIdentity Identity, int ProcessId);

public sealed record WindowMonitorResult(
    MainWindowStatus Status,
    MonitorInfo? DominantMonitor);

public sealed class WindowMonitorResolver
{
    private readonly IWindowTracker _windowTracker;
    private readonly IMonitorMapper _monitorMapper;

    public WindowMonitorResolver(IWindowTracker windowTracker, IMonitorMapper monitorMapper)
    {
        _windowTracker = windowTracker;
        _monitorMapper = monitorMapper;
    }

    public IReadOnlyDictionary<string, MonitorInfo?> ResolveDominantMonitors(
        IReadOnlyList<WindowCandidate> candidates)
    {
        return ResolveWindows(candidates)
            .ToDictionary(
                item => item.Key,
                item => item.Value.DominantMonitor,
                StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, WindowMonitorResult> ResolveWindows(
        IReadOnlyList<WindowCandidate> candidates)
    {
        return ResolveWindows(candidates, _monitorMapper.GetMonitors());
    }

    public IReadOnlyDictionary<string, WindowMonitorResult> ResolveWindows(
        IReadOnlyList<WindowCandidate> candidates,
        IReadOnlyList<MonitorInfo> monitors)
    {
        var result = new Dictionary<string, WindowMonitorResult>(StringComparer.Ordinal);

        // 去重进程号后一次性批量解析主窗口，避免每个候选应用各遍历一遍全部顶层窗口。
        // Resolve distinct process ids once and batch-resolve their main windows, instead
        // of walking every top-level window once per candidate application.
        var distinctProcessIds = candidates
            .Select(candidate => candidate.ProcessId)
            .Distinct()
            .ToArray();
        var snapshots = _windowTracker.GetMainWindowSnapshots(distinctProcessIds);

        foreach (var candidate in candidates)
        {
            if (result.TryGetValue(candidate.Identity.StableId, out var existing)
                && existing.Status == MainWindowStatus.Visible)
            {
                continue;
            }

            var snapshot = snapshots.TryGetValue(candidate.ProcessId, out var resolved)
                ? resolved
                : new MainWindowSnapshot(MainWindowStatus.NotFound, null);
            var windowResult = snapshot.Status switch
            {
                MainWindowStatus.Visible when snapshot.Bounds is { } bounds =>
                    new WindowMonitorResult(
                        MainWindowStatus.Visible,
                        OverlapCalculator.FindDominantMonitor(bounds, monitors)),
                MainWindowStatus.Minimized =>
                    new WindowMonitorResult(MainWindowStatus.Minimized, null),
                _ => new WindowMonitorResult(MainWindowStatus.NotFound, null)
            };

            if (!result.TryGetValue(candidate.Identity.StableId, out existing)
                || windowResult.Status == MainWindowStatus.Visible
                || (windowResult.Status == MainWindowStatus.Minimized
                    && existing.Status == MainWindowStatus.NotFound))
            {
                result[candidate.Identity.StableId] = windowResult;
            }
        }

        return result;
    }
}
