using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.System;

namespace AFMedia.Components.BuiltIn.Media;

public sealed class LyricsDefinition : ComponentDefinitionBase<LyricsSettings>
{
    public override ComponentMetadata Metadata { get; } = new(
        ComponentTypeIds.Lyrics,
        "Settings.LayoutWidget.LyricsTitle",
        "Settings.LayoutWidget.LyricsDescription",
        ComponentCategory.Media,
        ComponentCapabilities.Display,
        true,
        true,
        true,
        true,
        true,
        12);

    public override LyricsSettings CreateDefault() => new();

    public override ComponentMeasureResult Measure(LyricsSettings settings, ComponentMeasureContext context)
    {
        var fontSize = Math.Clamp(settings.FontSizeDip, 6, 72);
        var width = context.IsVertical ? 96 : 240;
        var lineCount = settings.DisplayMode switch
        {
            LyricsDisplayMode.CurrentAndNext => 2,
            // The floating mode overlaps the dimmed neighbour lines around the
            // active line, so it needs two line-heights rather than three.
            LyricsDisplayMode.FloatingThreeLine => 2,
            _ => 1
        };
        // The planar arc only enlarges the center glyph slightly, so reserve
        // a small amount of vertical room without creating a tall empty box.
        var arcPadding = settings.EnableArcScroll ? Math.Ceiling(fontSize * 0.5) : 0;
        var height = Math.Max(32, Math.Ceiling(fontSize * 1.35) * lineCount + arcPadding);
        return Result(
            ToCells(width, context.CellSizeDip),
            ToCells(height, context.CellSizeDip),
            1,
            1,
            true,
            context);
    }

    public override IReadOnlyList<ComponentValidationIssue> Validate(LyricsSettings settings)
    {
        var issues = new List<ComponentValidationIssue>();
        if (!Enum.IsDefined(settings.DisplayMode))
        {
            issues.Add(new("Lyrics.InvalidDisplayMode", "Component.Validation.LyricsDisplayMode"));
        }
        if (!Enum.IsDefined(settings.Transition))
        {
            issues.Add(new("Lyrics.InvalidTransition", "Component.Validation.LyricsTransition"));
        }
        if (settings.FontSizeDip is < 6 or > 72)
        {
            issues.Add(new("Lyrics.InvalidFontSize", "Component.Validation.LyricsFontSize"));
        }
        if (settings.FontWeight is < MetricDisplaySettings.MinFontWeight or > MetricDisplaySettings.MaxFontWeight)
        {
            issues.Add(new("Lyrics.InvalidFontWeight", "Component.Validation.MetricsFontWeight"));
        }
        if (settings.OffsetMilliseconds is < -60_000 or > 60_000)
        {
            issues.Add(new("Lyrics.InvalidOffset", "Component.Validation.LyricsOffset"));
        }
        return issues;
    }
}
