using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.System;

namespace AFMedia.Components.BuiltIn.Media;

public sealed class MediaSourceDefinition : ComponentDefinitionBase<MediaSourceSettings>
{
    public override ComponentMetadata Metadata { get; } = new(
        ComponentTypeIds.MediaSource, "Settings.LayoutWidget.MediaSourceTitle", "Settings.LayoutWidget.MediaSourceDescription",
        ComponentCategory.Media, ComponentCapabilities.Display | ComponentCapabilities.Invoke,
        true, true, true, true, true, 12);

    public override MediaSourceSettings CreateDefault() => new();

    public override ComponentMeasureResult Measure(MediaSourceSettings settings, ComponentMeasureContext context)
    {
        var fontSize = Math.Clamp(settings.FontSizeDip, 6, 72);
        var width = context.IsVertical ? 68 : 210;
        var height = Math.Max(40, Math.Max(12, Math.Ceiling(fontSize * 1.25)) * Math.Clamp(settings.MaxLines, 1, 2));
        return Result(ToCells(width, context.CellSizeDip), ToCells(height, context.CellSizeDip), 1, 1, true, context);
    }

    public override IReadOnlyList<ComponentValidationIssue> Validate(MediaSourceSettings settings)
    {
        var issues = new List<ComponentValidationIssue>();
        if (settings.FontSizeDip is < 6 or > 72 || settings.MaxLines is < 1 or > 2)
        {
            issues.Add(new("MediaSource.InvalidTextLayout", "Component.Validation.MediaSourceTextLayout"));
        }
        if (settings.FontWeight is < MetricDisplaySettings.MinFontWeight or > MetricDisplaySettings.MaxFontWeight)
        {
            issues.Add(new("MediaSource.InvalidFontWeight", "Component.Validation.MetricsFontWeight"));
        }
        return issues;
    }
}
