using System.Diagnostics;
using System.IO;
using AFMedia.Layout.Editing;
using AFMedia.Layout.Models;

namespace AFMedia.Services;

public sealed class ApplicationTriggerStateChangedEventArgs(
    string containerId,
    bool isTriggered) : EventArgs
{
    public string ContainerId { get; } = containerId;
    public bool IsTriggered { get; } = isTriggered;
}

/// <summary>
/// Low-overhead process presence monitor for hover-switch application rules.
/// It only polls while at least one rule exists and never requires elevation.
/// </summary>
public sealed class ApplicationTriggerMonitorService : IDisposable
{
    private const int PollIntervalMilliseconds = 1_000;
    private const int DebounceMilliseconds = 500;

    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly Func<IReadOnlyList<(string ProcessName, string? ExecutablePath)>> _processSnapshotProvider;
    private readonly Func<long> _getTimestamp;
    private readonly int _currentProcessId = Environment.ProcessId;
    private Dictionary<string, ContainerRuleState> _rules = new(StringComparer.Ordinal);
    private bool _disposed;

    public ApplicationTriggerMonitorService()
        : this(null, null)
    {
    }

    internal ApplicationTriggerMonitorService(
        Func<IReadOnlyList<(string ProcessName, string? ExecutablePath)>>? processSnapshotProvider,
        Func<long>? getTimestamp = null)
    {
        _processSnapshotProvider = processSnapshotProvider ?? SnapshotProcesses;
        _getTimestamp = getTimestamp ?? (() => Environment.TickCount64);
        _timer = new Timer(
            PollCallback,
            null,
            Timeout.Infinite,
            Timeout.Infinite);
    }

    public event EventHandler<ApplicationTriggerStateChangedEventArgs>? StateChanged;

    public bool IsTriggered(string containerId)
    {
        lock (_gate)
        {
            return _rules.TryGetValue(containerId, out var state) && state.IsTriggered;
        }
    }

    public void UpdateRules(LayoutProfile profile)
    {
        var requestedRules = new Dictionary<string, IReadOnlyList<LayoutApplicationTrigger>>(StringComparer.Ordinal);
        foreach (var container in profile.Containers.SelectMany(EnumerateContainers))
        {
            if (!container.Enabled ||
                container.ContainerKind != LayoutContainerKind.HoverSwitch ||
                container.ApplicationTriggers.Count == 0)
            {
                continue;
            }

            var triggers = container.ApplicationTriggers
                .Where(trigger => !string.IsNullOrWhiteSpace(trigger.ProcessName))
                .Select(trigger => new LayoutApplicationTrigger(
                    NormalizeProcessName(trigger.ProcessName)))
                .Where(trigger => trigger.ProcessName.Length > 0)
                .Distinct()
                .ToArray();
            if (triggers.Length == 0)
            {
                continue;
            }

            requestedRules[container.InstanceId] = triggers;
        }

        bool needsInitialSnapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            needsInitialSnapshot = requestedRules.Any(entry =>
                !_rules.TryGetValue(entry.Key, out var current) ||
                !current.Rules.SequenceEqual(entry.Value));
        }

        IReadOnlyList<(string ProcessName, string? ExecutablePath)>? initialProcesses = null;
        if (needsInitialSnapshot)
        {
            try
            {
                initialProcesses = _processSnapshotProvider();
            }
            catch
            {
                // The periodic poll will establish the initial state if enumeration is temporarily unavailable.
            }
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var next = new Dictionary<string, ContainerRuleState>(StringComparer.Ordinal);
            foreach (var (containerId, triggers) in requestedRules)
            {
                if (_rules.TryGetValue(containerId, out var existing) &&
                    existing.Rules.SequenceEqual(triggers))
                {
                    next[containerId] = existing;
                    continue;
                }

                var state = new ContainerRuleState(triggers);
                if (initialProcesses is not null)
                {
                    state.IsTriggered = MatchesAnyRule(triggers, initialProcesses);
                }

                next[containerId] = state;
            }

            _rules = next;
            _timer.Change(
                next.Count == 0 ? Timeout.Infinite : 0,
                next.Count == 0 ? Timeout.Infinite : PollIntervalMilliseconds);
        }
    }

    private void PollCallback(object? state)
    {
        Dictionary<string, ContainerRuleState> rules;
        lock (_gate)
        {
            if (_disposed || _rules.Count == 0)
            {
                return;
            }

            rules = _rules;
        }

        IReadOnlyList<(string ProcessName, string? ExecutablePath)> processes;
        try
        {
            processes = _processSnapshotProvider();
        }
        catch
        {
            // Process enumeration is best-effort. A transient access failure must
            // not affect layout rendering or disable the monitor permanently.
            return;
        }

        var now = _getTimestamp();
        var changes = new List<ApplicationTriggerStateChangedEventArgs>();
        foreach (var (containerId, ruleState) in rules)
        {
            var candidate = MatchesAnyRule(ruleState.Rules, processes);

            lock (_gate)
            {
                if (_disposed || !_rules.TryGetValue(containerId, out var current) ||
                    !ReferenceEquals(current, ruleState))
                {
                    continue;
                }

                if (candidate == current.IsTriggered)
                {
                    current.PendingCandidate = null;
                    continue;
                }

                if (current.PendingCandidate != candidate)
                {
                    current.PendingCandidate = candidate;
                    current.PendingSince = now;
                    continue;
                }

                if (now - current.PendingSince < DebounceMilliseconds)
                {
                    continue;
                }

                current.PendingCandidate = null;
                current.IsTriggered = candidate;
                changes.Add(new ApplicationTriggerStateChangedEventArgs(containerId, candidate));
            }
        }

        foreach (var change in changes)
        {
            try
            {
                StateChanged?.Invoke(this, change);
            }
            catch
            {
                // A subscriber must not terminate the timer callback.
            }
        }
    }

    // Kept internal for regression tests. Trigger rules intentionally match only
    // the normalized process name; executable paths are no longer user-configurable.
    internal static bool MatchesAnyRule(
        IEnumerable<LayoutApplicationTrigger> rules,
        IEnumerable<(string ProcessName, string? ExecutablePath)> processes) =>
        rules.Any(rule => processes.Any(process =>
            string.Equals(
                NormalizeProcessName(rule.ProcessName),
                NormalizeProcessName(process.ProcessName),
                StringComparison.OrdinalIgnoreCase)));

    private IReadOnlyList<(string ProcessName, string? ExecutablePath)> SnapshotProcesses()
    {
        var processes = new List<(string ProcessName, string? ExecutablePath)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id == _currentProcessId)
                {
                    continue;
                }

                try
                {
                    var name = NormalizeProcessName(process.ProcessName);
                    processes.Add((name, null));
                }
                catch
                {
                    // A process may exit or deny MainModule access between calls.
                }
            }
        }

        return processes;
    }

    internal void PollNowForTests() => PollCallback(null);

    private static IEnumerable<LayoutContainerElement> EnumerateContainers(
        LayoutContainerElement container)
    {
        yield return container;
        foreach (var nested in container.EnumerateContentSlots()
                     .SelectMany(slot => slot.Children)
                     .OfType<LayoutContainerElement>())
        {
            foreach (var item in EnumerateContainers(nested))
            {
                yield return item;
            }
        }
    }

    private static string NormalizeProcessName(string value) =>
        Path.GetFileNameWithoutExtension(value.Trim());

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _rules.Clear();
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        _timer.Dispose();
    }

    private sealed class ContainerRuleState(IReadOnlyList<LayoutApplicationTrigger> rules)
    {
        internal IReadOnlyList<LayoutApplicationTrigger> Rules { get; } = rules;
        internal bool IsTriggered { get; set; }
        internal bool? PendingCandidate { get; set; }
        internal long PendingSince { get; set; }
    }
}
