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
    private bool _isSyncingControls;
    private bool _isEditingDefaultDelay;
    private uint? _panelWidthPointerId;
    private double _panelWidthPointerOffset;
    private double _panelWidthPointerScale;
    private double? _panelWidthTrackScreenLeft;
    private bool _panelWidthUpdateQueued;
    private readonly DiagnosticsGestureRecognizer _diagnosticsGesture = new();
    private SystemBackdropPolicy? _backdropPolicy;
    private double _appliedPureWhiteContrastFactor = -1.0;

    public event EventHandler? BackRequested;
    public event EventHandler? MediaSettingsRequested;
    public event EventHandler? ContentSizeChanged;

    public SettingsView()
    {
        InitializeComponent();
        PanelWidthSlider.Maximum = RouteConfiguration.MaximumPanelWidth;
        PanelWidthSlider.Minimum = RouteConfiguration.MinimumPanelWidth;
        InitializeControlState(markInitialized: false);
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

    public void PrepareForDisplay(int windowWidth)
    {
        _isSyncingControls = true;
        try
        {
            RefreshMonitorMappings(notifySizeChanged: false);
            if (Visibility != Visibility.Visible)
            {
                Opacity = 0;
                Visibility = Visibility.Visible;
            }

            var contentWidth = Math.Max(0, windowWidth - 32);
            SettingsContentPanel.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
            UpdateLayout();
            InitializeControlState(markInitialized: true);
        }
        finally
        {
            _isSyncingControls = false;
        }
    }

    public void RefreshMonitorMappings(bool notifySizeChanged = true)
    {
        if (DataContext is SettingsViewModel viewModel)
        {
            var previousSync = _isSyncingControls;
            _isSyncingControls = true;
            try
            {
                CommitDefaultDelay(viewModel);
                viewModel.RefreshMonitorMappings();
                SyncToggleVisualStates(viewModel);
                UpdateBackdropCard(viewModel.IsWindowBackdropEnabled, notifySizeChanged);
                UpdateBlurValue(viewModel.PanelBlurRadius);
            }
            finally
            {
                _isSyncingControls = previousSync;
            }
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
        InitializeControlState(markInitialized: true);
    }

    private void InitializeControlState(bool markInitialized)
    {
        var previousSync = _isSyncingControls;
        _isSyncingControls = true;
        try
        {
            if (!_isInitialized && DataContext is SettingsViewModel widthSettings)
            {
                PanelWidthSlider.Value = widthSettings.PanelWidth;
                PanelWidthValue.Text = widthSettings.PanelWidth.ToString(CultureInfo.CurrentCulture);
            }

            if (markInitialized)
            {
                _isInitialized = true;
            }

            if (DataContext is SettingsViewModel viewModel)
            {
                RestoreDefaultDelayDisplay(viewModel.DefaultDelayMilliseconds);
                SyncToggleVisualStates(viewModel);
                UpdateBackdropCard(viewModel.IsWindowBackdropEnabled, notifySizeChanged: false);
                UpdateBlurValue(viewModel.PanelBlurRadius);
            }
        }
        finally
        {
            _isSyncingControls = previousSync;
        }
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
        if (!_isInitialized || _isSyncingControls)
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

        if (TryGetLightOrRootBrush("NeumorphicWellBorderBrush", out var brush))
        {
            DefaultDelayWellBorder.BorderBrush = brush;
        }
    }

    private bool TryGetLightOrRootBrush(
        string key,
        out Microsoft.UI.Xaml.Media.Brush brush)
    {
        var themeKey = ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        if (Resources.ThemeDictionaries.TryGetValue(themeKey, out var dictObj)
            && dictObj is ResourceDictionary themeDict
            && themeDict.TryGetValue(key, out var themedResource)
            && themedResource is Microsoft.UI.Xaml.Media.Brush themedBrush)
        {
            brush = themedBrush;
            return true;
        }

        if (Resources.TryGetValue(key, out var resource)
            && resource is Microsoft.UI.Xaml.Media.Brush rootBrush)
        {
            brush = rootBrush;
            return true;
        }

        brush = null!;
        return false;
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
            || _isSyncingControls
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

    private void UpdateBackdropCard(bool isEnabled, bool notifySizeChanged = true)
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
        var changed = BackdropMaterialCombo.Visibility != visibility
            || BlurSliderCard.Visibility != visibility;
        BackdropMaterialCombo.Visibility = visibility;
        BlurSliderCard.Visibility = visibility;
        changed |= UpdateBackdropPolicyNotice(isEnabled);
        if (notifySizeChanged && changed)
        {
            ContentSizeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ApplyHeaderBackdropContrast(
        bool useLightForeground,
        double pureWhiteContrastFactor = 1.0)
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

        ApplyPureWhiteBackdropContrast(pureWhiteContrastFactor);
    }

    private void ApplyPureWhiteBackdropContrast(double factor)
    {
        var clamped = Math.Clamp(factor, 0.0, 1.0);
        if (Math.Abs(_appliedPureWhiteContrastFactor - clamped) < 0.01)
        {
            return;
        }

        if (!Resources.ThemeDictionaries.TryGetValue("Light", out var dictObj)
            || dictObj is not ResourceDictionary lightDict)
        {
            return;
        }

        _appliedPureWhiteContrastFactor = clamped;

        SetSolidColor(
            lightDict,
            "CardBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x68, 0xDC, 0xE5, 0xF0),
                Windows.UI.Color.FromArgb(0x8E, 0xD0, 0xDC, 0xEB),
                clamped));
        SetSolidColor(
            lightDict,
            "CardBorderBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x14, 0x64, 0x74, 0x8B),
                Windows.UI.Color.FromArgb(0x28, 0x64, 0x74, 0x8B),
                clamped));
        SetSolidColor(
            lightDict,
            "NeumorphicRecessedRowBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x28, 0xC2, 0xCF, 0xE0),
                Windows.UI.Color.FromArgb(0x4E, 0xAE, 0xC0, 0xD6),
                clamped));
        SetSolidColor(
            lightDict,
            "NeumorphicRecessedRowBorderBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x14, 0x64, 0x74, 0x8B),
                Windows.UI.Color.FromArgb(0x24, 0x64, 0x74, 0x8B),
                clamped));
        SetSolidColor(
            lightDict,
            "NeumorphicSoftShadowBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x88, 0x52, 0x62, 0x77),
                Windows.UI.Color.FromArgb(0xF2, 0x47, 0x55, 0x69),
                clamped));

        SetGradientStops(
            lightDict,
            "NeumorphicWellBackgroundBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x44, 0xB4, 0xC3, 0xD6),
                Windows.UI.Color.FromArgb(0x74, 0x9C, 0xB0, 0xC8),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x36, 0xC2, 0xD0, 0xE2),
                Windows.UI.Color.FromArgb(0x62, 0xAC, 0xBE, 0xD4),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x28, 0xD0, 0xDC, 0xEC),
                Windows.UI.Color.FromArgb(0x50, 0xBC, 0xCD, 0xE0),
                clamped));
        SetGradientStops(
            lightDict,
            "NeumorphicWellBorderBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x20, 0x64, 0x74, 0x8B),
                Windows.UI.Color.FromArgb(0x3C, 0x52, 0x62, 0x77),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x14, 0x64, 0x74, 0x8B),
                Windows.UI.Color.FromArgb(0x28, 0x64, 0x74, 0x8B),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x0C, 0x64, 0x74, 0x8B),
                Windows.UI.Color.FromArgb(0x1A, 0x64, 0x74, 0x8B),
                clamped));
        SetGradientStops(
            lightDict,
            "NeumorphicStepButtonFaceBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x7C, 0xFA, 0xFC, 0xFF),
                Windows.UI.Color.FromArgb(0xEC, 0xFA, 0xFD, 0xFF),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x6A, 0xF2, 0xF7, 0xFD),
                Windows.UI.Color.FromArgb(0xDE, 0xF6, 0xFA, 0xFF),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x58, 0xE6, 0xEF, 0xF9),
                Windows.UI.Color.FromArgb(0xCC, 0xEC, 0xF4, 0xFC),
                clamped));
        SetGradientStops(
            lightDict,
            "NeumorphicStepButtonHoverBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x90, 0xFC, 0xFE, 0xFF),
                Windows.UI.Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x7E, 0xF5, 0xF9, 0xFE),
                Windows.UI.Color.FromArgb(0xEC, 0xFA, 0xFD, 0xFF),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x6C, 0xEB, 0xF3, 0xFB),
                Windows.UI.Color.FromArgb(0xDC, 0xF0, 0xF7, 0xFE),
                clamped));
        SetGradientStops(
            lightDict,
            "NeumorphicStepButtonBorderBrush",
            LerpColor(
                Windows.UI.Color.FromArgb(0x12, 0x64, 0x74, 0x8B),
                Windows.UI.Color.FromArgb(0x20, 0x64, 0x74, 0x8B),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x1C, 0x64, 0x74, 0x8B),
                Windows.UI.Color.FromArgb(0x32, 0x64, 0x74, 0x8B),
                clamped),
            LerpColor(
                Windows.UI.Color.FromArgb(0x2A, 0x52, 0x62, 0x77),
                Windows.UI.Color.FromArgb(0x4C, 0x47, 0x55, 0x69),
                clamped));
    }

    private static void SetSolidColor(
        ResourceDictionary dictionary,
        string key,
        Windows.UI.Color color)
    {
        if (dictionary.TryGetValue(key, out var resource)
            && resource is Microsoft.UI.Xaml.Media.SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    private static void SetGradientStops(
        ResourceDictionary dictionary,
        string key,
        Windows.UI.Color first,
        Windows.UI.Color second,
        Windows.UI.Color third)
    {
        if (dictionary.TryGetValue(key, out var resource)
            && resource is Microsoft.UI.Xaml.Media.LinearGradientBrush brush
            && brush.GradientStops.Count >= 3)
        {
            brush.GradientStops[0].Color = first;
            brush.GradientStops[1].Color = second;
            brush.GradientStops[2].Color = third;
        }
    }

    private static Windows.UI.Color LerpColor(
        Windows.UI.Color from,
        Windows.UI.Color to,
        double t) =>
        Windows.UI.Color.FromArgb(
            (byte)Math.Round(from.A + ((to.A - from.A) * t)),
            (byte)Math.Round(from.R + ((to.R - from.R) * t)),
            (byte)Math.Round(from.G + ((to.G - from.G) * t)),
            (byte)Math.Round(from.B + ((to.B - from.B) * t)));

    internal void SetBackdropPolicy(SystemBackdropPolicy policy)
    {
        if (_backdropPolicy == policy) return;
        _backdropPolicy = policy;
        if (UpdateBackdropPolicyNotice(BackdropToggle.IsChecked == true))
        {
            ContentSizeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool UpdateBackdropPolicyNotice(bool isEnabled)
    {
        var reason = _backdropPolicy?.Reason;
        var text = reason switch
        {
            "transparency-disabled" => "Windows 透明效果已关闭，当前使用兼容快照模糊。请在 Windows 设置 → 个性化 → 颜色中开启透明效果，恢复实时玻璃。",
            "energy-saver" => "Windows 节能模式限制了原生玻璃，当前使用兼容快照模糊。关闭节能模式后会自动恢复实时玻璃。",
            "high-contrast" => "Windows 高对比度已开启，当前使用实色背景以保持文字清晰。",
            "remote-session" => "远程会话中使用兼容快照模糊，返回本地会话后会自动恢复实时玻璃。",
            "advanced-effects-disabled" => "Windows 已限制高级视觉效果，当前使用兼容快照模糊。系统允许后会自动恢复实时玻璃。",
            _ => string.Empty,
        };
        var visibility = isEnabled && text.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        var changed = !string.Equals(BackdropPolicyNotice.Text, text, StringComparison.Ordinal)
            || BackdropPolicyNotice.Visibility != visibility;
        BackdropPolicyNotice.Text = text;
        BackdropPolicyNotice.Visibility = visibility;
        return changed;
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
