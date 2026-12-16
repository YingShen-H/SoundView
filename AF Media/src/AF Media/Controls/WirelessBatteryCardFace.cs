using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AFMedia.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AFMedia.Controls;

// Keep the visible face with its device, not its changing slot or telemetry record.
internal sealed class WirelessBatteryCardFace : ObservableObject
{
    private bool _isPinned = true;
    private bool _showChart;
    private bool _canShowChart;
    private bool _isDropTarget;

    public bool IsPinned { get => _isPinned; private set => SetProperty(ref _isPinned, value); }
    public bool ShowChart { get => _showChart; private set => SetProperty(ref _showChart, value); }
    public bool CanShowChart { get => _canShowChart; private set => SetProperty(ref _canShowChart, value); }
    public bool IsDropTarget { get => _isDropTarget; set => SetProperty(ref _isDropTarget, value); }

    internal void Update(WirelessBatteryPluginSettings settings, WirelessDeviceBatteryInfo device)
    {
        IsPinned = settings.IsDevicePinned(device.Key);
        CanShowChart = !device.IsCooler && settings.EnableHistoryAndForecast && settings.ShowChartOnCard &&
            device.Percent is >= 0 and <= 100 && ((device.Connected && !device.Asleep) || device.History12h is { Count: > 0 });
        if (!CanShowChart) ShowChart = false;
    }

    internal void ToggleChart() => ShowChart = CanShowChart && !ShowChart;
}

internal sealed class WirelessBatteryCardGesture(string deviceKey, Point origin)
{
    public string DeviceKey { get; } = deviceKey;
    public bool Moved { get; private set; }

    public void Move(Point current) => Moved |=
        Math.Abs(current.X - origin.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(current.Y - origin.Y) >= SystemParameters.MinimumVerticalDragDistance;

    public static bool IsInteractive(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ButtonBase or ComboBox or ScrollBar or TextBoxBase) return true;
            element = element is Visual ? VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }
}
