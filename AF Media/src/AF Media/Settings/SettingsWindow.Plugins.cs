using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using AFMedia.Components.BuiltIn.System;
using System.Windows.Automation;
using AFMedia.Controls;
using AFMedia.Components.Wpf.Controls;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.Models;
using AFMedia.Services;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;

public partial class SettingsWindow
{
    private bool _wirelessBatterySettingsSyncing;
    private bool _wirelessBatteryRefreshPending;
    private bool _offlineDevicesExpanded;
    private bool _ignoredDevicesExpanded;
    private readonly Dictionary<string, (TextBlock Summary, bool Present)> _coolerDescriptions = new(StringComparer.OrdinalIgnoreCase);

    private void PluginCatalog_OnCatalogChanged(object? sender, EventArgs e)
    {
        if (!_isInitialized)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!_isInitialized)
            {
                return;
            }

            RefreshPluginsPage();
            RebuildSearchIndex();
            _layoutEditorViewModel?.RefreshPaletteAvailability();
            RefreshLayoutEditor();
        });
    }

    private void WirelessBatteryPlugin_OnSnapshotChanged(object? sender, WirelessDeviceBatterySnapshot snapshot)
    {
        if (!_isInitialized)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!_isInitialized)
            {
                return;
            }

            RefreshBatteryCarouselDevices();
            if (snapshot.CoolerUpdate)
            {
                var latest = _wirelessBatteryPluginService.CurrentSnapshot;
                if (WirelessBatteryPage.Visibility == Visibility.Visible)
                {
                    foreach (var device in latest.Devices)
                    {
                        if (!device.IsCooler || !_coolerDescriptions.TryGetValue(device.Key, out var row)) continue;
                        if (row.Present != (device.Connected || device.Asleep))
                        {
                            RefreshWirelessBatterySettingsPanel();
                            break;
                        }
                        if (row.Present) row.Summary.Text = FormatDeviceSummary(device.Via, device);
                    }
                }
                RefreshBatteryPreviews(telemetryOnly: true);
                return;
            }

            if (PluginsPage.Visibility == Visibility.Visible)
            {
                RefreshInstalledPluginsList();
            }

            if (WirelessBatteryPage.Visibility == Visibility.Visible)
            {
                RefreshWirelessBatterySettingsPanel();
            }

            RefreshBatteryPreviews();
            if (LayoutEditorPage.Visibility == Visibility.Visible &&
                _batteryIconPicker?.IsOpen != true &&
                !HasOpenComboBox(LayoutPropertyHost) &&
                !_layoutEditorResizeInProgress &&
                !_layoutEditorMoveInProgress &&
                _layoutEditorSelection?.Model is LayoutWidgetElement { Settings: WirelessBatteryWidgetSettings
                    { MatchMode: AFMedia.Components.Plugins.WirelessBatteryMatchMode.SpecificDevice } })
            {
                RefreshLayoutProperties();
            }
        });
    }

    private void WirelessBatteryPlugin_OnSettingsChanged(object? sender, WirelessBatteryPluginSettings settings)
    {
        if (!_isInitialized)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!_isInitialized) return;
            RefreshBatteryPreviews();
            RefreshBatteryCarouselDevices();
            RefreshBatteryPropertyIcons();
            if (WirelessBatteryPage.Visibility == Visibility.Visible)
            {
                RefreshWirelessBatterySettingsPanel();
            }
        });
    }

    private bool IsWirelessBatteryPluginEnabled()
    {
        var plugin = _pluginCatalogService.FindPlugin(WirelessBatteryPluginService.PluginId);
        return plugin is { IsEnabled: true };
    }

    private void RefreshPluginsPage()
    {
        var batteryEnabled = IsWirelessBatteryPluginEnabled();
        if (NavWirelessBatteryItem is not null)
        {
            NavWirelessBatteryItem.Visibility = batteryEnabled ? Visibility.Visible : Visibility.Collapsed;
        }
        RefreshInstalledPluginsList();
        RefreshWirelessBatterySettingsPanel();
        if (!batteryEnabled && WirelessBatteryPage is { Visibility: Visibility.Visible })
        {
            NavigateToSection(SectionTag.Plugins);
        }
    }

    private void RefreshInstalledPluginsList()
    {
        if (InstalledPluginsPanel is null || PluginsEmptyCard is null)
        {
            return;
        }

        InstalledPluginsPanel.Children.Clear();
        var plugins = _pluginCatalogService.GetInstalledPlugins();
        PluginsEmptyCard.Visibility = plugins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var batterySnapshot = _wirelessBatteryPluginService.CurrentSnapshot;
        foreach (var plugin in plugins)
        {
            InstalledPluginsPanel.Children.Add(BuildInstalledPluginCard(plugin, batterySnapshot));
        }
    }

    private bool IsEditingWirelessBatterySettings()
    {
        if (WirelessBatterySettingsPanel is null)
        {
            return false;
        }

        // Saving an alias on mouse-down must not replace the checkbox before mouse-up.
        if (WirelessBatterySettingsPanel.IsMouseCaptureWithin) return true;
        if (Keyboard.FocusedElement is DependencyObject focused &&
            WirelessBatterySettingsPanel.IsAncestorOf(focused) &&
            focused is TextBox)
        {
            return true;
        }

        return _batteryIconPicker?.IsOpen == true || HasOpenComboBox(WirelessBatterySettingsPanel);
    }

    private static bool HasOpenComboBox(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ComboBox { IsDropDownOpen: true })
            {
                return true;
            }

            if (HasOpenComboBox(child))
            {
                return true;
            }
        }

        return false;
    }

    private void ResumeWirelessBatteryRefresh(object sender, RoutedEventArgs e)
    {
        if (!_wirelessBatteryRefreshPending) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isInitialized && _wirelessBatteryRefreshPending && WirelessBatteryPage.IsVisible)
                RefreshWirelessBatterySettingsPanel();
        });
    }

    private void RefreshWirelessBatterySettingsPanel()
    {
        if (WirelessBatterySettingsPanel is null)
        {
            return;
        }

        _wirelessBatteryRefreshPending = WirelessBatteryPage.IsVisible && IsEditingWirelessBatterySettings();
        if (_wirelessBatteryRefreshPending) return;

        var plugin = _pluginCatalogService.FindPlugin(WirelessBatteryPluginService.PluginId);
        if (plugin is null || !plugin.IsEnabled)
        {
            WirelessBatterySettingsPanel.Children.Clear();
            WirelessBatterySettingsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        WirelessBatterySettingsPanel.Visibility = Visibility.Visible;
        WirelessBatterySettingsPanel.Children.Clear();

        var settings = _wirelessBatteryPluginService.CurrentSettings;
        _wirelessBatterySettingsSyncing = true;
        try
        {
            AddWirelessDevicePreferences(settings);
            var pollingHeader = new TextBlock
            {
                Text = Loc.Get("Settings.Plugins.BatterySectionPollingTitle"),
                Style = TryFindResource("SettingsSectionTitleStyle") as Style
            };
            WirelessBatterySettingsPanel.Children.Add(pollingHeader);

            // Polling interval
            WirelessBatterySettingsPanel.Children.Add(BuildComboSettingCard(
                SymbolRegular.Timer24,
                Loc.Get("Settings.Plugins.BatteryPollIntervalTitle"),
                Loc.Get("Settings.Plugins.BatteryPollIntervalDesc"),
                [
                    (15, Loc.Get("Settings.Plugins.BatteryInterval15s")),
                    (30, Loc.Get("Settings.Plugins.BatteryInterval30s")),
                    (60, Loc.Get("Settings.Plugins.BatteryInterval1m")),
                    (300, Loc.Get("Settings.Plugins.BatteryInterval5m"))
                ],
                settings.PollIntervalSeconds,
                val => _wirelessBatteryPluginService.UpdateSettings(
                    _wirelessBatteryPluginService.CurrentSettings with { PollIntervalSeconds = val })));

            // Keep asleep devices
            WirelessBatterySettingsPanel.Children.Add(BuildComboSettingCard(
                SymbolRegular.Settings24,
                Loc.Get("Settings.Plugins.BatteryKeepAsleepTitle"),
                Loc.Get("Settings.Plugins.BatteryKeepAsleepDesc"),
                [
                    (0, Loc.Get("Settings.Plugins.BatteryKeepAsleep0h")),
                    (1, Loc.Get("Settings.Plugins.BatteryKeepAsleep1h")),
                    (6, Loc.Get("Settings.Plugins.BatteryKeepAsleep6h")),
                    (24, Loc.Get("Settings.Plugins.BatteryKeepAsleep24h")),
                    (48, Loc.Get("Settings.Plugins.BatteryKeepAsleep48h")),
                    (168, Loc.Get("Settings.Plugins.BatteryKeepAsleep7d"))
                ],
                settings.KeepAsleepHours,
                val => _wirelessBatteryPluginService.UpdateSettings(
                    _wirelessBatteryPluginService.CurrentSettings with { KeepAsleepHours = val })));

            WirelessBatterySettingsPanel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Settings.Plugins.BatterySectionAlertsTitle"),
                Style = TryFindResource("SettingsSectionTitleStyle") as Style
            });

            // Default low threshold
            WirelessBatterySettingsPanel.Children.Add(BuildComboSettingCard(
                SymbolRegular.BatteryCharge24,
                Loc.Get("Settings.Plugins.BatteryLowThresholdTitle"),
                Loc.Get("Settings.Plugins.BatteryLowThresholdDesc"),
                [
                    (50, "50%"),
                    (40, "40%"),
                    (30, "30%"),
                    (20, "20%"),
                    (15, "15%"),
                    (10, "10%"),
                    (5, "5%")
                ],
                settings.DefaultLowThreshold,
                val => _wirelessBatteryPluginService.UpdateSettings(
                    _wirelessBatteryPluginService.CurrentSettings with { DefaultLowThreshold = val })));

            // Low-battery Windows notification
            WirelessBatterySettingsPanel.Children.Add(BuildToggleSettingCard(
                SymbolRegular.Alert24,
                Loc.Get("Settings.Plugins.BatteryNotificationTitle"),
                Loc.Get("Settings.Plugins.BatteryNotificationDesc"),
                settings.LowBatteryNotification,
                enabled => _wirelessBatteryPluginService.UpdateSettings(
                    _wirelessBatteryPluginService.CurrentSettings with { LowBatteryNotification = enabled })));

            // Low-battery XInput controller vibration
            WirelessBatterySettingsPanel.Children.Add(BuildToggleSettingCard(
                SymbolRegular.Gauge24,
                Loc.Get("Settings.Plugins.BatteryVibrateTitle"),
                Loc.Get("Settings.Plugins.BatteryVibrateDesc"),
                settings.VibrateOnLowBattery,
                enabled => _wirelessBatteryPluginService.UpdateSettings(
                    _wirelessBatteryPluginService.CurrentSettings with { VibrateOnLowBattery = enabled })));

            // History + Clear all history
            WirelessBatterySettingsPanel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Settings.Plugins.BatterySectionHistoryTitle"),
                Style = TryFindResource("SettingsSectionTitleStyle") as Style
            });
            WirelessBatterySettingsPanel.Children.Add(BuildHistorySettingCard(settings));
        }
        finally
        {
            _wirelessBatterySettingsSyncing = false;
        }
    }

    private void AddWirelessDevicePreferences(WirelessBatteryPluginSettings settings)
    {
        WirelessBatterySettingsPanel.Children.Add(new TextBlock
        {
            Text = Loc.Get("Settings.Plugins.BatteryDevicesTitle"),
            Style = TryFindResource("SettingsSectionTitleStyle") as Style,
            Margin = new Thickness(0, 0, 0, 3)
        });
        WirelessBatterySettingsPanel.Children.Add(new TextBlock
        {
            Text = Loc.Get("Settings.Plugins.BatteryPaletteHelp"),
            Style = TryFindResource("SettingsRowDescriptionStyle") as Style,
            Margin = new Thickness(0, 0, 0, 10)
        });

        _coolerDescriptions.Clear();
        var live = _wirelessBatteryPluginService.CurrentSnapshot.Devices;
        var present = live.Where(device => device.Connected || device.Asleep).ToArray();
        var labels = PaletteBatteryDevice.Labels(present.Select(device => new PaletteBatteryDevice(
            device.Key, device.Name, device.ResolveCategory(), device.Via)));
        foreach (var device in present)
            WirelessBatterySettingsPanel.Children.Add(BuildWirelessDevicePreferenceCard(device.Key,
                labels[device.Key], device.Via, device.Kind, device, settings));

        if (present.Length == 0)
        {
            WirelessBatterySettingsPanel.Children.Add(new CardControl
            {
                Icon = new SymbolIcon(SymbolRegular.PlugDisconnected24),
                Header = new TextBlock
                {
                    Text = Loc.Get("Main.Plugin.WirelessBatteryNoDevice"),
                    Style = TryFindResource("SettingsRowDescriptionStyle") as Style
                }
            });
        }

        var offline = _wirelessBatteryPluginService.GetKnownDevices()
            .Where(device => !labels.ContainsKey(device.Key)).ToArray();
        if (offline.Length > 0)
        {
            var history = new StackPanel();
            foreach (var device in offline)
                history.Children.Add(BuildWirelessDevicePreferenceCard(device.Key, device.Name,
                    device.Via, device.Kind, null, settings));
            var expander = new System.Windows.Controls.Expander
            {
                Header = Loc.Get("Settings.Plugins.BatteryOfflineDevices", offline.Length),
                Style = TryFindResource("LayoutEditorExpanderStyle") as Style,
                Margin = new Thickness(0, 4, 0, 0),
                IsExpanded = _offlineDevicesExpanded,
                Content = history
            };
            expander.Expanded += (_, _) => _offlineDevicesExpanded = true;
            expander.Collapsed += (_, _) => _offlineDevicesExpanded = false;
            WirelessBatterySettingsPanel.Children.Add(expander);
        }

        AddIgnoredWirelessDevices();
    }

    private void AddIgnoredWirelessDevices()
    {
        var ignored = _wirelessBatteryPluginService.GetIgnoredDevices();

        var rows = new StackPanel();
        foreach (var device in ignored)
        {
            var row = new Border
            {
                Padding = new Thickness(10, 7, 8, 7),
                Margin = new Thickness(0, 0, 0, 4),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Child = new Grid()
            };
            SetDynamicResource(row, Border.BackgroundProperty, "MenuBackdropSurfaceBrush");
            SetDynamicResource(row, Border.BorderBrushProperty, "MenuBorderBrush");
            AutomationProperties.SetAutomationId(row, "BatteryIgnoredDeviceRow");
            var grid = (Grid)row.Child;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = device.Name,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Style = TryFindResource("SettingsRowTitleStyle") as Style
            });
            text.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", new[] { device.Via, device.IsCurrentlyPresent
                    ? Loc.Get("Main.Plugin.WirelessBatteryConnected")
                    : Loc.Get("Main.Plugin.WirelessBatteryOffline") }.Where(value => !string.IsNullOrWhiteSpace(value))),
                Style = TryFindResource("SettingsRowDescriptionStyle") as Style
            });
            grid.Children.Add(text);
            var restore = new Button
            {
                Content = Loc.Get("Settings.Plugins.BatteryRecoverIgnored"),
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(9, 4, 9, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Style = TryFindResource("SettingsActionButtonStyle") as Style
            };
            AutomationProperties.SetAutomationId(restore, "BatteryRestore");
            AutomationProperties.SetName(restore, $"{device.Name} · {restore.Content}");
            var permanentDelete = new Button
            {
                Content = Loc.Get("Settings.Plugins.BatteryDeletePermanently"),
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(9, 4, 9, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Style = TryFindResource("SettingsActionButtonStyle") as Style
            };
            AutomationProperties.SetAutomationId(permanentDelete, "BatteryDeletePermanently");
            AutomationProperties.SetName(permanentDelete, $"{device.Name} · {permanentDelete.Content}");
            permanentDelete.Click += async (_, _) => await ConfirmPermanentDeviceRemovalAsync(device, permanentDelete);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(restore);
            actions.Children.Add(permanentDelete);
            Grid.SetColumn(actions, 1);
            grid.Children.Add(actions);
            restore.Click += async (_, _) =>
            {
                restore.IsEnabled = false;
                try
                {
                    await _wirelessBatteryPluginService.RestoreDeviceAsync(device.Key);
                    RefreshWirelessBatterySettingsPanel();
                }
                catch (Exception exception)
                {
                    DiagnosticsLogService.Write("wireless-battery-restore-device", exception);
                }
                finally
                {
                    restore.IsEnabled = true;
                }
            };
            rows.Children.Add(row);
        }

        var expander = new System.Windows.Controls.Expander
        {
            Header = Loc.Get("Settings.Plugins.BatteryIgnoredDevices", ignored.Count),
            Style = TryFindResource("LayoutEditorExpanderStyle") as Style,
            Margin = new Thickness(0, 4, 0, 0),
            IsExpanded = _ignoredDevicesExpanded
        };
        AutomationProperties.SetAutomationId(expander, "BatteryIgnoredDevices");
        var recoveryPanel = new StackPanel();
        recoveryPanel.Children.Add(new TextBlock
        {
            Text = Loc.Get("Settings.Plugins.BatteryRecoverIgnoredHelp"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 2, 2, 6),
            Style = TryFindResource("SettingsRowDescriptionStyle") as Style
        });
        var rescan = new Button
        {
            Content = Loc.Get("Settings.Plugins.BatteryRescanIgnored"),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 0, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        AutomationProperties.SetAutomationId(rescan, "BatteryRescanIgnoredDevices");
        rescan.Click += async (_, _) =>
        {
            rescan.IsEnabled = false;
            try
            {
                await _wirelessBatteryPluginService.RequestRefreshAsync(rescan: true);
                SetPluginStatus(Loc.Get("Settings.Plugins.BatteryRescanRequested"));
            }
            catch (Exception exception)
            {
                DiagnosticsLogService.Write("wireless-battery-rescan", exception);
            }
            finally
            {
                rescan.IsEnabled = true;
            }
        };
        recoveryPanel.Children.Add(rescan);
        recoveryPanel.Children.Add(rows);
        expander.Content = recoveryPanel;
        expander.Expanded += (_, _) => _ignoredDevicesExpanded = true;
        expander.Collapsed += (_, _) => _ignoredDevicesExpanded = false;
        WirelessBatterySettingsPanel.Children.Add(expander);
    }

    internal Task ConfirmPermanentDeviceRemovalAsync(KnownWirelessDeviceItem device, Button button) =>
        ConfirmPermanentDeviceRemovalAsync(device, button, () => ConfirmPermanentDeviceRemovalAsync(device));

    internal async Task ConfirmPermanentDeviceRemovalAsync(
        KnownWirelessDeviceItem device,
        Button button,
        Func<Task<bool>> confirmRemoval)
    {
        button.IsEnabled = false;
        try
        {
            var confirm = await confirmRemoval();
            if (!confirm) return;

            var removedWidgets = 0;
            var clearedExclusions = 0;
            await _wirelessBatteryPluginService.RemoveDevicePermanentlyAsync(device.Key, async () => await Dispatcher.InvokeAsync(() =>
            {
                var current = _coordinator.Current.Layout;
                var savedResult = LayoutSettingsService.RemoveDeviceBindingsFromActiveAndBackup(device.Key, current);
                if (!Equals(current, savedResult.ActiveLayout))
                    _coordinator.ApplyLayoutWithoutSaving(savedResult.ActiveLayout);
                removedWidgets = savedResult.RemovedWidgetCount;
                clearedExclusions = savedResult.ClearedCarouselExclusionCount;
                removedWidgets += LayoutPreviewConfigurationService.RemoveDeviceBindings(device.Key);
            }, System.Windows.Threading.DispatcherPriority.Send));
            ReloadLayoutPreviewConfigurations();
            _layoutEditorViewModel?.Dispose();
            _layoutEditorViewModel = null;
            _layoutEditorSession = null;
            _layoutEditorSelection = null;
            SyncLayoutEditor();
            RefreshWirelessBatterySettingsPanel();
            SetPluginStatus(Loc.Get("Settings.Plugins.BatteryDeletePermanentlyDone", device.Name,
                removedWidgets, clearedExclusions));
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("wireless-battery-permanent-removal-failed", exception, device.Key);
            System.Windows.MessageBox.Show(Loc.Get("Settings.Plugins.BatteryDeletePermanentlyFailed", device.Name, exception.Message),
                Loc.Get("Settings.Plugins.BatteryDeletePermanentlyTitle"), System.Windows.MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    internal async Task<bool> ConfirmPermanentDeviceRemovalAsync(KnownWirelessDeviceItem device)
    {
        var message = Loc.Get("Settings.Plugins.BatteryDeletePermanentlyConfirm", device.Name);
        return await Dispatcher.InvokeAsync(() => System.Windows.MessageBox.Show(this, message,
                Loc.Get("Settings.Plugins.BatteryDeletePermanentlyTitle"), System.Windows.MessageBoxButton.YesNo,
                MessageBoxImage.Warning, System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes,
            System.Windows.Threading.DispatcherPriority.Send);
    }

    private CardControl BuildComboSettingCard(
        SymbolRegular symbol,
        string title,
        string description,
        IReadOnlyList<(int Value, string Label)> options,
        int currentValue,
        Action<int> onChanged)
    {
        var card = new CardControl
        {
            Margin = new Thickness(0, 0, 0, 3),
            Icon = new SymbolIcon(symbol)
        };
        var header = new StackPanel();
        header.Children.Add(new TextBlock
        {
            Text = title,
            Style = TryFindResource("SettingsRowTitleStyle") as Style
        });
        header.Children.Add(new TextBlock
        {
            Text = description,
            MaxWidth = 520,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = TryFindResource("SettingsRowDescriptionStyle") as Style
        });
        card.Header = header;

        var combo = new ComboBox
        {
            Width = 180,
            MinHeight = 32,
            VerticalAlignment = VerticalAlignment.Center
        };
        ComboBoxItem? selectedItem = null;
        foreach (var (value, label) in options)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            combo.Items.Add(item);
            if (value == currentValue)
            {
                selectedItem = item;
            }
        }
        combo.SelectedItem = selectedItem ?? combo.Items.OfType<ComboBoxItem>().FirstOrDefault();
        combo.SelectionChanged += (_, _) =>
        {
            if (_wirelessBatterySettingsSyncing || combo.SelectedItem is not ComboBoxItem { Tag: int chosen })
            {
                return;
            }

            onChanged(chosen);
        };
        card.Content = combo;
        return card;
    }

    private CardControl BuildToggleSettingCard(
        SymbolRegular symbol,
        string title,
        string description,
        bool isChecked,
        Action<bool> onChanged)
    {
        var card = new CardControl
        {
            Margin = new Thickness(0, 0, 0, 3),
            Icon = new SymbolIcon(symbol)
        };
        var header = new StackPanel();
        header.Children.Add(new TextBlock
        {
            Text = title,
            Style = TryFindResource("SettingsRowTitleStyle") as Style
        });
        header.Children.Add(new TextBlock
        {
            Text = description,
            MaxWidth = 520,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = TryFindResource("SettingsRowDescriptionStyle") as Style
        });
        card.Header = header;

        var toggle = new CheckBox
        {
            IsChecked = isChecked,
            VerticalAlignment = VerticalAlignment.Center,
            Style = TryFindResource("SettingsCardToggleStyle") as Style
        };
        toggle.Checked += (_, _) =>
        {
            if (!_wirelessBatterySettingsSyncing)
            {
                onChanged(true);
            }
        };
        toggle.Unchecked += (_, _) =>
        {
            if (!_wirelessBatterySettingsSyncing)
            {
                onChanged(false);
            }
        };
        card.Content = toggle;
        return card;
    }

    private CardControl BuildHistorySettingCard(WirelessBatteryPluginSettings settings)
    {
        var card = new CardControl
        {
            Margin = new Thickness(0, 0, 0, 3),
            Icon = new SymbolIcon(SymbolRegular.History24)
        };
        var header = new StackPanel();
        header.Children.Add(new TextBlock
        {
            Text = Loc.Get("Settings.Plugins.BatteryHistoryTitle"),
            Style = TryFindResource("SettingsRowTitleStyle") as Style
        });
        header.Children.Add(new TextBlock
        {
            Text = Loc.Get("Settings.Plugins.BatteryHistoryDesc"),
            MaxWidth = 480,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = TryFindResource("SettingsRowDescriptionStyle") as Style
        });
        card.Header = header;

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var toggle = new CheckBox
        {
            IsChecked = settings.EnableHistoryAndForecast,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Style = TryFindResource("SettingsCardToggleStyle") as Style
        };
        toggle.Checked += (_, _) =>
        {
            if (!_wirelessBatterySettingsSyncing)
            {
                _wirelessBatteryPluginService.UpdateSettings(
                    _wirelessBatteryPluginService.CurrentSettings with { EnableHistoryAndForecast = true });
            }
        };
        toggle.Unchecked += (_, _) =>
        {
            if (!_wirelessBatterySettingsSyncing)
            {
                _wirelessBatteryPluginService.UpdateSettings(
                    _wirelessBatteryPluginService.CurrentSettings with { EnableHistoryAndForecast = false });
            }
        };
        actions.Children.Add(toggle);

        var clearButton = new Button
        {
            Content = Loc.Get("Settings.Plugins.BatteryClearAllHistory"),
            Margin = new Thickness(0),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        clearButton.Click += async (_, _) =>
        {
            clearButton.IsEnabled = false;
            try
            {
                await _wirelessBatteryPluginService.ClearHistoryAsync();
                SetPluginStatus(Loc.Get("Settings.Plugins.BatteryHistoryCleared"));
            }
            finally
            {
                clearButton.IsEnabled = true;
            }
        };
        actions.Children.Add(clearButton);
        card.Content = actions;
        return card;
    }

    private static string FormatDeviceSummary(string via, WirelessDeviceBatteryInfo? live)
    {
        var state = live switch
        {
            { IsCooler: true } => CoolerCard.ModeText(live.Cooler),
            { Charging: true } => Loc.Get("Main.Plugin.WirelessBatteryCharging"),
            { Asleep: true } => Loc.Get("Main.Plugin.WirelessBatteryAsleep"),
            { Connected: true } => Loc.Get("Main.Plugin.WirelessBatteryConnected"),
            _ => Loc.Get("Main.Plugin.WirelessBatteryOffline")
        };
        return string.Join(" · ", new[] { via, WirelessBatteryLevelText.Format(live), state }.Where(t => !string.IsNullOrWhiteSpace(t)));
    }

    private Border BuildWirelessDevicePreferenceCard(
        string deviceKey,
        string originalName,
        string via,
        string kind,
        WirelessDeviceBatteryInfo? live,
        WirelessBatteryPluginSettings settings)
    {
        var pref = settings.GetDevicePreferences(deviceKey);
        var card = new Border
        {
            Margin = new Thickness(0, 0, 0, 4),
            Padding = new Thickness(8, 1, 7, 1),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1)
        };
        SetDynamicResource(card, Border.BackgroundProperty, "MenuBackdropSurfaceBrush");
        SetDynamicResource(card, Border.BorderBrushProperty, "MenuBorderBrush");
        AutomationProperties.SetAutomationId(card, "BatteryDeviceRow");

        var rowGrid = new Grid();
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconKind = settings.ResolveIconKind(deviceKey, kind);
        var icon = new WirelessDeviceIcon
        {
            Width = 20,
            Height = 20,
            FontFamily = TryFindResource("AppIconFontFamily") as FontFamily,
            FontSize = 16,
            IsEarbuds = iconKind == "earbuds",
            Glyph = WirelessBatteryViewModel.ResolveGlyphForKind(iconKind)
        };
        SetDynamicResource(icon, WirelessDeviceIcon.ForegroundProperty, "MenuPrimaryTextBrush");
        var changeIcon = new Button
        {
            Content = icon,
            Width = 32,
            Height = 32,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(4),
            ToolTip = Loc.Get("Settings.Layout.BatteryChangeIcon"),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        AutomationProperties.SetAutomationId(changeIcon, "BatteryManagedDeviceIcon");
        System.Windows.Automation.AutomationProperties.SetName(changeIcon, $"{originalName} · {changeIcon.ToolTip}");
        changeIcon.Click += (_, _) => OpenBatteryIconPicker(changeIcon, deviceKey);
        rowGrid.Children.Add(changeIcon);

        var details = new StackPanel();
        Grid.SetColumn(details, 1);

        var displayName = string.IsNullOrWhiteSpace(pref.CustomName) ? originalName : pref.CustomName;
        details.Children.Add(new TextBlock
        {
            Text = displayName,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = TryFindResource("SettingsRowTitleStyle") as Style
        });

        var isCooler = string.Equals(kind, "cooler", StringComparison.OrdinalIgnoreCase);
        var summary = new TextBlock
        {
            Text = FormatDeviceSummary(via, live),
            Margin = new Thickness(0, 0, 0, 2),
            Style = TryFindResource("SettingsRowDescriptionStyle") as Style
        };
        if (isCooler) _coolerDescriptions[deviceKey] = (summary, live is not null);
        details.Children.Add(summary);

        var renameInput = new Wpf.Ui.Controls.TextBox
        {
            Width = 156,
            PlaceholderText = Loc.Get("Settings.Plugins.BatteryRenameHint"),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinHeight = 27,
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Text = pref.CustomName ?? string.Empty,
            ToolTip = Loc.Get("Settings.Plugins.BatteryDeviceCustomNameHint"),
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetAutomationId(renameInput, "BatteryRenameInput");
        var renameButton = new Button
        {
            Content = Loc.Get("Settings.Plugins.BatteryRename"),
            Padding = new Thickness(7, 3, 7, 3),
            MinHeight = 27,
            Margin = new Thickness(0, 0, 7, 0),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        AutomationProperties.SetAutomationId(renameButton, "BatteryRename");
        AutomationProperties.SetName(renameButton, $"{originalName} · {renameButton.Content}");
        var isRenaming = false;
        void FinishRename(bool save)
        {
            if (!isRenaming) return;
            isRenaming = false;
            if (save && !_wirelessBatterySettingsSyncing)
            {
                var trimmed = string.IsNullOrWhiteSpace(renameInput.Text) ? null : renameInput.Text.Trim();
                var current = _wirelessBatteryPluginService.CurrentSettings.GetDevicePreferences(deviceKey).CustomName;
                if (!string.Equals(trimmed, current, StringComparison.Ordinal))
                    _wirelessBatteryPluginService.UpdateDevicePreferences(deviceKey, p => p with { CustomName = trimmed });
            }
            renameInput.Visibility = Visibility.Collapsed;
            renameButton.Visibility = Visibility.Visible;
        }
        renameButton.Click += (_, _) =>
        {
            isRenaming = true;
            renameButton.Visibility = Visibility.Collapsed;
            renameInput.Text = _wirelessBatteryPluginService.CurrentSettings.GetDevicePreferences(deviceKey).CustomName ?? string.Empty;
            renameInput.Visibility = Visibility.Visible;
            renameInput.Focus();
            renameInput.SelectAll();
        };
        renameInput.LostKeyboardFocus += (_, _) => FinishRename(save: true);
        renameInput.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                FinishRename(save: true);
                Keyboard.ClearFocus();
            }
            else if (args.Key == Key.Escape)
            {
                FinishRename(save: false);
                Keyboard.ClearFocus();
            }
        };
        var deviceOptions = new WrapPanel();
        deviceOptions.Children.Add(renameButton);
        deviceOptions.Children.Add(renameInput);
        var showInPalette = new CheckBox
        {
            Style = TryFindResource("SettingsOptionCheckBoxStyle") as Style,
            Content = Loc.Get("Settings.Plugins.BatteryAddToPalette"),
            Margin = new Thickness(0),
            MinHeight = 27,
            IsChecked = pref.ShowInPalette
        };
        System.Windows.Automation.AutomationProperties.SetName(showInPalette, $"{originalName} · {showInPalette.Content}");
        void SavePaletteChoice(object sender, RoutedEventArgs e)
        {
            if (_wirelessBatterySettingsSyncing) return;
            _wirelessBatteryPluginService.UpdateDevicePreferences(deviceKey,
                current => current with { ShowInPalette = showInPalette.IsChecked == true });
        }
        showInPalette.Checked += SavePaletteChoice;
        showInPalette.Unchecked += SavePaletteChoice;
        deviceOptions.Children.Add(showInPalette);
        details.Children.Add(deviceOptions);


        var controls = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var clearDeviceHistoryBtn = new Button
        {
            Content = Loc.Get("Settings.Plugins.BatteryClearDeviceHistory"),
            Margin = new Thickness(0, 0, 5, 0),
            Padding = new Thickness(7, 3, 7, 3),
            MinHeight = 27,
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        clearDeviceHistoryBtn.Click += async (_, _) =>
        {
            clearDeviceHistoryBtn.IsEnabled = false;
            try
            {
                await _wirelessBatteryPluginService.ClearHistoryAsync(deviceKey);
                SetPluginStatus(Loc.Get("Settings.Plugins.BatteryDeviceHistoryCleared", settings.GetDevicePreferences(deviceKey).CustomName ?? originalName));
            }
            finally
            {
                clearDeviceHistoryBtn.IsEnabled = true;
            }
        };
        if (!isCooler) controls.Children.Add(clearDeviceHistoryBtn);

        var forgetBtn = new Button
        {
            Content = Loc.Get("Settings.Plugins.BatteryIgnoreDevice"),
            Margin = new Thickness(0),
            Padding = new Thickness(7, 3, 7, 3),
            MinHeight = 27,
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        AutomationProperties.SetAutomationId(forgetBtn, "BatteryIgnore");
        forgetBtn.Click += async (_, _) =>
        {
            forgetBtn.IsEnabled = false;
            try
            {
                await _wirelessBatteryPluginService.ForgetDeviceAsync(deviceKey);
                RefreshWirelessBatterySettingsPanel();
            }
            catch (Exception exception)
            {
                DiagnosticsLogService.Write("wireless-battery-forget-device", exception);
            }
        };
        controls.Children.Add(forgetBtn);
        if (pref.HiddenInList)
        {
            var restore = new Button
            {
                Content = Loc.Get("Settings.Plugins.BatteryRestoreDevice"),
                Style = TryFindResource("SettingsActionButtonStyle") as Style,
                Padding = new Thickness(7, 3, 7, 3),
                MinHeight = 27,
                Margin = new Thickness(0, 0, 5, 0)
            };
            restore.Click += (_, _) => _wirelessBatteryPluginService.UpdateDevicePreferences(
                deviceKey, current => current with { HiddenInList = false });
            controls.Children.Insert(0, restore);
        }
        rowGrid.Children.Add(details);
        Grid.SetColumn(controls, 2);
        rowGrid.Children.Add(controls);
        card.Child = rowGrid;
        return card;
    }

    private CardControl BuildInstalledPluginCard(
        InstalledPluginInfo plugin,
        WirelessDeviceBatterySnapshot batterySnapshot)
    {
        var card = new CardControl
        {
            Margin = new Thickness(0, 0, 0, 4),
            Icon = new SymbolIcon(SymbolRegular.PlugConnected24)
        };

        var header = new StackPanel();
        var titleLine = string.IsNullOrWhiteSpace(plugin.Manifest.Version)
            ? plugin.EffectiveTitle
            : $"{plugin.EffectiveTitle}  v{plugin.Manifest.Version}";
        header.Children.Add(new TextBlock
        {
            Text = titleLine,
            Style = TryFindResource("SettingsRowTitleStyle") as Style
        });

        if (!string.IsNullOrWhiteSpace(plugin.Manifest.Description))
        {
            header.Children.Add(new TextBlock
            {
                Text = plugin.Manifest.Description,
                MaxWidth = 460,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Left,
                Style = TryFindResource("SettingsRowDescriptionStyle") as Style
            });
        }

        if (Uri.TryCreate(plugin.Manifest.SourceUrl, UriKind.Absolute, out var sourceUri) &&
            string.Equals(sourceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            var sourceText = new TextBlock
            {
                Margin = new Thickness(0, 4, 0, 0),
                MaxWidth = 460,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Left,
                Style = TryFindResource("SettingsRowDescriptionStyle") as Style
            };
            var sourceLink = new Hyperlink
            {
                NavigateUri = sourceUri
            };
            sourceLink.Inlines.Add(new Run($"{Loc.Get("Settings.Plugins.SourceRepository")} {sourceUri.AbsoluteUri}"));
            sourceLink.RequestNavigate += PluginSourceLink_OnRequestNavigate;
            sourceText.Inlines.Add(sourceLink);
            header.Children.Add(sourceText);
        }

        var metaParts = new List<string> { $"ID: {plugin.Manifest.Id}" };
        if (!string.IsNullOrWhiteSpace(plugin.Manifest.License))
        {
            metaParts.Add(plugin.Manifest.License!);
        }
        if (string.Equals(plugin.Manifest.Id, WirelessBatteryPluginService.PluginId, StringComparison.OrdinalIgnoreCase))
        {
            if (!plugin.IsEnabled)
            {
                metaParts.Add(Loc.Get("Settings.Plugins.StateDisabled"));
            }
            else if (batterySnapshot.IsRunning)
            {
                metaParts.Add(Loc.Get("Settings.Plugins.StateRunningDevices", batterySnapshot.Devices.Count));
            }
            else if (!string.IsNullOrWhiteSpace(batterySnapshot.LastError))
            {
                metaParts.Add(batterySnapshot.LastError!);
            }
            else
            {
                metaParts.Add(Loc.Get("Settings.Plugins.StateEnabled"));
            }
        }
        else
        {
            metaParts.Add(plugin.IsEnabled
                ? Loc.Get("Settings.Plugins.StateEnabled")
                : Loc.Get("Settings.Plugins.StateDisabled"));
        }

        header.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", metaParts),
            Margin = new Thickness(0, 4, 0, 0),
            MaxWidth = 460,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = TryFindResource("SettingsRowDescriptionStyle") as Style
        });

        card.Header = header;

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        var toggle = new CheckBox
        {
            IsChecked = plugin.IsEnabled,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Style = TryFindResource("SettingsCardToggleStyle") as Style
        };
        toggle.Checked += (_, _) => _pluginCatalogService.SetPluginEnabled(plugin.Manifest.Id, true);
        toggle.Unchecked += (_, _) => _pluginCatalogService.SetPluginEnabled(plugin.Manifest.Id, false);
        actions.Children.Add(toggle);

        var uninstallButton = new Button
        {
            Content = Loc.Get("Settings.Plugins.Uninstall"),
            Margin = new Thickness(0),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        uninstallButton.Click += async (_, _) =>
        {
            uninstallButton.IsEnabled = false;
            try
            {
                var removed = await _pluginCatalogService.UninstallPluginAsync(plugin.Manifest.Id);
                SetPluginStatus(removed
                    ? Loc.Get("Settings.Plugins.UninstallSuccess", plugin.EffectiveTitle)
                    : Loc.Get("Settings.Plugins.UninstallFailed"));
            }
            catch (Exception exception)
            {
                DiagnosticsLogService.Write("plugin-uninstall-ui", exception);
                SetPluginStatus(exception.Message);
            }
        };
        actions.Children.Add(uninstallButton);
        card.Content = actions;
        return card;
    }

    private void PluginSourceLink_OnRequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        if (e.Uri is null ||
            !string.Equals(e.Uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("plugin-source-open", exception, e.Uri.AbsoluteUri);
            SetPluginStatus(exception.Message);
        }
    }

    private async void ImportPluginZip_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.Get("Settings.Plugins.ImportZipDialogTitle"),
            Filter = "Plugin Package (*.zip)|*.zip|All Files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        await ImportPluginCoreAsync(() => _pluginCatalogService.ImportFromZipAsync(dialog.FileName));
    }

    private async void ImportPluginFolder_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Get("Settings.Plugins.ImportFolderDialogTitle")
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        await ImportPluginCoreAsync(() => _pluginCatalogService.ImportFromDirectoryAsync(dialog.FolderName));
    }

    private async Task ImportPluginCoreAsync(Func<Task<InstalledPluginInfo>> importer)
    {
        ImportPluginZipButton.IsEnabled = false;
        ImportPluginFolderButton.IsEnabled = false;
        try
        {
            var installed = await importer();
            SetPluginStatus(Loc.Get("Settings.Plugins.ImportSuccess", installed.EffectiveTitle, installed.Manifest.Version));
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("plugin-import-ui", exception);
            SetPluginStatus(Loc.Get("Settings.Plugins.ImportFailed", exception.Message));
        }
        finally
        {
            ImportPluginZipButton.IsEnabled = true;
            ImportPluginFolderButton.IsEnabled = true;
        }
    }

    private void OpenPluginsFolder_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_pluginCatalogService.PluginsDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", _pluginCatalogService.PluginsDirectory)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("plugin-open-folder-failed", exception);
            SetPluginStatus(exception.Message);
        }
    }

    private void SetPluginStatus(string message)
    {
        if (PluginStatusText is null)
        {
            return;
        }

        PluginStatusText.Text = message;
        PluginStatusText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }
}
