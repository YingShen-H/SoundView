using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn;
using AFMedia.Components.BuiltIn.System;

namespace AFMedia.Components.Plugins;

public sealed class WirelessBatteryDefinition : ComponentDefinitionBase<WirelessBatterySettings>
{
    public override ComponentMetadata Metadata { get; } = new(
        ComponentTypeIds.WirelessBattery,
        "Settings.LayoutWidget.WirelessBatteryTitle",
        "Settings.LayoutWidget.WirelessBatteryDescription",
        ComponentCategory.Plugin,
        ComponentCapabilities.Display | ComponentCapabilities.Invoke,
        true,
        true,
        true,
        true,
        true,
        38);

    public override WirelessBatterySettings CreateDefault() => new();

    public override ComponentMeasureResult Measure(
        WirelessBatterySettings settings,
        ComponentMeasureContext context)
    {
        var preferredDip = settings.DisplayMode switch
        {
            WirelessBatteryDisplayMode.IconOnly => 24,
            WirelessBatteryDisplayMode.PercentOnly => 36,
            _ => 56
        };
        return Result(
            ToCells(preferredDip, context.CellSizeDip),
            ToCells(24, context.CellSizeDip),
            1,
            1,
            true,
            context);
    }

    public override IReadOnlyList<ComponentValidationIssue> Validate(WirelessBatterySettings settings)
    {
        var issues = new List<ComponentValidationIssue>();
        if (!Enum.IsDefined(settings.MatchMode))
            issues.Add(new("WirelessBattery.InvalidMatchMode", "Component.Validation.WirelessBatteryMatchMode"));
        if (!Enum.IsDefined(settings.DeviceCategory))
            issues.Add(new("WirelessBattery.InvalidCategory", "Component.Validation.WirelessBatteryCategory"));
        if (!Enum.IsDefined(settings.DisplayMode) || !Enum.IsDefined(settings.IconStyle))
            issues.Add(new("WirelessBattery.InvalidDisplayMode", "Component.Validation.WirelessBatteryDisplayMode"));
        if (settings.FontSizeDip is < MetricDisplaySettings.MinFontSizeDip or > MetricDisplaySettings.MaxFontSizeDip)
            issues.Add(new("WirelessBattery.InvalidFontSize", "Component.Validation.MetricsFontSize"));
        if (settings.FontWeight is < MetricDisplaySettings.MinFontWeight or > MetricDisplaySettings.MaxFontWeight)
            issues.Add(new("WirelessBattery.InvalidFontWeight", "Component.Validation.MetricsFontWeight"));
        return issues;
    }

    public override bool IsInteractive(WirelessBatterySettings settings) => true;
}
