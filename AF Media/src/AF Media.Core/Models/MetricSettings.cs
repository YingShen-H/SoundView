namespace AFMedia.Models;

public readonly record struct MetricSettings(
    bool Enabled,
    bool ShowSystemMemory,
    bool ShowSystemCpu,
    bool ShowSystemGpu,
    bool ShowProcessMemory,
    bool LowGpuMode,
    bool AudioMonitorEnabled,
    bool OutputDeviceSwitcherEnabled,
    bool VolumeControlEnabled,
    bool OpenTaskManagerOnMetricsClick)
{
    public bool ShowGameFps { get; init; }
    public bool ShowCpuTemperature { get; init; }
    public bool ShowGpuTemperature { get; init; }
    public bool InputDeviceSwitcherEnabled { get; init; }

    public static MetricSettings Default { get; } = new(
        true,
        true,
        false,
        false,
        false,
        false,
        false,
        true,
        false,
        false);

    public int SelectedCount => Enabled
        ? (ShowSystemMemory ? 1 : 0) +
            (ShowSystemCpu ? 1 : 0) +
            (ShowSystemGpu ? 1 : 0) +
            (ShowProcessMemory ? 1 : 0) +
            (ShowCpuTemperature ? 1 : 0) +
            (ShowGpuTemperature ? 1 : 0) +
            (ShowGameFps ? 1 : 0)
        : 0;
}
