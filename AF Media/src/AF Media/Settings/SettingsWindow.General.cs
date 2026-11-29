using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Models;
using AFMedia.Services;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;
/// <summary>
/// 处理通用、窗口、性能和任务栏位置设置，并通过 SettingsCoordinator 提交变更。
/// Handles general, window, performance, and placement settings through SettingsCoordinator.
/// </summary>
public partial class SettingsWindow
{
    private void LanguageRadio_OnChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        var language = LanguageFollowSystemRadioButton.IsChecked == true
            ? AppLanguage.FollowSystem
            : LanguageZhCnRadioButton.IsChecked == true
                ? AppLanguage.ZhCn
                : LanguageZhTwRadioButton.IsChecked == true
                    ? AppLanguage.ZhTw
                    : AppLanguage.EnUs;
        TryUpdate(() => _coordinator.UpdateLanguage(language));
    }

    private void MetricCheckBox_OnChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        var current = _coordinator.Current.Metrics;
        TryUpdate(() => _coordinator.UpdateMetrics(current with
        {
            LowGpuMode = LowGpuModeCheckBox.IsChecked == true
        }));
    }

    private void WindowCheckBox_OnChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        UpdateWindowSettings();
    }

    private void NoMediaText_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        UpdateWindowSettings();
    }

    private void NoMediaModeComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        UpdateNoMediaStateControls();
        UpdateWindowSettings();
    }

    private void NoMediaToggle_OnChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        _isSyncing = true;
        try
        {
            if (ReferenceEquals(sender, NoMediaStateEnabledCheckBox) &&
                NoMediaStateEnabledCheckBox.IsChecked == true)
            {
                HideMiddleContainerWhenNoMediaCheckBox.IsChecked = false;
            }
            else if (ReferenceEquals(sender, HideMiddleContainerWhenNoMediaCheckBox) &&
                HideMiddleContainerWhenNoMediaCheckBox.IsChecked == true)
            {
                NoMediaStateEnabledCheckBox.IsChecked = false;
            }

            UpdateNoMediaStateControls();
        }
        finally
        {
            _isSyncing = false;
        }

        UpdateWindowSettings();
    }

    private void UpdateNoMediaStateControls()
    {
        var enabled = NoMediaStateEnabledCheckBox.IsChecked == true;
        var triggered = NoMediaModeComboBox.SelectedIndex == (int)NoMediaPresentationMode.TriggeredContainer;
        NoMediaCustomContentPanel.Visibility = triggered ? Visibility.Collapsed : Visibility.Visible;
        NoMediaModeComboBox.IsEnabled = enabled;
        NoMediaCustomContentPanel.IsEnabled = enabled;
        NoMediaStateEnabledCheckBox.IsEnabled = HideMiddleContainerWhenNoMediaCheckBox.IsChecked != true;
        HideMiddleContainerWhenNoMediaCheckBox.IsEnabled = !enabled;
    }

    private void WindowRadio_OnChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        UpdateWindowSettings();
    }

    private void UpdateWindowSettings()
    {
        var current = _coordinator.Current.Window;
        var hostMode = FloatingModeRadioButton.IsChecked == true
            ? WindowHostMode.Floating
            : WindowHostMode.Taskbar;
        var layoutMode = VerticalLayoutRadioButton.IsChecked == true
            ? PlayerLayoutMode.Vertical
            : HorizontalLayoutRadioButton.IsChecked == true
                ? PlayerLayoutMode.Horizontal
                : PlayerLayoutMode.Automatic;
        var settings = current with
        {
            NoMediaStateEnabled = NoMediaStateEnabledCheckBox.IsChecked == true,
            NoMediaMode = NoMediaModeComboBox.SelectedIndex == (int)NoMediaPresentationMode.TriggeredContainer
                ? NoMediaPresentationMode.TriggeredContainer
                : NoMediaPresentationMode.CustomContent,
            NoMediaTitle = NoMediaTitleTextBox.Text,
            NoMediaSubtitle = NoMediaSubtitleTextBox.Text,
            HideArtworkWhenNoMedia = HideArtworkWhenNoMediaCheckBox.IsChecked == true,
            HideMiddleContainerWhenNoMedia = NoMediaStateEnabledCheckBox.IsChecked == true
                ? false
                : HideMiddleContainerWhenNoMediaCheckBox.IsChecked == true,
            HideTrailingContainerWhenNoMedia = HideTrailingContainerWhenNoMediaCheckBox.IsChecked == true,
            AlwaysOnTop = AlwaysOnTopCheckBox.IsChecked == true,
            HostMode = hostMode,
            LayoutMode = layoutMode
        };
        TryUpdate(() => _coordinator.UpdateWindow(settings));
    }

    private void PlacementCheckBox_OnChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        var current = _coordinator.Current.Placement;
        var next = ReferenceEquals(sender, AutomaticPlacementCheckBox)
            ? current with { AutomaticPlacement = AutomaticPlacementCheckBox.IsChecked == true }
            : current with
            {
                PositionLocked = LockPositionCheckBox.IsChecked == true,
                VerticalPositionLocked = LockPositionCheckBox.IsChecked == true
            };
        TryUpdate(() => _coordinator.UpdatePlacement(next));
    }

    private void ResetPosition_OnClick(object sender, RoutedEventArgs e)
    {
        var currentWindow = _coordinator.Current.Window with
        {
            FloatingLeft = null,
            FloatingTop = null
        };
        TryUpdate(() =>
        {
            _coordinator.UpdatePlacement(PlacementSettings.Default);
            _coordinator.UpdateWindow(currentWindow);
        });
    }

}
