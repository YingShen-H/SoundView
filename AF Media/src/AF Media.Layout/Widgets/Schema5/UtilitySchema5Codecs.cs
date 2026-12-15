using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Components.BuiltIn.Layout;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Components.Plugins;
using AFMedia.Layout.Models;
using ComponentMetricKind = AFMedia.Components.BuiltIn.System.MetricKind;
using LayoutMetricKind = AFMedia.Layout.Models.MetricKind;

namespace AFMedia.Layout.Widgets.Schema5;

internal sealed class SpectrumSchema5Codec : Schema5ComponentCodec<SpectrumSettings, SpectrumWidgetSettings>
{
    public override string TypeId => ComponentTypeIds.Spectrum;
    protected override SpectrumWidgetSettings ToSchema5(SpectrumSettings settings) =>
        new(settings.BandCount, settings.RefreshRateHz, settings.SensitivityPercent);
    protected override SpectrumSettings FromSchema5(SpectrumWidgetSettings settings) =>
        new(settings.BandCount, settings.RefreshRateHz, settings.SensitivityPercent);
}

internal sealed class MetricsSchema5Codec : Schema5ComponentCodec<MetricsSettings, MetricsWidgetSettings>
{
    public override string TypeId => ComponentTypeIds.Metrics;
    protected override MetricsWidgetSettings ToSchema5(MetricsSettings settings) =>
        new((LayoutMetricKind)settings.Metric, settings.OpenTaskManagerOnClick, settings.RefreshIntervalMilliseconds,
            settings.EffectiveCycleMetrics.Select(metric => (LayoutMetricKind)metric).ToArray(),
            settings.FontSizeDip, settings.FontWeight);
    protected override MetricsSettings FromSchema5(MetricsWidgetSettings settings) =>
        new((ComponentMetricKind)settings.Metric, settings.OpenTaskManagerOnClick, settings.RefreshIntervalMilliseconds,
            settings.CycleMetrics.Select(metric => (ComponentMetricKind)metric).ToArray(),
            MetricDisplaySettings.NormalizeFontSizeDip(settings.FontSizeDip),
            MetricDisplaySettings.NormalizeFontWeight(settings.FontWeight));
}

internal sealed class DedicatedMetricSchema5Codec(
    string typeId,
    ComponentMetricKind metric) :
    Schema5ComponentCodec<DedicatedMetricSettings, DedicatedMetricWidgetSettings>
{
    public override string TypeId => typeId;

    protected override DedicatedMetricWidgetSettings ToSchema5(DedicatedMetricSettings settings) =>
        new(settings.OpenTaskManagerOnClick, settings.RefreshIntervalMilliseconds,
            settings.FontSizeDip, settings.FontWeight);

    protected override DedicatedMetricSettings FromSchema5(DedicatedMetricWidgetSettings settings) =>
        new(typeId, metric, settings.OpenTaskManagerOnClick, settings.RefreshIntervalMilliseconds,
            MetricDisplaySettings.NormalizeFontSizeDip(settings.FontSizeDip),
            MetricDisplaySettings.NormalizeFontWeight(settings.FontWeight));
}

internal sealed class SeparatorSchema5Codec : Schema5ComponentCodec<SeparatorSettings, SeparatorWidgetSettings>
{
    public override string TypeId => ComponentTypeIds.Separator;
    protected override SeparatorWidgetSettings ToSchema5(SeparatorSettings settings) =>
        new(settings.ThicknessDip, settings.LengthDip);
    protected override SeparatorSettings FromSchema5(SeparatorWidgetSettings settings) =>
        new(settings.ThicknessDip, settings.LengthDip);
}

internal sealed class WirelessBatterySchema5Codec :
    Schema5ComponentCodec<WirelessBatterySettings, WirelessBatteryWidgetSettings>
{
    public override string TypeId => ComponentTypeIds.WirelessBattery;

    protected override WirelessBatteryWidgetSettings ToSchema5(WirelessBatterySettings settings) =>
        new(
            settings.MatchMode,
            settings.DeviceCategory,
            settings.TargetDeviceKey,
            settings.TargetDeviceName,
            settings.DisplayMode,
            settings.FontSizeDip,
            settings.FontWeight,
            settings.IconStyle,
            settings.AutoRotate,
            settings.RotationSeconds,
            settings.ExcludedDeviceKeys?.ToArray());

    protected override WirelessBatterySettings FromSchema5(WirelessBatteryWidgetSettings settings) =>
        new(
            Enum.IsDefined(settings.MatchMode) ? settings.MatchMode : WirelessBatteryMatchMode.ByCategory,
            Enum.IsDefined(settings.DeviceCategory) ? settings.DeviceCategory : WirelessDeviceCategory.Any,
            string.IsNullOrWhiteSpace(settings.TargetDeviceKey) ? null : settings.TargetDeviceKey.Trim(),
            string.IsNullOrWhiteSpace(settings.TargetDeviceName) ? null : settings.TargetDeviceName.Trim(),
            Enum.IsDefined(settings.DisplayMode) ? settings.DisplayMode : WirelessBatteryDisplayMode.IconAndPercent,
            MetricDisplaySettings.NormalizeFontSizeDip(settings.FontSizeDip),
            MetricDisplaySettings.NormalizeFontWeight(settings.FontWeight),
            Enum.IsDefined(settings.IconStyle) ? settings.IconStyle : WirelessBatteryIconStyle.Plain,
            settings.AutoRotate,
            settings.RotationSeconds,
            settings.ExcludedDeviceKeys?.ToArray());
}
