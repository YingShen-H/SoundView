using SoundView.App.ViewModels;
using SoundView.App.Services;
using SoundView.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Numerics;
using System.Collections.Generic;
using Windows.UI;

namespace SoundView.App.Views;

public sealed partial class RoutePanelView : UserControl
{
    public event EventHandler? SettingsRequested;

    public event EventHandler? ContentSizeChanged;

    public event EventHandler? DefaultOutputDropDownClosed;

    // 当前打开的手动设备浮窗；关闭路由页面时需要主动收起，避免下次打开仍停留在浮开状态。
    // The open manual-device flyout; hidden explicitly when the panel closes so it never
    // reappears in the fly-open state on next show.
    private Flyout? _manualDeviceFlyout;
    private Flyout? _defaultOutputFlyout;
    private bool _redirectingDefaultDropDown;
    private double _lastReportedContentHeight;
    private readonly BrightnessInputSession _brightnessInputSession = new();
    private double _appliedPureWhiteContrastFactor = -1.0;

    public RoutePanelView()
    {
        InitializeComponent();
        UpdateRouteHeaderVisibility();
        LiveRouteState.RouteHeaderVisibilityChanged += OnRouteHeaderVisibilityChanged;
        AddHandler(PointerPressedEvent, new PointerEventHandler(Route_BrightnessPointerPressed), true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(Route_BrightnessPointerReleased), true);
        AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Route_BrightnessPointerCaptureLost), true);
        AddHandler(KeyDownEvent, new KeyEventHandler(Route_BrightnessKeyDown), true);
        AddHandler(KeyUpEvent, new KeyEventHandler(Route_BrightnessKeyUp), true);
        DefaultOutputComboBox.DropDownOpened += DefaultOutputComboBox_DropDownOpened;
        DefaultOutputComboBox.DropDownClosed += DefaultOutputComboBox_DropDownClosed;
        RouteContentPanel.SizeChanged += RouteContentPanel_SizeChanged;
        // 与设置页相同：WinUI 3 桌面端滚轮可能收不到，设备多到溢出时由根接管滚轮手动滚动。
        // Same as the settings page: WinUI 3 desktop wheel input can be dropped, so the
        // root force-handles the wheel to scroll when many devices overflow the panel.
        AddHandler(PointerWheelChangedEvent, new PointerEventHandler(Route_PointerWheelChanged), true);
    }

    private void RouteContentPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Height - _lastReportedContentHeight) < 0.5)
        {
            return;
        }

        _lastReportedContentHeight = e.NewSize.Height;
        ContentSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Route_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        var step = delta > 0 ? -60d : 60d;
        RouteScrollViewer.ChangeView(null, RouteScrollViewer.VerticalOffset + step, null);
        e.Handled = true;
    }

    public bool IsDefaultOutputDropDownOpen =>
        DefaultOutputComboBox.IsDropDownOpen ||
        (_defaultOutputFlyout is { IsOpen: true });

    /// <summary>供 MainWindow 的 Win32 滚轮拦截器驱动的滚动器。</summary>
    /// <summary>The scroller driven by MainWindow's Win32 wheel interceptor.</summary>
    internal ScrollViewer ScrollViewer => RouteScrollViewer;

    /// <summary>
    /// 关闭路由页面时调用：收起默认输出下拉框与设备选择浮窗，保证下次打开是干净状态。
    /// Called when the route panel closes: collapses the default-output dropdown and the
    /// device flyout so the next open starts clean.
    /// </summary>
    public void CloseTransientState()
    {
        DefaultOutputComboBox.IsDropDownOpen = false;
        NeumorphicComboBoxFlyout.Close(DefaultOutputComboBox);
        _defaultOutputFlyout = null;
        if (_manualDeviceFlyout is { IsOpen: true } open)
        {
            open.Hide();
        }

        _manualDeviceFlyout = null;
    }

    private void DefaultOutputComboBox_DropDownClosed(
        object? sender,
        object e)
    {
        if (_redirectingDefaultDropDown)
        {
            return;
        }

        DefaultOutputDropDownClosed?.Invoke(this, EventArgs.Empty);
    }

    private void DefaultOutputComboBox_DropDownOpened(object? sender, object e)
    {
        _redirectingDefaultDropDown = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            DefaultOutputComboBox.IsDropDownOpen = false;
            DispatcherQueue.TryEnqueue(() =>
            {
                _redirectingDefaultDropDown = false;
                _defaultOutputFlyout = NeumorphicComboBoxFlyout.Show(
                    DefaultOutputComboBox,
                    hideVerticalScrollBar: true);
                _defaultOutputFlyout.Closed += (_, _) =>
                {
                    _defaultOutputFlyout = null;
                    DefaultOutputDropDownClosed?.Invoke(this, EventArgs.Empty);
                };
            });
        }))
        {
            _redirectingDefaultDropDown = false;
        }
    }

    public int GetDesiredWindowHeight(int windowWidth)
    {
        var contentWidth = Math.Max(0, windowWidth - 32);
        RouteContentPanel.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
        return (int)Math.Ceiling(RouteContentPanel.DesiredSize.Height + 32);
    }

    private void OnRouteHeaderVisibilityChanged(object? sender, EventArgs e)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            UpdateRouteHeaderVisibility();
        }
        else
        {
            DispatcherQueue.TryEnqueue(UpdateRouteHeaderVisibility);
        }
    }

    private void UpdateRouteHeaderVisibility()
    {
        RouteHeaderGrid.Opacity = LiveRouteState.IsRouteHeaderHidden ? 0d : 1d;
    }

    public void ApplyHeaderBackdropContrast(
        bool useLightLeftForeground,
        bool useLightRightForeground,
        double pureWhiteContrastFactor = 1.0)
    {
        RouteHeaderTitleText.Foreground = new SolidColorBrush(useLightLeftForeground
            ? Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFC)
            : Color.FromArgb(0xFF, 0x0F, 0x17, 0x2A));
        RouteHeaderArrowIcon.Foreground = new SolidColorBrush(useLightLeftForeground
            ? Color.FromArgb(0xFF, 0xCB, 0xD5, 0xE1)
            : Color.FromArgb(0xFF, 0x64, 0x74, 0x8B));
        RouteHeaderSettingsIcon.Foreground = new SolidColorBrush(useLightRightForeground
            ? Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFC)
            : Color.FromArgb(0xFF, 0x0F, 0x17, 0x2A));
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
            "RouteCardBrush",
            LerpColor(
                Color.FromArgb(0x68, 0xDC, 0xE5, 0xF0),
                Color.FromArgb(0x8E, 0xD0, 0xDC, 0xEB),
                clamped));
        SetSolidColor(
            lightDict,
            "RouteCardBorderBrush",
            LerpColor(
                Color.FromArgb(0x14, 0x64, 0x74, 0x8B),
                Color.FromArgb(0x28, 0x64, 0x74, 0x8B),
                clamped));
        SetSolidColor(
            lightDict,
            "RouteRowBrush",
            LerpColor(
                Color.FromArgb(0x28, 0xC2, 0xCF, 0xE0),
                Color.FromArgb(0x4E, 0xAE, 0xC0, 0xD6),
                clamped));
        SetSolidColor(
            lightDict,
            "RoutePillWellBrush",
            LerpColor(
                Color.FromArgb(0x42, 0xB4, 0xC3, 0xD7),
                Color.FromArgb(0x6C, 0x9F, 0xB2, 0xC9),
                clamped));
        SetSolidColor(
            lightDict,
            "RoutePillBorderBrush",
            LerpColor(
                Color.FromArgb(0x18, 0x64, 0x74, 0x8B),
                Color.FromArgb(0x30, 0x52, 0x62, 0x77),
                clamped));
        SetSolidColor(
            lightDict,
            "RouteSoftShadowBrush",
            LerpColor(
                Color.FromArgb(0x88, 0x52, 0x62, 0x77),
                Color.FromArgb(0xF2, 0x47, 0x55, 0x69),
                clamped));

        SetGradientStops(
            lightDict,
            "RouteControlBrush",
            LerpColor(
                Color.FromArgb(0x7C, 0xFA, 0xFC, 0xFF),
                Color.FromArgb(0xEC, 0xFA, 0xFD, 0xFF),
                clamped),
            LerpColor(
                Color.FromArgb(0x6A, 0xF2, 0xF7, 0xFD),
                Color.FromArgb(0xDE, 0xF6, 0xFA, 0xFF),
                clamped),
            LerpColor(
                Color.FromArgb(0x58, 0xE6, 0xEF, 0xF9),
                Color.FromArgb(0xCC, 0xEC, 0xF4, 0xFC),
                clamped));
        SetGradientStops(
            lightDict,
            "RouteControlHoverBrush",
            LerpColor(
                Color.FromArgb(0x90, 0xFC, 0xFE, 0xFF),
                Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF),
                clamped),
            LerpColor(
                Color.FromArgb(0x7E, 0xF5, 0xF9, 0xFE),
                Color.FromArgb(0xEC, 0xFA, 0xFD, 0xFF),
                clamped),
            LerpColor(
                Color.FromArgb(0x6C, 0xEB, 0xF3, 0xFB),
                Color.FromArgb(0xDC, 0xF0, 0xF7, 0xFE),
                clamped));
        SetGradientStops(
            lightDict,
            "RouteControlBorderBrush",
            LerpColor(
                Color.FromArgb(0x12, 0x64, 0x74, 0x8B),
                Color.FromArgb(0x20, 0x64, 0x74, 0x8B),
                clamped),
            LerpColor(
                Color.FromArgb(0x1C, 0x64, 0x74, 0x8B),
                Color.FromArgb(0x32, 0x64, 0x74, 0x8B),
                clamped),
            LerpColor(
                Color.FromArgb(0x2A, 0x52, 0x62, 0x77),
                Color.FromArgb(0x4C, 0x47, 0x55, 0x69),
                clamped));
        SetTwoStopGradient(
            lightDict,
            "RoutePillSelectedBrush",
            LerpColor(
                Color.FromArgb(0xA0, 0xE0, 0xF2, 0xFE),
                Color.FromArgb(0xE4, 0xE0, 0xF2, 0xFE),
                clamped),
            LerpColor(
                Color.FromArgb(0x8E, 0xBA, 0xE6, 0xFD),
                Color.FromArgb(0xD4, 0xBA, 0xE6, 0xFD),
                clamped));
    }

    private static void SetSolidColor(
        ResourceDictionary dictionary,
        string key,
        Color color)
    {
        if (dictionary.TryGetValue(key, out var resource)
            && resource is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    private static void SetGradientStops(
        ResourceDictionary dictionary,
        string key,
        Color first,
        Color second,
        Color third)
    {
        if (dictionary.TryGetValue(key, out var resource)
            && resource is LinearGradientBrush brush
            && brush.GradientStops.Count >= 3)
        {
            brush.GradientStops[0].Color = first;
            brush.GradientStops[1].Color = second;
            brush.GradientStops[2].Color = third;
        }
    }

    private static void SetTwoStopGradient(
        ResourceDictionary dictionary,
        string key,
        Color first,
        Color second)
    {
        if (dictionary.TryGetValue(key, out var resource)
            && resource is LinearGradientBrush brush
            && brush.GradientStops.Count >= 2)
        {
            brush.GradientStops[0].Color = first;
            brush.GradientStops[1].Color = second;
        }
    }

    private static Color LerpColor(Color from, Color to, double t) =>
        Color.FromArgb(
            (byte)Math.Round(from.A + ((to.A - from.A) * t)),
            (byte)Math.Round(from.R + ((to.R - from.R) * t)),
            (byte)Math.Round(from.G + ((to.G - from.G) * t)),
            (byte)Math.Round(from.B + ((to.B - from.B) * t)));

    private void TitleSettingsButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void AppIconButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element
            || !TryResolveCurrentRow(element, out var row)
            || !row.IsManualMode)
        {
            return;
        }

        ShowManualDeviceFlyout(element, row);
    }

    private bool TryResolveCurrentRow(
        FrameworkElement element,
        out RouteAppRowViewModel row)
    {
        if (element.Tag is string stableId
            && DataContext is RoutePanelViewModel panel)
        {
            var currentRow = panel.Groups
                .SelectMany(group => group.Apps)
                .FirstOrDefault(candidate =>
                    string.Equals(candidate.StableId, stableId, StringComparison.Ordinal));
            if (currentRow is not null)
            {
                row = currentRow;
                return true;
            }
        }

        if (element.DataContext is RouteAppRowViewModel dataContextRow)
        {
            row = dataContextRow;
            return true;
        }

        row = null!;
        return false;
    }

    private void ShowManualDeviceFlyout(
        FrameworkElement element,
        RouteAppRowViewModel row)
    {
        var lightTheme = ActualTheme == ElementTheme.Light;
        var hitTransparentBrush = new SolidColorBrush(Color.FromArgb(0x01, 0xFF, 0xFF, 0xFF));
        var popupBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        popupBrush.GradientStops.Add(new GradientStop
        {
            Color = lightTheme
                ? Color.FromArgb(0xE2, 0xDC, 0xE6, 0xF2)
                : Color.FromArgb(0xDC, 0x1A, 0x26, 0x38),
            Offset = 0,
        });
        popupBrush.GradientStops.Add(new GradientStop
        {
            Color = lightTheme
                ? Color.FromArgb(0xDA, 0xD2, 0xDE, 0xEC)
                : Color.FromArgb(0xD2, 0x15, 0x20, 0x30),
            Offset = 0.5,
        });
        popupBrush.GradientStops.Add(new GradientStop
        {
            Color = lightTheme
                ? Color.FromArgb(0xD2, 0xC8, 0xD6, 0xE6)
                : Color.FromArgb(0xC8, 0x11, 0x1A, 0x28),
            Offset = 1,
        });
        var mistOverlayBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        mistOverlayBrush.GradientStops.Add(new GradientStop
        {
            Color = lightTheme
                ? Color.FromArgb(0x38, 0xFA, 0xFC, 0xFF)
                : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
            Offset = 0,
        });
        mistOverlayBrush.GradientStops.Add(new GradientStop
        {
            Color = lightTheme
                ? Color.FromArgb(0x20, 0xE2, 0xEA, 0xF4)
                : Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF),
            Offset = 1,
        });
        var popupBorderBrush = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0x2E, 0x64, 0x74, 0x8B)
            : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        var selectedBorderBrush = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0x32, 0x64, 0x74, 0x8B)
            : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        var normalForeground = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0xFF, 0x33, 0x41, 0x55)
            : Color.FromArgb(0xFF, 0xE2, 0xE8, 0xF0));
        var selectedForeground = new SolidColorBrush(Color.FromArgb(0xFF, 0x02, 0x84, 0xC7));
        var selectedBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        selectedBrush.GradientStops.Add(new GradientStop
        {
            Color = lightTheme
                ? Color.FromArgb(0xDC, 0xFA, 0xFD, 0xFF)
                : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF),
            Offset = 0,
        });
        selectedBrush.GradientStops.Add(new GradientStop
        {
            Color = lightTheme
                ? Color.FromArgb(0xC4, 0xEE, 0xF5, 0xFC)
                : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF),
            Offset = 1,
        });
        var hoverBrush = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0x8C, 0xF8, 0xFB, 0xFF)
            : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        var transparentBrush = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        var flyoutPresenterStyle = new Style(typeof(FlyoutPresenter));
        flyoutPresenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, transparentBrush));
        flyoutPresenterStyle.Setters.Add(new Setter(Control.BorderBrushProperty, transparentBrush));
        flyoutPresenterStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        flyoutPresenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        flyoutPresenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(13)));

        var flyoutWidth = Math.Min(350d, Math.Max(290d, ActualWidth - 140d));
        var itemWidth = Math.Max(1d, flyoutWidth - 12d);
        var list = new StackPanel
        {
            Width = itemWidth,
            MaxWidth = itemWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0),
            Orientation = Orientation.Vertical,
        };
        var listScrollViewer = new ScrollViewer
        {
            Width = itemWidth,
            MaxWidth = itemWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MaxHeight = 260,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            Content = list,
        };
        var innerMistHost = new Grid();
        innerMistHost.Children.Add(new Border
        {
            Margin = new Thickness(-5),
            Background = mistOverlayBrush,
            CornerRadius = new CornerRadius(13),
            IsHitTestVisible = false,
        });
        innerMistHost.Children.Add(listScrollViewer);
        var popupSurface = new Border
        {
            Width = flyoutWidth,
            MaxHeight = 270,
            Padding = new Thickness(5),
            Background = popupBrush,
            BorderBrush = popupBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Child = innerMistHost,
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 24),
        };
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.Top,
            Content = popupSurface,
            FlyoutPresenterStyle = flyoutPresenterStyle,
        };

        for (var index = 0; index < row.ManualDeviceOptions.Count; index++)
        {
            var deviceIndex = index;
            var device = row.ManualDeviceOptions[deviceIndex];
            var selected = deviceIndex == row.ManualDeviceIndex;
            var text = new TextBlock
            {
                Text = device.DisplayName,
                FontFamily = new FontFamily("Segoe UI Variable Text"),
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = selected ? selectedForeground : normalForeground,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var check = new FontIcon
            {
                Glyph = "\uE73E",
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 12,
                Foreground = selectedForeground,
                Visibility = selected ? Visibility.Visible : Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var rowGrid = new Grid { ColumnSpacing = 10 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(check, 1);
            rowGrid.Children.Add(text);
            rowGrid.Children.Add(check);

            var rowSurface = new Border
            {
                Width = itemWidth,
                MaxWidth = itemWidth,
                Height = 36,
                Margin = new Thickness(0, 1, 0, 1),
                Padding = new Thickness(11, 0, 10, 0),
                Background = selected ? selectedBrush : hitTransparentBrush,
                BorderBrush = selected ? selectedBorderBrush : transparentBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left,
                IsTapEnabled = true,
                Child = rowGrid,
            };
            rowSurface.PointerEntered += (_, _) =>
            {
                if (!selected)
                {
                    rowSurface.Background = hoverBrush;
                }
            };
            rowSurface.PointerExited += (_, _) =>
            {
                if (!selected)
                {
                    rowSurface.Background = hitTransparentBrush;
                }
            };
            rowSurface.Tapped += (_, _) =>
            {
                row.ManualDeviceIndex = deviceIndex;
                if (DataContext is RoutePanelViewModel panel)
                {
                    panel.RefreshAfterUserChange();
                }

                flyout.Hide();
            };
            list.Children.Add(rowSurface);
        }
        // 同一时间只保留一个浮窗：打开新浮窗前先收起旧的并记录引用，
        // 供关闭路由页面时主动收起。
        // Only one flyout stays open: hide the previous one first and keep the
        // reference so the panel close path can dismiss it explicitly.
        if (_manualDeviceFlyout is { IsOpen: true } open)
        {
            open.Hide();
        }

        _manualDeviceFlyout = flyout;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_manualDeviceFlyout, flyout))
            {
                _manualDeviceFlyout = null;
            }
        };
        flyout.ShowAt(element);
    }

    private static int FindDeviceIndex(
        IReadOnlyList<AudioDeviceInfo> devices,
        object? clickedItem)
    {
        if (clickedItem is not AudioDeviceInfo clickedDevice)
        {
            return -1;
        }

        for (var index = 0; index < devices.Count; index++)
        {
            if (string.Equals(devices[index].Id, clickedDevice.Id, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is RouteAppRowViewModel row)
        {
            row.IsMuted = !row.IsMuted;
        }
    }

    private void MasterMuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is RouteDeviceGroupViewModel group)
        {
            group.IsMuted = !group.IsMuted;
        }
    }

    private void GroupExpansionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is RouteDeviceGroupViewModel group)
        {
            group.IsExpanded = !group.IsExpanded;
        }
    }

    private void BrightnessExpansionButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is RoutePanelViewModel panel)
        {
            panel.ToggleBrightnessExpanded();
        }
    }

    private void Route_BrightnessPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (FindBrightnessSlider(e.OriginalSource) is not { } slider)
        {
            return;
        }

        if (ReferenceEquals(slider, MasterBrightnessSlider))
        {
            if (_brightnessInputSession.BeginMaster())
            {
                DiagnosticsLogService.Write("brightness-ui-input-started", details: "Control=Master;Input=Pointer");
                var pointerValue = slider.Value;
                if (DataContext is RoutePanelViewModel panel)
                {
                    panel.BeginMasterBrightnessDrag();
                    if (Math.Abs(panel.MasterBrightnessValue - pointerValue) >= 0.01d)
                    {
                        panel.MasterBrightnessValue = pointerValue;
                        LogMasterBrightnessValueForwarded(pointerValue);
                    }
                }
            }
        }
        else if (GetMonitorBrightness(slider) is { } monitor
            && _brightnessInputSession.BeginMonitor(slider))
        {
            DiagnosticsLogService.Write(
                "brightness-ui-input-started",
                details: $"Control=Monitor;Display={monitor.DisplayName};Input=Pointer");
            var pointerValue = slider.Value;
            if (Math.Abs(monitor.Value - pointerValue) >= 0.01d)
            {
                monitor.SetUserValue(pointerValue);
                LogMonitorBrightnessValueForwarded(monitor, pointerValue);
            }
        }
    }

    private void Route_BrightnessPointerReleased(object sender, PointerRoutedEventArgs e) =>
        EndBrightnessInput(FindBrightnessSlider(e.OriginalSource), "PointerReleased");

    private void Route_BrightnessPointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        EndBrightnessInput(FindBrightnessSlider(e.OriginalSource), "PointerCaptureLost");

    private void Route_BrightnessKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsBrightnessNavigationKey(e.Key)
            || FindBrightnessSlider(e.OriginalSource) is not { } slider)
        {
            return;
        }

        if (ReferenceEquals(slider, MasterBrightnessSlider))
        {
            if (_brightnessInputSession.BeginMaster())
            {
                DiagnosticsLogService.Write("brightness-ui-input-started", details: $"Control=Master;Input=Keyboard;Key={e.Key}");
                var keyValue = slider.Value;
                if (DataContext is RoutePanelViewModel panel)
                {
                    panel.BeginMasterBrightnessDrag();
                    if (Math.Abs(panel.MasterBrightnessValue - keyValue) >= 0.01d)
                    {
                        panel.MasterBrightnessValue = keyValue;
                        LogMasterBrightnessValueForwarded(keyValue);
                    }
                }
            }
        }
        else if (GetMonitorBrightness(slider) is { } monitor
            && _brightnessInputSession.BeginMonitor(slider))
        {
            DiagnosticsLogService.Write(
                "brightness-ui-input-started",
                details: $"Control=Monitor;Display={monitor.DisplayName};Input=Keyboard;Key={e.Key}");
            var keyValue = slider.Value;
            if (Math.Abs(monitor.Value - keyValue) >= 0.01d)
            {
                monitor.SetUserValue(keyValue);
                LogMonitorBrightnessValueForwarded(monitor, keyValue);
            }
        }
    }

    private void Route_BrightnessKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (IsBrightnessNavigationKey(e.Key))
        {
            EndBrightnessInput(FindBrightnessSlider(e.OriginalSource), "KeyUp");
        }
    }

    private void MasterBrightnessSlider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs e)
    {
        if (!_brightnessInputSession.IsMasterActive)
        {
            DiagnosticsLogService.Write(
                "brightness-ui-value-changed-while-idle",
                details: $"Control=Master;Value={e.NewValue:0.##}");
        }

        if (_brightnessInputSession.IsMasterActive && DataContext is RoutePanelViewModel panel)
        {
            panel.MasterBrightnessValue = e.NewValue;
            if (_brightnessInputSession.TryMarkMasterValueForwarded())
            {
                LogMasterBrightnessValueForwarded(e.NewValue);
            }
        }
    }

    private void MonitorBrightnessSlider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs e)
    {
        if (sender is Slider idleSlider
            && !_brightnessInputSession.IsMonitorActive(idleSlider)
            && GetMonitorBrightness(idleSlider) is { } idleMonitor)
        {
            DiagnosticsLogService.Write(
                "brightness-ui-value-changed-while-idle",
                details: $"Control=Monitor;Display={idleMonitor.DisplayName};Value={e.NewValue:0.##}");
        }

        if (sender is Slider slider
            && _brightnessInputSession.IsMonitorActive(slider)
            && GetMonitorBrightness(slider) is { } monitor)
        {
            monitor.SetUserValue(e.NewValue);
            if (_brightnessInputSession.TryMarkMonitorValueForwarded(slider))
            {
                LogMonitorBrightnessValueForwarded(monitor, e.NewValue);
            }
        }
    }

    private static void LogMasterBrightnessValueForwarded(double value) =>
        DiagnosticsLogService.Write(
            "brightness-ui-value-forwarded",
            details: $"Control=Master;Value={value:0.##}");

    private static void LogMonitorBrightnessValueForwarded(
        MonitorBrightnessViewModel monitor,
        double value) =>
        DiagnosticsLogService.Write(
            "brightness-ui-value-forwarded",
            details: $"Control=Monitor;Display={monitor.DisplayName};Value={value:0.##}");

    private void EndBrightnessInput(Slider? slider, string inputEnd)
    {
        if (slider is null)
        {
            return;
        }

        if (ReferenceEquals(slider, MasterBrightnessSlider))
        {
            if (_brightnessInputSession.IsMasterActive)
            {
                _brightnessInputSession.EndMaster();
                (DataContext as RoutePanelViewModel)?.EndMasterBrightnessDrag();
                DiagnosticsLogService.Write("brightness-ui-input-ended", details: $"Control=Master;Input={inputEnd}");
            }
        }
        else if (_brightnessInputSession.IsMonitorActive(slider)
            && GetMonitorBrightness(slider) is { } monitor)
        {
            _brightnessInputSession.EndMonitor(slider);
            DiagnosticsLogService.Write(
                "brightness-ui-input-ended",
                details: $"Control=Monitor;Display={monitor.DisplayName};Input={inputEnd}");
        }
    }

    private static Slider? FindBrightnessSlider(object? source)
    {
        var current = source as DependencyObject;
        while (current is not null)
        {
            if (current is Slider slider
                && (slider.Name is nameof(MasterBrightnessSlider) or "MonitorBrightnessSlider"))
            {
                return slider;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    internal static MonitorBrightnessViewModel? ResolveMonitorBrightness(object? tag, object? dataContext) =>
        tag as MonitorBrightnessViewModel
        ?? dataContext as MonitorBrightnessViewModel;

    private static MonitorBrightnessViewModel? GetMonitorBrightness(Slider slider) =>
        ResolveMonitorBrightness(slider.Tag, slider.DataContext);

    private static bool IsBrightnessNavigationKey(Windows.System.VirtualKey key) =>
        key is Windows.System.VirtualKey.Left
            or Windows.System.VirtualKey.Right
            or Windows.System.VirtualKey.Up
            or Windows.System.VirtualKey.Down
            or Windows.System.VirtualKey.Home
            or Windows.System.VirtualKey.End;

}
