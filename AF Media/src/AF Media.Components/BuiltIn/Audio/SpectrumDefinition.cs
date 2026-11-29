using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Audio;

public sealed class SpectrumDefinition : ComponentDefinitionBase<SpectrumSettings>
{
    public const int MaximumBandCount = SpectrumSettings.MaximumBandCount;

    public override ComponentMetadata Metadata { get; } = new(
        ComponentTypeIds.Spectrum, "Settings.LayoutWidget.SpectrumTitle", "Settings.LayoutWidget.SpectrumDescription",
        ComponentCategory.Audio, ComponentCapabilities.Display, true, true, true, true, true, 23);

    public override SpectrumSettings CreateDefault() => new();

    public override ComponentMeasureResult Measure(SpectrumSettings settings, ComponentMeasureContext context) =>
        Result(
            ToCells(88, context.CellSizeDip), ToCells(24, context.CellSizeDip),
            ToCells(24, context.CellSizeDip), ToCells(12, context.CellSizeDip), true, context);

    public override IReadOnlyList<ComponentValidationIssue> Validate(SpectrumSettings settings)
    {
        var issues = new List<ComponentValidationIssue>();
        if (settings.BandCount is < 1 or > MaximumBandCount) issues.Add(new("Spectrum.InvalidBandCount", "Component.Validation.SpectrumBandCount"));
        if (settings.RefreshRateHz is < 5 or > 30) issues.Add(new("Spectrum.InvalidRefreshRate", "Component.Validation.SpectrumRefreshRate"));
        if (settings.SensitivityPercent is < 1 or > 400) issues.Add(new("Spectrum.InvalidSensitivity", "Component.Validation.SpectrumSensitivity"));
        return issues;
    }

    public static float GetBandPeak(IReadOnlyList<float> source, int bandIndex, int bandCount)
    {
        var first = bandIndex * source.Count / bandCount;
        var end = (bandIndex + 1) * source.Count / bandCount;
        var peak = 0f;
        for (var index = first; index < end; index++)
        {
            peak = Math.Max(peak, source[index]);
        }

        return Math.Min(peak, 1f);
    }
}
