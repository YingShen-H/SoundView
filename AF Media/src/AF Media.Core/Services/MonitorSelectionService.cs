using AFMedia.Models;
using SoundView.Core.Models;
using SoundView.Core.Routing;

namespace AFMedia.Services;

public static class MonitorSelectionService
{
    public static MonitorInfo? Resolve(WindowSettings settings, IReadOnlyList<MonitorInfo> monitors)
    {
        if (settings.PreferredMonitor is not { } selection)
        {
            return settings.PreferredScreenIndex == 0
                ? monitors.FirstOrDefault(monitor => monitor.IsPrimary)
                : null;
        }

        var mappings = Synchronize(selection, monitors);
        var saved = mappings[0];
        if (!saved.IsPresent || saved.RequiresConfirmation || saved.HardwareIdentity is not { } identity)
        {
            return null;
        }

        var matches = monitors.Where(monitor =>
            StringComparer.OrdinalIgnoreCase.Equals(monitor.Id, saved.MonitorId)).ToArray();
        return matches.Length == 1
            ? matches[0] with { HardwareIdentity = WithCollisionEvidence(identity, mappings) }
            : null;
    }

    public static MonitorSelection? CreateSelection(MonitorInfo monitor)
    {
        var identity = NormalizeIdentity(monitor.HardwareIdentity);
        return identity is not null && MonitorBindingResolver.CanBind(identity)
            ? new MonitorSelection(monitor.DisplayName, identity)
            : null;
    }

    public static WindowSettings? SelectMonitor(
        WindowSettings settings,
        MonitorInfo monitor,
        int displayNumber,
        IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (displayNumber < 0 ||
            monitors.Count(candidate => StringComparer.OrdinalIgnoreCase.Equals(candidate.Id, monitor.Id)) != 1 ||
            CreateSelection(monitor) is not { } selection)
        {
            return null;
        }

        var nextSettings = settings with
        {
            PreferredScreenIndex = displayNumber,
            PreferredMonitor = NormalizeSelection(selection, monitors)
        };
        return Resolve(nextSettings, monitors) is { } resolved &&
            StringComparer.OrdinalIgnoreCase.Equals(resolved.Id, monitor.Id)
            ? nextSettings
            : null;
    }

    public static string? GetPlacementKey(MonitorHardwareIdentity? identity)
    {
        identity = NormalizeIdentity(identity);
        if (identity is { IsAmbiguous: false, HardwareId: { } hardwareId })
        {
            // Hardware IDs contain case-sensitive encoded EDID fields.
            return "hardware:" + hardwareId;
        }

        return identity?.ConnectionId is { } connectionId ? "connection:" + connectionId : null;
    }

    public static bool RequiresMonitorConfirmation(WindowSettings settings) =>
        settings.PreferredMonitor is { } selection
            ? !MonitorBindingResolver.CanBind(NormalizeIdentity(selection.Identity))
            : settings.PreferredScreenIndex > 0;

    /// <summary>
    /// 保存同步后的身份和碰撞知识，目标离线时也保留。调用方在快照变化后持久化返回值。
    /// Retains synchronized identity and collision evidence, including while the selected monitor is offline.
    /// </summary>
    public static MonitorSelection? NormalizeSelection(MonitorSelection? selection, IReadOnlyList<MonitorInfo> monitors)
    {
        if (selection is null)
        {
            return null;
        }

        var mappings = Synchronize(selection, monitors);
        var saved = mappings[0];
        var identity = WithCollisionEvidence(saved.HardwareIdentity ?? new(null, null, true), mappings);
        return new MonitorSelection(saved.MonitorName ?? string.Empty, NormalizeIdentity(identity)!);
    }

    private static IReadOnlyList<MonitorDeviceMapping> Synchronize(MonitorSelection selection, IReadOnlyList<MonitorInfo> monitors)
    {
        var identity = NormalizeIdentity(selection.Identity);
        var snapshot = PrepareSnapshot(monitors);
        if (identity is { HardwareId: null, ConnectionId: { } connectionId })
        {
            var connectedIdentity = snapshot.Select(monitor => monitor.HardwareIdentity)
                .SingleOrDefault(candidate => StringComparer.OrdinalIgnoreCase.Equals(candidate?.ConnectionId, connectionId));
            if (connectedIdentity?.HardwareId is { } hardwareId && !string.IsNullOrWhiteSpace(hardwareId))
            {
                identity = identity with { HardwareId = hardwareId };
            }
        }

        var saved = new MonitorDeviceMapping(string.Empty, selection.DisplayName, null, false,
            HardwareIdentity: identity, RequiresConfirmation: !MonitorBindingResolver.CanBind(identity));
        return MonitorBindingResolver.Synchronize([saved], snapshot);
    }

    private static IReadOnlyList<MonitorInfo> PrepareSnapshot(IReadOnlyList<MonitorInfo> monitors)
    {
        var logicalSources = monitors.GroupBy(monitor => monitor.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var duplicateConnections = monitors.Select(monitor => monitor.HardwareIdentity?.ConnectionId)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .GroupBy(path => path!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (logicalSources.Length == monitors.Count && duplicateConnections.Count == 0)
        {
            return monitors;
        }

        // Preserve serial collisions before hiding identities for unusable topology entries.
        var identities = monitors.Select(monitor => monitor.HardwareIdentity).ToArray();
        var duplicateHardware = identities.Where(identity => !string.IsNullOrWhiteSpace(identity?.HardwareId))
            .GroupBy(identity => identity!.HardwareId!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key);
        var collisions = KnownCollisions(identities).Concat(duplicateHardware)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var unbindable = new MonitorHardwareIdentity(null, null, true, collisions.Length == 0 ? null : collisions);

        return logicalSources.Select(group =>
        {
            var monitor = group.First();
            var sharedConnection = monitor.HardwareIdentity?.ConnectionId is { } path && duplicateConnections.Contains(path);
            return group.Count() > 1 || sharedConnection ? monitor with { HardwareIdentity = unbindable } : monitor;
        }).ToArray();
    }

    private static MonitorHardwareIdentity WithCollisionEvidence(
        MonitorHardwareIdentity identity, IReadOnlyList<MonitorDeviceMapping> mappings)
    {
        var collisions = KnownCollisions(mappings.Select(mapping => mapping.HardwareIdentity))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return identity with { CollidingHardwareIds = collisions.Length == 0 ? null : collisions };
    }

    private static IEnumerable<string> KnownCollisions(IEnumerable<MonitorHardwareIdentity?> identities) =>
        identities.SelectMany(identity => identity is { IsAmbiguous: true, HardwareId: { } hardwareId }
                ? (identity.CollidingHardwareIds ?? []).Append(hardwareId)
                : identity?.CollidingHardwareIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id));

    private static MonitorHardwareIdentity? NormalizeIdentity(MonitorHardwareIdentity? identity) => identity is null
        ? null
        : identity with
        {
            HardwareId = string.IsNullOrWhiteSpace(identity.HardwareId) ? null : identity.HardwareId.Trim(),
            ConnectionId = string.IsNullOrWhiteSpace(identity.ConnectionId) ? null : identity.ConnectionId.Trim().ToUpperInvariant(),
            IsAmbiguous = identity.IsAmbiguous || identity.HardwareId is { } hardwareId &&
                identity.CollidingHardwareIds?.Contains(hardwareId, StringComparer.Ordinal) == true
        };
}
