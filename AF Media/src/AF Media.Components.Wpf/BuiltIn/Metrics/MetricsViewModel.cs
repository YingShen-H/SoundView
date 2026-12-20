using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AFMedia.Components.BuiltIn.System;
using System.Windows;

namespace AFMedia.Components.Wpf.BuiltIn.Metrics;

public partial class MetricsViewModel : ComponentViewModelBase
{
    private readonly Action? _metricsRequested;

    public MetricsViewModel(
        string instanceId,
        IMetricComponentSettings settings,
        Action? metricsRequested = null) : base(instanceId)
    {
        Settings = settings;
        _metricsRequested = metricsRequested;
        Text = GetPlaceholder(settings.Metric);
    }

    public IMetricComponentSettings Settings { get; }
    [ObservableProperty] private string text = string.Empty;

    public double FontSizeDip => MetricDisplaySettings.NormalizeFontSizeDip(Settings.FontSizeDip);
    public System.Windows.FontWeight FontWeight => System.Windows.FontWeight.FromOpenTypeWeight(
        MetricDisplaySettings.NormalizeFontWeight(Settings.FontWeight));
    [RelayCommand]
    private void OpenTaskManager()
    {
        if (Settings.OpenTaskManagerOnClick) _metricsRequested?.Invoke();
    }

    private static string GetPlaceholder(MetricKind metric) => metric switch
    {
        MetricKind.SystemMemory => "MEM --",
        MetricKind.SystemCpu => "CPU --",
        MetricKind.SystemGpu => "GPU --",
        MetricKind.ProcessMemory => "APP --",
        MetricKind.GameFps => "FPS --",
        MetricKind.CpuTemperature => "CPU --°C",
        MetricKind.GpuTemperature => "GPU --°C",
        _ => "--"
    };
}
