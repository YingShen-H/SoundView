using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.System;

public enum MetricKind
{
    SystemMemory = 0,
    SystemCpu = 1,
    SystemGpu = 2,
    ProcessMemory = 3,
    GameFps = 4,
    CpuTemperature = 5,
    GpuTemperature = 6
}

public static class MetricDisplaySettings
{
    public const int MinFontSizeDip = 6;
    public const int MaxFontSizeDip = 72;
    public const int DefaultFontSizeDip = 11;
    public const int MinFontWeight = 300;
    public const int MaxFontWeight = 900;
    public const int DefaultFontWeight = 400;

    public static int NormalizeFontSizeDip(int value) =>
        Math.Clamp(value, MinFontSizeDip, MaxFontSizeDip);

    public static int NormalizeFontWeight(int value) =>
        Math.Clamp(value, MinFontWeight, MaxFontWeight);
}

public interface IMetricComponentSettings : IComponentSettings
{
    MetricKind Metric { get; }
    bool OpenTaskManagerOnClick { get; }
    int RefreshIntervalMilliseconds { get; }
    int FontSizeDip { get; }
    int FontWeight { get; }
    IReadOnlyList<MetricKind> EffectiveCycleMetrics { get; }
}

public sealed record MetricsSettings(
    MetricKind Metric = MetricKind.SystemMemory,
    bool OpenTaskManagerOnClick = false,
    int RefreshIntervalMilliseconds = 2500,
    IReadOnlyList<MetricKind>? CycleMetrics = null,
    int FontSizeDip = MetricDisplaySettings.DefaultFontSizeDip,
    int FontWeight = MetricDisplaySettings.DefaultFontWeight) : IMetricComponentSettings
{
    public string TypeId => ComponentTypeIds.Metrics;
    public IReadOnlyList<MetricKind> EffectiveCycleMetrics => CycleMetrics is { Count: > 0 } ? CycleMetrics : [Metric];
}

public sealed record DedicatedMetricSettings(
    string ComponentTypeId,
    MetricKind Metric,
    bool OpenTaskManagerOnClick = false,
    int RefreshIntervalMilliseconds = 1000,
    int FontSizeDip = MetricDisplaySettings.DefaultFontSizeDip,
    int FontWeight = MetricDisplaySettings.DefaultFontWeight) : IMetricComponentSettings
{
    public string TypeId => ComponentTypeId;
    public IReadOnlyList<MetricKind> EffectiveCycleMetrics => [Metric];
}

public static class DedicatedMetricTypes
{
    private static readonly IReadOnlyDictionary<string, MetricKind> TypeMap =
        new Dictionary<string, MetricKind>(StringComparer.Ordinal)
        {
            [ComponentTypeIds.SystemMemory] = MetricKind.SystemMemory,
            [ComponentTypeIds.SystemCpu] = MetricKind.SystemCpu,
            [ComponentTypeIds.SystemGpu] = MetricKind.SystemGpu,
            [ComponentTypeIds.ProcessMemory] = MetricKind.ProcessMemory,
            [ComponentTypeIds.GameFps] = MetricKind.GameFps,
            [ComponentTypeIds.CpuTemperature] = MetricKind.CpuTemperature,
            [ComponentTypeIds.GpuTemperature] = MetricKind.GpuTemperature
        };

    public static IReadOnlyCollection<string> TypeIds { get; } = TypeMap.Keys.ToArray();

    public static bool TryGetMetric(string typeId, out MetricKind metric) =>
        TypeMap.TryGetValue(typeId, out metric);
}
