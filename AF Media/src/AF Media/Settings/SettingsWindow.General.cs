using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Models;
using AFMedia.Services;
using Microsoft.Win32;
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

    private void ImportOptionCheckBox_OnChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        UpdateConfigTransferControls();
    }

    internal ConfigurationImportOptions GetConfigurationImportOptions() => new(
        ImportSettings: ImportSettingsCheckBox?.IsChecked == true,
        ImportLayoutEditor: ImportLayoutEditorCheckBox?.IsChecked == true);

    private void UpdateConfigTransferControls()
    {
        if (ImportConfigurationButton is null)
        {
            return;
        }

        var options = GetConfigurationImportOptions();
        ImportConfigurationButton.IsEnabled = options.HasAnySelection;
        if (!options.HasAnySelection)
        {
            ShowConfigTransferStatus(Loc.Get("Settings.General.ImportSelectAtLeastOneHint"));
        }
        else if (ConfigTransferStatusText is not null &&
                 string.Equals(
                     ConfigTransferStatusText.Text,
                     Loc.Get("Settings.General.ImportSelectAtLeastOneHint"),
                     StringComparison.Ordinal))
        {
            ConfigTransferStatusText.Text = string.Empty;
            ConfigTransferStatusText.Visibility = Visibility.Collapsed;
        }
    }

    private void ExportConfiguration_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = Loc.Get("Settings.General.ExportConfigDialogTitle"),
            Filter = Loc.Get("Settings.General.ConfigFileFilter"),
            DefaultExt = ".json",
            AddExtension = true,
            FileName = $"AF-Media-config-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var previewState = new LayoutPreviewConfigurationState(
                LayoutPreviewConfigurationService.ExcludeBuiltInDefault(_layoutPreviewConfigurations),
                _selectedLayoutPreviewConfigurationName ?? string.Empty);
            ConfigurationTransferService.ExportToFile(dialog.FileName, _coordinator, previewState);
            ShowConfigTransferStatus(
                Loc.Get("Settings.General.ExportConfigSuccessFormat", Path.GetFileName(dialog.FileName)));
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("export-configuration", exception, dialog.FileName);
            MessageBox.Show(
                Loc.Get("Settings.General.ExportConfigFailedFormat", exception.Message),
                Loc.Get("Settings.General.ExportConfigAction"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ImportConfiguration_OnClick(object sender, RoutedEventArgs e)
    {
        var options = GetConfigurationImportOptions();
        if (!options.HasAnySelection)
        {
            ShowConfigTransferStatus(Loc.Get("Settings.General.ImportSelectAtLeastOneHint"));
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = Loc.Get("Settings.General.ImportConfigDialogTitle"),
            Filter = Loc.Get("Settings.General.ConfigFileFilter"),
            DefaultExt = ".json",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var result = ConfigurationTransferService.ImportFromFile(
                dialog.FileName,
                _coordinator,
                options);
            if (result.ImportedLayoutEditor)
            {
                ReloadLayoutPreviewConfigurations(result.LayoutPreviewState);
                SyncLayoutEditor();
            }

            if (result.ImportedSettings)
            {
                ApplyWpfUiTheme();
                QueueBackdropRefresh();
            }

            var fileName = Path.GetFileName(dialog.FileName);
            var statusMessage = (result.ImportedSettings, result.ImportedLayoutEditor) switch
            {
                (true, true) => Loc.Get("Settings.General.ImportConfigSuccessBothFormat", fileName),
                (true, false) => Loc.Get("Settings.General.ImportConfigSuccessSettingsOnlyFormat", fileName),
                _ => Loc.Get("Settings.General.ImportConfigSuccessLayoutOnlyFormat", fileName)
            };
            ShowConfigTransferStatus(statusMessage);
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("import-configuration", exception, dialog.FileName);
            MessageBox.Show(
                Loc.Get("Settings.General.ImportConfigFailedFormat", exception.Message),
                Loc.Get("Settings.General.ImportConfigAction"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ShowConfigTransferStatus(string message)
    {
        if (ConfigTransferStatusText is null)
        {
            return;
        }

        ConfigTransferStatusText.Text = message;
        ConfigTransferStatusText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

}
