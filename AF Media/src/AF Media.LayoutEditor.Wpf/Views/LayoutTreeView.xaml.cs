using System.Windows;
using System.Windows.Controls;
using AFMedia.Layout.Editing;
using AFMedia.LayoutEditor.Wpf.ViewModels;

namespace AFMedia.LayoutEditor.Wpf.Views;

public partial class LayoutTreeView : UserControl
{
    public LayoutTreeView() => InitializeComponent();

    public event EventHandler<LayoutTreeItemViewModel>? ItemSelected;

    private void Tree_OnSelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is LayoutEditorViewModel viewModel &&
            e.NewValue is LayoutTreeItemViewModel item &&
            (item.Kind != LayoutEditorNodeKind.Slot ||
                LayoutSlotGeometry.TryParseSelectionId(item.InstanceId, out _, out _)))
        {
            viewModel.SelectNode(item.InstanceId);
            ItemSelected?.Invoke(this, item);
        }
    }
}
