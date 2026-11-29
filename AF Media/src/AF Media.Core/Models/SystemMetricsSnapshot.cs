namespace AFMedia.Models;

public readonly record struct SystemMetricsSnapshot(
    int SystemMemoryPercent,
    int? SystemCpuPercent,
    int? SystemGpuPercent,
    long ProcessMemoryMegabytes)
{
    public int? GameFramesPerSecond { get; init; }
    public int? CpuTemperatureCelsius { get; init; }
    public int? GpuTemperatureCelsius { get; init; }
}
