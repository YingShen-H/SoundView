using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.System;

public sealed class DedicatedMetricDefinition(
    string typeId,
    MetricKind metric,
    string nameResourceKey,
    string descriptionResourceKey,
    int sortOrder) : ComponentDefinitionBase<DedicatedMetricSettings>
{
    public override ComponentMetadata Metadata { get; } = new(
        typeId,
        nameResourceKey,
        descriptionResourceKey,
        ComponentCategory.System,
        ComponentCapabilities.Display | ComponentCapabilities.Invoke,
        true,
        true,
        true,
        true,
        true,
        sortOrder);

    public override DedicatedMetricSettings CreateDefault() => new(
        typeId,
        metric,
        RefreshIntervalMilliseconds: metric == MetricKind.GameFps ? 500 : 1000);

    public override ComponentMeasureResult Measure(
        DedicatedMetricSettings settings,
        ComponentMeasureContext context) =>
        Result(ToCells(40, context.CellSizeDip), ToCells(24, context.CellSizeDip), 1, 1, true, context);

    public override IReadOnlyList<ComponentValidationIssue> Validate(DedicatedMetricSettings settings)
    {
        if (settings.ComponentTypeId != typeId || settings.Metric != metric)
        {
            return [new("Metrics.TypeMismatch", "Component.Validation.MetricsTypeMismatch")];
        }

        var issues = new List<ComponentValidationIssue>();
        if (settings.RefreshIntervalMilliseconds is < 250 or > 60_000)
            issues.Add(new("Metrics.InvalidRefreshInterval", "Component.Validation.MetricsRefreshInterval"));
        if (settings.FontSizeDip is < MetricDisplaySettings.MinFontSizeDip or > MetricDisplaySettings.MaxFontSizeDip)
            issues.Add(new("Metrics.InvalidFontSize", "Component.Validation.MetricsFontSize"));
        if (settings.FontWeight is < MetricDisplaySettings.MinFontWeight or > MetricDisplaySettings.MaxFontWeight)
            issues.Add(new("Metrics.InvalidFontWeight", "Component.Validation.MetricsFontWeight"));
        return issues;
    }

    public override bool IsInteractive(DedicatedMetricSettings settings) =>
        settings.OpenTaskManagerOnClick;
}
