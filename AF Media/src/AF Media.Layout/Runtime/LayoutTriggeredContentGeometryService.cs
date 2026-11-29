using AFMedia.Layout.Models;

namespace AFMedia.Layout.Runtime;

/// <summary>
/// Reserves an orthogonal grid band for application-triggered content while it is visible.
/// This is a transient profile transform; saved layout coordinates are never changed.
/// </summary>
public static class LayoutTriggeredContentGeometryService
{
    public static LayoutProfile Arrange(
        LayoutProfile profile,
        IReadOnlySet<string>? triggeredContainerIds,
        bool triggeredBeforeNear = false,
        bool reserveRuntimeLane = true)
    {
        if (!reserveRuntimeLane)
        {
            return profile;
        }

        if (triggeredContainerIds is null || triggeredContainerIds.Count == 0)
        {
            return profile;
        }

        var body = LayoutGridGeometryService.CalculateBodyGridBounds(profile);
        if (body is null)
        {
            return profile;
        }

        var activeContainers = profile.Containers
            .Where(container => container.Enabled &&
                container.ContainerKind == LayoutContainerKind.HoverSwitch &&
                triggeredContainerIds.Contains(container.InstanceId) &&
                container.GridBounds is not null &&
                container.SecondarySlot.GridBounds is null &&
                container.TriggeredSlot?.GridBounds is null &&
                container.TriggeredSlot?.Children.Any(child => child.Enabled) == true)
            .Select(container => container.InstanceId)
            .ToHashSet(StringComparer.Ordinal);
        if (activeContainers.Count == 0)
        {
            return profile;
        }

        var vertical = profile.LayoutMode == PlayerLayoutMode.Vertical;
        var laneSize = vertical ? body.Width : body.Height;
        var deltaX = vertical ? laneSize : 0;
        var deltaY = vertical ? 0 : laneSize;
        var containers = profile.Containers.ToArray();
        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var maxColumns = grid.Columns;
        var maxRows = grid.Rows;

        for (var index = 0; index < containers.Length; index++)
        {
            var container = containers[index];
            if (container.GridBounds is not { } bounds)
            {
                continue;
            }

            if (!activeContainers.Contains(container.InstanceId))
            {
                if (triggeredBeforeNear && container.Enabled)
                {
                    containers[index] = container with
                    {
                        GridBounds = OffsetGlobalBounds(bounds, deltaX, deltaY)
                    };
                }

                continue;
            }

            var slotOffsetX = triggeredBeforeNear ? 0 : deltaX;
            var slotOffsetY = triggeredBeforeNear ? 0 : deltaY;
            containers[index] = container with
            {
                GridBounds = vertical
                    ? bounds with { Width = bounds.Width + laneSize }
                    : bounds with { Height = bounds.Height + laneSize },
                SecondarySlot = triggeredBeforeNear
                    ? OffsetSlot(container.SecondarySlot, deltaX, deltaY)
                    : container.SecondarySlot,
                TriggeredSlot = triggeredBeforeNear
                    ? container.TriggeredSlot
                    : OffsetSlot(container.TriggeredSlot!, slotOffsetX, slotOffsetY)
            };
        }

        var collapses = profile.CollapseContainers;
        if (triggeredBeforeNear)
        {
            collapses = collapses.Select(collapse => collapse with
            {
                GridBounds = OffsetGlobalBounds(collapse.GridBounds, deltaX, deltaY)
            }).ToArray();
        }

        foreach (var container in containers)
        {
            if (container.Enabled && container.GridBounds is { } bounds)
            {
                maxColumns = Math.Max(maxColumns, bounds.Right);
                maxRows = Math.Max(maxRows, bounds.Bottom);
            }
        }
        foreach (var collapse in collapses.Where(item => item.Enabled))
        {
            maxColumns = Math.Max(maxColumns, collapse.GridBounds.Right);
            maxRows = Math.Max(maxRows, collapse.GridBounds.Bottom);
        }

        return profile with
        {
            Grid = grid with
            {
                Columns = Math.Clamp(maxColumns, LayoutGridSettings.MinimumCells, LayoutGridSettings.MaximumColumns),
                Rows = Math.Clamp(maxRows, LayoutGridSettings.MinimumCells, LayoutGridSettings.MaximumRows)
            },
            Containers = containers,
            CollapseContainers = collapses
        };
    }

    private static LayoutGridRect OffsetGlobalBounds(
        LayoutGridRect bounds,
        int offsetX,
        int offsetY) =>
        new(bounds.X + offsetX, bounds.Y + offsetY, bounds.Width, bounds.Height);

    private static LayoutSlot OffsetSlot(LayoutSlot slot, int offsetX, int offsetY) =>
        slot with
        {
            GridBounds = slot.GridBounds is { } bounds
                ? new LayoutGridRect(bounds.X + offsetX, bounds.Y + offsetY, bounds.Width, bounds.Height)
                : null,
            Children = slot.Children.Select(child => OffsetElement(child, offsetX, offsetY)).ToArray()
        };

    private static LayoutElement OffsetElement(LayoutElement element, int offsetX, int offsetY)
    {
        if (element.GridBounds is not { } bounds)
        {
            return element;
        }

        var offset = new LayoutGridRect(
            bounds.X + offsetX,
            bounds.Y + offsetY,
            bounds.Width,
            bounds.Height);
        return element switch
        {
            LayoutContainerElement nested => nested with { GridBounds = offset },
            LayoutWidgetElement widget => widget with { GridBounds = offset },
            _ => element
        };
    }
}
