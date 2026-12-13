using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AFMedia.Layout.Editing;
using AFMedia.LayoutEditor.Wpf.ViewModels;

namespace AFMedia.LayoutEditor.Wpf.Views;

public partial class LayoutTreeView : UserControl
{
    public LayoutTreeView() => InitializeComponent();

    public event EventHandler<LayoutTreeItemViewModel>? ItemSelected;
    public event EventHandler<LayoutTreeRemoveRequestedEventArgs>? ItemRemoveRequested;

    private void Tree_OnSelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is LayoutEditorViewModel viewModel &&
            e.NewValue is LayoutTreeItemViewModel item &&
            (item.Kind != LayoutEditorNodeKind.Slot ||
                LayoutSlotGeometry.TryParseSelectionId(item.InstanceId, out _, out _)))
        {
            if (ItemSelected is not null)
            {
                ItemSelected.Invoke(this, item);
            }
            else
            {
                viewModel.SelectNode(item.InstanceId);
            }
        }
    }

    private void TreeNode_OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LayoutTreeItemViewModel item } element ||
            !item.CanRemove)
        {
            return;
        }

        if (DataContext is LayoutEditorViewModel viewModel)
        {
            if (ItemSelected is not null)
            {
                ItemSelected.Invoke(this, item);
            }
            else
            {
                viewModel.SelectNode(item.InstanceId);
            }
        }

        ItemRemoveRequested?.Invoke(this, new LayoutTreeRemoveRequestedEventArgs(item, element));
        e.Handled = true;
    }
}

public sealed class LayoutTreeRemoveRequestedEventArgs(
    LayoutTreeItemViewModel item,
    FrameworkElement source) : EventArgs
{
    public LayoutTreeItemViewModel Item { get; } = item;
    public FrameworkElement Source { get; } = source;
}
