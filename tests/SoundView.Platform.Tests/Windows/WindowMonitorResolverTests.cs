using SoundView.Contracts;
using SoundView.Core.Geometry;
using SoundView.Core.Models;
using SoundView.Platform.Windows;

namespace SoundView.Platform.Tests.Windows;

public sealed class WindowMonitorResolverTests
{
    [Fact]
    public void ResolveWindows_UsesSuppliedTopologyWithoutEnumeratingAgain()
    {
        var app = new AppIdentity("exe:topology", "Player", null, null);
        var monitor = new MonitorInfo(@"\\.\DISPLAY2", "S72M", 0, 0, 1920, 1080, true);
        var resolver = new WindowMonitorResolver(
            new FakeWindowTracker(new Dictionary<int, ScreenRect> { [42] = new(100, 100, 900, 700) }),
            new FailingMonitorMapper());

        var result = resolver.ResolveWindows([new WindowCandidate(app, 42)], [monitor]);

        Assert.Same(monitor, result[app.StableId].DominantMonitor);
    }

    [Fact]
    public void ResolveDominantMonitors_UsesMainWindowOverlapForEachProcess()
    {
        var app = new AppIdentity("exe:player", "Player", null, null);
        var monitors = new[]
        {
            new MonitorInfo("monitor:1", "Left", 0, 0, 1920, 1080, true),
            new MonitorInfo("monitor:2", "Right", 1920, 0, 3840, 1080, false)
        };
        var tracker = new FakeWindowTracker(
            new Dictionary<int, ScreenRect>
            {
                [42] = new ScreenRect(1600, 100, 3000, 900)
            });
        var resolver = new WindowMonitorResolver(tracker, new FakeMonitorMapper(monitors));

        var result = resolver.ResolveDominantMonitors([new WindowCandidate(app, 42)]);

        Assert.Equal("monitor:2", result[app.StableId]?.Id);
    }

    [Fact]
    public void ResolveDominantMonitors_ReturnsNullWhenMainWindowIsMissing()
    {
        var app = new AppIdentity("exe:hidden", "Hidden", null, null);
        var monitors = new[]
        {
            new MonitorInfo("monitor:1", "Primary", 0, 0, 1920, 1080, true)
        };
        var resolver = new WindowMonitorResolver(
            new FakeWindowTracker(new Dictionary<int, ScreenRect>()),
            new FakeMonitorMapper(monitors));

        var result = resolver.ResolveDominantMonitors([new WindowCandidate(app, 99)]);

        Assert.True(result.ContainsKey(app.StableId));
        Assert.Null(result[app.StableId]);
    }

    [Fact]
    public void ResolveDominantMonitors_UsesLaterProcessWhenFirstCandidateHasNoMainWindow()
    {
        var app = new AppIdentity("exe:browser", "Browser", null, null);
        var monitors = new[]
        {
            new MonitorInfo("monitor:1", "Primary", 0, 0, 1920, 1080, true)
        };
        var tracker = new FakeWindowTracker(
            new Dictionary<int, ScreenRect>
            {
                [101] = new ScreenRect(100, 100, 900, 700)
            });
        var resolver = new WindowMonitorResolver(tracker, new FakeMonitorMapper(monitors));

        var result = resolver.ResolveDominantMonitors(
            [
                new WindowCandidate(app, 100),
                new WindowCandidate(app, 101)
            ]);

        Assert.Equal("monitor:1", result[app.StableId]?.Id);
    }

    [Fact]
    public void ResolveWindows_ReportsMinimizedMainWindowWithoutMonitor()
    {
        var app = new AppIdentity("exe:minimized", "Minimized", null, null);
        var monitors = new[]
        {
            new MonitorInfo("monitor:1", "Primary", 0, 0, 1920, 1080, true)
        };
        var resolver = new WindowMonitorResolver(
            new FakeWindowTracker(
                new Dictionary<int, ScreenRect>(),
                new HashSet<int> { 42 }),
            new FakeMonitorMapper(monitors));

        var result = resolver.ResolveWindows([new WindowCandidate(app, 42)]);

        Assert.Equal(MainWindowStatus.Minimized, result[app.StableId].Status);
        Assert.Null(result[app.StableId].DominantMonitor);
    }

    private sealed class FakeWindowTracker : IWindowTracker
    {
        private readonly IReadOnlyDictionary<int, ScreenRect> _windowsByProcessId;
        private readonly IReadOnlySet<int> _minimizedProcessIds;

        public FakeWindowTracker(
            IReadOnlyDictionary<int, ScreenRect> windowsByProcessId,
            IReadOnlySet<int>? minimizedProcessIds = null)
        {
            _windowsByProcessId = windowsByProcessId;
            _minimizedProcessIds = minimizedProcessIds ?? new HashSet<int>();
        }

        public ScreenRect? TryGetMainWindowRect(int processId)
        {
            return _windowsByProcessId.TryGetValue(processId, out var rect)
                ? rect
                : null;
        }

        public MainWindowSnapshot GetMainWindowSnapshot(int processId)
        {
            if (_minimizedProcessIds.Contains(processId))
            {
                return new MainWindowSnapshot(MainWindowStatus.Minimized, null);
            }

            return _windowsByProcessId.TryGetValue(processId, out var rect)
                ? new MainWindowSnapshot(MainWindowStatus.Visible, rect)
                : new MainWindowSnapshot(MainWindowStatus.NotFound, null);
        }

        public IReadOnlyDictionary<int, MainWindowSnapshot> GetMainWindowSnapshots(
            IReadOnlyCollection<int> processIds)
        {
            var snapshots = new Dictionary<int, MainWindowSnapshot>();
            foreach (var processId in processIds)
            {
                snapshots[processId] = GetMainWindowSnapshot(processId);
            }

            return snapshots;
        }
    }

    private sealed class FakeMonitorMapper : IMonitorMapper
    {
        private readonly IReadOnlyList<MonitorInfo> _monitors;

        public FakeMonitorMapper(IReadOnlyList<MonitorInfo> monitors)
        {
            _monitors = monitors;
        }

        public IReadOnlyList<MonitorInfo> GetMonitors()
        {
            return _monitors;
        }
    }

    private sealed class FailingMonitorMapper : IMonitorMapper
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => throw new InvalidOperationException("Must use the supplied display snapshot.");
    }
}
