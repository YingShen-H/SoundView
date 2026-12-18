using AFMedia.Components.Plugins;
using AFMedia.Layout.Models;

namespace AFMedia.Services;

public sealed record WirelessBatteryLayoutRemovalResult(LayoutDocument Document, int RemovedWidgetCount, int ClearedCarouselExclusionCount);

/// <summary>Removes a retired device's explicit battery widgets and carousel exclusions.</summary>
public static class WirelessBatteryDeviceLayoutRemoval
{
    public static WirelessBatteryLayoutRemovalResult Remove(LayoutDocument document, string deviceKey)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        var removed = 0;
        var exclusions = 0;
        var horizontal = CleanProfile(document.Horizontal, deviceKey, ref removed, ref exclusions);
        var vertical = CleanProfile(document.Vertical, deviceKey, ref removed, ref exclusions);
        var updated = removed == 0 && exclusions == 0 ? document : document with { Horizontal = horizontal, Vertical = vertical };
        return new(updated, removed, exclusions);
    }

    private static LayoutProfile CleanProfile(LayoutProfile profile, string key, ref int removed, ref int exclusions)
    {
        var containers = new LayoutContainerElement[profile.Containers.Count];
        for (var index = 0; index < containers.Length; index++)
            containers[index] = CleanContainer(profile.Containers[index], key, ref removed, ref exclusions);
        var collapses = new LayoutCollapseContainer[profile.CollapseContainers.Count];
        for (var index = 0; index < collapses.Length; index++)
        {
            var collapse = profile.CollapseContainers[index];
            collapses[index] = collapse with { ExpandedSlot = CleanSlot(collapse.ExpandedSlot, key, ref removed, ref exclusions) };
        }
        return containers.SequenceEqual(profile.Containers) && collapses.SequenceEqual(profile.CollapseContainers)
            ? profile : profile with { Containers = containers, CollapseContainers = collapses };
    }

    private static LayoutContainerElement CleanContainer(LayoutContainerElement container, string key, ref int removed, ref int exclusions)
    {
        var primary = CleanSlot(container.PrimarySlot, key, ref removed, ref exclusions);
        var secondary = CleanSlot(container.SecondarySlot, key, ref removed, ref exclusions);
        var triggered = CleanSlot(container.TriggeredSlot ?? LayoutSlot.Empty("triggered"), key, ref removed, ref exclusions);
        if (ReferenceEquals(primary, container.PrimarySlot) && ReferenceEquals(secondary, container.SecondarySlot) &&
            ReferenceEquals(triggered, container.TriggeredSlot)) return container;
        return container with { PrimarySlot = primary, SecondarySlot = secondary, TriggeredSlot = triggered };
    }

    private static LayoutSlot CleanSlot(LayoutSlot slot, string key, ref int removed, ref int exclusions)
    {
        var children = new List<LayoutElement>(slot.Children.Count);
        var changed = false;
        foreach (var child in slot.Children)
        {
            if (child is LayoutWidgetElement { TypeId: "plugin.wireless-battery",
                Settings: WirelessBatteryWidgetSettings { MatchMode: WirelessBatteryMatchMode.SpecificDevice, TargetDeviceKey: { } target } } &&
                IsSameDeviceKey(target, key))
            { removed++; changed = true; continue; }
            var cleaned = child switch
            {
                LayoutWidgetElement { TypeId: "plugin.wireless-battery",
                    Settings: WirelessBatteryWidgetSettings { ExcludedDeviceKeys: { Length: > 0 } excluded } } widget =>
                    CleanCarousel(widget, excluded, key, ref exclusions),
                LayoutContainerElement nested => CleanContainer(nested, key, ref removed, ref exclusions),
                _ => child
            };
            changed |= !ReferenceEquals(cleaned, child);
            children.Add(cleaned);
        }
        return changed ? slot with { Children = children } : slot;
    }

    private static bool IsSameDeviceKey(string candidate, string key) =>
        string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase) ||
        candidate.Length > key.Length && candidate.StartsWith(key, StringComparison.OrdinalIgnoreCase) &&
        candidate[key.Length] == '#';

    private static LayoutWidgetElement CleanCarousel(LayoutWidgetElement widget, string[] excluded, string key, ref int exclusions)
    {
        var remaining = excluded.Where(item => !IsSameDeviceKey(item, key)).ToArray();
        exclusions += excluded.Length - remaining.Length;
        if (remaining.Length == excluded.Length) return widget;
        return widget with { Settings = ((WirelessBatteryWidgetSettings)widget.Settings) with
            { ExcludedDeviceKeys = remaining.Length == 0 ? null : remaining } };
    }
}
