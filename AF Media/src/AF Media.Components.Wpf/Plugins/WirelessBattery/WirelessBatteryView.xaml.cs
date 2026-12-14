using System.Windows.Controls;
using System.Windows.Input;

namespace AFMedia.Components.Wpf.Plugins.WirelessBattery;

public partial class WirelessBatteryView : UserControl
{
    public WirelessBatteryView() => InitializeComponent();

    private void BatteryButton_OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (DataContext is WirelessBatteryViewModel viewModel && viewModel.IsEnabled)
        {
            viewModel.RequestHover(true, BatteryButton);
        }
    }

    private void BatteryButton_OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (DataContext is WirelessBatteryViewModel viewModel)
        {
            viewModel.RequestHover(false, BatteryButton);
        }
    }

    private void BatteryButton_OnPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is WirelessBatteryViewModel viewModel && viewModel.IsEnabled)
        {
            e.Handled = true;
            viewModel.RequestContextMenu(BatteryButton);
        }
    }

    private void BatteryButton_OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is WirelessBatteryViewModel viewModel && viewModel.IsEnabled)
        {
            e.Handled = true;
            if (e.CursorLeft < 0)
            {
                viewModel.RequestContextMenu(BatteryButton);
            }
        }
    }
}
