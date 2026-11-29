using SoundView.Core.Models;

namespace SoundView.Core.Routing;

public static class MonitorBindingResolver
{
    public static IReadOnlyList<MonitorDeviceMapping> Synchronize(
        IReadOnlyList<MonitorDeviceMapping> savedMappings,
        IReadOnlyList<MonitorInfo> monitors)
    {
        // One logical source can represent several clone targets. It cannot inherit
        // the binding of whichever target happens to be enumerated first.
        var current = monitors
            .GroupBy(monitor => monitor.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Count() == 1
                ? group.First()
                : group.First() with { HardwareIdentity = new(null, null, true) })
            .ToArray();
        var ambiguousHardware = new HashSet<string>(StringComparer.Ordinal);
        RememberAmbiguity(savedMappings.Select(mapping => mapping.HardwareIdentity), ambiguousHardware);
        RememberAmbiguity(current.Select(monitor => monitor.HardwareIdentity), ambiguousHardware);

        var result = savedMappings.Select(mapping => mapping with
        {
            IsPresent = false,
            HardwareIdentity = WithRememberedAmbiguity(mapping.HardwareIdentity, ambiguousHardware),
            RequiresConfirmation = mapping.RequiresConfirmation || mapping.HardwareIdentity is null
        }).ToList();
        var identities = current.Select(monitor =>
            WithRememberedAmbiguity(monitor.HardwareIdentity, ambiguousHardware)).ToArray();
        var matched = Enumerable.Repeat(-1, current.Length).ToArray();
        var used = new bool[savedMappings.Count];

        // Reserve reliable hardware matches across the whole snapshot before paths.
        // Otherwise an unidentified screen on an old port could steal a moved screen.
        for (var monitorIndex = 0; monitorIndex < current.Length; monitorIndex++)
        {
            var identity = identities[monitorIndex];
            if (identity is not { IsAmbiguous: false } || !HasValue(identity.HardwareId))
            {
                continue;
            }

            Match(monitorIndex, saved =>
                saved is { IsAmbiguous: false } && SameHardwareId(saved.HardwareId, identity.HardwareId));
        }

        for (var monitorIndex = 0; monitorIndex < current.Length; monitorIndex++)
        {
            if (matched[monitorIndex] >= 0)
            {
                continue;
            }

            var identity = identities[monitorIndex];
            if (CanBind(identity) && HasValue(identity!.ConnectionId))
            {
                Match(monitorIndex, saved => CanBind(saved)
                    && SameId(saved!.ConnectionId, identity.ConnectionId)
                    && SameHardwareKnowledge(saved.HardwareId, identity.HardwareId));
            }

            if (matched[monitorIndex] < 0 && !CanBind(identity))
            {
                // Unknown rows carry no binding. Reuse their placeholder even after
                // an offline snapshot, while null legacy identities stay untouched.
                for (var savedIndex = 0; savedIndex < savedMappings.Count; savedIndex++)
                {
                    var saved = savedMappings[savedIndex];
                    if (!used[savedIndex] && saved.HardwareIdentity is not null
                        && !CanBind(saved.HardwareIdentity)
                        && saved.OutputDeviceId is null && saved.SavedOutputDeviceName is null
                        && SameId(saved.MonitorId, current[monitorIndex].Id))
                    {
                        matched[monitorIndex] = savedIndex;
                        used[savedIndex] = true;
                        break;
                    }
                }
            }
        }

        for (var monitorIndex = 0; monitorIndex < current.Length; monitorIndex++)
        {
            var monitor = current[monitorIndex];
            var identity = identities[monitorIndex];
            var savedIndex = matched[monitorIndex];
            if (savedIndex >= 0)
            {
                var saved = result[savedIndex];
                result[savedIndex] = saved with
                {
                    MonitorId = monitor.Id,
                    MonitorName = monitor.DisplayName,
                    IsPresent = true,
                    HardwareIdentity = MergeIdentity(saved.HardwareIdentity, identity)
                };
            }
            else
            {
                var requiresConfirmation = identity?.IsAmbiguous == true || savedMappings.Any(saved =>
                    saved.HardwareIdentity is null
                    || SameId(saved.MonitorId, monitor.Id)
                    || SameId(saved.HardwareIdentity.ConnectionId, identity?.ConnectionId));
                result.Add(new MonitorDeviceMapping(monitor.Id, monitor.DisplayName, null, true,
                    HardwareIdentity: identity ?? new(null, null), RequiresConfirmation: requiresConfirmation));
            }
        }

        return result;

        void Match(int monitorIndex, Func<MonitorHardwareIdentity?, bool> predicate)
        {
            var candidates = Enumerable.Range(0, result.Count)
                .Where(index => !used[index] && predicate(result[index].HardwareIdentity)).ToArray();
            var confirmed = candidates.Where(index => !result[index].RequiresConfirmation).ToArray();
            var online = candidates.Where(index => savedMappings[index].IsPresent).ToArray();

            // Preserve an explicit choice across offline snapshots. A pending row
            // can use its unique previous online slot while the user is choosing.
            var candidate = candidates.Length == 1 ? candidates[0]
                : confirmed.Length == 1 ? confirmed[0]
                : confirmed.Length == 0 && online.Length == 1 ? online[0]
                : -1;
            if (candidate >= 0)
            {
                matched[monitorIndex] = candidate;
                used[candidate] = true;
            }
            else if (candidates.Length > 1)
            {
                // Quarantine only this identity's conflicting records; the next
                // explicit choice then becomes its sole confirmed candidate.
                foreach (var index in candidates)
                {
                    result[index] = result[index] with { RequiresConfirmation = true };
                }
            }
        }
    }

    public static bool CanBind(MonitorHardwareIdentity? identity)
        => identity is not null && (HasValue(identity.ConnectionId)
            || (!identity.IsAmbiguous && HasValue(identity.HardwareId)));

    private static void RememberAmbiguity(
        IEnumerable<MonitorHardwareIdentity?> identities,
        HashSet<string> ambiguousHardware)
    {
        var snapshot = identities.ToArray();
        foreach (var hardwareId in snapshot.SelectMany(identity => identity?.CollidingHardwareIds ?? []))
        {
            if (HasValue(hardwareId))
            {
                ambiguousHardware.Add(hardwareId);
            }
        }

        foreach (var group in snapshot.Where(identity => HasValue(identity?.HardwareId))
                     .GroupBy(identity => identity!.HardwareId!, StringComparer.Ordinal))
        {
            if (group.Count() > 1 || group.Any(identity => identity!.IsAmbiguous))
            {
                ambiguousHardware.Add(group.Key);
            }
        }
    }

    private static MonitorHardwareIdentity? WithRememberedAmbiguity(
        MonitorHardwareIdentity? identity,
        HashSet<string> ambiguousHardware)
        => identity is not null && HasValue(identity.HardwareId) && ambiguousHardware.Contains(identity.HardwareId!)
            ? identity with { IsAmbiguous = true }
            : identity;

    private static MonitorHardwareIdentity? MergeIdentity(
        MonitorHardwareIdentity? saved,
        MonitorHardwareIdentity? current)
        => current is null ? saved : current with
        {
            HardwareId = HasValue(current.HardwareId) ? current.HardwareId : saved?.HardwareId,
            ConnectionId = HasValue(current.ConnectionId) ? current.ConnectionId : saved?.ConnectionId,
            IsAmbiguous = current.IsAmbiguous || saved?.IsAmbiguous == true,
            CollidingHardwareIds = MergeCollisionEvidence(saved?.CollidingHardwareIds, current.CollidingHardwareIds)
        };

    private static IReadOnlyList<string>? MergeCollisionEvidence(
        IReadOnlyList<string>? saved,
        IReadOnlyList<string>? current)
    {
        var evidence = (saved ?? []).Concat(current ?? []).Where(HasValue)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return evidence.Length == 0 ? null : evidence;
    }

    private static bool SameHardwareKnowledge(string? saved, string? current)
        => !HasValue(saved) && !HasValue(current) || SameHardwareId(saved, current);

    private static bool SameHardwareId(string? first, string? second)
        => HasValue(first) && HasValue(second) && StringComparer.Ordinal.Equals(first, second);

    private static bool SameId(string? first, string? second)
        => HasValue(first) && HasValue(second) && StringComparer.OrdinalIgnoreCase.Equals(first, second);

    private static bool HasValue(string? value) => !string.IsNullOrWhiteSpace(value);
}
