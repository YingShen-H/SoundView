using AFMedia.Layout.Editing;
using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;
using AFMedia.Components.Abstractions;

namespace AFMedia.Services;

/// <summary>
/// 结构化编辑失败原因；指南第 5 节要求的全部原因都在其中，另补充了若干实现必需的原因。
/// Structured edit failures; all reasons required by guide section 5 are present, plus a few implementation-required ones.
/// </summary>
public enum LayoutGridFailure
{
    None = 0,
    ContainerNotFound = 1,
    DuplicateInstanceId = 2,
    OutOfGrid = 3,
    Overlap = 4,
    WidgetOutsideContainer = 5,
    WidgetOverlap = 6,
    DisconnectedContainerGraph = 7,
    LastNonCollapseContainer = 8,
    MissingAnchor = 9,
    InvalidAttachmentSide = 10,
    MultipleAttachmentSides = 11,
    CollapseTouchesOtherContainer = 12,
    ContainerWouldExposeChild = 13,
    WidgetNotAllowed = 14,
    MissingGridBounds = 15,
    AnchorInUse = 16,
    NotSupported = 17
}

/// <summary>
/// 一次编辑尝试的不可变结果：成功时携带更新后的档案，失败时携带原因。
/// Immutable result of an edit attempt: the updated profile on success, or a failure reason.
/// </summary>
public sealed record LayoutGridEditResult(LayoutProfile? Updated, LayoutGridFailure Failure)
{
    public bool Success => Failure == LayoutGridFailure.None && Updated is not null;

    public static LayoutGridEditResult Ok(LayoutProfile updated) => new(updated, LayoutGridFailure.None);

    public static LayoutGridEditResult Fail(LayoutGridFailure failure) => new(null, failure);
}

/// <summary>
/// 全图验证报告中的一条错误；InstanceId 定位对象，Failure 说明原因。
/// One error in a full-profile validation report; InstanceId locates the object.
/// </summary>
public sealed record LayoutValidationError(string InstanceId, LayoutGridFailure Failure);

/// <summary>
/// 放置工具：选择组件目录工具后拖拽创建容器，或选择组件工具后在目标容器槽位内拖拽创建组件。
/// A placement tool: either a container kind dragged onto the canvas, or a widget type dragged into a target container slot.
/// </summary>
public sealed record LayoutPlacementTool(
    LayoutContainerKind? ContainerKind,
    string? WidgetTypeId,
    string? OwnerContainerId,
    LayoutSlotKind SlotKind)
{
    public static LayoutPlacementTool Container(LayoutContainerKind kind) =>
        new(kind, null, null, LayoutSlotKind.Primary);

    public static LayoutPlacementTool Widget(string typeId, string ownerContainerId, LayoutSlotKind slotKind) =>
        new(null, typeId, ownerContainerId, slotKind);

    public bool IsContainer => ContainerKind.HasValue;
    public bool IsWidget => WidgetTypeId is not null;
}

/// <summary>
/// 折叠容器依附解析结果：锚点、接边（锚点被依附的边）和公共边段。
/// Attachment resolution: the anchor, the attached anchor side, and the shared edge segment.
/// </summary>
public sealed record LayoutAttachmentInfo(
    LayoutContainerElement? Anchor,
    LayoutEdge Side,
    LayoutGridRect SharedEdge,
    bool Valid,
    LayoutGridFailure Failure);

/// <summary>
/// 集中的、UI 无关的网格布局约束服务：放置、移动、八点缩放、删除、启用的全图验证与结构化失败。
/// Central UI-agnostic grid layout constraint service: placement, movement, eight-handle resize, removal, enable/disable with full-graph validation.
/// </summary>
public static class LayoutGridConstraintService
{
    // ---------- 创建工厂 ----------

    public static LayoutContainerElement CreateContainer(LayoutContainerKind kind)
    {
        var normalizedKind = kind == LayoutContainerKind.HoverSwitch
            ? LayoutContainerKind.HoverSwitch
            : LayoutContainerKind.Static;
        return new LayoutContainerElement(
            $"container-{Guid.NewGuid():N}",
            true,
            LayoutGeometry.Auto,
            normalizedKind,
            LayoutFlowOrientation.Automatic,
            LayoutContentAlignment.Center,
            LayoutContentAlignment.Center,
            normalizedKind == LayoutContainerKind.HoverSwitch
                ? LayoutTriggerMode.PointerNear
                : LayoutTriggerMode.Always,
            48,
            normalizedKind == LayoutContainerKind.HoverSwitch
                ? LayoutAnimationSettings.Default
                : new LayoutAnimationSettings(false, 0, 0, LayoutEasingKind.Linear),
            LayoutSlot.Empty(normalizedKind == LayoutContainerKind.HoverSwitch ? "leave" : "content"),
            LayoutSlot.Empty(normalizedKind == LayoutContainerKind.HoverSwitch ? "near" : "unused"));
    }

    public static LayoutWidgetElement CreateWidget(string typeId, IComponentSettingsMapper? settingsMapper = null)
    {
        var mapper = settingsMapper ?? ComponentDefinitionAdapter.Default;
        if (!mapper.TryCreateDefaultSettings(typeId, out var settings))
        {
            throw new ArgumentException($"Unknown layout component TypeId: {typeId}", nameof(typeId));
        }
        return new LayoutWidgetElement(
            $"widget-{Guid.NewGuid():N}",
            true,
            LayoutGeometry.Auto,
            typeId,
            settings);
    }

    public static LayoutCollapseContainer CreateCollapseContainer(
        LayoutContainerElement anchor,
        LayoutEdge attachmentSide,
        LayoutGridRect rect)
    {
        return new LayoutCollapseContainer(
            $"collapse-{Guid.NewGuid():N}",
            true,
            rect,
            new LayoutAttachment(anchor.InstanceId, attachmentSide),
            6,
            72,
            LayoutAnimationSettings.Default,
            LayoutSlot.Empty("expanded"));
    }

    // ---------- 对象查找 ----------

    public static LayoutContainerElement? FindContainer(LayoutProfile profile, string instanceId) =>
        profile.Containers.FirstOrDefault(container =>
            string.Equals(container.InstanceId, instanceId, StringComparison.Ordinal));

    public static LayoutContainerElement? FindWidgetOwnerContainer(LayoutProfile profile, string widgetId)
    {
        var owner = FindWidgetOwner(profile, widgetId);
        return owner is { } value
            ? FindContainer(profile, value.ContainerId)
            : null;
    }

    public static LayoutCollapseContainer? FindCollapse(LayoutProfile profile, string instanceId) =>
        profile.CollapseContainers.FirstOrDefault(container =>
            string.Equals(container.InstanceId, instanceId, StringComparison.Ordinal));

    public static object? FindAny(LayoutProfile profile, string instanceId)
    {
        foreach (var container in profile.Containers)
        {
            if (string.Equals(container.InstanceId, instanceId, StringComparison.Ordinal))
            {
                return container;
            }

            foreach (var slot in Slots(container))
            {
                var widget = slot.Children.OfType<LayoutWidgetElement>()
                    .FirstOrDefault(item => string.Equals(item.InstanceId, instanceId, StringComparison.Ordinal));
                if (widget is not null)
                {
                    return widget;
                }
            }
        }

        foreach (var collapse in profile.CollapseContainers)
        {
            if (string.Equals(collapse.InstanceId, instanceId, StringComparison.Ordinal))
            {
                return collapse;
            }

            var widget = collapse.ExpandedSlot.Children.OfType<LayoutWidgetElement>()
                .FirstOrDefault(item => string.Equals(item.InstanceId, instanceId, StringComparison.Ordinal));
            if (widget is not null)
            {
                return widget;
            }
        }

        return null;
    }

    private static IEnumerable<LayoutSlot> Slots(LayoutContainerElement container)
    {
        foreach (var slot in container.EnumerateContentSlots())
        {
            yield return slot;
        }
    }

    // ---------- 全图验证 ----------

    /// <summary>
    /// 验证整个档案并返回全部错误；结构化失败原因与指南第 5 节一致。
    /// Validates the whole profile and returns every error with the structured reasons from guide section 5.
    /// </summary>
    public static IReadOnlyList<LayoutValidationError> ValidateProfile(
        LayoutProfile profile,
        IComponentSettingsMapper? settingsMapper = null)
    {
        var errors = new List<LayoutValidationError>();
        var grid = profile.Grid ?? LayoutGridSettings.Default;

        ValidateUniqueIds(profile, errors);
        ValidateNonCollapseContainers(profile, grid, errors);
        ValidateCollapseContainers(profile, grid, errors);
        ValidateWidgets(profile, errors, settingsMapper);
        ValidateConnectivity(profile, errors);
        return errors;
    }

    public static bool IsProfileValid(LayoutProfile profile, IComponentSettingsMapper? settingsMapper = null) =>
        ValidateProfile(profile, settingsMapper).Count == 0;

    private static void ValidateUniqueIds(LayoutProfile profile, ICollection<LayoutValidationError> errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var container in profile.Containers)
        {
            if (!seen.Add(container.InstanceId))
            {
                errors.Add(new LayoutValidationError(container.InstanceId, LayoutGridFailure.DuplicateInstanceId));
            }

            foreach (var slot in Slots(container))
            {
                foreach (var widget in slot.Children.OfType<LayoutWidgetElement>())
                {
                    if (!seen.Add(widget.InstanceId))
                    {
                        errors.Add(new LayoutValidationError(widget.InstanceId, LayoutGridFailure.DuplicateInstanceId));
                    }
                }
            }
        }

        foreach (var collapse in profile.CollapseContainers)
        {
            if (!seen.Add(collapse.InstanceId))
            {
                errors.Add(new LayoutValidationError(collapse.InstanceId, LayoutGridFailure.DuplicateInstanceId));
            }

            foreach (var widget in collapse.ExpandedSlot.Children.OfType<LayoutWidgetElement>())
            {
                if (!seen.Add(widget.InstanceId))
                {
                    errors.Add(new LayoutValidationError(widget.InstanceId, LayoutGridFailure.DuplicateInstanceId));
                }
            }
        }
    }

    private static void ValidateNonCollapseContainers(
        LayoutProfile profile,
        LayoutGridSettings grid,
        ICollection<LayoutValidationError> errors)
    {
        var containers = profile.Containers.Where(container => container.GridBounds is not null).ToArray();
        for (var index = 0; index < profile.Containers.Count; index++)
        {
            var container = profile.Containers[index];
            var bounds = container.GridBounds;
            if (bounds is null)
            {
                errors.Add(new LayoutValidationError(container.InstanceId, LayoutGridFailure.MissingGridBounds));
                continue;
            }

            if (bounds.IsEmpty)
            {
                errors.Add(new LayoutValidationError(container.InstanceId, LayoutGridFailure.OutOfGrid));
                continue;
            }

            if (!IsInGrid(bounds, grid))
            {
                errors.Add(new LayoutValidationError(container.InstanceId, LayoutGridFailure.OutOfGrid));
            }

            for (var otherIndex = index + 1; otherIndex < profile.Containers.Count; otherIndex++)
            {
                var other = profile.Containers[otherIndex];
                if (other.GridBounds is { } otherBounds && bounds.Overlaps(otherBounds))
                {
                    errors.Add(new LayoutValidationError(other.InstanceId, LayoutGridFailure.Overlap));
                }
            }
        }
    }

    private static void ValidateCollapseContainers(
        LayoutProfile profile,
        LayoutGridSettings grid,
        ICollection<LayoutValidationError> errors)
    {
        foreach (var collapse in profile.CollapseContainers)
        {
            var bounds = collapse.GridBounds;
            if (bounds is null)
            {
                errors.Add(new LayoutValidationError(collapse.InstanceId, LayoutGridFailure.MissingGridBounds));
                continue;
            }

            if (bounds.IsEmpty || !IsInGrid(bounds, grid))
            {
                errors.Add(new LayoutValidationError(collapse.InstanceId, LayoutGridFailure.OutOfGrid));
            }

            if (!collapse.Enabled)
            {
                // 禁用的折叠容器不参与依附规则，避免重启后无法清理陈旧配置。
                // Disabled collapse containers skip attachment rules so stale configuration can be cleaned up.
                continue;
            }

            var anchor = FindContainer(profile, collapse.Attachment.AnchorContainerId);
            if (anchor is null || !anchor.Enabled || anchor.GridBounds is null)
            {
                errors.Add(new LayoutValidationError(collapse.InstanceId, LayoutGridFailure.MissingAnchor));
                continue;
            }

            foreach (var other in AllContainers(profile))
            {
                if (string.Equals(other.InstanceId, collapse.InstanceId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (other.GridBounds is { } otherBounds && bounds.Overlaps(otherBounds))
                {
                    errors.Add(new LayoutValidationError(collapse.InstanceId, LayoutGridFailure.Overlap));
                }
            }

            var connectionSide = ConnectionSide(collapse.Attachment);
            var anchorSide = ContactSide(bounds, anchor.GridBounds);
            if (anchorSide != connectionSide)
            {
                errors.Add(new LayoutValidationError(collapse.InstanceId, LayoutGridFailure.InvalidAttachmentSide));
                continue;
            }

            foreach (var other in AllContainers(profile))
            {
                if (string.Equals(other.InstanceId, collapse.InstanceId, StringComparison.Ordinal) ||
                    other.GridBounds is null)
                {
                    continue;
                }

                var side = ContactSide(bounds, other.GridBounds);
                if (side is null)
                {
                    continue;
                }

                if (side == connectionSide)
                {
                    if (!string.Equals(other.InstanceId, anchor.InstanceId, StringComparison.Ordinal))
                    {
                        errors.Add(new LayoutValidationError(collapse.InstanceId, LayoutGridFailure.MultipleAttachmentSides));
                    }
                }
                else
                {
                    errors.Add(new LayoutValidationError(collapse.InstanceId, LayoutGridFailure.CollapseTouchesOtherContainer));
                }
            }
        }
    }

    private static void ValidateWidgets(
        LayoutProfile profile,
        ICollection<LayoutValidationError> errors,
        IComponentSettingsMapper? settingsMapper)
    {
        foreach (var container in profile.Containers)
        {
            if (container.GridBounds is not { } bounds)
            {
                continue;
            }

            ValidateSlot(container, container.PrimarySlot, bounds, errors);
            ValidateSlot(container, container.SecondarySlot, bounds, errors);
            if (container.ContainerKind == LayoutContainerKind.HoverSwitch)
            {
                ValidateSlot(
                    container,
                    container.TriggeredSlot ?? LayoutSlot.Empty("triggered"),
                    bounds,
                    errors);
            }
            if (container.ContainerKind == LayoutContainerKind.HoverSwitch)
            {
                foreach (var widget in container.PrimarySlot.Children.OfType<LayoutWidgetElement>())
                {
                    if (widget.Enabled && LayoutComponentCatalog.IsInteractive(widget, settingsMapper))
                    {
                        errors.Add(new LayoutValidationError(widget.InstanceId, LayoutGridFailure.WidgetNotAllowed));
                    }
                }
            }
        }

        foreach (var collapse in profile.CollapseContainers)
        {
            if (collapse.GridBounds is { } bounds)
            {
                ValidateSlot(collapse, collapse.ExpandedSlot, bounds, errors);
            }
        }
    }

    private static void ValidateSlot(
        object owner,
        LayoutSlot slot,
        LayoutGridRect ownerBounds,
        ICollection<LayoutValidationError> errors)
    {
        var slotBounds = slot.ResolveBounds(ownerBounds);
        if (slotBounds.IsEmpty ||
            slotBounds.X < 0 ||
            slotBounds.Y < 0 ||
            slotBounds.Right > ownerBounds.Width ||
            slotBounds.Bottom > ownerBounds.Height)
        {
            errors.Add(new LayoutValidationError(slot.SlotId, LayoutGridFailure.WidgetOutsideContainer));
        }

        foreach (var nested in slot.Children.OfType<LayoutContainerElement>())
        {
            errors.Add(new LayoutValidationError(nested.InstanceId, LayoutGridFailure.NotSupported));
        }

        var widgets = slot.Children.OfType<LayoutWidgetElement>()
            .Where(widget => widget.Enabled)
            .ToArray();
        foreach (var widget in widgets)
        {
            var bounds = widget.GridBounds;
            if (bounds is null)
            {
                errors.Add(new LayoutValidationError(widget.InstanceId, LayoutGridFailure.MissingGridBounds));
                continue;
            }

            if (bounds.IsEmpty)
            {
                errors.Add(new LayoutValidationError(widget.InstanceId, LayoutGridFailure.OutOfGrid));
                continue;
            }

            if (bounds.X < 0 ||
                bounds.Y < 0 ||
                bounds.Right > slotBounds.Width ||
                bounds.Bottom > slotBounds.Height)
            {
                errors.Add(new LayoutValidationError(widget.InstanceId, LayoutGridFailure.WidgetOutsideContainer));
            }
        }

        for (var index = 0; index < widgets.Length; index++)
        {
            for (var otherIndex = index + 1; otherIndex < widgets.Length; otherIndex++)
            {
                if (widgets[index].GridBounds is { } first &&
                    widgets[otherIndex].GridBounds is { } second &&
                    first.Overlaps(second))
                {
                    errors.Add(new LayoutValidationError(widgets[otherIndex].InstanceId, LayoutGridFailure.WidgetOverlap));
                }
            }
        }
    }

    private static void ValidateConnectivity(LayoutProfile profile, ICollection<LayoutValidationError> errors)
    {
        var enabled = profile.Containers
            .Where(container => container.Enabled && container.GridBounds is not null)
            .ToArray();
        if (enabled.Length == 0)
        {
            return;
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(enabled[0].InstanceId);
        visited.Add(enabled[0].InstanceId);
        var byId = enabled.ToDictionary(container => container.InstanceId, StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            var current = byId[queue.Dequeue()];
            foreach (var other in enabled)
            {
                if (!visited.Contains(other.InstanceId) &&
                    AreEdgeConnected(current.GridBounds!, other.GridBounds!))
                {
                    visited.Add(other.InstanceId);
                    queue.Enqueue(other.InstanceId);
                }
            }
        }

        foreach (var container in enabled.Where(container => !visited.Contains(container.InstanceId)))
        {
            errors.Add(new LayoutValidationError(container.InstanceId, LayoutGridFailure.DisconnectedContainerGraph));
        }
    }

    // ---------- 相邻图与依附 ----------

    /// <summary>
    /// 解析启用非折叠容器的连通分量；返回每个分量的容器 ID 列表。
    /// Resolves connected components of enabled non-collapse containers; returns container IDs per component.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> ResolveContainerGraph(LayoutProfile profile)
    {
        var enabled = profile.Containers
            .Where(container => container.Enabled && container.GridBounds is not null)
            .ToArray();
        var components = new List<IReadOnlyList<string>>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in enabled)
        {
            if (!visited.Add(start.InstanceId))
            {
                continue;
            }

            var component = new List<string> { start.InstanceId };
            var queue = new Queue<LayoutContainerElement>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var other in enabled)
                {
                    if (!visited.Contains(other.InstanceId) &&
                        AreEdgeConnected(current.GridBounds!, other.GridBounds!))
                    {
                        visited.Add(other.InstanceId);
                        component.Add(other.InstanceId);
                        queue.Enqueue(other);
                    }
                }
            }

            components.Add(component);
        }

        return components;
    }

    /// <summary>
    /// 解析折叠容器当前依附；公共边为 1 格厚的矩形，坐标使用档案全局网格。
    /// Resolves a collapse container's current attachment; the shared edge is a one-cell-thick grid rectangle.
    /// </summary>
    public static LayoutAttachmentInfo ResolveAttachment(LayoutCollapseContainer collapse, LayoutProfile profile)
    {
        var bounds = collapse.GridBounds;
        if (bounds is null)
        {
            return new LayoutAttachmentInfo(null, collapse.Attachment.AttachmentSide, LayoutGridRect.Unit(0, 0), false, LayoutGridFailure.MissingGridBounds);
        }

        var anchor = FindContainer(profile, collapse.Attachment.AnchorContainerId);
        if (anchor is null || !anchor.Enabled || anchor.GridBounds is null)
        {
            return new LayoutAttachmentInfo(null, collapse.Attachment.AttachmentSide, bounds, false, LayoutGridFailure.MissingAnchor);
        }

        var anchorBounds = anchor.GridBounds;
        var side = ContactSide(bounds, anchorBounds);
        if (side != ConnectionSide(collapse.Attachment))
        {
            return new LayoutAttachmentInfo(anchor, collapse.Attachment.AttachmentSide, bounds, false, LayoutGridFailure.InvalidAttachmentSide);
        }

        var shared = side switch
        {
            LayoutEdge.Top => new LayoutGridRect(
                Math.Max(bounds.X, anchorBounds.X),
                bounds.Y,
                Math.Min(bounds.Right, anchorBounds.Right) - Math.Max(bounds.X, anchorBounds.X),
                1),
            LayoutEdge.Bottom => new LayoutGridRect(
                Math.Max(bounds.X, anchorBounds.X),
                bounds.Bottom - 1,
                Math.Min(bounds.Right, anchorBounds.Right) - Math.Max(bounds.X, anchorBounds.X),
                1),
            LayoutEdge.Left => new LayoutGridRect(
                bounds.X,
                Math.Max(bounds.Y, anchorBounds.Y),
                1,
                Math.Min(bounds.Bottom, anchorBounds.Bottom) - Math.Max(bounds.Y, anchorBounds.Y)),
            _ => new LayoutGridRect(
                bounds.Right - 1,
                Math.Max(bounds.Y, anchorBounds.Y),
                1,
                Math.Min(bounds.Bottom, anchorBounds.Bottom) - Math.Max(bounds.Y, anchorBounds.Y))
        };
        return new LayoutAttachmentInfo(anchor, collapse.Attachment.AttachmentSide, shared, true, LayoutGridFailure.None);
    }

    // ---------- 编辑操作 ----------

    /// <summary>
    /// Adds a caller-provided widget to a container slot and validates the
    /// resulting immutable profile. The editor uses this overload when a
    /// palette entry carries semantic settings such as a specific command.
    /// </summary>
    public static LayoutGridEditResult TryAddWidget(
        LayoutProfile profile,
        string containerId,
        LayoutSlotKind slotKind,
        LayoutWidgetElement widget,
        IComponentSettingsMapper? settingsMapper = null)
    {
        if (FindAny(profile, widget.InstanceId) is not null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.DuplicateInstanceId);
        }

        if (FindContainer(profile, containerId) is null && FindCollapse(profile, containerId) is null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        if (widget.GridBounds is null)
        {
            if (!TryPrepareAutomaticWidgetPlacement(
                    profile,
                    containerId,
                    slotKind,
                    widget,
                    settingsMapper,
                    out profile,
                    out widget))
            {
                return LayoutGridEditResult.Fail(LayoutGridFailure.WidgetOutsideContainer);
            }
        }

        if (FindContainer(profile, containerId) is { } container)
        {
            if (slotKind == LayoutSlotKind.Expanded ||
                (slotKind is (LayoutSlotKind.Secondary or LayoutSlotKind.Triggered) &&
                    container.ContainerKind != LayoutContainerKind.HoverSwitch))
            {
                return LayoutGridEditResult.Fail(LayoutGridFailure.NotSupported);
            }

            var slot = container.GetSlot(slotKind);
            var candidate = profile with
            {
                Containers = Replace(
                    profile.Containers,
                    container with
                    {
                        PrimarySlot = slotKind == LayoutSlotKind.Primary
                            ? slot with { Children = slot.Children.Append(widget).ToArray() }
                            : container.PrimarySlot,
                        SecondarySlot = slotKind == LayoutSlotKind.Secondary
                            ? slot with { Children = slot.Children.Append(widget).ToArray() }
                            : container.SecondarySlot,
                        TriggeredSlot = slotKind == LayoutSlotKind.Triggered
                            ? slot with { Children = slot.Children.Append(widget).ToArray() }
                            : container.TriggeredSlot
                    })
            };
            return ValidateCandidate(candidate, widget.InstanceId, settingsMapper);
        }

        if (FindCollapse(profile, containerId) is { } collapse && slotKind == LayoutSlotKind.Expanded)
        {
            var candidate = profile with
            {
                CollapseContainers = Replace(
                    profile.CollapseContainers,
                    collapse with
                    {
                        ExpandedSlot = collapse.ExpandedSlot with
                        {
                            Children = collapse.ExpandedSlot.Children.Append(widget).ToArray()
                        }
                    })
            };
            return ValidateCandidate(candidate, widget.InstanceId, settingsMapper);
        }

        return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
    }

    private static bool TryPrepareAutomaticWidgetPlacement(
        LayoutProfile profile,
        string containerId,
        LayoutSlotKind slotKind,
        LayoutWidgetElement widget,
        IComponentSettingsMapper? settingsMapper,
        out LayoutProfile preparedProfile,
        out LayoutWidgetElement preparedWidget)
    {
        preparedProfile = profile;
        preparedWidget = widget;
        var inlineOwner = FindContainer(profile, containerId);
        var collapseOwner = FindCollapse(profile, containerId);
        var ownerBounds = inlineOwner?.GridBounds ?? collapseOwner?.GridBounds;
        if (ownerBounds is not { } bounds)
        {
            return false;
        }

        if (inlineOwner is not null)
        {
            bounds = inlineOwner.GetSlot(slotKind).ResolveBounds(bounds);
        }

        var required = WidgetMeasurementService.MeasureRequiredCells(profile, widget, settingsMapper);
        var sizes = new[]
        {
            required,
            (Math.Min(required.Width, bounds.Width), required.Height),
            (Math.Min(required.Width, bounds.Width), Math.Min(required.Height, bounds.Height))
        }
        .Where(size => size.Item1 > 0 && size.Item2 > 0)
        .Distinct()
        .ToArray();

        foreach (var size in sizes)
        {
            if (TryFindFreeWidgetRect(profile, containerId, slotKind, bounds, size, out var rect))
            {
                preparedWidget = widget with { GridBounds = rect };
                return true;
            }
        }

        if (inlineOwner?.ContainerKind != LayoutContainerKind.Static)
        {
            return false;
        }

        foreach (var size in sizes)
        {
            if (TryExpandStaticContainerForWidget(
                    profile,
                    inlineOwner,
                    slotKind,
                    size,
                    settingsMapper,
                    out preparedProfile,
                    out var rect))
            {
                preparedWidget = widget with { GridBounds = rect };
                return true;
            }
        }

        return false;
    }

    private static bool TryFindFreeWidgetRect(
        LayoutProfile profile,
        string containerId,
        LayoutSlotKind slotKind,
        LayoutGridRect ownerBounds,
        (int Width, int Height) size,
        out LayoutGridRect rect)
    {
        for (var y = 0; y + size.Height <= ownerBounds.Height; y++)
        {
            for (var x = 0; x + size.Width <= ownerBounds.Width; x++)
            {
                var candidate = new LayoutGridRect(x, y, size.Width, size.Height);
                if (CanPlaceWidget(profile, containerId, slotKind, candidate))
                {
                    rect = candidate;
                    return true;
                }
            }
        }

        rect = LayoutGridRect.Unit(0, 0);
        return false;
    }

    private static bool TryExpandStaticContainerForWidget(
        LayoutProfile profile,
        LayoutContainerElement owner,
        LayoutSlotKind slotKind,
        (int Width, int Height) size,
        IComponentSettingsMapper? settingsMapper,
        out LayoutProfile expandedProfile,
        out LayoutGridRect widgetBounds)
    {
        expandedProfile = profile;
        widgetBounds = LayoutGridRect.Unit(0, 0);
        if (owner.GridBounds is not { } ownerBounds || slotKind != LayoutSlotKind.Primary)
        {
            return false;
        }

        var candidates = new[]
        {
            new LayoutGridRect(0, ownerBounds.Height, Math.Min(size.Width, ownerBounds.Width), size.Height),
            new LayoutGridRect(ownerBounds.Width, 0, size.Width, Math.Min(size.Height, ownerBounds.Height))
        };
        foreach (var candidate in candidates.Where(candidate => !candidate.IsEmpty))
        {
            var expandedBounds = new LayoutGridRect(
                ownerBounds.X,
                ownerBounds.Y,
                Math.Max(ownerBounds.Width, candidate.Right),
                Math.Max(ownerBounds.Height, candidate.Bottom));
            if (expandedBounds.Width > LayoutGridSettings.MaximumColumns ||
                expandedBounds.Height > LayoutGridSettings.MaximumRows)
            {
                continue;
            }

            var grid = LayoutGridSettings.Normalize(profile.Grid) with
            {
                Columns = Math.Max(profile.Grid.Columns, expandedBounds.Right),
                Rows = Math.Max(profile.Grid.Rows, expandedBounds.Bottom)
            };
            var candidateOwner = owner with { GridBounds = expandedBounds };
            var candidateProfile = profile with
            {
                Grid = LayoutGridSettings.Normalize(grid),
                Containers = Replace(profile.Containers, candidateOwner)
            };
            if (ValidateProfile(candidateProfile, settingsMapper).Count != 0 ||
                !CanPlaceWidget(candidateProfile, owner.InstanceId, slotKind, candidate))
            {
                continue;
            }

            expandedProfile = candidateProfile;
            widgetBounds = candidate;
            return true;
        }

        return false;
    }

    public static LayoutGridEditResult TryCreateFromDrag(
        LayoutProfile profile,
        LayoutPlacementTool tool,
        int startCellX,
        int startCellY,
        int currentCellX,
        int currentCellY,
        IComponentSettingsMapper? settingsMapper = null)
    {
        var rect = LayoutGridRect.FromDrag(startCellX, startCellY, currentCellX, currentCellY);
        if (tool.IsContainer)
        {
            return TryCreateContainerFromRect(profile, tool.ContainerKind!.Value, rect, settingsMapper);
        }

        return TryCreateWidgetFromRect(profile, tool, rect, settingsMapper);
    }

    private static LayoutGridEditResult TryCreateContainerFromRect(
        LayoutProfile profile,
        LayoutContainerKind kind,
        LayoutGridRect rect,
        IComponentSettingsMapper? settingsMapper)
    {
        var container = CreateContainer(kind) with { GridBounds = rect };
        var candidate = profile with
        {
            Containers = profile.Containers.Append(container).ToArray()
        };
        if (rect.IsEmpty || !IsInGrid(rect, profile.Grid))
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.OutOfGrid);
        }

        return ValidateCandidate(candidate, container.InstanceId, settingsMapper);
    }

    private static LayoutGridEditResult TryCreateWidgetFromRect(
        LayoutProfile profile,
        LayoutPlacementTool tool,
        LayoutGridRect rect,
        IComponentSettingsMapper? settingsMapper)
    {
        if (tool.OwnerContainerId is not { } ownerId)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        var owner = FindContainer(profile, ownerId);
        if (owner is null || !owner.Enabled || owner.GridBounds is not { } ownerBounds)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        if (tool.SlotKind != LayoutSlotKind.Primary &&
            tool.SlotKind != LayoutSlotKind.Secondary &&
            tool.SlotKind != LayoutSlotKind.Triggered)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.NotSupported);
        }

        if (tool.SlotKind is (LayoutSlotKind.Secondary or LayoutSlotKind.Triggered) &&
            owner.ContainerKind != LayoutContainerKind.HoverSwitch)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.NotSupported);
        }

        var slotBounds = owner.GetSlot(tool.SlotKind).ResolveBounds(ownerBounds);
        var absoluteSlotBounds = new LayoutGridRect(
            ownerBounds.X + slotBounds.X,
            ownerBounds.Y + slotBounds.Y,
            slotBounds.Width,
            slotBounds.Height);
        if (!absoluteSlotBounds.Contains(rect))
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.WidgetOutsideContainer);
        }

        // 画布全局格转槽位局部格；独立槽位不能再使用父容器原点。
        // Convert canvas-global cells to slot-local cells; independent slots do not use the parent origin.
        var local = new LayoutGridRect(
            rect.X - absoluteSlotBounds.X,
            rect.Y - absoluteSlotBounds.Y,
            rect.Width,
            rect.Height);
        LayoutWidgetElement widget;
        try
        {
            widget = CreateWidget(tool.WidgetTypeId!, settingsMapper) with { GridBounds = local };
        }
        catch (ArgumentException)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.NotSupported);
        }
        if (!LayoutComponentCatalog.TryGet(tool.WidgetTypeId!, out _))
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.NotSupported);
        }

        var slot = owner.GetSlot(tool.SlotKind);
        var candidate = RewriteContainerSlot(
            profile,
            ownerId,
            tool.SlotKind,
            slot with { Children = slot.Children.Append(widget).ToArray() });
        return ValidateCandidate(candidate, widget.InstanceId, settingsMapper);
    }

    public static LayoutGridEditResult TryMove(
        LayoutProfile profile,
        string instanceId,
        int deltaX,
        int deltaY,
        IComponentSettingsMapper? settingsMapper = null,
        bool expandWidgetOwner = false)
    {
        if (deltaX == 0 && deltaY == 0)
        {
            return LayoutGridEditResult.Ok(profile);
        }

        if (LayoutSlotGeometry.TryParseSelectionId(instanceId, out var slotContainerId, out var slotKind))
        {
            return TryMoveSlot(profile, slotContainerId, slotKind, deltaX, deltaY, settingsMapper);
        }

        var target = FindAny(profile, instanceId);
        if (target is null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        switch (target)
        {
            case LayoutContainerElement container when container.GridBounds is { } bounds:
            {
                var candidate = profile with
                {
                    Containers = Replace(profile.Containers, container with
                    {
                        GridBounds = new LayoutGridRect(
                            bounds.X + deltaX,
                            bounds.Y + deltaY,
                            bounds.Width,
                            bounds.Height)
                    })
                };
                return ValidateCandidate(candidate, instanceId, settingsMapper);
            }
            case LayoutCollapseContainer collapse when collapse.GridBounds is { } bounds:
            {
                var candidate = profile with
                {
                    CollapseContainers = Replace(profile.CollapseContainers, collapse with
                    {
                        GridBounds = new LayoutGridRect(
                            bounds.X + deltaX,
                            bounds.Y + deltaY,
                            bounds.Width,
                            bounds.Height)
                    })
                };
                return ValidateCandidate(candidate, instanceId, settingsMapper);
            }
            case LayoutWidgetElement widget when widget.GridBounds is { } bounds:
            {
                var next = widget with
                {
                    GridBounds = new LayoutGridRect(
                        bounds.X + deltaX,
                        bounds.Y + deltaY,
                        bounds.Width,
                        bounds.Height)
                };
                var owner = FindWidgetOwner(profile, instanceId);
                if (owner is null)
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
                }

                // Independent near/triggered slots have their own fixed frame. A widget
                // move may grow the primary container (or an expanded edge slot), but it
                // must stop at an independent slot boundary and leave that frame for
                // explicit slot-handle resizing.
                var canExpandWidgetOwner = expandWidgetOwner &&
                    !LayoutSlotGeometry.IsIndependent(owner.Value.SlotKind);

                return UpdateWidget(
                    profile,
                    owner.Value.ContainerId,
                    owner.Value.SlotKind,
                    next,
                    settingsMapper,
                    canExpandWidgetOwner);
            }
            default:
                return LayoutGridEditResult.Fail(LayoutGridFailure.MissingGridBounds);
        }
    }

    public static LayoutGridEditResult TryMoveSlot(
        LayoutProfile profile,
        string containerId,
        LayoutSlotKind slotKind,
        int deltaX,
        int deltaY,
        IComponentSettingsMapper? settingsMapper = null)
    {
        if (!LayoutSlotGeometry.IsIndependent(slotKind) ||
            FindContainer(profile, containerId) is not { ContainerKind: LayoutContainerKind.HoverSwitch, GridBounds: { } ownerBounds } owner)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        var slot = owner.GetSlot(slotKind);
        var current = slot.ResolveBounds(ownerBounds);
        var moved = new LayoutGridRect(current.X + deltaX, current.Y + deltaY, current.Width, current.Height);
        return UpdateIndependentSlot(profile, owner, slotKind, slot with { GridBounds = moved }, settingsMapper);
    }

    public static LayoutGridEditResult TryResizeSlot(
        LayoutProfile profile,
        string containerId,
        LayoutSlotKind slotKind,
        int leftDelta,
        int topDelta,
        int rightDelta,
        int bottomDelta,
        IComponentSettingsMapper? settingsMapper = null,
        bool reflowAdjacentContainers = false)
    {
        if (!LayoutSlotGeometry.IsIndependent(slotKind) ||
            FindContainer(profile, containerId) is not { ContainerKind: LayoutContainerKind.HoverSwitch, GridBounds: { } ownerBounds } owner)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        var slot = owner.GetSlot(slotKind);
        var current = slot.ResolveBounds(ownerBounds);
        var resized = ResizeRect(current, leftDelta, topDelta, rightDelta, bottomDelta);
        if (resized.IsEmpty)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.OutOfGrid);
        }

        var shifted = slot with
        {
            GridBounds = resized,
            Children = slot.Children
                .Select(child => child is LayoutWidgetElement { GridBounds: { } bounds } widget
                    ? widget with
                    {
                        GridBounds = new LayoutGridRect(
                            bounds.X - leftDelta,
                            bounds.Y - topDelta,
                            bounds.Width,
                            bounds.Height)
                    }
                    : child)
                .ToArray()
        };
        if (reflowAdjacentContainers &&
            (resized.X < 0 || resized.Y < 0 || resized.Right > ownerBounds.Width || resized.Bottom > ownerBounds.Height))
        {
            var growLeft = Math.Min(0, resized.X);
            var growTop = Math.Min(0, resized.Y);
            var growRight = Math.Max(0, resized.Right - ownerBounds.Width);
            var growBottom = Math.Max(0, resized.Bottom - ownerBounds.Height);
            // Independent content frames must retain their size when the hidden owner grows.
            var stableOwner = owner with
            {
                SecondarySlot = owner.SecondarySlot with { GridBounds = owner.SecondarySlot.ResolveBounds(ownerBounds) },
                TriggeredSlot = (owner.TriggeredSlot ?? LayoutSlot.Empty("triggered")) with
                {
                    GridBounds = (owner.TriggeredSlot ?? LayoutSlot.Empty("triggered")).ResolveBounds(ownerBounds)
                }
            };
            var expandedOwner = ShiftChildren(stableOwner, growLeft, growTop) with
            {
                GridBounds = ResizeRect(ownerBounds, growLeft, growTop, growRight, growBottom)
            };
            shifted = shifted with
            {
                GridBounds = resized with { X = resized.X - growLeft, Y = resized.Y - growTop }
            };
            expandedOwner = slotKind == LayoutSlotKind.Secondary
                ? expandedOwner with { SecondarySlot = shifted }
                : expandedOwner with { TriggeredSlot = shifted };
            var candidate = profile with { Containers = Replace(profile.Containers, expandedOwner) };
            var reflowed = ReflowAdjacentContainers(candidate, containerId, ownerBounds,
                growLeft, growTop, growRight, growBottom);
            return reflowed is null
                ? LayoutGridEditResult.Fail(LayoutGridFailure.OutOfGrid)
                : ValidateCandidate(reflowed, LayoutSlotGeometry.GetSelectionId(containerId, slotKind), settingsMapper);
        }
        return UpdateIndependentSlot(profile, owner, slotKind, shifted, settingsMapper);
    }

    public static LayoutGridEditResult TryRemoveSlot(
        LayoutProfile profile,
        string containerId,
        LayoutSlotKind slotKind,
        IComponentSettingsMapper? settingsMapper = null)
    {
        if (!LayoutSlotGeometry.IsIndependent(slotKind) ||
            FindContainer(profile, containerId) is not { ContainerKind: LayoutContainerKind.HoverSwitch } owner)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        var slot = owner.GetSlot(slotKind) with
        {
            Children = [],
            GridBounds = null
        };
        return UpdateIndependentSlot(profile, owner, slotKind, slot, settingsMapper);
    }

    private static LayoutGridEditResult UpdateIndependentSlot(
        LayoutProfile profile,
        LayoutContainerElement owner,
        LayoutSlotKind slotKind,
        LayoutSlot slot,
        IComponentSettingsMapper? settingsMapper)
    {
        var updated = slotKind == LayoutSlotKind.Secondary
            ? owner with { SecondarySlot = slot }
            : owner with { TriggeredSlot = slot };
        var candidate = profile with { Containers = Replace(profile.Containers, updated) };
        return ValidateCandidate(
            candidate,
            LayoutSlotGeometry.GetSelectionId(owner.InstanceId, slotKind),
            settingsMapper);
    }

    /// <summary>Resolves an editor drag to the reachable bounds using the normal resize constraints.</summary>
    public static LayoutGridEditResult TryResizeToBoundary(
        LayoutProfile profile,
        string instanceId,
        int leftDelta,
        int topDelta,
        int rightDelta,
        int bottomDelta,
        IComponentSettingsMapper? settingsMapper = null,
        bool expandWidgetOwner = true,
        bool fitChildrenToBounds = false,
        bool reflowAdjacentContainers = true)
    {
        var horizontalSteps = (int)Math.Clamp(
            Math.Max(Math.Abs((long)leftDelta), Math.Abs((long)rightDelta)),
            0L,
            LayoutGridSettings.MaximumColumns);
        var verticalSteps = (int)Math.Clamp(
            Math.Max(Math.Abs((long)topDelta), Math.Abs((long)bottomDelta)),
            0L,
            LayoutGridSettings.MaximumRows);
        leftDelta = Math.Clamp(leftDelta, -horizontalSteps, horizontalSteps);
        rightDelta = Math.Clamp(rightDelta, -horizontalSteps, horizontalSteps);
        topDelta = Math.Clamp(topDelta, -verticalSteps, verticalSteps);
        bottomDelta = Math.Clamp(bottomDelta, -verticalSteps, verticalSteps);

        (int Left, int Top, int Right, int Bottom) DeltasAt(int x, int y) => (
            Ramp(leftDelta, x, horizontalSteps),
            Ramp(topDelta, y, verticalSteps),
            Ramp(rightDelta, x, horizontalSteps),
            Ramp(bottomDelta, y, verticalSteps));

        LayoutGridEditResult ResizeAt(int x, int y)
        {
            var delta = DeltasAt(x, y);
            return TryResize(profile, instanceId, delta.Left, delta.Top, delta.Right, delta.Bottom,
                settingsMapper, expandWidgetOwner, fitChildrenToBounds, reflowAdjacentContainers);
        }

        var requested = ResizeAt(horizontalSteps, verticalSteps);
        if (requested.Success || requested.Failure is not (
            LayoutGridFailure.OutOfGrid or LayoutGridFailure.Overlap or
            LayoutGridFailure.WidgetOutsideContainer or LayoutGridFailure.WidgetOverlap or
            LayoutGridFailure.DisconnectedContainerGraph or LayoutGridFailure.ContainerWouldExposeChild or
            LayoutGridFailure.InvalidAttachmentSide or LayoutGridFailure.MultipleAttachmentSides or
            LayoutGridFailure.CollapseTouchesOtherContainer))
        {
            return requested;
        }

        if (horizontalSteps > 0 && verticalSteps > 0 &&
            leftDelta <= 0 && rightDelta >= 0 && topDelta <= 0 && bottomDelta >= 0 &&
            FindAny(profile, instanceId) is LayoutWidgetElement { Enabled: true, GridBounds: { } bounds } &&
            FindWidgetOwner(profile, instanceId) is { } owner &&
            !CanExpandWidgetOwner(owner.ContainerId, owner.SlotKind, expandWidgetOwner))
        {
            // Growing a widget in a fixed slot can only remove free space.
            // Inspect every reachable size because obstacles can make the valid
            // region non-monotonic along either axis.
            var bestX = 0;
            var bestY = 0;
            var bestDistance = DistanceSquared(bestX, bestY);
            for (var column = 0; column <= horizontalSteps; column++)
            {
                for (var row = 0; row <= verticalSteps; row++)
                {
                    if (!FitsAt(column, row))
                    {
                        continue;
                    }

                    var candidateDistance = DistanceSquared(column, row);
                    if (candidateDistance < bestDistance)
                    {
                        bestX = column;
                        bestY = row;
                        bestDistance = candidateDistance;
                    }
                }
            }

            var closest = ResizeAt(bestX, bestY);
            if (closest.Success)
            {
                return closest;
            }

            bool FitsAt(int x, int y)
            {
                var delta = DeltasAt(x, y);
                var candidate = ResizeRect(bounds, delta.Left, delta.Top, delta.Right, delta.Bottom);
                return CanPlaceWidget(profile, owner.ContainerId, owner.SlotKind, candidate, instanceId);
            }
        }

        var distance = Math.Max(horizontalSteps, verticalSteps);
        var diagonal = Search(0, distance - 1, step => ResizeAt(
            Ramp(horizontalSteps, step, distance), Ramp(verticalSteps, step, distance)),
            LayoutGridEditResult.Ok(profile));
        if (horizontalSteps == 0 || verticalSteps == 0)
        {
            return diagonal.Result;
        }

        var x = Ramp(horizontalSteps, diagonal.Step, distance);
        var y = Ramp(verticalSteps, diagonal.Step, distance);
        // A corner can keep moving along either edge when an obstacle blocks the
        // diagonal. Compare both orders so an arbitrary axis does not win.
        var horizontal = Search(x, horizontalSteps, step => ResizeAt(step, y), diagonal.Result);
        var thenVertical = Search(y, verticalSteps, step => ResizeAt(horizontal.Step, step), horizontal.Result);
        var vertical = Search(y, verticalSteps, step => ResizeAt(x, step), diagonal.Result);
        var thenHorizontal = Search(x, horizontalSteps, step => ResizeAt(step, vertical.Step), vertical.Result);
        return DistanceSquared(horizontal.Step, thenVertical.Step) <= DistanceSquared(thenHorizontal.Step, vertical.Step)
            ? thenVertical.Result
            : thenHorizontal.Result;

        static int Ramp(int delta, int step, int count) => count == 0 ? 0 : delta * step / count;

        int DistanceSquared(int stepX, int stepY)
        {
            var remainingX = horizontalSteps - stepX;
            var remainingY = verticalSteps - stepY;
            return remainingX * remainingX + remainingY * remainingY;
        }

        static (int Step, LayoutGridEditResult Result) Search(
            int lower, int upper, Func<int, LayoutGridEditResult> evaluate, LayoutGridEditResult fallback)
        {
            // Reflow can move a neighbor past an obstacle, so valid sizes may
            // have gaps. Try the steps nearest the pointer first.
            for (var step = upper; step > lower; step--)
            {
                var candidate = evaluate(step);
                if (candidate.Success)
                {
                    return (step, candidate);
                }
            }

            return (lower, fallback);
        }
    }

    public static LayoutGridEditResult TryResize(
        LayoutProfile profile,
        string instanceId,
        LayoutEdge edge,
        int delta,
        IComponentSettingsMapper? settingsMapper = null)
    {
        return TryResize(
            profile,
            instanceId,
            edge == LayoutEdge.Left ? delta : 0,
            edge == LayoutEdge.Top ? delta : 0,
            edge == LayoutEdge.Right ? delta : 0,
            edge == LayoutEdge.Bottom ? delta : 0,
            settingsMapper);
    }

    public static LayoutGridEditResult TryResize(
        LayoutProfile profile,
        string instanceId,
        int leftDelta,
        int topDelta,
        int rightDelta,
        int bottomDelta,
        IComponentSettingsMapper? settingsMapper = null,
        bool expandWidgetOwner = false,
        bool fitChildrenToBounds = false,
        bool reflowAdjacentContainers = false)
    {
        if (leftDelta == 0 && topDelta == 0 && rightDelta == 0 && bottomDelta == 0)
        {
            return LayoutGridEditResult.Ok(profile);
        }

        if (LayoutSlotGeometry.TryParseSelectionId(instanceId, out var slotContainerId, out var slotKind))
        {
            return TryResizeSlot(
                profile,
                slotContainerId,
                slotKind,
                leftDelta,
                topDelta,
                rightDelta,
                bottomDelta,
                settingsMapper,
                reflowAdjacentContainers);
        }

        var target = FindAny(profile, instanceId);
        if (target is null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        switch (target)
        {
            case LayoutContainerElement container when container.GridBounds is { } bounds:
            {
                var resized = ResizeRect(bounds, leftDelta, topDelta, rightDelta, bottomDelta);
                if (resized.IsEmpty)
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.OutOfGrid);
                }

                var shifted = ShiftChildren(container, leftDelta, topDelta);
                var isShrinking = resized.Width < bounds.Width || resized.Height < bounds.Height;
                // A shrink must never rewrite child geometry. Once any child would
                // cross the new edge, stop the resize and preserve the authored layout.
                if (fitChildrenToBounds && !isShrinking)
                {
                    shifted = FitChildrenToContainer(shifted, resized.Width, resized.Height);
                }
                else if (ChildrenExposeContainer(shifted, resized.Width, resized.Height))
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerWouldExposeChild);
                }

                var candidate = profile with
                {
                    Containers = Replace(profile.Containers, shifted with { GridBounds = resized })
                };
                if (reflowAdjacentContainers)
                {
                    var reflowed = ReflowAdjacentContainers(
                        candidate,
                        instanceId,
                        bounds,
                        leftDelta,
                        topDelta,
                        rightDelta,
                        bottomDelta);
                    if (reflowed is null)
                    {
                        return LayoutGridEditResult.Fail(LayoutGridFailure.OutOfGrid);
                    }

                    candidate = reflowed;
                }
                return ValidateCandidate(candidate, instanceId, settingsMapper);
            }
            case LayoutCollapseContainer collapse when collapse.GridBounds is { } bounds:
            {
                var resized = ResizeRect(bounds, leftDelta, topDelta, rightDelta, bottomDelta);
                if (resized.IsEmpty)
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.OutOfGrid);
                }

                var shifted = ShiftChildren(collapse, leftDelta, topDelta);
                var isShrinking = resized.Width < bounds.Width || resized.Height < bounds.Height;
                // Keep the expanded slot intact while shrinking an edge container too;
                // the resize is rejected as soon as any child would be exposed.
                if (fitChildrenToBounds && !isShrinking)
                {
                    shifted = FitChildrenToCollapse(shifted, resized.Width, resized.Height);
                }
                else if (ChildrenExposeBounds(shifted.ExpandedSlot, resized))
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerWouldExposeChild);
                }

                var candidate = profile with
                {
                    CollapseContainers = Replace(profile.CollapseContainers, shifted with { GridBounds = resized })
                };
                return ValidateCandidate(candidate, instanceId, settingsMapper);
            }
            case LayoutWidgetElement widget when widget.GridBounds is { } bounds:
            {
                var owner = FindWidgetOwner(profile, instanceId);
                if (owner is null)
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
                }

                var resized = ResizeRect(bounds, leftDelta, topDelta, rightDelta, bottomDelta);
                if (resized.IsEmpty)
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.OutOfGrid);
                }

                // The trailing built-in container is independently resizable, but its
                // widgets must never resize the container or reflow its neighbors.
                // Keep this invariant at the constraint boundary so every editor path
                // gets the same behavior, even when it requests the default expansion.
                var canExpandWidgetOwner = CanExpandWidgetOwner(
                    owner.Value.ContainerId, owner.Value.SlotKind, expandWidgetOwner);

                return UpdateWidget(
                    profile,
                    owner.Value.ContainerId,
                    owner.Value.SlotKind,
                    widget with { GridBounds = resized },
                    settingsMapper,
                    canExpandWidgetOwner,
                    reflowAdjacentContainers && canExpandWidgetOwner,
                    bounds);
            }
            default:
                return LayoutGridEditResult.Fail(LayoutGridFailure.MissingGridBounds);
        }
    }

    private static bool CanExpandWidgetOwner(string containerId, LayoutSlotKind slotKind, bool expandWidgetOwner) =>
        expandWidgetOwner &&
        !string.Equals(containerId, LayoutContainerInstanceIds.Trailing, StringComparison.Ordinal) &&
        !LayoutSlotGeometry.IsIndependent(slotKind);

    public static LayoutGridEditResult TryRemove(LayoutProfile profile, string instanceId)
    {
        if (LayoutSlotGeometry.TryParseSelectionId(instanceId, out var slotContainerId, out var slotKind))
        {
            return TryRemoveSlot(profile, slotContainerId, slotKind, settingsMapper: null);
        }

        var target = FindAny(profile, instanceId);
        if (target is null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        if (target is LayoutContainerElement container)
        {
            var enabledCount = profile.Containers.Count(item => item.Enabled);
            if (enabledCount == 1 && container.Enabled)
            {
                return LayoutGridEditResult.Fail(LayoutGridFailure.LastNonCollapseContainer);
            }

            if (profile.CollapseContainers.Any(collapse =>
                    collapse.Enabled &&
                    string.Equals(collapse.Attachment.AnchorContainerId, instanceId, StringComparison.Ordinal)))
            {
                return LayoutGridEditResult.Fail(LayoutGridFailure.AnchorInUse);
            }

            var candidate = profile with
            {
                Containers = profile.Containers
                    .Where(item => !string.Equals(item.InstanceId, instanceId, StringComparison.Ordinal))
                    .ToArray()
            };
            var errors = ValidateProfile(candidate);
            if (errors.Count > 0)
            {
                return LayoutGridEditResult.Fail(PickFailure(errors, null));
            }

            return LayoutGridEditResult.Ok(candidate);
        }

        if (target is LayoutCollapseContainer)
        {
            var candidate = profile with
            {
                CollapseContainers = profile.CollapseContainers
                    .Where(item => !string.Equals(item.InstanceId, instanceId, StringComparison.Ordinal))
                    .ToArray()
            };
            return LayoutGridEditResult.Ok(candidate);
        }

        // 组件删除：从所属槽位移除。
        var widgetOwner = FindWidgetOwner(profile, instanceId);
        if (widgetOwner is null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        var slot = GetSlot(profile, widgetOwner.Value.ContainerId, widgetOwner.Value.SlotKind);
        if (slot is null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        var rewritten = slot with
        {
            Children = slot.Children
                .Where(item => !string.Equals(item.InstanceId, instanceId, StringComparison.Ordinal))
                .ToArray()
        };
        return LayoutGridEditResult.Ok(RewriteContainerSlot(profile, widgetOwner.Value.ContainerId, widgetOwner.Value.SlotKind, rewritten));
    }

    public static LayoutGridEditResult TrySetEnabled(
        LayoutProfile profile,
        string instanceId,
        bool enabled)
    {
        var target = FindAny(profile, instanceId);
        if (target is null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        if (target is LayoutContainerElement container)
        {
            if (!enabled)
            {
                var enabledCount = profile.Containers.Count(item => item.Enabled);
                if (enabledCount == 1 && container.Enabled)
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.LastNonCollapseContainer);
                }

                if (profile.CollapseContainers.Any(collapse =>
                        collapse.Enabled &&
                        string.Equals(collapse.Attachment.AnchorContainerId, instanceId, StringComparison.Ordinal)))
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.AnchorInUse);
                }
            }

            var candidate = profile with
            {
                Containers = Replace(profile.Containers, container with { Enabled = enabled })
            };
            return ValidateCandidate(candidate, instanceId);
        }

        if (target is LayoutCollapseContainer collapse)
        {
            var candidate = profile with
            {
                CollapseContainers = Replace(profile.CollapseContainers, collapse with { Enabled = enabled })
            };
            return ValidateCandidate(candidate, instanceId);
        }

        return LayoutGridEditResult.Fail(LayoutGridFailure.NotSupported);
    }

    /// <summary>
    /// 属性面板直接编辑 X/Y/W/H 时复用同一约束服务。
    /// Property-panel X/Y/W/H edits reuse this same constraint service.
    /// </summary>
    public static LayoutGridEditResult TrySetGridBounds(
        LayoutProfile profile,
        string instanceId,
        LayoutGridRect rect,
        IComponentSettingsMapper? settingsMapper = null)
    {
        if (LayoutSlotGeometry.TryParseSelectionId(instanceId, out var slotContainerId, out var slotKind) &&
            FindContainer(profile, slotContainerId) is { ContainerKind: LayoutContainerKind.HoverSwitch } slotOwner)
        {
            var slot = slotOwner.GetSlot(slotKind) with { GridBounds = rect };
            return UpdateIndependentSlot(profile, slotOwner, slotKind, slot, settingsMapper);
        }

        var target = FindAny(profile, instanceId);
        if (target is null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        switch (target)
        {
            case LayoutContainerElement container:
            {
                var candidate = profile with
                {
                    Containers = Replace(profile.Containers, container with { GridBounds = rect })
                };
                return ValidateCandidate(candidate, instanceId, settingsMapper);
            }
            case LayoutCollapseContainer collapse:
            {
                var candidate = profile with
                {
                    CollapseContainers = Replace(profile.CollapseContainers, collapse with { GridBounds = rect })
                };
                return ValidateCandidate(candidate, instanceId, settingsMapper);
            }
            case LayoutWidgetElement widget:
            {
                var owner = FindWidgetOwner(profile, instanceId);
                if (owner is null)
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
                }

                return ValidateCandidate(
                    ReplaceWidget(profile, owner.Value.ContainerId, owner.Value.SlotKind, widget with { GridBounds = rect }),
                    instanceId,
                    settingsMapper);
            }
            default:
                return LayoutGridEditResult.Fail(LayoutGridFailure.MissingGridBounds);
        }
    }

    // ---------- 查询 ----------

    /// <summary>
    /// 候选容器矩形是否可放置；ignoredId 表示移动中的对象自身。
    /// Whether a candidate container rectangle can be placed; ignoredId is the instance being moved.
    /// </summary>
    public static bool CanPlaceContainer(
        LayoutProfile profile,
        LayoutGridRect candidate,
        string? ignoredId = null)
    {
        if (candidate.IsEmpty || !IsInGrid(candidate, profile.Grid))
        {
            return false;
        }

        foreach (var container in profile.Containers)
        {
            if (string.Equals(container.InstanceId, ignoredId, StringComparison.Ordinal) ||
                container.GridBounds is not { } bounds)
            {
                continue;
            }

            if (candidate.Overlaps(bounds))
            {
                return false;
            }
        }

        foreach (var collapse in profile.CollapseContainers)
        {
            if (!collapse.Enabled || collapse.GridBounds is not { } collapseBounds)
            {
                continue;
            }

            if (candidate.Overlaps(collapseBounds))
            {
                return false;
            }

            var contact = ContactSide(candidate, collapseBounds);
            if (contact is null)
            {
                continue;
            }

            var isAnchor = string.Equals(collapse.Attachment.AnchorContainerId, ignoredId, StringComparison.Ordinal) &&
                contact == ConnectionSide(collapse.Attachment);
            if (!isAnchor)
            {
                return false;
            }
        }

        return IsConnectedAfterPlacement(profile, candidate, ignoredId);
    }

    /// <summary>
    /// 候选组件局部矩形是否可放入容器指定槽位；ignoredId 表示移动中的组件自身。
    /// Whether a candidate widget-local rectangle fits the container slot; ignoredId is the widget being moved.
    /// </summary>
    public static bool CanPlaceWidget(
        LayoutProfile profile,
        string ownerId,
        LayoutSlotKind slotKind,
        LayoutGridRect candidate,
        string? ignoredId = null)
    {
        var inlineOwner = FindContainer(profile, ownerId);
        var collapseOwner = FindCollapse(profile, ownerId);
        var ownerBounds = inlineOwner?.GridBounds ?? collapseOwner?.GridBounds;
        var slot = GetSlot(profile, ownerId, slotKind);
        if ((inlineOwner is null && collapseOwner is null) ||
            inlineOwner is { Enabled: false } ||
            collapseOwner is { Enabled: false } ||
            ownerBounds is not { } bounds ||
            slot is null)
        {
            return false;
        }

        var slotBounds = slot.ResolveBounds(bounds);

        if (candidate.IsEmpty ||
            candidate.X < 0 ||
            candidate.Y < 0 ||
            candidate.Right > slotBounds.Width ||
            candidate.Bottom > slotBounds.Height)
        {
            return false;
        }

        return slot.Children.OfType<LayoutWidgetElement>()
            .Where(widget => widget.Enabled &&
                !string.Equals(widget.InstanceId, ignoredId, StringComparison.Ordinal))
            .All(widget => widget.GridBounds is not { } bounds || !candidate.Overlaps(bounds));
    }

    // ---------- 内部工具 ----------

    private static LayoutGridEditResult ValidateCandidate(
        LayoutProfile candidate,
        string instanceId,
        IComponentSettingsMapper? settingsMapper = null)
    {
        var errors = ValidateProfile(candidate, settingsMapper);
        if (errors.Count == 0)
        {
            return LayoutGridEditResult.Ok(candidate);
        }

        return LayoutGridEditResult.Fail(PickFailure(errors, instanceId));
    }

    private static LayoutGridFailure PickFailure(IReadOnlyList<LayoutValidationError> errors, string? instanceId)
    {
        if (instanceId is not null)
        {
            var direct = errors.FirstOrDefault(error =>
                string.Equals(error.InstanceId, instanceId, StringComparison.Ordinal));
            if (direct is not null)
            {
                return direct.Failure;
            }
        }

        return errors.Count > 0 ? errors[0].Failure : LayoutGridFailure.NotSupported;
    }

    private static bool IsInGrid(LayoutGridRect rect, LayoutGridSettings grid) =>
        rect.Width >= 1 &&
        rect.Height >= 1 &&
        rect.X >= 0 &&
        rect.Y >= 0 &&
        rect.Right <= grid.Columns &&
        rect.Bottom <= grid.Rows;

    private static IEnumerable<ContainerRef> AllContainers(LayoutProfile profile)
    {
        foreach (var container in profile.Containers)
        {
            yield return new ContainerRef(container.InstanceId, container.Enabled, container.GridBounds);
        }

        foreach (var collapse in profile.CollapseContainers)
        {
            yield return new ContainerRef(collapse.InstanceId, collapse.Enabled, collapse.GridBounds);
        }
    }

    private readonly record struct ContainerRef(string InstanceId, bool Enabled, LayoutGridRect? GridBounds);

    /// <summary>
    /// 两个矩形是否边相接（垂直接边或水平接边且交叉长度至少一格）。
    /// Whether two rectangles share a vertical or horizontal edge with an intersection of at least one cell.
    /// </summary>
    public static bool AreEdgeConnected(LayoutGridRect a, LayoutGridRect b) =>
        ((a.Right == b.X || b.Right == a.X) &&
            Math.Min(a.Bottom, b.Bottom) > Math.Max(a.Y, b.Y)) ||
        ((a.Bottom == b.Y || b.Bottom == a.Y) &&
            Math.Min(a.Right, b.Right) > Math.Max(a.X, b.X));

    /// <summary>
    /// 返回 a 的哪条边与 b 相接；不相接时返回 null。
    /// Returns which side of a touches b, or null when they do not touch.
    /// </summary>
    public static LayoutEdge? ContactSide(LayoutGridRect a, LayoutGridRect b)
    {
        if (a.Bottom == b.Y && Math.Min(a.Right, b.Right) > Math.Max(a.X, b.X))
        {
            return LayoutEdge.Bottom;
        }

        if (a.Y == b.Bottom && Math.Min(a.Right, b.Right) > Math.Max(a.X, b.X))
        {
            return LayoutEdge.Top;
        }

        if (a.Right == b.X && Math.Min(a.Bottom, b.Bottom) > Math.Max(a.Y, b.Y))
        {
            return LayoutEdge.Right;
        }

        if (a.X == b.Right && Math.Min(a.Bottom, b.Bottom) > Math.Max(a.Y, b.Y))
        {
            return LayoutEdge.Left;
        }

        return null;
    }

    /// <summary>
    /// 折叠容器与锚点相接的自身边（AttachmentSide 是锚点被依附的边，故取对边）。
    /// The collapse container's own side that must touch the anchor (opposite of the anchor side).
    /// </summary>
    public static LayoutEdge ConnectionSide(LayoutAttachment attachment) => attachment.AttachmentSide switch
    {
        LayoutEdge.Top => LayoutEdge.Bottom,
        LayoutEdge.Bottom => LayoutEdge.Top,
        LayoutEdge.Left => LayoutEdge.Right,
        _ => LayoutEdge.Left
    };

    private static LayoutGridRect ResizeRect(
        LayoutGridRect rect,
        int leftDelta,
        int topDelta,
        int rightDelta,
        int bottomDelta) => new(
            rect.X + leftDelta,
            rect.Y + topDelta,
            rect.Width + rightDelta - leftDelta,
            rect.Height + bottomDelta - topDelta);

    private static bool ChildrenExposeContainer(
        LayoutContainerElement container,
        int width,
        int height)
    {
        return Slots(container).Any(slot =>
        {
            var slotBounds = slot.ResolveBounds(new LayoutGridRect(0, 0, width, height));
            if (slotBounds.X < 0 || slotBounds.Y < 0 ||
                slotBounds.Right > width || slotBounds.Bottom > height)
            {
                return true;
            }

            return slot.Children.OfType<LayoutWidgetElement>()
                .Where(widget => widget.Enabled && widget.GridBounds is not null)
                .Any(widget =>
                {
                    var bounds = widget.GridBounds!;
                    return bounds.X < 0 || bounds.Y < 0 ||
                        bounds.Right > slotBounds.Width || bounds.Bottom > slotBounds.Height;
                });
        });
    }

    private static LayoutContainerElement ShiftChildren(
        LayoutContainerElement container,
        int shiftX,
        int shiftY)
    {
        if (shiftX == 0 && shiftY == 0)
        {
            return container;
        }

        LayoutSlot Shift(LayoutSlot slot)
        {
            if (slot.GridBounds is { } slotBounds)
            {
                return slot with
                {
                    GridBounds = new LayoutGridRect(
                        slotBounds.X - shiftX,
                        slotBounds.Y - shiftY,
                        slotBounds.Width,
                        slotBounds.Height)
                };
            }

            return slot with
            {
                Children = slot.Children
                    .Select(child => child is LayoutWidgetElement { GridBounds: { } bounds } widget
                        ? widget with
                        {
                            GridBounds = new LayoutGridRect(
                                bounds.X - shiftX,
                                bounds.Y - shiftY,
                                bounds.Width,
                                bounds.Height)
                        }
                        : child)
                    .ToArray()
            };
        }
        return container with
        {
            PrimarySlot = Shift(container.PrimarySlot),
            SecondarySlot = Shift(container.SecondarySlot),
            TriggeredSlot = container.TriggeredSlot is { } triggered
                ? Shift(triggered)
                : null
        };
    }

    private static LayoutCollapseContainer ShiftChildren(
        LayoutCollapseContainer container,
        int shiftX,
        int shiftY)
    {
        if (shiftX == 0 && shiftY == 0)
        {
            return container;
        }

        return container with
        {
            ExpandedSlot = ShiftSlot(container.ExpandedSlot, -shiftX, -shiftY)
        };
    }

    private static LayoutSlot ShiftSlot(LayoutSlot slot, int offsetX, int offsetY) => slot with
    {
        Children = slot.Children
            .Select(child => child is LayoutWidgetElement { GridBounds: { } bounds } widget
                ? widget with
                {
                    GridBounds = new LayoutGridRect(
                        bounds.X + offsetX,
                        bounds.Y + offsetY,
                        bounds.Width,
                        bounds.Height)
                }
                : child)
            .ToArray()
    };

    private static LayoutContainerElement FitChildrenToContainer(
        LayoutContainerElement container,
        int width,
        int height)
    {
        LayoutSlot Fit(LayoutSlot slot) => FitSlot(slot, width, height);

        return container with
        {
            PrimarySlot = Fit(container.PrimarySlot),
            SecondarySlot = Fit(container.SecondarySlot),
            TriggeredSlot = container.TriggeredSlot is { } triggered
                ? Fit(triggered)
                : null
        };
    }

    private static LayoutCollapseContainer FitChildrenToCollapse(
        LayoutCollapseContainer container,
        int width,
        int height) =>
        container with { ExpandedSlot = FitSlot(container.ExpandedSlot, width, height) };

    private static LayoutSlot FitSlot(LayoutSlot slot, int width, int height)
    {
        var slotBounds = slot.GridBounds is { } current
            ? FitRect(current, width, height)
            : new LayoutGridRect(0, 0, width, height);
        return slot with
        {
            GridBounds = slot.GridBounds is null ? null : slotBounds,
            Children = slot.Children
                .Select(child => child is LayoutWidgetElement { GridBounds: { } bounds } widget
                    ? widget with { GridBounds = FitRect(bounds, slotBounds.Width, slotBounds.Height) }
                    : child)
                .ToArray()
        };
    }

    private static LayoutGridRect FitRect(LayoutGridRect bounds, int width, int height)
    {
        var safeWidth = Math.Max(1, width);
        var safeHeight = Math.Max(1, height);
        var x = Math.Clamp(bounds.X, 0, safeWidth - 1);
        var y = Math.Clamp(bounds.Y, 0, safeHeight - 1);
        var right = Math.Clamp(Math.Max(x + 1, bounds.Right), x + 1, safeWidth);
        var bottom = Math.Clamp(Math.Max(y + 1, bounds.Bottom), y + 1, safeHeight);
        return new LayoutGridRect(x, y, right - x, bottom - y);
    }

    /// <summary>
    /// Resize the selected container while keeping edge-connected neighbors
    /// attached to the moved edge. This is used by the visual editor only;
    /// the strict public resize path keeps rejecting overlaps for callers that
    /// require an immutable, already-valid profile.
    /// </summary>
    private static LayoutProfile? ReflowAdjacentContainers(
        LayoutProfile profile,
        string instanceId,
        LayoutGridRect original,
        int leftDelta,
        int topDelta,
        int rightDelta,
        int bottomDelta)
    {
        static bool Overlap(int firstStart, int firstEnd, int secondStart, int secondEnd) =>
            Math.Min(firstEnd, secondEnd) > Math.Max(firstStart, secondStart);

        static (int X, int Y) ShiftFor(
            LayoutGridRect bounds,
            LayoutGridRect originalBounds,
            int left,
            int top,
            int right,
            int bottom)
        {
            var x = 0;
            var y = 0;
            if (right != 0 && bounds.X >= originalBounds.Right &&
                Overlap(bounds.Y, bounds.Bottom, originalBounds.Y, originalBounds.Bottom))
            {
                x += right;
            }

            if (left != 0 && bounds.Right <= originalBounds.X &&
                Overlap(bounds.Y, bounds.Bottom, originalBounds.Y, originalBounds.Bottom))
            {
                x += left;
            }

            if (bottom != 0 && bounds.Y >= originalBounds.Bottom &&
                Overlap(bounds.X, bounds.Right, originalBounds.X, originalBounds.Right))
            {
                y += bottom;
            }

            if (top != 0 && bounds.Bottom <= originalBounds.Y &&
                Overlap(bounds.X, bounds.Right, originalBounds.X, originalBounds.Right))
            {
                y += top;
            }

            return (x, y);
        }

        LayoutGridRect Shift(LayoutGridRect bounds, int x, int y) =>
            new(bounds.X + x, bounds.Y + y, bounds.Width, bounds.Height);

        var containers = profile.Containers
            .Select(container =>
            {
                if (string.Equals(container.InstanceId, instanceId, StringComparison.Ordinal) ||
                    container.GridBounds is not { } bounds)
                {
                    return container;
                }

                var delta = ShiftFor(
                    bounds,
                    original,
                    leftDelta,
                    topDelta,
                    rightDelta,
                    bottomDelta);
                return delta == (0, 0)
                    ? container
                    : container with { GridBounds = Shift(bounds, delta.X, delta.Y) };
            })
            .ToArray();

        var collapseContainers = profile.CollapseContainers
            .Select(collapse =>
            {
                var delta = ShiftFor(
                    collapse.GridBounds,
                    original,
                    leftDelta,
                    topDelta,
                    rightDelta,
                    bottomDelta);
                return delta == (0, 0)
                    ? collapse
                    : collapse with { GridBounds = Shift(collapse.GridBounds, delta.X, delta.Y) };
            })
            .ToArray();

        var allBounds = containers
            .Select(item => item.GridBounds)
            .Concat(collapseContainers.Select(item => item.GridBounds))
            .Where(bounds => bounds is not null)
            .Select(bounds => bounds!)
            .ToArray();
        if (allBounds.Any(bounds => bounds.X < 0 || bounds.Y < 0))
        {
            return null;
        }

        var maxRight = allBounds.Length == 0 ? 0 : allBounds.Max(bounds => bounds.Right);
        var maxBottom = allBounds.Length == 0 ? 0 : allBounds.Max(bounds => bounds.Bottom);
        if (maxRight > LayoutGridSettings.MaximumColumns ||
            maxBottom > LayoutGridSettings.MaximumRows)
        {
            return null;
        }

        var grid = LayoutGridSettings.Normalize(profile.Grid);
        if (maxRight > grid.Columns || maxBottom > grid.Rows)
        {
            grid = grid with
            {
                Columns = Math.Max(grid.Columns, maxRight),
                Rows = Math.Max(grid.Rows, maxBottom)
            };
        }

        return profile with
        {
            Grid = grid,
            Containers = containers,
            CollapseContainers = collapseContainers
        };
    }

    private static bool ChildrenExposeBounds(LayoutSlot slot, LayoutGridRect owner)
    {
        return slot.Children.OfType<LayoutWidgetElement>()
            .Where(widget => widget.Enabled && widget.GridBounds is not null)
            .Any(widget =>
            {
                var bounds = widget.GridBounds!;
                return bounds.X < 0 ||
                    bounds.Y < 0 ||
                    bounds.Right > owner.Width ||
                    bounds.Bottom > owner.Height;
            });
    }

    private static bool IsConnectedAfterPlacement(
        LayoutProfile profile,
        LayoutGridRect candidate,
        string? ignoredId)
    {
        var rects = new List<LayoutGridRect>();
        foreach (var container in profile.Containers)
        {
            if (!container.Enabled || container.GridBounds is not { } bounds)
            {
                continue;
            }

            rects.Add(string.Equals(container.InstanceId, ignoredId, StringComparison.Ordinal)
                ? candidate
                : bounds);
        }

        if (ignoredId is null)
        {
            // 追加场景：候选矩形是尚未入图的新容器，必须参与连通性分析。
            // When appending, the candidate is a brand-new container and must join the graph.
            rects.Add(candidate);
        }

        if (rects.Count == 0)
        {
            return true;
        }

        var visited = new HashSet<int>();
        var queue = new Queue<int>();
        queue.Enqueue(0);
        visited.Add(0);
        while (queue.Count > 0)
        {
            var index = queue.Dequeue();
            for (var other = 0; other < rects.Count; other++)
            {
                if (visited.Contains(other))
                {
                    continue;
                }

                if (AreEdgeConnected(rects[index], rects[other]))
                {
                    visited.Add(other);
                    queue.Enqueue(other);
                }
            }
        }

        return visited.Count == rects.Count;
    }

    private static IReadOnlyList<T> Replace<T>(IReadOnlyList<T> source, T item)
    {
        return source.Select(existing => Match(existing, item) ? item : existing).ToArray();
    }

    private static bool Match<T>(T existing, T item) => (existing, item) switch
    {
        (LayoutElement a, LayoutElement b) =>
            string.Equals(a.InstanceId, b.InstanceId, StringComparison.Ordinal),
        (LayoutCollapseContainer a, LayoutCollapseContainer b) =>
            string.Equals(a.InstanceId, b.InstanceId, StringComparison.Ordinal),
        _ => Equals(existing, item)
    };

    private static (string ContainerId, LayoutSlotKind SlotKind)? FindWidgetOwner(
        LayoutProfile profile,
        string widgetId)
    {
        foreach (var container in profile.Containers)
        {
            if (container.PrimarySlot.Children.Any(child =>
                    string.Equals(child.InstanceId, widgetId, StringComparison.Ordinal)))
            {
                return (container.InstanceId, LayoutSlotKind.Primary);
            }

            if (container.SecondarySlot.Children.Any(child =>
                    string.Equals(child.InstanceId, widgetId, StringComparison.Ordinal)))
            {
                return (container.InstanceId, LayoutSlotKind.Secondary);
            }

            if (container.TriggeredSlot?.Children.Any(child =>
                    string.Equals(child.InstanceId, widgetId, StringComparison.Ordinal)) == true)
            {
                return (container.InstanceId, LayoutSlotKind.Triggered);
            }
        }

        foreach (var collapse in profile.CollapseContainers)
        {
            if (collapse.ExpandedSlot.Children.Any(child =>
                    string.Equals(child.InstanceId, widgetId, StringComparison.Ordinal)))
            {
                return (collapse.InstanceId, LayoutSlotKind.Expanded);
            }
        }

        return null;
    }

    private static LayoutSlot? GetSlot(LayoutProfile profile, string containerId, LayoutSlotKind slotKind)
    {
        if (FindContainer(profile, containerId) is { } container)
        {
            return container.GetSlot(slotKind);
        }

        if (FindCollapse(profile, containerId) is { } collapse)
        {
            return slotKind == LayoutSlotKind.Expanded ? collapse.ExpandedSlot : null;
        }

        return null;
    }

    private static LayoutProfile RewriteContainerSlot(
        LayoutProfile profile,
        string containerId,
        LayoutSlotKind slotKind,
        LayoutSlot slot)
    {
        if (FindCollapse(profile, containerId) is { } collapse)
        {
            return profile with
            {
                CollapseContainers = Replace(
                    profile.CollapseContainers,
                    collapse with { ExpandedSlot = slot })
            };
        }

        var container = FindContainer(profile, containerId);
        if (container is null)
        {
            return profile;
        }

        var updated = slotKind switch
        {
            LayoutSlotKind.Secondary => container with { SecondarySlot = slot },
            LayoutSlotKind.Triggered => container with { TriggeredSlot = slot },
            _ => container with { PrimarySlot = slot }
        };
        return profile with
        {
            Containers = Replace(profile.Containers, updated)
        };
    }

    private static LayoutProfile ReplaceWidget(
        LayoutProfile profile,
        string containerId,
        LayoutSlotKind slotKind,
        LayoutWidgetElement widget)
    {
        var current = GetSlot(profile, containerId, slotKind);
        if (current is null)
        {
            return profile;
        }

        var slot = current with
        {
            Children = current.Children
                .Select(child => string.Equals(child.InstanceId, widget.InstanceId, StringComparison.Ordinal)
                    ? widget
                    : child)
                .ToArray()
        };
        return RewriteContainerSlot(profile, containerId, slotKind, slot);
    }

    private static LayoutGridEditResult UpdateWidget(
        LayoutProfile profile,
        string containerId,
        LayoutSlotKind slotKind,
        LayoutWidgetElement widget,
        IComponentSettingsMapper? settingsMapper,
        bool expandOwner,
        bool reflowAdjacentContainers = false,
        LayoutGridRect? originalWidgetBounds = null)
    {
        if (widget.GridBounds is not { } candidateBounds)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.MissingGridBounds);
        }

        var inlineOwner = FindContainer(profile, containerId);
        var collapseOwner = FindCollapse(profile, containerId);
        var ownerBounds = inlineOwner?.GridBounds ?? collapseOwner?.GridBounds;
        var slot = GetSlot(profile, containerId, slotKind);
        if (ownerBounds is null || slot is null)
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.ContainerNotFound);
        }

        var originalOwnerBounds = ownerBounds;
        var independentSlot = inlineOwner is not null && LayoutSlotGeometry.IsIndependent(slotKind);
        var editableBounds = independentSlot
            ? slot.ResolveBounds(ownerBounds)
            : ownerBounds;

        var expandLeft = Math.Max(0, -candidateBounds.X);
        var expandTop = Math.Max(0, -candidateBounds.Y);
        var expandRight = Math.Max(0, candidateBounds.Right - editableBounds.Width);
        var expandBottom = Math.Max(0, candidateBounds.Bottom - editableBounds.Height);
        if (!expandOwner && (expandLeft > 0 || expandTop > 0 || expandRight > 0 || expandBottom > 0))
        {
            return LayoutGridEditResult.Fail(LayoutGridFailure.WidgetOutsideContainer);
        }

        var updatedProfile = profile;
        if (expandLeft > 0 || expandTop > 0 || expandRight > 0 || expandBottom > 0)
        {
            var expandedBounds = new LayoutGridRect(
                editableBounds.X - expandLeft,
                editableBounds.Y - expandTop,
                editableBounds.Width + expandLeft + expandRight,
                editableBounds.Height + expandTop + expandBottom);
            if (independentSlot)
            {
                var expandedSlot = slot with
                {
                    GridBounds = expandedBounds,
                    Children = ShiftSlot(slot, expandLeft, expandTop).Children
                };
                updatedProfile = RewriteContainerSlot(profile, containerId, slotKind, expandedSlot);
            }
            else if (inlineOwner is not null)
            {
                var expanded = ShiftChildren(inlineOwner, -expandLeft, -expandTop) with
                {
                    GridBounds = expandedBounds
                };
                updatedProfile = profile with
                {
                    Containers = Replace(profile.Containers, expanded)
                };
            }
            else if (collapseOwner is not null)
            {
                var expanded = ShiftChildren(collapseOwner, -expandLeft, -expandTop) with
                {
                    GridBounds = expandedBounds
                };
                updatedProfile = profile with
                {
                    CollapseContainers = Replace(profile.CollapseContainers, expanded)
                };
            }

            candidateBounds = new LayoutGridRect(
                candidateBounds.X + expandLeft,
                candidateBounds.Y + expandTop,
                candidateBounds.Width,
                candidateBounds.Height);
            widget = widget with { GridBounds = candidateBounds };
        }

        updatedProfile = ReplaceWidget(updatedProfile, containerId, slotKind, widget);
        if (reflowAdjacentContainers &&
            !independentSlot &&
            inlineOwner is not null &&
            originalWidgetBounds is { } originalWidget &&
            FindContainer(updatedProfile, containerId) is { GridBounds: { } currentOwnerBounds } currentOwner)
        {
            var originAfterExpansion = new LayoutGridRect(
                originalWidget.X + expandLeft,
                originalWidget.Y + expandTop,
                originalWidget.Width,
                originalWidget.Height);
            var currentWidgets = currentOwner.EnumerateContentSlots()
                .SelectMany(slot => slot.Children.OfType<LayoutWidgetElement>())
                .Where(item => item.Enabled && item.GridBounds is not null)
                .Select(item => item.GridBounds!)
                .ToArray();

            if (currentWidgets.Length > 0)
            {
                // Shrink only the owner edge pulled inward by this widget resize.
                // Other active widgets set the hard limit, so authored children
                // remain unchanged and inside the owner.
                var shrinkLeft = candidateBounds.X > originAfterExpansion.X
                    ? Math.Min(candidateBounds.X - originAfterExpansion.X, currentWidgets.Min(item => item.X))
                    : 0;
                var shrinkTop = candidateBounds.Y > originAfterExpansion.Y
                    ? Math.Min(candidateBounds.Y - originAfterExpansion.Y, currentWidgets.Min(item => item.Y))
                    : 0;
                var shrinkRight = candidateBounds.Right < originAfterExpansion.Right
                    ? Math.Min(originAfterExpansion.Right - candidateBounds.Right,
                        Math.Max(0, currentOwnerBounds.Width - currentWidgets.Max(item => item.Right)))
                    : 0;
                var shrinkBottom = candidateBounds.Bottom < originAfterExpansion.Bottom
                    ? Math.Min(originAfterExpansion.Bottom - candidateBounds.Bottom,
                        Math.Max(0, currentOwnerBounds.Height - currentWidgets.Max(item => item.Bottom)))
                    : 0;

                if (shrinkLeft > 0 || shrinkTop > 0 || shrinkRight > 0 || shrinkBottom > 0)
                {
                    var contractedBounds = new LayoutGridRect(
                        currentOwnerBounds.X + shrinkLeft,
                        currentOwnerBounds.Y + shrinkTop,
                        currentOwnerBounds.Width - shrinkLeft - shrinkRight,
                        currentOwnerBounds.Height - shrinkTop - shrinkBottom);
                    var contractedOwner = ShiftChildren(currentOwner, shrinkLeft, shrinkTop) with
                    {
                        GridBounds = contractedBounds
                    };
                    updatedProfile = updatedProfile with
                    {
                        Containers = Replace(updatedProfile.Containers, contractedOwner)
                    };
                }
            }

            var resizedOwnerBounds = FindContainer(updatedProfile, containerId)!.GridBounds!;
            var leftDelta = resizedOwnerBounds.X - originalOwnerBounds.X;
            var topDelta = resizedOwnerBounds.Y - originalOwnerBounds.Y;
            var rightDelta = resizedOwnerBounds.Right - originalOwnerBounds.Right;
            var bottomDelta = resizedOwnerBounds.Bottom - originalOwnerBounds.Bottom;
            if (leftDelta != 0 || topDelta != 0 || rightDelta != 0 || bottomDelta != 0)
            {
                var reflowed = ReflowAdjacentContainers(
                    updatedProfile,
                    containerId,
                    originalOwnerBounds,
                    leftDelta,
                    topDelta,
                    rightDelta,
                    bottomDelta);
                if (reflowed is null)
                {
                    return LayoutGridEditResult.Fail(LayoutGridFailure.OutOfGrid);
                }

                updatedProfile = reflowed;
            }
        }

        return ValidateCandidate(
            updatedProfile,
            widget.InstanceId,
            settingsMapper);
    }
}
