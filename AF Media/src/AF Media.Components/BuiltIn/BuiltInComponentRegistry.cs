using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Components.BuiltIn.Containers;
using AFMedia.Components.BuiltIn.Layout;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.BuiltIn.Playback;
using AFMedia.Components.BuiltIn.System;

namespace AFMedia.Components.BuiltIn;

public sealed class BuiltInComponentRegistry : IComponentRegistry
{
    private static readonly IReadOnlyList<IComponentDefinition> Definitions = CreateDefinitions();
    private static readonly IReadOnlyDictionary<string, IComponentDefinition> DefinitionsById =
        Definitions.ToDictionary(
            definition => definition.Metadata.TypeId,
            StringComparer.Ordinal);
    public IReadOnlyList<IComponentDefinition> Items => Definitions;

    public bool TryGet(string typeId, out IComponentDefinition definition)
    {
        return DefinitionsById.TryGetValue(typeId, out definition!);
    }

    private static IReadOnlyList<IComponentDefinition> CreateDefinitions()
    {
        var list = new List<IComponentDefinition>();
        list.Add(new StaticContainerDefinition());
        list.Add(new HoverSwitchContainerDefinition());
        list.Add(new CollapseContainerDefinition());
        list.Add(new ArtworkDefinition());
        list.Add(new MediaTextDefinition());
        list.Add(new LyricsDefinition());
        list.Add(new MediaSourceDefinition());
        list.Add(new PlaybackCommandDefinition());
        list.Add(new OutputDeviceDefinition());
        list.Add(new InputDeviceDefinition());
        list.Add(new VolumeDefinition());
        list.Add(new SpectrumDefinition());
        list.Add(new DedicatedMetricDefinition(
            ComponentTypeIds.SystemMemory,
            MetricKind.SystemMemory,
            "Settings.LayoutWidget.SystemMemoryTitle",
            "Settings.LayoutWidget.SystemMemoryDescription",
            30));
        list.Add(new DedicatedMetricDefinition(
            ComponentTypeIds.SystemCpu,
            MetricKind.SystemCpu,
            "Settings.LayoutWidget.SystemCpuTitle",
            "Settings.LayoutWidget.SystemCpuDescription",
            31));
        list.Add(new DedicatedMetricDefinition(
            ComponentTypeIds.SystemGpu,
            MetricKind.SystemGpu,
            "Settings.LayoutWidget.SystemGpuTitle",
            "Settings.LayoutWidget.SystemGpuDescription",
            32));
        list.Add(new DedicatedMetricDefinition(
            ComponentTypeIds.ProcessMemory,
            MetricKind.ProcessMemory,
            "Settings.LayoutWidget.ProcessMemoryTitle",
            "Settings.LayoutWidget.ProcessMemoryDescription",
            33));
        list.Add(new DedicatedMetricDefinition(
            ComponentTypeIds.GameFps,
            MetricKind.GameFps,
            "Settings.LayoutWidget.GameFpsTitle",
            "Settings.LayoutWidget.GameFpsDescription",
            34));
        list.Add(new DedicatedMetricDefinition(
            ComponentTypeIds.CpuTemperature,
            MetricKind.CpuTemperature,
            "Settings.LayoutWidget.CpuTemperatureTitle",
            "Settings.LayoutWidget.CpuTemperatureDescription",
            35));
        list.Add(new DedicatedMetricDefinition(
            ComponentTypeIds.GpuTemperature,
            MetricKind.GpuTemperature,
            "Settings.LayoutWidget.GpuTemperatureTitle",
            "Settings.LayoutWidget.GpuTemperatureDescription",
            36));
        list.Add(new MetricsDefinition());
        list.Add(new SeparatorDefinition());
        return list;
    }

}
