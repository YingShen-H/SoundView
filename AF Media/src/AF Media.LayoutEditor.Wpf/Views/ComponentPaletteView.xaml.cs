using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AFMedia.LayoutEditor.Wpf.ViewModels;

namespace AFMedia.LayoutEditor.Wpf.Views;

public partial class ComponentPaletteView : UserControl
{
    private Point _dragStart;
    private Button? _pressedButton;
    private FrameworkElement? _pressedIcon;
    private readonly Dictionary<ContentControl, ComponentPaletteItemViewModel?> _previewHosts = [];
    private Func<ComponentPaletteItemViewModel, FrameworkElement?>? _previewFactory;

    public ComponentPaletteView()
    {
        InitializeComponent();
        DataContextChanged += ComponentPaletteView_OnDataContextChanged;
    }

    public event Action<FrameworkElement>? PreviewReleasing;
    public event EventHandler<ComponentPaletteItemViewModel>? ItemInvoked;
    public event EventHandler<ComponentPaletteDragEventArgs>? ItemDragRequested;
    public event Action<FrameworkElement, string>? BatteryIconRequested;
    public event Action? ManageBatteryDevicesRequested;
    public Func<FrameworkElement, FrameworkElement?>? BatteryIconFinder { get; set; }
    public Func<ComponentPaletteItemViewModel, FrameworkElement?>? PreviewFactory
    {
        get => _previewFactory;
        set
        {
            if (_previewFactory == value) return;
            _previewFactory = value;
            ClearPreviews();
            foreach (var host in _previewHosts.Keys.ToArray()) UpdatePreview(host);
        }
    }

    // The window calls this before disposing its preview surfaces. Collapsing a
    // page does not unload WPF controls, so never retain a disposed preview.
    public void ClearPreviews()
    {
        foreach (var host in _previewHosts.Keys.ToArray())
        {
            ReleasePreview(host);
            _previewHosts[host] = null;
        }
    }

    public void RefreshPreview(ComponentPaletteItemViewModel item)
    {
        foreach (var host in _previewHosts.Where(pair => ReferenceEquals(pair.Value, item)).Select(pair => pair.Key).ToArray())
        {
            ReleasePreview(host);
            UpdatePreview(host);
        }
    }

    private void ReleasePreview(ContentControl host)
    {
        if (host.Content is not FrameworkElement preview) return;
        host.Content = null;
        PreviewReleasing?.Invoke(preview);
    }

    private void ManageBatteryDevices_OnClick(object sender, RoutedEventArgs e) =>
        ManageBatteryDevicesRequested?.Invoke();

    private void PaletteButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ComponentPaletteItemViewModel item } button) return;
        var icon = _pressedButton == button ? _pressedIcon : null;
        _pressedButton = null;
        _pressedIcon = null;
        if (icon is not null && item.BatteryDeviceKey is { } key)
        {
            BatteryIconRequested?.Invoke(icon, key);
            return;
        }
        ItemInvoked?.Invoke(this, item);
    }

    private void Preview_OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ContentControl host)
        {
            _previewHosts.TryAdd(host, null);
            UpdatePreview(host);
        }
    }

    private void Preview_OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ContentControl host && _previewHosts.Remove(host)) ReleasePreview(host);
    }

    private void Preview_OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ContentControl host && _previewHosts.ContainsKey(host)) UpdatePreview(host);
    }

    private void UpdatePreview(ContentControl host)
    {
        var item = host.DataContext as ComponentPaletteItemViewModel;
        if (item is not null && ReferenceEquals(_previewHosts[host], item) && host.Content is not null) return;

        ReleasePreview(host);
        host.Content = item is null ? null : _previewFactory?.Invoke(item);
        _previewHosts[host] = item;
        host.RenderTransform = Transform.Identity;
    }

    private void ComponentPaletteView_OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        EnsureSelectedCategory();

    private void PaletteTabControl_OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        EnsureSelectedCategory();

    private void EnsureSelectedCategory()
    {
        if (PaletteTabControl is null || PaletteTabControl.Items.Count == 0 || PaletteTabControl.SelectedIndex >= 0)
        {
            return;
        }

        var desired = DataContext is LayoutEditorViewModel viewModel
            ? Math.Clamp(viewModel.SelectedCategoryIndex, 0, PaletteTabControl.Items.Count - 1)
            : 0;
        PaletteTabControl.SelectedIndex = desired;
    }

    private void PaletteButton_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _pressedButton = sender as Button;
        _pressedIcon = null;
        if (_pressedButton?.DataContext is ComponentPaletteItemViewModel { BatteryDeviceKey: not null } &&
            BatteryIconFinder?.Invoke(_pressedButton) is { IsVisible: true } icon &&
            new Rect(icon.RenderSize).Contains(e.GetPosition(icon)))
        {
            _pressedIcon = icon;
        }
    }

    private void PaletteButton_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not Button { DataContext: ComponentPaletteItemViewModel { BatteryDeviceKey: { } key } } button) return;
        if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            BatteryIconRequested?.Invoke(button, key);
            e.Handled = true;
        }
    }

    private void PaletteButton_OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || sender != _pressedButton ||
            sender is not Button { DataContext: ComponentPaletteItemViewModel item } button)
        {
            return;
        }

        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        // Release the button before entering WPF's drag loop so a cancelled drag cannot click it.
        _pressedButton = null;
        _pressedIcon = null;
        button.ReleaseMouseCapture();
        ItemDragRequested?.Invoke(this, new ComponentPaletteDragEventArgs(item, button));
    }
}

public sealed class ComponentPaletteDragEventArgs(
    ComponentPaletteItemViewModel item,
    FrameworkElement source) : EventArgs
{
    public ComponentPaletteItemViewModel Item { get; } = item;
    public FrameworkElement Source { get; } = source;
}
