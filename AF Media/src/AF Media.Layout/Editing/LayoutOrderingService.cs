using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;
using AFMedia.Components.Abstractions;
using AFMedia.Services;

namespace AFMedia.Layout.Editing;

/// <summary>
/// Immutable sibling ordering and widget relocation operations for the editor.
/// </summary>
public static class LayoutOrderingService
{
    public static bool TryReorderTopLevel(
        LayoutProfile profile,
        string sourceId,
        string targetId,
        out LayoutProfile updated)
    {
        if (TryReorderList(profile.Containers, sourceId, targetId, out var containers))
        {
            updated = profile with { Containers = containers };
            return true;
        }

        if (TryReorderList(profile.CollapseContainers, sourceId, targetId, out var collapses))
        {
            updated = profile with { CollapseContainers = collapses };
            return true;
        }

        updated = profile;
        return false;
    }

    public static bool TryRelocateWidget(
        LayoutProfile profile,
        string instanceId,
        string targetContainerId,
        LayoutSlotKind targetSlot,
        out LayoutProfile updated,
        IComponentSettingsMapper? settingsMapper = null) =>
        TryRelocateWidget(
            profile,
            instanceId,
            targetContainerId,
            targetSlot,
            targetBounds: null,
            out updated,
            settingsMapper);

    /// <summary>
    /// Moves a widget to a slot and optionally assigns an exact local-grid rectangle.
    /// A same-slot, same-rectangle drop is a no-op so it does not create undo history.
    /// </summary>
    public static bool TryRelocateWidget(
        LayoutProfile profile,
        string instanceId,
        string targetContainerId,
        LayoutSlotKind targetSlot,
        LayoutGridRect? targetBounds,
        out LayoutProfile updated,
        IComponentSettingsMapper? settingsMapper = null)
    {
        if (LayoutGridConstraintService.FindAny(profile, instanceId) is not LayoutWidgetElement widget)
        {
            updated = profile;
            return false;
        }

        var hasExplicitBounds = targetBounds is not null;
        var sourceOwner = FindWidgetOwner(profile, instanceId);
        var localBounds = targetBounds ?? widget.GridBounds ?? LayoutGridRect.Unit(0, 0);
        if (!hasExplicitBounds &&
            sourceOwner is { } currentOwner &&
            string.Equals(currentOwner.ContainerId, targetContainerId, StringComparison.Ordinal) &&
            currentOwner.SlotKind == targetSlot)
        {
            updated = profile;
            return false;
        }

        if (hasExplicitBounds &&
            sourceOwner is { } owner &&
            string.Equals(owner.ContainerId, targetContainerId, StringComparison.Ordinal) &&
            owner.SlotKind == targetSlot &&
            widget.GridBounds == localBounds)
        {
            updated = profile;
            return false;
        }

        var removed = LayoutGridConstraintService.TryRemove(profile, instanceId);
        if (!removed.Success || removed.Updated is not { } withoutWidget)
        {
            updated = profile;
            return false;
        }

        if (!hasExplicitBounds)
        {
            var autoPlaced = LayoutGridConstraintService.TryAddWidget(
                withoutWidget,
                targetContainerId,
                targetSlot,
                widget with { GridBounds = null },
                settingsMapper);
            updated = autoPlaced.Updated ?? profile;
            return autoPlaced.Success;
        }

        if (targetSlot == LayoutSlotKind.Expanded &&
            LayoutGridConstraintService.FindCollapse(withoutWidget, targetContainerId) is { } collapse)
        {
            var collapseCandidate = withoutWidget with
            {
                CollapseContainers = withoutWidget.CollapseContainers.Select(item => item.InstanceId == collapse.InstanceId
                    ? item with
                    {
                        ExpandedSlot = collapse.ExpandedSlot with
                        {
                            Children = collapse.ExpandedSlot.Children
                                .Append(widget with { GridBounds = localBounds })
                                .ToArray()
                        }
                    }
                    : item).ToArray()
            };
            if (LayoutGridConstraintService.ValidateProfile(collapseCandidate, settingsMapper).Count == 0)
            {
                updated = collapseCandidate;
                return true;
            }

            updated = profile;
            return false;
        }

        var target = LayoutGridConstraintService.FindContainer(withoutWidget, targetContainerId);
        if (target is null || targetSlot == LayoutSlotKind.Expanded ||
            targetSlot is (LayoutSlotKind.Secondary or LayoutSlotKind.Triggered) &&
            target.ContainerKind != LayoutContainerKind.HoverSwitch)
        {
            updated = profile;
            return false;
        }

        var slot = target.GetSlot(targetSlot);
        var candidateWidget = widget with { GridBounds = localBounds };
        var candidate = withoutWidget with
        {
            Containers = withoutWidget.Containers.Select(item => item.InstanceId == target.InstanceId
                ? targetSlot switch
                {
                    LayoutSlotKind.Secondary => item with
                    {
                        SecondarySlot = slot with { Children = slot.Children.Append(candidateWidget).ToArray() }
                    },
                    LayoutSlotKind.Triggered => item with
                    {
                        TriggeredSlot = slot with { Children = slot.Children.Append(candidateWidget).ToArray() }
                    },
                    _ => item with
                    {
                        PrimarySlot = slot with { Children = slot.Children.Append(candidateWidget).ToArray() }
                    }
                }
                : item).ToArray()
        };
        var errors = LayoutGridConstraintService.ValidateProfile(candidate, settingsMapper);
        if (errors.Count != 0)
        {
            updated = profile;
            return false;
        }

        updated = candidate;
        return true;
    }

    private static (string ContainerId, LayoutSlotKind SlotKind)? FindWidgetOwner(
        LayoutProfile profile,
        string instanceId)
    {
        foreach (var container in profile.Containers)
        {
            if (container.PrimarySlot.Children.Any(child =>
                    string.Equals(child.InstanceId, instanceId, StringComparison.Ordinal)))
            {
                return (container.InstanceId, LayoutSlotKind.Primary);
            }

            if (container.SecondarySlot.Children.Any(child =>
                    string.Equals(child.InstanceId, instanceId, StringComparison.Ordinal)))
            {
                return (container.InstanceId, LayoutSlotKind.Secondary);
            }

            if (container.TriggeredSlot?.Children.Any(child =>
                    string.Equals(child.InstanceId, instanceId, StringComparison.Ordinal)) == true)
            {
                return (container.InstanceId, LayoutSlotKind.Triggered);
            }
        }

        foreach (var collapse in profile.CollapseContainers)
        {
            if (collapse.ExpandedSlot.Children.Any(child =>
                    string.Equals(child.InstanceId, instanceId, StringComparison.Ordinal)))
            {
                return (collapse.InstanceId, LayoutSlotKind.Expanded);
            }
        }

        return null;
    }

    private static bool TryReorderList<T>(IReadOnlyList<T> source, string sourceId, string targetId, out IReadOnlyList<T> updated)
    {
        var items = source.ToList();
        var sourceIndex = items.FindIndex(item => GetId(item) == sourceId);
        var targetIndex = items.FindIndex(item => GetId(item) == targetId);
        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex)
        {
            updated = source;
            return false;
        }

        var item = items[sourceIndex];
        items.RemoveAt(sourceIndex);
        if (sourceIndex < targetIndex)
        {
            targetIndex--;
        }
        items.Insert(targetIndex, item);
        updated = items.ToArray();
        return true;
    }

    private static string? GetId<T>(T item) => item switch
    {
        LayoutElement element => element.InstanceId,
        LayoutCollapseContainer collapse => collapse.InstanceId,
        _ => null
    };
}
