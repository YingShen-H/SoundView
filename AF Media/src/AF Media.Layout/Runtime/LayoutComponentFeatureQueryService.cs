using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;
using LayoutMetricKind = AFMedia.Layout.Models.MetricKind;

namespace AFMedia.Layout.Runtime;

/// <summary>
/// Derives platform-neutral runtime capabilities declared by an enabled layout.
/// Schema-5 DTO inspection stays inside Layout; Core only consumes this result.
/// </summary>
public static class LayoutComponentFeatureQueryService
{
    public static LayoutComponentFeatureSet Resolve(
        LayoutProfile profile,
        IComponentSettingsMapper? settingsMapper = null)
    {
        var mapper = settingsMapper ?? ComponentDefinitionAdapter.Default;
        var legacyMetrics = LayoutProfileQueryService.FindWidgets(profile, ComponentTypeIds.Metrics)
            .Select(widget => mapper.TryMapSettings(widget, out var settings) ? settings : null)
            .OfType<IMetricComponentSettings>();
        var dedicatedMetrics = DedicatedMetricTypes.TypeIds
            .SelectMany(typeId => LayoutProfileQueryService.FindWidgets(profile, typeId))
            .Select(widget => mapper.TryMapSettings(widget, out var settings) ? settings : null)
            .OfType<IMetricComponentSettings>();
        var metrics = legacyMetrics
            .Concat(dedicatedMetrics)
            .ToArray();
        var requestedMetrics = metrics
            .SelectMany(settings => settings.EffectiveCycleMetrics)
            .Select(metric => (LayoutMetricKind)(int)metric)
            .ToHashSet();
        var commands = LayoutProfileQueryService.FindWidgets(profile, ComponentTypeIds.PlaybackCommand)
            .Concat(LayoutProfileQueryService.FindWidgets(profile, ComponentTypeIds.OutputDevice))
            .Concat(LayoutProfileQueryService.FindWidgets(profile, ComponentTypeIds.InputDevice))
            .Concat(LayoutProfileQueryService.FindWidgets(profile, ComponentTypeIds.Volume))
            .Select(widget => mapper.TryMapSettings(widget, out var settings) ? settings : null)
            .ToHashSet();

        return new LayoutComponentFeatureSet(
            requestedMetrics,
            LayoutProfileQueryService.ContainsWidget(profile, ComponentTypeIds.Spectrum),
            commands.Any(settings => settings is OutputDeviceSettings),
            commands.Any(settings => settings is VolumeSettings),
            metrics.Any(settings => settings.OpenTaskManagerOnClick),
            metrics.Length == 0
                ? null
                : metrics.Min(settings => Math.Clamp(settings.RefreshIntervalMilliseconds, 250, 30_000)),
            commands.Any(settings => settings is InputDeviceSettings));
    }
}

public sealed record LayoutComponentFeatureSet(
    IReadOnlySet<LayoutMetricKind> RequestedMetrics,
    bool SpectrumEnabled,
    bool OutputDeviceEnabled,
    bool VolumeEnabled,
    bool OpenTaskManagerOnClick,
    int? MinimumMetricRefreshIntervalMilliseconds,
    bool InputDeviceEnabled = false);
