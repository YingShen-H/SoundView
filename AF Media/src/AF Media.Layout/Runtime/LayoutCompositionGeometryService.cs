using AFMedia.Layout.Models;
using AFMedia.Layout.Editing;

namespace AFMedia.Layout.Runtime;

/// <summary>
/// Pure composition geometry for expanded and collapsed layout containers.
/// </summary>
public static class LayoutCompositionGeometryService
{
    public static LayoutSize GridRectToDip(LayoutGridRect rect, int cellSizeDip)
    {
        var cell = Math.Max(cellSizeDip, 1);
        return new LayoutSize(rect.Width * cell, rect.Height * cell);
    }

    public static LayoutSize CalculateDesiredSize(LayoutProfile profile)
    {
        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var union = LayoutGridGeometryService.CalculateBodyGridBounds(profile);
        return union is null
            ? new LayoutSize(grid.CellSizeDip, grid.CellSizeDip)
            : GridRectToDip(union, grid.CellSizeDip);
    }

    public static LayoutSize CalculateCompositionSize(
        LayoutProfile profile,
        IReadOnlySet<string>? expandedCollapseIds = null)
    {
        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var union = CalculateCompositionGridBounds(profile, expandedCollapseIds);
        return union is null
            ? new LayoutSize(grid.CellSizeDip, grid.CellSizeDip)
            : GridRectToDip(union, grid.CellSizeDip);
    }

    /// <summary>
    /// Returns the visual scale applied by ComponentLayoutSurface to the layout root.
    /// The host must include this transform when reserving space, otherwise the
    /// transformed content is clipped by its unscaled parent.
    /// </summary>
    public static (double X, double Y) GetSurfaceScale(LayoutProfile profile)
    {
        var length = Math.Clamp(profile.Surface.LengthScalePercent, 70, 125) / 100d;
        var thickness = Math.Clamp(profile.Surface.ThicknessScalePercent, 70, 125) / 100d;
        return profile.LayoutMode == PlayerLayoutMode.Vertical
            ? (thickness, length)
            : (length, thickness);
    }

    /// <summary>
    /// Expands the logical grid for the visual surface while preserving widget
    /// sizes. The previous implementation used a LayoutTransform, which also
    /// stretched text, artwork and icons. Extra cells are introduced by expanding
    /// container geometry and remapping child positions inside each container.
    /// </summary>
    public static LayoutProfile ExpandForSurface(LayoutProfile profile)
    {
        var normalizedGrid = LayoutGridSettings.Normalize(profile.Grid);
        var requestedScale = GetSurfaceScale(profile);
        var preserveLengthScale = profile.LayoutMode == PlayerLayoutMode.Vertical
            ? requestedScale.Y < 1 && !IsShrinkBlocked(profile, requestedScale.Y, axisIsX: false)
            : requestedScale.X < 1 && !IsShrinkBlocked(profile, requestedScale.X, axisIsX: true);
        var preserveThicknessScale = profile.LayoutMode == PlayerLayoutMode.Vertical
            ? requestedScale.X < 1 && !IsShrinkBlocked(profile, requestedScale.X, axisIsX: true)
            : requestedScale.Y < 1 && !IsShrinkBlocked(profile, requestedScale.Y, axisIsX: false);
        // A shrink operation cannot safely reduce a packed grid without making
        // fixed-size widgets overlap. Keep the original geometry below 100% and
        // use the grid-expansion path for all larger values.
        var scale = (
            X: Math.Max(1, requestedScale.X),
            Y: Math.Max(1, requestedScale.Y));
        var body = LayoutGridGeometryService.CalculateBodyGridBounds(profile);
        if (body is null || (Math.Abs(scale.X - 1) < 0.0001 && Math.Abs(scale.Y - 1) < 0.0001))
        {
            return profile with
            {
                Surface = profile.Surface with
                {
                    LengthScalePercent = preserveLengthScale
                    ? profile.Surface.LengthScalePercent
                    : 100,
                    ThicknessScalePercent = preserveThicknessScale
                    ? profile.Surface.ThicknessScalePercent
                    : 100
                }
            };
        }

        var containers = profile.Containers
            .Select(container => TransformTopLevelContainer(container, body, scale))
            .ToArray();
        var collapseContainers = profile.CollapseContainers
            .Select(collapse => TransformCollapseContainer(collapse, body, scale))
            .ToArray();

        var maxRight = body.Right;
        var maxBottom = body.Bottom;
        foreach (var container in containers)
        {
            if (container.GridBounds is { } bounds)
            {
                maxRight = Math.Max(maxRight, bounds.Right);
                maxBottom = Math.Max(maxBottom, bounds.Bottom);
            }
        }
        foreach (var collapse in collapseContainers)
        {
            maxRight = Math.Max(maxRight, collapse.GridBounds.Right);
            maxBottom = Math.Max(maxBottom, collapse.GridBounds.Bottom);
        }

        var grid = normalizedGrid with
        {
            Columns = Math.Clamp(Math.Max(normalizedGrid.Columns, maxRight), LayoutGridSettings.MinimumCells, LayoutGridSettings.MaximumColumns),
            Rows = Math.Clamp(Math.Max(normalizedGrid.Rows, maxBottom), LayoutGridSettings.MinimumCells, LayoutGridSettings.MaximumRows)
        };
        return profile with
        {
            Surface = profile.Surface with
            {
                LengthScalePercent = preserveLengthScale
                    ? profile.Surface.LengthScalePercent
                    : 100,
                ThicknessScalePercent = preserveThicknessScale
                    ? profile.Surface.ThicknessScalePercent
                    : 100
            },
            Grid = grid,
            Containers = containers,
            CollapseContainers = collapseContainers
        };
    }

    public static LayoutSize CalculateScaledCompositionSize(
        LayoutProfile profile,
        IReadOnlySet<string>? expandedCollapseIds = null)
    {
        var size = CalculateCompositionSize(profile, expandedCollapseIds);
        var scale = GetSurfaceScale(profile);
        return new LayoutSize(size.WidthDip * scale.X, size.HeightDip * scale.Y);
    }

    public static LayoutGridRect? CalculateCompositionGridBounds(
        LayoutProfile profile,
        IReadOnlySet<string>? expandedCollapseIds = null)
    {
        var union = LayoutGridGeometryService.CalculateBodyGridBounds(profile);
        foreach (var collapse in profile.CollapseContainers)
        {
            if (!collapse.Enabled)
            {
                continue;
            }

            var bounds = collapse.GridBounds;
            var expanded = expandedCollapseIds is null || expandedCollapseIds.Contains(collapse.InstanceId);
            var footprint = expanded
                ? bounds
                : CalculateCollapseTriggerBounds(collapse, profile);
            union = union is { } current ? Union(current, footprint) : footprint;
        }

        return union;
    }

    public static LayoutGridRect CalculateCollapseTriggerBounds(
        LayoutCollapseContainer collapse,
        LayoutProfile profile)
    {
        var bounds = collapse.GridBounds;
        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var info = AFMedia.Services.LayoutGridConstraintService.ResolveAttachment(collapse, profile);
        if (!info.Valid || info.SharedEdge.IsEmpty)
        {
            return ClampToGrid(bounds, grid);
        }

        var cellSize = Math.Max(grid.CellSizeDip, 1);
        var trigger = Math.Max(
            1,
            (int)Math.Ceiling(Math.Clamp(collapse.TriggerThicknessDip, 2, 24) / (double)cellSize));
        var shared = info.SharedEdge;
        var side = AFMedia.Services.LayoutGridConstraintService.ConnectionSide(collapse.Attachment);
        var rect = side switch
        {
            LayoutEdge.Top => new LayoutGridRect(shared.X, bounds.Y, shared.Width, Math.Min(trigger, bounds.Height)),
            LayoutEdge.Bottom => new LayoutGridRect(shared.X, bounds.Bottom - Math.Min(trigger, bounds.Height), shared.Width, Math.Min(trigger, bounds.Height)),
            LayoutEdge.Left => new LayoutGridRect(bounds.X, shared.Y, Math.Min(trigger, bounds.Width), shared.Height),
            _ => new LayoutGridRect(bounds.Right - Math.Min(trigger, bounds.Width), shared.Y, Math.Min(trigger, bounds.Width), shared.Height)
        };
        return ClampToGrid(rect, grid);
    }

    private static LayoutGridRect ClampToGrid(LayoutGridRect rect, LayoutGridSettings grid)
    {
        var left = Math.Max(0, rect.X);
        var top = Math.Max(0, rect.Y);
        var right = Math.Min(grid.Columns, rect.Right);
        var bottom = Math.Min(grid.Rows, rect.Bottom);
        return new LayoutGridRect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static LayoutGridRect Union(LayoutGridRect a, LayoutGridRect b) =>
        new(
            Math.Min(a.X, b.X),
            Math.Min(a.Y, b.Y),
            Math.Max(a.Right, b.Right) - Math.Min(a.X, b.X),
            Math.Max(a.Bottom, b.Bottom) - Math.Min(a.Y, b.Y));

    private static LayoutContainerElement TransformTopLevelContainer(
        LayoutContainerElement container,
        LayoutGridRect body,
        (double X, double Y) scale)
    {
        if (container.GridBounds is not { } oldBounds)
        {
            return container;
        }

        var newBounds = TransformGlobalRect(oldBounds, body, scale);
        return container with
        {
            GridBounds = newBounds,
            PrimarySlot = TransformSlot(container.PrimarySlot, oldBounds, newBounds),
            SecondarySlot = TransformSlot(container.SecondarySlot, oldBounds, newBounds),
            TriggeredSlot = container.TriggeredSlot is { } triggered
                ? TransformSlot(triggered, oldBounds, newBounds)
                : null
        };
    }

    private static LayoutCollapseContainer TransformCollapseContainer(
        LayoutCollapseContainer collapse,
        LayoutGridRect body,
        (double X, double Y) scale)
    {
        var newBounds = TransformGlobalRect(collapse.GridBounds, body, scale);
        return collapse with
        {
            GridBounds = newBounds,
            ExpandedSlot = TransformSlot(
                collapse.ExpandedSlot,
                collapse.GridBounds,
                newBounds)
        };
    }

    private static LayoutSlot TransformSlot(
        LayoutSlot slot,
        LayoutGridRect oldOwner,
        LayoutGridRect newOwner)
    {
        var oldSlotBounds = slot.ResolveBounds(oldOwner);
        var newSlotBounds = slot.GridBounds is null
            ? new LayoutGridRect(0, 0, newOwner.Width, newOwner.Height)
            : TransformLocalRect(oldSlotBounds, oldOwner, newOwner, expandSize: true);
        var children = slot.Children
            .Select(child => TransformChild(child, oldSlotBounds, newSlotBounds))
            .ToArray();
        return slot with
        {
            GridBounds = slot.GridBounds is null ? null : newSlotBounds,
            Children = children
        };
    }

    private static LayoutElement TransformChild(
        LayoutElement child,
        LayoutGridRect oldOwner,
        LayoutGridRect newOwner)
    {
        if (child.GridBounds is not { } oldBounds)
        {
            return child;
        }

        var newBounds = TransformLocalRect(oldBounds, oldOwner, newOwner, expandSize: child is LayoutContainerElement);
        return child switch
        {
            LayoutContainerElement nested => nested with
            {
                GridBounds = newBounds,
                PrimarySlot = TransformSlot(nested.PrimarySlot, oldBounds, newBounds),
                SecondarySlot = TransformSlot(nested.SecondarySlot, oldBounds, newBounds),
                TriggeredSlot = nested.TriggeredSlot is { } triggered
                    ? TransformSlot(triggered, oldBounds, newBounds)
                    : null
            },
            LayoutWidgetElement widget => widget with { GridBounds = newBounds },
            _ => child
        };
    }

    private static LayoutGridRect TransformGlobalRect(
        LayoutGridRect bounds,
        LayoutGridRect body,
        (double X, double Y) scale)
    {
        var left = MapGridEdge(bounds.X, body.X, scale.X);
        var right = MapGridEdge(bounds.Right, body.X, scale.X);
        var top = MapGridEdge(bounds.Y, body.Y, scale.Y);
        var bottom = MapGridEdge(bounds.Bottom, body.Y, scale.Y);
        return new LayoutGridRect(
            left,
            top,
            Math.Max(1, right - left),
            Math.Max(1, bottom - top));
    }

    private static LayoutGridRect TransformLocalRect(
        LayoutGridRect bounds,
        LayoutGridRect oldOwner,
        LayoutGridRect newOwner,
        bool expandSize)
    {
        var xScale = oldOwner.Width > 0 ? newOwner.Width / (double)oldOwner.Width : 1;
        var yScale = oldOwner.Height > 0 ? newOwner.Height / (double)oldOwner.Height : 1;
        var left = MapGridEdge(bounds.X, 0, xScale);
        var top = MapGridEdge(bounds.Y, 0, yScale);
        // Rounded edges keep adjacent slots aligned and within their expanded owner.
        var width = expandSize ? MapGridEdge(bounds.Right, 0, xScale) - left : bounds.Width;
        var height = expandSize ? MapGridEdge(bounds.Bottom, 0, yScale) - top : bounds.Height;
        return new LayoutGridRect(
            Math.Max(0, left),
            Math.Max(0, top),
            Math.Max(1, width),
            Math.Max(1, height));
    }

    private static int MapGridEdge(int coordinate, int origin, double scale) =>
        origin + (int)Math.Round((coordinate - origin) * scale, MidpointRounding.AwayFromZero);

    private static bool IsShrinkBlocked(LayoutProfile profile, double requestedScale, bool axisIsX)
    {
        if (requestedScale >= 1)
        {
            return false;
        }

        var body = LayoutGridGeometryService.CalculateBodyGridBounds(profile);
        var fixedContent = CalculateFixedContentBounds(profile);
        if (body is null || fixedContent is null)
        {
            return false;
        }

        var bodyLength = axisIsX ? body.Width : body.Height;
        var fixedLength = axisIsX ? fixedContent.Width : fixedContent.Height;
        return bodyLength > 0 && bodyLength * requestedScale + 0.0001 < fixedLength;
    }

    private static LayoutGridRect? CalculateFixedContentBounds(LayoutProfile profile)
    {
        LayoutGridRect? union = null;
        foreach (var container in profile.Containers.Where(item =>
                     item.Enabled && item.GridBounds is not null))
        {
            var bounds = container.GridBounds!;
            var hasContent = false;
            foreach (var slot in EnumerateSlots(container))
            {
                var slotBounds = slot.ResolveBounds(bounds);
                hasContent |= AddFixedContentBounds(
                    slot,
                    bounds.X + slotBounds.X,
                    bounds.Y + slotBounds.Y,
                    ref union);
            }

            // Empty containers still have an intrinsic editor/runtime minimum. Keep
            // their footprint fixed instead of shrinking them into a zero-sized slot.
            if (!hasContent)
            {
                union = union is { } current ? Union(current, bounds) : bounds;
            }
        }

        return union;
    }

    private static bool AddFixedContentBounds(
        LayoutSlot slot,
        int originX,
        int originY,
        ref LayoutGridRect? union)
    {
        var hasContent = false;
        foreach (var child in slot.Children.Where(item => item.Enabled && item.GridBounds is not null))
        {
            var bounds = child.GridBounds!;
            var global = new LayoutGridRect(
                originX + bounds.X,
                originY + bounds.Y,
                bounds.Width,
                bounds.Height);
            if (child is LayoutWidgetElement)
            {
                union = union is { } current ? Union(current, global) : global;
                hasContent = true;
                continue;
            }

            if (child is LayoutContainerElement nested)
            {
                var nestedHasContent = false;
                foreach (var nestedSlot in EnumerateSlots(nested))
                {
                    nestedHasContent |= AddFixedContentBounds(
                        nestedSlot,
                        global.X,
                        global.Y,
                        ref union);
                }

                if (!nestedHasContent)
                {
                    union = union is { } current ? Union(current, global) : global;
                }

                hasContent |= nestedHasContent || global.Width > 0 && global.Height > 0;
            }
        }

        return hasContent;
    }

    private static IEnumerable<LayoutSlot> EnumerateSlots(LayoutContainerElement container)
    {
        yield return container.PrimarySlot;
        if (container.ContainerKind == LayoutContainerKind.HoverSwitch)
        {
            yield return container.SecondarySlot;
            yield return container.TriggeredSlot ?? LayoutSlot.Empty("triggered");
        }
    }
}

public readonly record struct LayoutSize(double WidthDip, double HeightDip);
