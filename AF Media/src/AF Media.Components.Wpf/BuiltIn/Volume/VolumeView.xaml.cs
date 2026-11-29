using System.Windows.Controls;
using System.Windows.Input;

namespace AFMedia.Components.Wpf.BuiltIn.Volume;

public partial class VolumeView : UserControl
{
    public VolumeView() => InitializeComponent();

    private void VolumeButton_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is not VolumeViewModel viewModel || !viewModel.IsAvailable) return;
        e.Handled = true;
        viewModel.RequestWheel(e.Delta, VolumeButton);
    }

    private void VolumeButton_OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (DataContext is VolumeViewModel viewModel && viewModel.IsAvailable)
        {
            viewModel.RequestHover(true, VolumeButton);
        }
    }

    private void VolumeButton_OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (DataContext is VolumeViewModel viewModel)
        {
            viewModel.RequestHover(false, VolumeButton);
        }
    }
}
