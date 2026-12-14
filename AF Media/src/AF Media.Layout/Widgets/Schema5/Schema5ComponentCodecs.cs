using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Components.Plugins;

namespace AFMedia.Layout.Widgets.Schema5;

internal static class Schema5ComponentCodecs
{
    public static IReadOnlyList<ISchema5ComponentCodec> All { get; } =
    [
        new ArtworkSchema5Codec(),
        new MediaTextSchema5Codec(),
        new LyricsSchema5Codec(),
        new MediaSourceSchema5Codec(),
        new PlaybackCommandSchema5Codec(),
        new OutputDeviceSchema5Codec(),
        new InputDeviceSchema5Codec(),
        new VolumeSchema5Codec(),
        new SpectrumSchema5Codec(),
        new MetricsSchema5Codec(),
        new DedicatedMetricSchema5Codec(ComponentTypeIds.SystemMemory, MetricKind.SystemMemory),
        new DedicatedMetricSchema5Codec(ComponentTypeIds.SystemCpu, MetricKind.SystemCpu),
        new DedicatedMetricSchema5Codec(ComponentTypeIds.SystemGpu, MetricKind.SystemGpu),
        new DedicatedMetricSchema5Codec(ComponentTypeIds.ProcessMemory, MetricKind.ProcessMemory),
        new DedicatedMetricSchema5Codec(ComponentTypeIds.GameFps, MetricKind.GameFps),
        new DedicatedMetricSchema5Codec(ComponentTypeIds.CpuTemperature, MetricKind.CpuTemperature),
        new DedicatedMetricSchema5Codec(ComponentTypeIds.GpuTemperature, MetricKind.GpuTemperature),
        new WirelessBatterySchema5Codec(),
        new SeparatorSchema5Codec()
    ];
}
