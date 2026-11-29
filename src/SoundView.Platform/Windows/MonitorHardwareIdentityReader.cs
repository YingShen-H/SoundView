using SoundView.Core.Models;
using System.Text;

namespace SoundView.Platform.Windows;

internal sealed record WmiMonitorIdentityReading(
    string InstanceName, string? ManufacturerName, string? ProductCode, string? SerialNumber);

internal sealed record MonitorIdentityMetadata(string DisplayName, MonitorHardwareIdentity HardwareIdentity);

internal sealed class MonitorHardwareIdentityReader
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TopologyRetryInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    private readonly object _gate = new();
    private readonly Func<IReadOnlyList<WmiMonitorIdentityReading>> _readSource;
    private readonly TimeProvider _timeProvider;
    private readonly HashSet<string> _knownCollisions = new(StringComparer.Ordinal);
    private IReadOnlyList<WmiMonitorIdentityReading> _readings = [];
    private string? _topology;
    private DateTimeOffset? _lastAttempt;
    private DateTimeOffset _nextRefresh;
    private bool _topologyNeedsRefresh;
    private int _invalidationGeneration;
    private int _appliedInvalidationGeneration;

    internal MonitorHardwareIdentityReader(
        Func<IReadOnlyList<WmiMonitorIdentityReading>>? readSource = null,
        TimeProvider? timeProvider = null)
    {
        _readSource = readSource ?? WmiMonitorIdentitySource.Read;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    // Window notifications must never wait for a WMI query holding the reader lock.
    internal void Invalidate() => Interlocked.Increment(ref _invalidationGeneration);

    internal IReadOnlyDictionary<string, MonitorIdentityMetadata> Read(IReadOnlyList<ActiveDisplayTarget> targets)
    {
        var topology = string.Join("\n", targets.Select(target =>
                $"{Encode(target.SessionDisplayName)}.{Encode(MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.MonitorDevicePath))}.{target.IsPhysical}")
            .Order(StringComparer.Ordinal));
        lock (_gate)
        {
            ApplyPendingInvalidation();
            var capturedGeneration = _appliedInvalidationGeneration;
            var now = _timeProvider.GetUtcNow();
            if (!string.Equals(topology, _topology, StringComparison.Ordinal))
            {
                // Never apply a previous topology's WMI snapshot to a newly attached target.
                _topology = topology;
                _readings = [];
                _topologyNeedsRefresh = true;
            }

            var topologyRetryDue = _topologyNeedsRefresh
                && (!_lastAttempt.HasValue || now - _lastAttempt.Value >= TopologyRetryInterval);
            if (targets.Any(target => target.IsPhysical)
                && (topologyRetryDue || (!_topologyNeedsRefresh && now >= _nextRefresh)))
            {
                _lastAttempt = now;
                _topologyNeedsRefresh = false;
                _nextRefresh = now + RetryInterval;
                try
                {
                    var readings = _readSource();
                    if (readings.Count > 0)
                    {
                        _readings = readings;
                    }

                    var knownPaths = readings.Select(reading => MonitorDeviceIdentity.NormalizeDeviceInstancePath(reading.InstanceName))
                        .ToHashSet(StringComparer.Ordinal);
                    if (targets.Where(target => target.IsPhysical).All(target => knownPaths.Contains(
                        MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.MonitorDevicePath))))
                    {
                        _nextRefresh = now + RefreshInterval;
                    }
                }
                catch (Exception)
                {
                    // Keep previously confirmed metadata for this unchanged topology and retry later.
                }
            }

            // A device change during the query makes its result stale even when the path is reused.
            ApplyPendingInvalidation();
            var snapshotInvalidated = capturedGeneration != _appliedInvalidationGeneration;
            var metadata = Build(targets, _readings, out var currentCollisions);
            _knownCollisions.UnionWith(currentCollisions);
            var collisionEvidence = _knownCollisions.Order(StringComparer.Ordinal).ToArray();
            return metadata.ToDictionary(pair => pair.Key, pair =>
                pair.Value with
                {
                    HardwareIdentity = pair.Value.HardwareIdentity with
                    {
                        HardwareId = snapshotInvalidated ? null : pair.Value.HardwareIdentity.HardwareId,
                        ConnectionId = snapshotInvalidated ? null : pair.Value.HardwareIdentity.ConnectionId,
                        IsAmbiguous = snapshotInvalidated || pair.Value.HardwareIdentity.IsAmbiguous
                            || pair.Value.HardwareIdentity.HardwareId is string hardwareId && _knownCollisions.Contains(hardwareId),
                        CollidingHardwareIds = collisionEvidence.Length == 0 ? null : collisionEvidence
                    }
                }, StringComparer.OrdinalIgnoreCase);
        }
    }

    private void ApplyPendingInvalidation()
    {
        var generation = Volatile.Read(ref _invalidationGeneration);
        if (generation != _appliedInvalidationGeneration)
        {
            _appliedInvalidationGeneration = generation;
            _readings = [];
            _lastAttempt = null;
            _topologyNeedsRefresh = true;
        }
    }

    internal static IReadOnlyDictionary<string, MonitorIdentityMetadata> Build(
        IReadOnlyList<ActiveDisplayTarget> targets,
        IReadOnlyList<WmiMonitorIdentityReading> readings) => Build(targets, readings, out _);

    private static IReadOnlyDictionary<string, MonitorIdentityMetadata> Build(
        IReadOnlyList<ActiveDisplayTarget> targets,
        IReadOnlyList<WmiMonitorIdentityReading> readings,
        out IReadOnlyList<string> collidingHardwareIds)
    {
        var readingsByPath = readings
            .GroupBy(reading => MonitorDeviceIdentity.NormalizeDeviceInstancePath(reading.InstanceName), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var identitiesByPath = new Dictionary<string, MonitorHardwareIdentity>(StringComparer.Ordinal);
        foreach (var target in targets.Where(target => target.IsPhysical))
        {
            var connectionId = MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.MonitorDevicePath);
            if (!IsConnectionPath(connectionId))
            {
                continue;
            }

            string? hardwareId = null;
            if (readingsByPath.TryGetValue(connectionId, out var matchingReadings))
            {
                var keys = matchingReadings.Select(reading => MonitorDeviceIdentity.CreateHardwareId(
                        reading.ManufacturerName, reading.ProductCode, reading.SerialNumber))
                    .Distinct(StringComparer.Ordinal).ToArray();
                if (keys.Length == 1)
                {
                    hardwareId = keys[0];
                }
            }

            identitiesByPath[connectionId] = new MonitorHardwareIdentity(hardwareId, connectionId);
        }

        var duplicateHardwareIds = identitiesByPath.Values
            .Where(identity => identity.HardwareId is not null)
            .GroupBy(identity => identity.HardwareId!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        // Preserve all collisions before logical clone sources hide their physical identities.
        collidingHardwareIds = duplicateHardwareIds.Order(StringComparer.Ordinal).ToArray();
        var sharedConnections = targets.GroupBy(target =>
                MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.MonitorDevicePath), StringComparer.Ordinal)
            .Where(group => group.Select(target => target.SessionDisplayName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, MonitorIdentityMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in targets.GroupBy(target => target.SessionDisplayName, StringComparer.OrdinalIgnoreCase))
        {
            var physicalTargets = group.DistinctBy(target =>
                MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.MonitorDevicePath), StringComparer.Ordinal).ToArray();
            if (physicalTargets.Length > 1 || physicalTargets.Any(target => sharedConnections.Contains(
                MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.MonitorDevicePath))))
            {
                var collisions = physicalTargets
                    .Select(target => MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.MonitorDevicePath))
                    .Where(identitiesByPath.ContainsKey)
                    .Select(path => identitiesByPath[path].HardwareId)
                    .Where(hardwareId => hardwareId is not null && duplicateHardwareIds.Contains(hardwareId))
                    .Select(hardwareId => hardwareId!)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                result[group.Key] = new MonitorIdentityMetadata("复制显示",
                    new MonitorHardwareIdentity(null, null, true, collisions.Length == 0 ? null : collisions));
                continue;
            }

            var target = physicalTargets[0];
            var path = MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.MonitorDevicePath);
            var identity = target.IsPhysical && identitiesByPath.TryGetValue(path, out var matched)
                ? matched
                : new MonitorHardwareIdentity(null, null);
            if (identity.HardwareId is not null && duplicateHardwareIds.Contains(identity.HardwareId))
            {
                identity = identity with { IsAmbiguous = true };
            }

            var displayName = string.IsNullOrWhiteSpace(target.FriendlyName)
                ? target.IsInternal ? "内置屏幕"
                    : identity.ConnectionId is not null ? path.Split('\\')[1] : target.SessionDisplayName
                : target.FriendlyName;
            result[group.Key] = new MonitorIdentityMetadata(displayName, identity);
        }

        return result;
    }

    private static bool IsConnectionPath(string path) => MonitorDeviceIdentity.IsPhysicalDisplay(path)
        && path.Split('\\') is { Length: >= 3 } parts
        && parts.All(part => !string.IsNullOrWhiteSpace(part));

    private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}
