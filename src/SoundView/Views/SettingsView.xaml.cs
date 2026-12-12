using System.Globalization;
using System.Runtime.InteropServices;
using SoundView.App.ViewModels;
using SoundView.App.Services;
using SoundView.Core.Configuration;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using SoundView.Shared;

namespace SoundView.App.Views;

public sealed partial class SettingsView : UserControl
{
    private const int DelayStep = 50;
    private bool _isInitialized;
    private bool _isEditingDefaultDelay;
    private uint? _panelWidthPointerId;
    private double _panelWidthPointerOffset;
    private double _panelWidthPointerScale;
    private double? _panelWidthTrackScreenLeft;
    private bool _panelWidthUpdateQueued;
    private readonly DiagnosticsGestureRecognizer _diagnosticsGesture = new();
    private SystemBackdropPolicy? _backdropPolicy;

    public event EventHandler? BackRequested;
    public event EventHandler? MediaSettingsRequested;
    public event EventHandler? ContentSizeChanged;

    public SettingsView()
    {
        InitializeComponent();
        PanelWidthSlider.Maximum = RouteConfiguration.MaximumPanelWidth;
        PanelWidthSlider.Minimum = RouteConfiguration.MinimumPanelWidth;
        AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(OnRootPointerPressed),
            handledEventsToo: true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SettingsContentPanel.SizeChanged += (_, _) => ContentSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    public ScrollViewer ScrollViewer => SettingsScrollViewer;

    public int? PreviewPanelWidth { get; private set; }

    public void SetPanelWidthSliderAlignment(bool alignLeft)
    {
        PanelWidthSliderHost.HorizontalAlignment = alignLeft
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Right;
    }

    public int GetDesiredWindowHeight(int windowWidth)
    {
        var contentWidth = Math.Max(0, windowWidth - 32);
        SettingsContentPanel.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
        // ItemsRepeater realizes its final row after the first measure pass. The extra
        // bottom inset keeps the binding card's rounded edge clear of the window border.
        return (int)Math.Ceiling(SettingsContentPanel.DesiredSize.Height + 48);
    }

    public void RefreshMonitorMappings()
    {
        if (DataContext is SettingsViewModel viewModel)
        {
            CommitDefaultDelay(viewModel);
            viewModel.RefreshMonitorMappings();
            SyncToggleVisualStates(viewModel);
            UpdateBackdropCard(viewModel.IsWindowBackdropEnabled);
            UpdateBlurValue(viewModel.PanelBlurRadius);
        }
    }

    public void CloseOpenDropDowns()
    {
        _panelWidthPointerId = null;
        CommitPanelWidth();
        PanelWidthSlider.SetThumbPointerState(false);
        CommitPendingEdits();

        NeumorphicComboBoxFlyout.CloseAll(this);
        CloseOpenDropDowns(this);
    }

    public void CommitPendingEdits()
    {
        if (DataContext is SettingsViewModel viewModel)
        {
            CommitDefaultDelay(viewModel);
        }

        _isEditingDefaultDelay = false;
        UpdateDefaultDelayWellFocusState(isFocused: false);
        if (DefaultDelayTextBox.FocusState != FocusState.Unfocused)
        {
            SettingsScrollViewer.Focus(FocusState.Programmatic);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized && DataContext is SettingsViewModel widthSettings)
        {
            PanelWidthSlider.Value = widthSettings.PanelWidth;
            PanelWidthValue.Text = widthSettings.PanelWidth.ToString(CultureInfo.CurrentCulture);
        }

        _isInitialized = true;
        if (DataContext is SettingsViewModel viewModel)
        {
            RestoreDefaultDelayDisplay(viewModel.DefaultDelayMilliseconds);
            SyncToggleVisualStates(viewModel);
            UpdateBackdropCard(viewModel.IsWindowBackdropEnabled);
            UpdateBlurValue(viewModel.PanelBlurRadius);
        }

        ContentSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void MonitorComboBox_DropDownOpened(object sender, object e)
    {
        if (sender is ComboBox combo)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                combo.IsDropDownOpen = false;
                DispatcherQueue.TryEnqueue(() => NeumorphicComboBoxFlyout.Show(combo));
            });
        }
    }

    private void BackdropMaterialComboBox_DropDownOpened(object sender, object e)
    {
        if (sender is ComboBox combo)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                combo.IsDropDownOpen = false;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (combo.Visibility == Visibility.Visible)
                    {
                        NeumorphicComboBoxFlyout.Show(combo);
                    }
                });
            });
        }
    }

    private void PanelWidthTrack_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_panelWidthPointerId is null)
        {
            PanelWidthSlider.SetThumbPointerState(true);
        }
    }

    private void PanelWidthTrack_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_panelWidthPointerId is null)
        {
            PanelWidthSlider.SetThumbPointerState(false);
        }
    }

    private void PanelWidthTrack_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var track = (Border)sender;
        var point = e.GetCurrentPoint(track);
        if (_panelWidthPointerId is not null
            || (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
            || !track.CapturePointer(e.Pointer))
        {
            return;
        }

        PanelWidthSlider.Focus(FocusState.Pointer);
        _panelWidthPointerId = e.Pointer.PointerId;
        PanelWidthSlider.SetThumbPointerState(true, isPressed: true);
        _panelWidthPointerScale = track.XamlRoot.RasterizationScale;
        _panelWidthTrackScreenLeft = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse
            && GetPhysicalCursorPos(out var cursor)
                ? cursor.X - point.Position.X * _panelWidthPointerScale
                : null;

        var thumbWidth = PanelWidthSlider.HorizontalThumbWidth;
        var fraction = (PanelWidthSlider.Value - PanelWidthSlider.Minimum)
            / (PanelWidthSlider.Maximum - PanelWidthSlider.Minimum);
        var thumbCenter = thumbWidth / 2 + (track.ActualWidth - thumbWidth) * fraction;
        var offset = point.Position.X - thumbCenter;
        _panelWidthPointerOffset = Math.Abs(offset) <= thumbWidth / 2 ? offset : 0;

        ApplyPanelWidthPointer(track, point.Position.X);
        e.Handled = true;
    }

    private void PanelWidthTrack_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_panelWidthPointerId == e.Pointer.PointerId)
        {
            var track = (Border)sender;
            ApplyPanelWidthPointer(track, GetPanelWidthPointerX(track, e));
            e.Handled = true;
        }
    }

    private void PanelWidthTrack_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_panelWidthPointerId == e.Pointer.PointerId)
        {
            var track = (Border)sender;
            ApplyPanelWidthPointer(track, GetPanelWidthPointerX(track, e));
            PanelWidthTrack_PointerEnded(sender, e);
            track.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }
    }

    private void PanelWidthTrack_PointerEnded(object sender, PointerRoutedEventArgs e)
    {
        if (_panelWidthPointerId == e.Pointer.PointerId)
        {
            _panelWidthPointerId = null;
            var track = (Border)sender;
            var point = e.GetCurrentPoint(track).Position;
            PanelWidthSlider.SetThumbPointerState(
                e.Pointer.PointerDeviceType == PointerDeviceType.Mouse
                && point.X >= 0 && point.X <= track.ActualWidth
                && point.Y >= 0 && point.Y <= track.ActualHeight);
            QueuePanelWidthUpdate();
        }
    }

    private double GetPanelWidthPointerX(Border track, PointerRoutedEventArgs e)
    {
        // Keep mouse coordinates relative to the same screen position for the
        // entire drag, even while WinUI updates its window-to-screen transform.
        return _panelWidthTrackScreenLeft is double left && GetPhysicalCursorPos(out var cursor)
            ? (cursor.X - left) / _panelWidthPointerScale
            : e.GetCurrentPoint(track).Position.X;
    }

    private void ApplyPanelWidthPointer(Border track, double x)
    {
        // The window itself moves as its width changes. Use the pointer's position
        // on the fixed track instead of the native Thumb's accumulated drag delta.
        var thumbWidth = PanelWidthSlider.HorizontalThumbWidth;
        var travel = Math.Max(1, track.ActualWidth - thumbWidth);
        var fraction = Math.Clamp((x - _panelWidthPointerOffset - thumbWidth / 2) / travel, 0, 1);
        var steps = (PanelWidthSlider.Maximum - PanelWidthSlider.Minimum) / PanelWidthSlider.StepFrequency;
        PanelWidthSlider.Value = PanelWidthSlider.Minimum
            + Math.Round(fraction * steps) * PanelWidthSlider.StepFrequency;
    }

    private void PanelWidthSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isInitialized)
        {
            return;
        }

        var width = (int)Math.Round(e.NewValue);
        PreviewPanelWidth = width;
        PanelWidthValue.Text = width.ToString(CultureInfo.CurrentCulture);
        QueuePanelWidthUpdate();
    }

    private void QueuePanelWidthUpdate()
    {
        if (_panelWidthUpdateQueued)
        {
            return;
        }

        // Let the slider finish processing the input event before moving the window.
        _panelWidthUpdateQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _panelWidthUpdateQueued = false;
            if (PreviewPanelWidth is null)
            {
                return;
            }

            ContentSizeChanged?.Invoke(this, EventArgs.Empty);
            if (_panelWidthPointerId is null)
            {
                CommitPanelWidth();
            }
        });
    }

    private void CommitPanelWidth()
    {
        if (PreviewPanelWidth is int width && DataContext is SettingsViewModel viewModel)
        {
            viewModel.PanelWidth = width;
            PreviewPanelWidth = null;
        }
    }

    private void ResetPanelWidthButton_Click(object sender, RoutedEventArgs e) =>
        PanelWidthSlider.Value = RouteConfiguration.DefaultPanelWidth;

    private void DecreaseDelayButton_Click(object sender, RoutedEventArgs e) => StepDelay(-DelayStep);

    private void IncreaseDelayButton_Click(object sender, RoutedEventArgs e) => StepDelay(DelayStep);

    private void DecreaseDelayButton_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        SetStepGlyphHoverState(isDecrease: true, isHovered: true);

    private void DecreaseDelayButton_PointerExited(object sender, PointerRoutedEventArgs e) =>
        SetStepGlyphHoverState(isDecrease: true, isHovered: false);

    private void IncreaseDelayButton_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        SetStepGlyphHoverState(isDecrease: false, isHovered: true);

    private void IncreaseDelayButton_PointerExited(object sender, PointerRoutedEventArgs e) =>
        SetStepGlyphHoverState(isDecrease: false, isHovered: false);

    private void SetStepGlyphHoverState(bool isDecrease, bool isHovered)
    {
        Microsoft.UI.Xaml.Media.Brush? targetBrush = null;
        if (isHovered)
        {
            targetBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Windows.UI.Color.FromArgb(0xFF, 0x0E, 0xA5, 0xE9));
        }
        else if (Resources.TryGetValue("NeumorphicStepGlyphBrush", out var resource)
                 && resource is Microsoft.UI.Xaml.Media.Brush defaultBrush)
        {
            targetBrush = defaultBrush;
        }

        if (targetBrush is null)
        {
            return;
        }

        if (isDecrease)
        {
            if (DecreaseGlyphBar is not null)
            {
                DecreaseGlyphBar.Fill = targetBrush;
            }
        }
        else
        {
            if (IncreaseGlyphHorizontalBar is not null)
            {
                IncreaseGlyphHorizontalBar.Fill = targetBrush;
            }

            if (IncreaseGlyphVerticalBar is not null)
            {
                IncreaseGlyphVerticalBar.Fill = targetBrush;
            }
        }
    }

    private void StepDelay(int delta)
    {
        if (DataContext is not SettingsViewModel viewModel)
        {
            return;
        }

        CommitDefaultDelay(viewModel);
        viewModel.DefaultDelayMilliseconds = Math.Clamp(
            viewModel.DefaultDelayMilliseconds + delta,
            SettingsViewModel.MinimumDefaultDelayMilliseconds,
            SettingsViewModel.MaximumDefaultDelayMilliseconds);
        RestoreDefaultDelayDisplay(viewModel.DefaultDelayMilliseconds);
    }

    private void DefaultDelayTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _isEditingDefaultDelay = true;
        UpdateDefaultDelayWellFocusState(isFocused: true);
    }

    private void DefaultDelayTextBox_LosingFocus(UIElement sender, LosingFocusEventArgs args)
    {
        if (DataContext is SettingsViewModel viewModel)
        {
            CommitDefaultDelay(viewModel);
        }

        _isEditingDefaultDelay = false;
        UpdateDefaultDelayWellFocusState(isFocused: false);
    }

    private void DefaultDelayTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel)
        {
            CommitDefaultDelay(viewModel);
        }

        _isEditingDefaultDelay = false;
        UpdateDefaultDelayWellFocusState(isFocused: false);
    }

    private void DefaultDelayTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape)
            || DataContext is not SettingsViewModel viewModel)
        {
            return;
        }

        CommitDefaultDelay(viewModel);
        _isEditingDefaultDelay = false;
        UpdateDefaultDelayWellFocusState(isFocused: false);
        SettingsScrollViewer.Focus(FocusState.Programmatic);
        e.Handled = true;
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsDescendantOf(source, DefaultDelayTextBox))
        {
            return;
        }

        if (_isEditingDefaultDelay
            || DefaultDelayTextBox.FocusState != FocusState.Unfocused
            || HasUncommittedDefaultDelayText())
        {
            CommitPendingEdits();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
    }

    private bool HasUncommittedDefaultDelayText()
    {
        if (DataContext is not SettingsViewModel viewModel)
        {
            return false;
        }

        var expectedText = viewModel.DefaultDelayMilliseconds.ToString(CultureInfo.CurrentCulture);
        return !string.Equals(DefaultDelayTextBox.Text, expectedText, StringComparison.Ordinal);
    }

    private void UpdateDefaultDelayWellFocusState(bool isFocused)
    {
        if (DefaultDelayWellBorder is null)
        {
            return;
        }

        if (isFocused)
        {
            DefaultDelayWellBorder.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Windows.UI.Color.FromArgb(0x99, 0x28, 0xA9, 0xF5));
            return;
        }

        if (Resources.TryGetValue("NeumorphicWellBorderBrush", out var resource)
            && resource is Microsoft.UI.Xaml.Media.Brush brush)
        {
            DefaultDelayWellBorder.BorderBrush = brush;
        }
    }

    private static bool IsDescendantOf(DependencyObject? element, DependencyObject target)
    {
        for (var current = element; current is not null; current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, target))
            {
                return true;
            }
        }

        return false;
    }

    private void CommitDefaultDelay(SettingsViewModel viewModel)
    {
        var value = SettingsViewModel.NormalizeDefaultDelayText(
            DefaultDelayTextBox.Text,
            viewModel.DefaultDelayMilliseconds,
            CultureInfo.CurrentCulture);
        viewModel.DefaultDelayMilliseconds = value;
        RestoreDefaultDelayDisplay(value);
    }

    private void RestoreDefaultDelayDisplay(int value)
    {
        DefaultDelayTextBox.Text = value.ToString(CultureInfo.CurrentCulture);
    }

    private void SettingsToggle_StateChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized
            || sender is not ToggleButton toggle
            || DataContext is not SettingsViewModel viewModel)
        {
            return;
        }

        var isEnabled = toggle.IsChecked == true;
        if (ReferenceEquals(toggle, AutoStartToggle))
        {
            viewModel.IsAutoStartEnabled = isEnabled;
        }
        else if (ReferenceEquals(toggle, MediaPlayerToggle))
        {
            viewModel.IsMediaPlayerFeatureEnabled = isEnabled;
        }
        else if (ReferenceEquals(toggle, AutoCollapseToggle))
        {
            viewModel.IsAutoCollapseEnabled = isEnabled;
        }
        else if (ReferenceEquals(toggle, RouteHeaderHiddenToggle))
        {
            viewModel.IsRouteHeaderHidden = isEnabled;
        }
        else if (ReferenceEquals(toggle, BackdropToggle))
        {
            viewModel.IsWindowBackdropEnabled = isEnabled;
            UpdateBackdropCard(isEnabled);
        }

        DiagnosticsLogService.Write(
            "setting-changed",
            details: $"Setting={GetToggleName(toggle)};Enabled={isEnabled}");
        SyncToggleVisualState(toggle, isEnabled);
    }

    private static string GetToggleName(ToggleButton toggle)
    {
        if (toggle.Name == nameof(AutoStartToggle))
        {
            return "AutoStart";
        }

        if (toggle.Name == nameof(MediaPlayerToggle))
        {
            return "MediaPlayer";
        }

        if (toggle.Name == nameof(AutoCollapseToggle))
        {
            return "AutoCollapse";
        }

        if (toggle.Name == nameof(RouteHeaderHiddenToggle))
        {
            return "RouteHeaderHidden";
        }

        if (toggle.Name == nameof(BackdropToggle))
        {
            return "Backdrop";
        }

        return toggle.Name;
    }

    private void SyncToggleVisualStates(SettingsViewModel viewModel)
    {
        SyncToggleVisualState(AutoStartToggle, viewModel.IsAutoStartEnabled);
        SyncToggleVisualState(MediaPlayerToggle, viewModel.IsMediaPlayerFeatureEnabled);
        SyncToggleVisualState(AutoCollapseToggle, viewModel.IsAutoCollapseEnabled);
        SyncToggleVisualState(RouteHeaderHiddenToggle, viewModel.IsRouteHeaderHidden);
        SyncToggleVisualState(BackdropToggle, viewModel.IsWindowBackdropEnabled);
    }

    private static void SyncToggleVisualState(ToggleButton toggle, bool isEnabled)
    {
        VisualStateManager.GoToState(
            toggle,
            isEnabled ? "Checked" : "Unchecked",
            useTransitions: false);
    }

    private void UpdateBackdropCard(bool isEnabled)
    {
        VisualStateManager.GoToState(
            BackdropToggle,
            isEnabled ? "Checked" : "Unchecked",
            useTransitions: false);
        if (!isEnabled)
        {
            NeumorphicComboBoxFlyout.Close(BackdropMaterialCombo);
        }

        var visibility = isEnabled ? Visibility.Visible : Visibility.Collapsed;
        BackdropMaterialCombo.Visibility = visibility;
        BlurSliderCard.Visibility = visibility;
        UpdateBackdropPolicyNotice(isEnabled);
        ContentSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyHeaderBackdropContrast(bool useLightForeground)
    {
        SettingsHeaderTitleText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
            useLightForeground
                ? Windows.UI.Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFC)
                : Windows.UI.Color.FromArgb(0xFF, 0x0F, 0x17, 0x2A));
        if (SettingsHeaderBackIcon is not null)
        {
            SettingsHeaderBackIcon.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                useLightForeground
                    ? Windows.UI.Color.FromArgb(0xFF, 0xCB, 0xD5, 0xE1)
                    : Windows.UI.Color.FromArgb(0xFF, 0x64, 0x74, 0x8B));
        }
    }

    internal void SetBackdropPolicy(SystemBackdropPolicy policy)
    {
        if (_backdropPolicy == policy) return;
        _backdropPolicy = policy;
        UpdateBackdropPolicyNotice(BackdropToggle.IsChecked == true);
        ContentSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateBackdropPolicyNotice(bool isEnabled)
    {
        var reason = _backdropPolicy?.Reason;
        BackdropPolicyNotice.Text = reason switch
        {
            "transparency-disabled" => "Windows 透明效果已关闭，当前使用兼容快照模糊。请在 Windows 设置 → 个性化 → 颜色中开启透明效果，恢复实时玻璃。",
            "energy-saver" => "Windows 节能模式限制了原生玻璃，当前使用兼容快照模糊。关闭节能模式后会自动恢复实时玻璃。",
            "high-contrast" => "Windows 高对比度已开启，当前使用实色背景以保持文字清晰。",
            "remote-session" => "远程会话中使用兼容快照模糊，返回本地会话后会自动恢复实时玻璃。",
            "advanced-effects-disabled" => "Windows 已限制高级视觉效果，当前使用兼容快照模糊。系统允许后会自动恢复实时玻璃。",
            _ => string.Empty,
        };
        BackdropPolicyNotice.Visibility = isEnabled && BackdropPolicyNotice.Text.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BlurSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateBlurValue((int)Math.Round(e.NewValue));
    }

    private void UpdateBlurValue(int radius)
    {
        if (BlurValueText is { } label)
        {
            label.Text = radius.ToString(CultureInfo.CurrentCulture);
        }
    }

    private static void CloseOpenDropDowns(DependencyObject root)
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, index);
            if (child is ComboBox { IsDropDownOpen: true } combo)
            {
                combo.IsDropDownOpen = false;
            }

            CloseOpenDropDowns(child);
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void MediaSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        MediaSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void DiagnosticsGestureArea_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is UIElement element)
        {
            element.CapturePointer(e.Pointer);
        }

        _diagnosticsGesture.ProcessDown(DateTimeOffset.UtcNow);
        e.Handled = true;
    }

    private async void DiagnosticsGestureArea_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is UIElement element)
        {
            element.ReleasePointerCapture(e.Pointer);
        }

        _diagnosticsGesture.ProcessUp(DateTimeOffset.UtcNow);
        if (_diagnosticsGesture.ConsumeExportRequest())
        {
            DiagnosticsLogService.Write("diagnostics-export-requested");
            var afMediaLogPath = DiagnosticsLogService.AfMediaLogFilePath;
            var exportPath = await Task.Run(
                () => DiagnosticsLogService.ExportCombinedSnapshot(afMediaLogPath));
            if (string.IsNullOrWhiteSpace(exportPath))
            {
                ShowDiagnosticsExportNotification(
                    DiagnosticsExportNotification.FormatFailureMessage(),
                    InfoBarSeverity.Error);
            }
            else
            {
                ShowDiagnosticsExportNotification(
                    DiagnosticsExportNotification.FormatSuccessMessage(exportPath),
                    InfoBarSeverity.Success);
            }
        }

        e.Handled = true;
    }

    private void ShowDiagnosticsExportNotification(string message, InfoBarSeverity severity)
    {
        DiagnosticsExportInfoBar.Message = message;
        DiagnosticsExportInfoBar.Severity = severity;
        DiagnosticsExportInfoBar.IsOpen = true;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicalCursorPos(out NativePoint point);
}
