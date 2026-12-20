using AFMedia.Components.BuiltIn.System;
using AFMedia.Layout.Models;
using AFMedia.Layout.Model;

namespace AFMedia.Layout.Serialization;

public static class LayoutDocumentNormalizer
{
    public static LayoutDocument Normalize(LayoutDocument document)
    {
        if (document.SchemaVersion > LayoutSchemaVersion())
        {
            throw new InvalidDataException($"Unsupported layout schema version: {document.SchemaVersion}.");
        }

        return document with
        {
            SchemaVersion = LayoutSchemaVersion(),
            Horizontal = NormalizeProfile(document.Horizontal with
            {
                Key = LayoutProfileKey.Horizontal,
                LayoutMode = PlayerLayoutMode.Horizontal
            }),
            Vertical = NormalizeProfile(document.Vertical with
            {
                Key = LayoutProfileKey.Vertical,
                LayoutMode = PlayerLayoutMode.Vertical
            })
        };
    }

    public static void ValidateOrThrow(LayoutDocument document)
    {
        var failures = document.Horizontal
            .GetValidationErrors("horizontal")
            .Concat(document.Vertical.GetValidationErrors("vertical"))
            .ToArray();
        if (failures.Length > 0)
        {
            throw new InvalidDataException($"Layout validation failed: {string.Join("; ", failures)}");
        }
    }

    private static LayoutProfile NormalizeProfile(LayoutProfile profile)
    {
        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var containers = profile.Containers.Select(container =>
        {
            var bounds = NormalizeBounds(container.GridBounds, grid);
            return container with
            {
                GridBounds = bounds,
                PrimarySlot = NormalizeSlot(container.PrimarySlot, bounds),
                SecondarySlot = NormalizeSlot(container.SecondarySlot, bounds),
                TriggeredSlot = NormalizeSlot(container.TriggeredSlot ?? LayoutSlot.Empty("triggered"), bounds),
                ApplicationTriggers = NormalizeApplicationTriggers(container.ApplicationTriggers)
            };
        }).ToArray();
        var collapseContainers = profile.CollapseContainers.Select(collapse =>
        {
            var bounds = NormalizeBounds(collapse.GridBounds, grid)!;
            return collapse with
            {
                GridBounds = bounds,
                ExpandedSlot = NormalizeSlot(collapse.ExpandedSlot, bounds)
            };
        }).ToArray();
        return profile with
        {
            Grid = grid,
            Containers = containers,
            CollapseContainers = collapseContainers
        };
    }

    private static LayoutSlot NormalizeSlot(LayoutSlot slot, LayoutGridRect? ownerBounds = null) =>
        slot with
        {
            GridBounds = NormalizeLocalBounds(slot.GridBounds, ownerBounds),
            Children = slot.Children.Select(NormalizeElement).ToArray()
        };

    private static IReadOnlyList<LayoutApplicationTrigger> NormalizeApplicationTriggers(
        IReadOnlyList<LayoutApplicationTrigger>? triggers) =>
        (triggers ?? [])
            .Where(trigger => !string.IsNullOrWhiteSpace(trigger.ProcessName))
            .Select(trigger => new LayoutApplicationTrigger(
                System.IO.Path.GetFileNameWithoutExtension(trigger.ProcessName.Trim())))
            .ToArray();

    private static LayoutElement NormalizeElement(LayoutElement element) => element switch
    {
        LayoutWidgetElement widget => widget with
        {
            GridBounds = widget.GridBounds?.Normalized,
            Settings = NormalizeWidgetSettings(widget.Settings)
        },
        LayoutContainerElement container => container with
        {
            GridBounds = container.GridBounds?.Normalized,
            PrimarySlot = NormalizeSlot(container.PrimarySlot, container.GridBounds?.Normalized),
            SecondarySlot = NormalizeSlot(container.SecondarySlot, container.GridBounds?.Normalized),
            TriggeredSlot = NormalizeSlot(container.TriggeredSlot ?? LayoutSlot.Empty("triggered"), container.GridBounds?.Normalized),
            ApplicationTriggers = NormalizeApplicationTriggers(container.ApplicationTriggers)
        },
        _ => element
    };

    private static WidgetSettings NormalizeWidgetSettings(WidgetSettings settings) => settings switch
    {
        MetricsWidgetSettings metrics => metrics with
        {
            FontSizeDip = MetricDisplaySettings.NormalizeFontSizeDip(metrics.FontSizeDip),
            FontWeight = MetricDisplaySettings.NormalizeFontWeight(metrics.FontWeight)
        },
        DedicatedMetricWidgetSettings metric => metric with
        {
            FontSizeDip = MetricDisplaySettings.NormalizeFontSizeDip(metric.FontSizeDip),
            FontWeight = MetricDisplaySettings.NormalizeFontWeight(metric.FontWeight)
        },
        MediaTextWidgetSettings text => text with
        {
            FontWeight = MetricDisplaySettings.NormalizeFontWeight(text.FontWeight)
        },
        LyricsWidgetSettings lyrics => lyrics with
        {
            FontWeight = MetricDisplaySettings.NormalizeFontWeight(lyrics.FontWeight)
        },
        WirelessBatteryWidgetSettings battery => battery with
        {
            FontWeight = MetricDisplaySettings.NormalizeFontWeight(battery.FontWeight)
        },
        _ => settings
    };

    private static LayoutGridRect? NormalizeBounds(LayoutGridRect? bounds, LayoutGridSettings grid)
    {
        if (bounds is null) return null;
        var normalized = bounds.Normalized;
        var x = Math.Clamp(normalized.X, 0, Math.Max(0, grid.Columns - 1));
        var y = Math.Clamp(normalized.Y, 0, Math.Max(0, grid.Rows - 1));
        var width = Math.Clamp(normalized.Width, 1, grid.Columns - x);
        var height = Math.Clamp(normalized.Height, 1, grid.Rows - y);
        return new LayoutGridRect(x, y, width, height);
    }

    private static LayoutGridRect? NormalizeLocalBounds(
        LayoutGridRect? bounds,
        LayoutGridRect? ownerBounds)
    {
        if (bounds is null)
        {
            return null;
        }
        if (ownerBounds is null)
        {
            return bounds.Normalized;
        }

        var normalized = bounds.Normalized;
        var x = Math.Clamp(normalized.X, 0, Math.Max(0, ownerBounds.Width - 1));
        var y = Math.Clamp(normalized.Y, 0, Math.Max(0, ownerBounds.Height - 1));
        var width = Math.Clamp(normalized.Width, 1, ownerBounds.Width - x);
        var height = Math.Clamp(normalized.Height, 1, ownerBounds.Height - y);
        return new LayoutGridRect(x, y, width, height);
    }

    private static int LayoutSchemaVersion() => LayoutSchemaContract.Version;

    private static IEnumerable<string> GetValidationErrors(this LayoutProfile profile, string label)
    {
        foreach (var error in Services.LayoutGridConstraintService.ValidateProfile(profile))
        {
            yield return $"{label}:{error.InstanceId}:{error.Failure}";
        }
    }
}
