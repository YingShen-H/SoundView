using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Services;

namespace AFMedia.Layout.Editing;

/// <summary>
/// Pure, immutable edits for widget and container properties. Skin assignment
/// remains in the WPF/Core adapter because it depends on the skin catalog.
/// </summary>
public static class LayoutPropertyEditService
{
    public static bool TryClearPrimaryContent(LayoutProfile profile, string containerId, out LayoutProfile updated) =>
        TryUpdateElement(profile, containerId, element =>
            element is LayoutContainerElement { ContainerKind: LayoutContainerKind.HoverSwitch } container
                ? container with { PrimarySlot = container.PrimarySlot with { Children = [] } }
                : element, out updated);

    public static bool TryUpdateWidgetSettings(
        LayoutProfile profile,
        string instanceId,
        WidgetSettings settings,
        out LayoutProfile updated)
    {
        if (settings is WirelessBatteryWidgetSettings next &&
            LayoutElementQueryService.Find(profile, instanceId) is LayoutWidgetElement
            { Settings: WirelessBatteryWidgetSettings previous, GridBounds: { } bounds } widget &&
            (previous.DisplayMode != next.DisplayMode ||
             (next.DisplayMode != WirelessBatteryDisplayMode.IconAndPercent &&
              (previous.FontSizeDip != next.FontSizeDip || previous.IconStyle != next.IconStyle))))
        {
            var combined = previous.DisplayMode == WirelessBatteryDisplayMode.IconAndPercent
                ? new BatteryGridSize(bounds.Width, bounds.Height)
                : previous.CombinedSize;
            var compact = next.DisplayMode != WirelessBatteryDisplayMode.IconAndPercent;
            settings = next with { CombinedSize = compact ? combined : null };
            var (width, height) = WidgetMeasurementService.MeasureRequiredCells(profile, widget with { Settings = settings });
            if (!compact && combined is { Width: > 0 and <= LayoutGridSettings.MaximumColumns,
                                           Height: > 0 and <= LayoutGridSettings.MaximumRows })
            {
                (width, height) = (combined.Width, combined.Height);
            }

            // The released cells may now belong to another widget. Use the editor's
            // boundary solver, keeping the origin, siblings and container fixed.
            var resize = LayoutGridConstraintService.TryResizeToBoundary(profile, instanceId,
                0, 0, width - bounds.Width, height - bounds.Height,
                expandWidgetOwner: false, reflowAdjacentContainers: false);
            profile = resize.Updated ?? profile;
        }

        return TryUpdateElement(profile, instanceId,
            element => element is LayoutWidgetElement widget
                ? widget with { Settings = settings }
                : element,
            out updated);
    }

    public static bool TryResetWidgetProperties(
        LayoutProfile profile,
        string instanceId,
        out LayoutProfile updated,
        IComponentSettingsMapper? settingsMapper = null) =>
        TryUpdateElement(profile, instanceId, element =>
        {
            if (element is not LayoutWidgetElement widget)
            {
                return element;
            }

            var mapper = settingsMapper ?? ComponentDefinitionAdapter.Default;
            if (!mapper.TryCreateDefaultSettings(widget.TypeId, out var defaults))
            {
                return element;
            }
            defaults = (defaults, widget.Settings) switch
            {
                (CommandWidgetSettings defaultCommand, CommandWidgetSettings currentCommand) =>
                    defaultCommand with { Command = currentCommand.Command },
                (MediaTextWidgetSettings defaultText, MediaTextWidgetSettings currentText) =>
                    defaultText with { TextKind = currentText.TextKind },
                (WirelessBatteryWidgetSettings defaultBattery, WirelessBatteryWidgetSettings battery) =>
                    defaultBattery with
                    {
                        MatchMode = battery.MatchMode,
                        DeviceCategory = battery.DeviceCategory,
                        TargetDeviceKey = battery.TargetDeviceKey,
                        TargetDeviceName = battery.TargetDeviceName
                    },
                _ => defaults
            };
            return widget with
            {
                Settings = defaults,
                SkinId = null,
                SkinVersion = null,
                SkinSettings = null
            };
        }, out updated);

    public static bool TryUpdateGeometry(
        LayoutProfile profile,
        string instanceId,
        LayoutGeometry geometry,
        out LayoutProfile updated) =>
        TryUpdateElement(profile, instanceId, element => element with { Geometry = geometry }, out updated);

    public static bool TryUpdateContainer(
        LayoutProfile profile,
        string instanceId,
        int proximityDip,
        LayoutContentAlignment contentAlignment,
        LayoutContentAlignment secondaryContentAlignment,
        LayoutAnimationSettings animation,
        out LayoutProfile updated)
    {
        var container = FindContainer(profile, instanceId);
        if (container is null)
        {
            updated = profile;
            return false;
        }

        updated = profile with
        {
            Containers = Replace(profile.Containers, container with
            {
                Orientation = LayoutFlowOrientation.Automatic,
                ContentAlignment = Enum.IsDefined(contentAlignment) ? contentAlignment : LayoutContentAlignment.Center,
                SecondaryContentAlignment = Enum.IsDefined(secondaryContentAlignment) ? secondaryContentAlignment : LayoutContentAlignment.Center,
                Trigger = container.ContainerKind == LayoutContainerKind.HoverSwitch ? LayoutTriggerMode.PointerNear : LayoutTriggerMode.Always,
                ProximityDip = Math.Clamp(proximityDip, 0, 256),
                Animation = animation
            })
        };
        return true;
    }

    public static bool TryUpdateApplicationTriggers(
        LayoutProfile profile,
        string instanceId,
        IReadOnlyList<LayoutApplicationTrigger> triggers,
        out LayoutProfile updated)
    {
        var container = FindContainer(profile, instanceId);
        if (container is null || container.ContainerKind != LayoutContainerKind.HoverSwitch)
        {
            updated = profile;
            return false;
        }

        var normalized = triggers
            .Where(trigger => !string.IsNullOrWhiteSpace(trigger.ProcessName))
            .Select(trigger => new LayoutApplicationTrigger(NormalizeTriggerProcessName(trigger.ProcessName)))
            .Where(trigger => !string.IsNullOrWhiteSpace(trigger.ProcessName))
            .ToArray();
        updated = profile with
        {
            Containers = Replace(profile.Containers, container with
            {
                ApplicationTriggers = normalized
            })
        };
        return true;
    }

    /// <summary>
    /// 追加一个应用触发条件；同名进程名（忽略大小写、忽略 .exe 后缀与路径）已存在时原样返回，
    /// 因此同一容器里不会出现两行等价条件。
    /// Appends an application trigger; when an equivalent process name already exists
    /// (case-insensitive, ignoring the .exe suffix and any path) the list is returned unchanged,
    /// so one container never holds two rows that mean the same thing.
    /// </summary>
    public static IReadOnlyList<LayoutApplicationTrigger> AppendApplicationTrigger(
        IReadOnlyList<LayoutApplicationTrigger> triggers,
        string processName)
    {
        var normalized = NormalizeTriggerProcessName(processName);
        if (normalized.Length == 0 ||
            triggers.Any(trigger => string.Equals(
                NormalizeTriggerProcessName(trigger.ProcessName),
                normalized,
                StringComparison.OrdinalIgnoreCase)))
        {
            return triggers;
        }

        return triggers.Append(new LayoutApplicationTrigger(normalized)).ToArray();
    }

    private static string NormalizeTriggerProcessName(string? processName) =>
        string.IsNullOrWhiteSpace(processName)
            ? string.Empty
            : System.IO.Path.GetFileNameWithoutExtension(processName.Trim());

    public static bool TryResetContainer(LayoutProfile profile, string instanceId, out LayoutProfile updated)
    {
        var container = FindContainer(profile, instanceId);
        if (container is null)
        {
            updated = profile;
            return false;
        }

        var defaults = LayoutGridConstraintService.CreateContainer(container.ContainerKind);
        updated = profile with
        {
            Containers = Replace(profile.Containers, container with
            {
                Geometry = LayoutGeometry.Auto,
                Orientation = LayoutFlowOrientation.Automatic,
                ContentAlignment = defaults.ContentAlignment,
                SecondaryContentAlignment = defaults.SecondaryContentAlignment,
                Trigger = defaults.Trigger,
                ProximityDip = defaults.ProximityDip,
                Animation = defaults.Animation
            })
        };
        return true;
    }

    public static bool TryUpdateCollapse(
        LayoutProfile profile,
        string instanceId,
        LayoutEdge attachmentSide,
        LayoutEdge? unavailableSide,
        int triggerThicknessDip,
        int proximityDip,
        LayoutAnimationSettings animation,
        out LayoutProfile updated)
    {
        if (unavailableSide == attachmentSide || FindCollapse(profile, instanceId) is not { } collapse)
        {
            updated = profile;
            return false;
        }

        updated = profile with
        {
            CollapseContainers = Replace(profile.CollapseContainers, collapse with
            {
                Attachment = collapse.Attachment with { AttachmentSide = attachmentSide },
                TriggerThicknessDip = Math.Clamp(triggerThicknessDip, 2, 24),
                ProximityDip = Math.Clamp(proximityDip, 0, 256),
                Animation = animation
            })
        };
        return true;
    }

    public static bool TryResetCollapse(LayoutProfile profile, string instanceId, out LayoutProfile updated)
    {
        var collapse = FindCollapse(profile, instanceId);
        if (collapse is null)
        {
            updated = profile;
            return false;
        }

        updated = profile with
        {
            CollapseContainers = Replace(profile.CollapseContainers, collapse with
            {
                TriggerThicknessDip = 6,
                ProximityDip = 72,
                Animation = LayoutAnimationSettings.Default
            })
        };
        return true;
    }

    private static LayoutContainerElement? FindContainer(LayoutProfile profile, string id) =>
        profile.Containers.SelectMany(EnumerateContainers).FirstOrDefault(item => item.InstanceId == id);

    private static IEnumerable<LayoutContainerElement> EnumerateContainers(LayoutContainerElement container)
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

    private static LayoutCollapseContainer? FindCollapse(LayoutProfile profile, string id) =>
        profile.CollapseContainers.FirstOrDefault(item => item.InstanceId == id);

    private static bool TryUpdateElement(
        LayoutProfile profile,
        string instanceId,
        Func<LayoutElement, LayoutElement> update,
        out LayoutProfile updated)
    {
        var state = new EditState();
        var containers = profile.Containers.Select(container => UpdateContainer(container, instanceId, update, state)).ToArray();
        if (state.Changed)
        {
            updated = profile with { Containers = containers };
            return true;
        }

        var collapses = profile.CollapseContainers.Select(collapse =>
        {
            var children = collapse.ExpandedSlot.Children.Select(child =>
            {
                if (child.InstanceId != instanceId)
                {
                    return child;
                }

                var next = update(child);
                state.Changed = next != child;
                return next;
            }).ToArray();
            return state.Changed ? collapse with { ExpandedSlot = collapse.ExpandedSlot with { Children = children } } : collapse;
        }).ToArray();

        updated = state.Changed ? profile with { CollapseContainers = collapses } : profile;
        return state.Changed;
    }

    private static LayoutContainerElement UpdateContainer(
        LayoutContainerElement container,
        string instanceId,
        Func<LayoutElement, LayoutElement> update,
        EditState state)
    {
        if (state.Changed)
        {
            return container;
        }

        if (container.InstanceId == instanceId)
        {
            var next = update(container);
            state.Changed = next != container;
            return next as LayoutContainerElement ?? container;
        }

        LayoutSlot Rewrite(LayoutSlot slot)
        {
            var children = slot.Children.Select(child =>
            {
                if (state.Changed)
                {
                    return child;
                }

                if (child.InstanceId == instanceId)
                {
                    var next = update(child);
                    state.Changed = next != child;
                    return next;
                }

                return child is LayoutContainerElement nested
                    ? UpdateContainer(nested, instanceId, update, state)
                    : child;
            }).ToArray();
            return slot with { Children = children };
        }

        return container with
        {
            PrimarySlot = Rewrite(container.PrimarySlot),
            SecondarySlot = Rewrite(container.SecondarySlot),
            TriggeredSlot = container.TriggeredSlot is { } triggered
                ? Rewrite(triggered)
                : null
        };
    }

    private static IReadOnlyList<T> Replace<T>(IReadOnlyList<T> source, T item) =>
        source.Select(existing => Match(existing, item) ? item : existing).ToArray();

    private static bool Match<T>(T existing, T item) => (existing, item) switch
    {
        (LayoutElement a, LayoutElement b) => a.InstanceId == b.InstanceId,
        (LayoutCollapseContainer a, LayoutCollapseContainer b) => a.InstanceId == b.InstanceId,
        _ => Equals(existing, item)
    };

    private sealed class EditState
    {
        public bool Changed { get; set; }
    }
}
