using System.Windows.Controls;
using System.Windows.Input;

namespace AFMedia.Components.Wpf.BuiltIn.InputDevice;

public partial class InputDeviceView : UserControl
{
    public InputDeviceView() => InitializeComponent();

    private void DeviceButton_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is not InputDeviceViewModel viewModel) return;
        e.Handled = true;
        viewModel.RequestWheel(e.Delta, DeviceButton);
    }

    private void DeviceButton_OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (DataContext is InputDeviceViewModel viewModel && viewModel.IsEnabled)
        {
            viewModel.RequestHover(true, DeviceButton);
        }
    }

    private void DeviceButton_OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (DataContext is InputDeviceViewModel viewModel)
        {
            viewModel.RequestHover(false, DeviceButton);
        }
    }
}
