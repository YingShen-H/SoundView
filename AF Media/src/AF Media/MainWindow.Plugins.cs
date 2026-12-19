using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Components.Plugins;
using AFMedia.Components.Wpf.Controls;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.Controls;
using AFMedia.Layout.Editing;
using AFMedia.Layout.Models;
using AFMedia.Models;
using AFMedia.Services;
using Loc = AFMedia.Services.Localization;

namespace AFMedia;

public partial class MainWindow
{
    private readonly Dictionary<string, string> _wirelessBatterySelections = new(StringComparer.Ordinal);
    private WirelessDeviceBatterySnapshot _lastWirelessBatterySnapshot = WirelessDeviceBatterySnapshot.Empty;
    private DispatcherTimer? _wirelessBatteryHoverOpenTimer;
    private DispatcherTimer? _wirelessBatteryHoverCloseTimer;
    private FrameworkElement? _pendingWirelessBatteryHoverTarget;
    private WirelessBatteryViewModel? _wirelessBatteryHoverOwner;
    private bool WirelessBatteryOpenedByHover => _wirelessBatteryHoverOwner is not null;
    private ContextMenu? _wirelessBatteryQuickMenu;

    private void InitializePlugins()
    {
        _wirelessBatteryPluginService.SnapshotChanged += WirelessBatteryPluginService_OnSnapshotChanged;
        _wirelessBatteryPluginService.SettingsChanged += WirelessBatteryPluginService_OnSettingsChanged;
        _wirelessBatteryPluginService.LowBatteryAlertTriggered += WirelessBatteryPluginService_OnLowBatteryAlertTriggered;
        _wirelessBatteryPluginService.EnsureStarted();
        _lastWirelessBatterySnapshot = _wirelessBatteryPluginService.CurrentSnapshot;
        ApplyWirelessBatterySettings(_wirelessBatteryPluginService.CurrentSettings);
        ApplyWirelessBatterySnapshot(_lastWirelessBatterySnapshot);
    }

    private void DisposePlugins()
    {
        _wirelessBatteryHoverOpenTimer?.Stop();
        _wirelessBatteryHoverCloseTimer?.Stop();
        if (_wirelessBatteryQuickMenu is not null)
        {
            _wirelessBatteryQuickMenu.IsOpen = false;
            _wirelessBatteryQuickMenu = null;
        }
        _wirelessBatteryPluginService.SnapshotChanged -= WirelessBatteryPluginService_OnSnapshotChanged;
        _wirelessBatteryPluginService.SettingsChanged -= WirelessBatteryPluginService_OnSettingsChanged;
        _wirelessBatteryPluginService.LowBatteryAlertTriggered -= WirelessBatteryPluginService_OnLowBatteryAlertTriggered;
        if (_ownsWirelessBatteryPluginService)
        {
            _wirelessBatteryPluginService.Dispose();
        }
    }

    private void WirelessBatteryPluginService_OnSnapshotChanged(
        object? sender,
        WirelessDeviceBatterySnapshot snapshot)
    {
        if (_isClosed)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed)
            {
                return;
            }

            _lastWirelessBatterySnapshot = _wirelessBatteryPluginService.CurrentSnapshot;
            ApplyWirelessBatterySnapshot(_lastWirelessBatterySnapshot, snapshot.CoolerUpdate);
        });
    }

    private void WirelessBatteryPluginService_OnSettingsChanged(
        object? sender,
        WirelessBatteryPluginSettings settings)
    {
        if (_isClosed)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed)
            {
                return;
            }

            ApplyWirelessBatterySettings(_wirelessBatteryPluginService.CurrentSettings);
            if (WirelessBatteryPopup.IsOpen)
            {
                RefreshWirelessBatteryPopupItems(_lastWirelessBatterySnapshot);
            }
        });
    }

    private void WirelessBatteryPluginService_OnLowBatteryAlertTriggered(
        object? sender,
        WirelessBatteryLowAlertEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed || _wirelessBatteryPluginService.CurrentSettings.IsIgnored(e.Device.Key))
            {
                return;
            }

            var percent = e.Device.Percent ?? e.ThresholdPercent;
            var title = Loc.Get("Main.Plugin.WirelessBatteryLowAlertTitle", e.EffectiveName);
            var body = Loc.Get("Main.Plugin.WirelessBatteryLowAlertBody", e.EffectiveName, percent);
            if (_trayIconService is not null)
            {
                _trayIconService.ShowNotification(title, body, isWarning: true);
            }
            else
            {
                TrayIconService.ShowTransientNotification(Dispatcher, title, body, isWarning: true);
            }
        });
    }

    private void ApplyWirelessBatterySettings(WirelessBatteryPluginSettings settings)
    {
        _componentSurface?.SetWirelessBatterySettings(settings);
        foreach (var edge in _edgeSurfaces)
        {
            edge.Surface.SetWirelessBatterySettings(settings);
        }
    }

    private void ApplyWirelessBatterySnapshot(WirelessDeviceBatterySnapshot snapshot, bool telemetryOnly = false)
    {
        _componentSurface?.SetWirelessBatterySnapshot(snapshot);
        foreach (var edge in _edgeSurfaces)
        {
            edge.Surface.SetWirelessBatterySnapshot(snapshot);
        }

        if (WirelessBatteryPopup.IsOpen)
        {
            RefreshWirelessBatteryPopupItems(snapshot, telemetryOnly);
        }
    }

    private void ComponentSurface_OnWirelessBatterySelectionChanged(WirelessBatteryViewModel battery)
    {
        if (WirelessBatteryPopup.IsOpen && ReferenceEquals(_wirelessBatteryHoverOwner, battery))
        {
            RefreshWirelessBatteryPopupItems(_lastWirelessBatterySnapshot);
            WirelessBatteryScrollViewer.ScrollToTop();
        }
    }

    private void ComponentSurface_OnWirelessBatteryRequested(
        object? sender,
        LayoutWirelessBatteryEventArgs e)
    {
        _wirelessBatteryHoverOpenTimer?.Stop();
        _wirelessBatteryHoverCloseTimer?.Stop();
        if (_wirelessBatteryQuickMenu is not null)
        {
            _wirelessBatteryQuickMenu.IsOpen = false;
        }
        if (WirelessBatteryPopup.IsOpen && !WirelessBatteryOpenedByHover &&
            ReferenceEquals(WirelessBatteryPopup.PlacementTarget, e.PlacementTarget))
        {
            WirelessBatteryPopup.IsOpen = false;
            return;
        }

        // A click promotes an existing hover preview to the full list without reopening its HWND.
        OpenWirelessBatteryPopup(e.PlacementTarget, fromHover: false);
    }

    private void ComponentSurface_OnWirelessBatteryHoverChanged(
        object? sender,
        LayoutWirelessBatteryHoverEventArgs e)
    {
        if (!e.IsHovered)
        {
            if (ReferenceEquals(_pendingWirelessBatteryHoverTarget, e.PlacementTarget))
            {
                _wirelessBatteryHoverOpenTimer?.Stop();
                _pendingWirelessBatteryHoverTarget = null;
            }
            if (WirelessBatteryOpenedByHover && ReferenceEquals(WirelessBatteryPopup.PlacementTarget, e.PlacementTarget))
            {
                ScheduleWirelessBatteryHoverClose();
            }
            return;
        }

        if (_isMenuOpen || !_wirelessBatteryPluginService.CurrentSettings.OpenCardOnHover ||
            (WirelessBatteryPopup.IsOpen && !WirelessBatteryOpenedByHover))
        {
            return;
        }

        _wirelessBatteryHoverCloseTimer?.Stop();
        if (WirelessBatteryPopup.IsOpen)
        {
            if (!ReferenceEquals(WirelessBatteryPopup.PlacementTarget, e.PlacementTarget))
            {
                OpenWirelessBatteryPopup(e.PlacementTarget, fromHover: true);
            }
            return;
        }

        _pendingWirelessBatteryHoverTarget = e.PlacementTarget;
        _wirelessBatteryHoverOpenTimer ??= CreateTimer(
            TimeSpan.FromMilliseconds(180),
            OnWirelessBatteryHoverOpenTick);
        _wirelessBatteryHoverOpenTimer.Stop();
        _wirelessBatteryHoverOpenTimer.Start();
    }

    private void WirelessBatteryPopupRoot_OnMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _wirelessBatteryHoverCloseTimer?.Stop();
    }

    private void WirelessBatteryPopupRoot_OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (WirelessBatteryOpenedByHover && _audioPopupCoordinator.IsWirelessBatteryOpen &&
            !HasOpenWirelessBatteryComboBox())
        {
            ScheduleWirelessBatteryHoverClose();
        }
    }

    private void OpenWirelessBatteryPopup(FrameworkElement? placementTarget, bool fromHover)
    {
        CancelCardGesture();
        // The pointer can leave the button to interact with this popup. Keep only
        // the originating carousel paused until the card closes or becomes the full list.
        if (_wirelessBatteryHoverOwner is not null) _wirelessBatteryHoverOwner.IsHoverCardOpen = false;
        _wirelessBatteryHoverOwner = fromHover ? placementTarget?.DataContext as WirelessBatteryViewModel : null;
        if (_wirelessBatteryHoverOwner is not null) _wirelessBatteryHoverOwner.IsHoverCardOpen = true;
        _pendingWirelessBatteryHoverTarget = null;
        _audioPopupCoordinator.CloseOutputDevicePopups();
        _audioPopupCoordinator.CloseInputDevicePopups();
        _audioPopupCoordinator.CloseVolumePopups();
        if (placementTarget is not null)
        {
            _audioPopupCoordinator.SetWirelessBatteryPlacementTarget(placementTarget);
        }

        WirelessBatteryDeviceList.ItemTemplate = (DataTemplate)WirelessBatteryDeviceList.FindResource(
            WirelessBatteryOpenedByHover ? "BatteryHoverTemplate" : "BatteryOverviewTemplate");
        WirelessBatteryPopupRoot.Padding = WirelessBatteryOpenedByHover ? new Thickness(6) : new Thickness(6, 6, 6, 2);
        WirelessBatteryHeader.Padding = WirelessBatteryOpenedByHover ? new Thickness(10, 8, 10, 8) : new Thickness(10, 7, 10, 7);
        WirelessBatteryPopupRoot.SetResourceReference(Border.BackgroundProperty,
            WirelessBatteryOpenedByHover ? "ContextMenuBackgroundBrush" : "BatteryPanelBrush");
        WirelessBatteryHeader.SetResourceReference(Border.BackgroundProperty,
            WirelessBatteryOpenedByHover ? "ContextMenuHeaderBrush" : "BatteryCardBrush");
        RefreshWirelessBatteryPopupItems(_lastWirelessBatterySnapshot);
        WirelessBatteryScrollViewer.ScrollToTop();
        WirelessBatteryScrollViewer.ScrollToLeftEnd();
        WirelessBatteryPopup.IsOpen = true;
        _ = _wirelessBatteryPluginService.RequestRefreshAsync();
    }

    private DispatcherTimer CreateTimer(TimeSpan interval, EventHandler tick)
    {
        var timer = new DispatcherTimer(interval, DispatcherPriority.Background, tick, Dispatcher);
        timer.Stop();
        return timer;
    }

    private void OnWirelessBatteryHoverOpenTick(object? sender, EventArgs e)
    {
        _wirelessBatteryHoverOpenTimer?.Stop();
        if (_isClosed ||
            _isMenuOpen ||
            !_wirelessBatteryPluginService.CurrentSettings.OpenCardOnHover ||
            _pendingWirelessBatteryHoverTarget is not { IsMouseOver: true })
        {
            return;
        }

        OpenWirelessBatteryPopup(_pendingWirelessBatteryHoverTarget, fromHover: true);
    }

    private void ComponentSurface_OnWirelessBatteryContextMenuRequested(
        object? sender,
        LayoutWirelessBatteryContextMenuEventArgs e)
    {
        _wirelessBatteryHoverOpenTimer?.Stop();
        _wirelessBatteryHoverCloseTimer?.Stop();
        _pendingWirelessBatteryHoverTarget = null;
        PlayerMenu.IsOpen = false;
        _audioPopupCoordinator.CloseAll();
        PrepareContextMenuWindow();

        if (_wirelessBatteryQuickMenu is not null)
        {
            _wirelessBatteryQuickMenu.IsOpen = false;
        }

        var menu = BuildWirelessBatteryQuickMenu(e.WidgetInstanceId, e.PlacementTarget);
        _wirelessBatteryQuickMenu = menu;
        menu.Placement = PlacementMode.MousePoint;
        menu.PlacementTarget = e.PlacementTarget ?? this;
        menu.IsOpen = true;
    }

    private ContextMenu BuildWirelessBatteryQuickMenu(
        string widgetInstanceId,
        FrameworkElement? placementTarget)
    {
        var menu = new ContextMenu
        {
            MinWidth = 248,
            MaxWidth = 420,
            MaxHeight = 576
        };
        menu.Opened += (_, _) =>
        {
            _isMenuOpen = true;
            UpdateMouseHookState();
            SetExpanded(expanded: true, animate: true);
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_wirelessBatteryQuickMenu, menu))
            {
                _wirelessBatteryQuickMenu = null;
                _isMenuOpen = PlayerMenu.IsOpen;
                UpdateMouseHookState();
                ScheduleCollapse();
            }
        };

        var openCardItem = CreateQuickMenuItem(
            Loc.Get("Main.Plugin.MenuOpenCard"),
            "\uE8A7",
            () => OpenWirelessBatteryPopup(placementTarget, fromHover: false));
        menu.Items.Add(openCardItem);
        menu.Items.Add(CreateQuickMenuSeparator());

        var settings = _wirelessBatteryPluginService.CurrentSettings;
        var target = placementTarget?.DataContext as WirelessBatteryViewModel;
        var devices = _lastWirelessBatterySnapshot.Devices;
        if (target is { IsAutomatic: true })
        {
            var current = devices.FirstOrDefault(d => string.Equals(d.Key, target.DeviceKey, StringComparison.OrdinalIgnoreCase));
            if (current is not null)
            {
                var heading = CreateDeviceMenuHeader(current, settings);
                heading.IsEnabled = false;
                menu.Items.Add(heading);
                AddQuickDeviceSettings(menu.Items, current, settings);
            }
            else
            {
                menu.Items.Add(new MenuItem { Header = Loc.Get(devices.Count == 0
                    ? "Main.Plugin.WirelessBatteryNoDevice" : "Main.Plugin.WirelessBatteryAllHidden"), IsEnabled = false });
            }
        }
        else if (devices.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = Loc.Get("Main.Plugin.WirelessBatteryNoDevice"), IsEnabled = false });
        }
        else
        {
            foreach (var device in devices.OrderByDescending(d =>
                         string.Equals(d.Key, target?.DeviceKey, StringComparison.OrdinalIgnoreCase)))
            {
                var submenu = CreateDeviceMenuHeader(device, settings);
                AddQuickDeviceSettings(submenu.Items, device, settings);
                menu.Items.Add(submenu);
            }
        }

        menu.Items.Add(CreateQuickMenuSeparator());
        menu.Items.Add(CreateQuickMenuItem(
            Loc.Get("Main.Plugin.MenuRescan"),
            "\uE895",
            () => _ = _wirelessBatteryPluginService.RequestRefreshAsync(rescan: true)));
        menu.Items.Add(CreateQuickMenuItem(
            Loc.Get("Main.Plugin.WirelessBatteryRefresh"),
            "\uE72C",
            () => _ = _wirelessBatteryPluginService.RequestRefreshAsync()));

        menu.Items.Add(BuildQuickWidgetSubmenu(widgetInstanceId, settings));
        menu.Items.Add(BuildQuickCardSubmenu(settings));

        menu.Items.Add(CreateQuickMenuItem(
            Loc.Get("Main.Plugin.MenuOpenPluginSettings"),
            "\uE713",
            () => (Application.Current as App)?.ShowSettingsWindow("WirelessBattery")));

        return menu;
    }

    private MenuItem CreateDeviceMenuHeader(
        WirelessDeviceBatteryInfo live,
        WirelessBatteryPluginSettings settings)
    {
        var displayName = settings.ResolveDisplayName(live);
        var status = WirelessBatteryPopupItem.FormatStatus(live);
        var level = WirelessBatteryPopupItem.FormatLevel(live);
        var header = new DockPanel();
        var statusLabel = new TextBlock { Text = $"{level} · {status}", Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(statusLabel, Dock.Right);
        header.Children.Add(statusLabel);
        header.Children.Add(new TextBlock { Text = displayName, TextTrimming = TextTrimming.CharacterEllipsis });
        var iconKind = settings.ResolveIconKind(live.Key, live.Kind);
        var deviceMenu = new MenuItem
        {
            Header = header,
            Icon = new WirelessDeviceIcon
            {
                Width = 16, Height = 16, FontSize = 14,
                FontFamily = TryFindResource("AppIconFontFamily") as FontFamily,
                IsEarbuds = iconKind == "earbuds",
                Glyph = WirelessBatteryViewModel.ResolveGlyphForKind(iconKind)
            }
        };
        System.Windows.Automation.AutomationProperties.SetName(deviceMenu, $"{displayName}  ({level}, {status})");

        return deviceMenu;
    }

    private void AddQuickDeviceSettings(ItemCollection items, WirelessDeviceBatteryInfo live,
        WirelessBatteryPluginSettings settings)
    {
        var deviceKey = live.Key;
        var pref = settings.GetDevicePreferences(deviceKey);
        var remaining = WirelessBatteryPopupItem.FormatRemainingText(live);
        var details = new[] { live.Via, remaining }.Where(text => !string.IsNullOrWhiteSpace(text));
        items.Add(new MenuItem
        {
            Header = new TextBlock { Text = string.Join(Environment.NewLine, details), TextWrapping = TextWrapping.Wrap },
            IsEnabled = false
        });
        items.Add(CreateQuickMenuSeparator());

        if (live.Connected && !live.Asleep && live.Dpi is { Stages.Count: > 0 } dpi)
        {
            var dpiMenu = new MenuItem
            {
                Header = Loc.Get("Main.Plugin.MenuDpiStages"),
                Icon = CreateQuickMenuGlyph("\uE962")
            };
            for (var i = 0; i < dpi.Stages.Count; i++)
            {
                var stageIndex = i;
                var stageValue = dpi.Stages[i];
                var stageItem = new MenuItem
                {
                    Header = $"{stageValue} DPI",
                    IsCheckable = true,
                    IsChecked = i == dpi.Active
                };
                stageItem.Click += (_, _) =>
                    _ = _wirelessBatteryPluginService.SetDpiAsync(deviceKey, stageIndex, stageValue, edit: false);
                dpiMenu.Items.Add(stageItem);
            }
            items.Add(dpiMenu);
        }

        if (!live.IsCooler)
        {
            var thresholdMenu = new MenuItem
            {
                Header = Loc.Get("Main.Plugin.MenuLowThreshold"),
                Icon = CreateQuickMenuGlyph("\uEBA7")
            };
            var followGlobalItem = new MenuItem
            {
                Header = Loc.Get("Main.Plugin.MenuFollowGlobalThreshold", settings.DefaultLowThreshold),
                IsCheckable = true,
                IsChecked = pref.LowBatteryThreshold is null
            };
            followGlobalItem.Click += (_, _) =>
                _wirelessBatteryPluginService.UpdateDevicePreferences(deviceKey, p => p with { LowBatteryThreshold = null });
            thresholdMenu.Items.Add(followGlobalItem);

            foreach (var threshold in new[] { 50, 40, 30, 20, 15, 10, 5 })
            {
                var th = threshold;
                var thItem = new MenuItem
                {
                    Header = $"{th}%",
                    IsCheckable = true,
                    IsChecked = pref.LowBatteryThreshold == th
                };
                thItem.Click += (_, _) =>
                    _wirelessBatteryPluginService.UpdateDevicePreferences(deviceKey, p => p with { LowBatteryThreshold = th });
                thresholdMenu.Items.Add(thItem);
            }
            items.Add(thresholdMenu);
        }

        var hideCardItem = new MenuItem
        {
            Header = Loc.Get("Settings.Plugins.BatteryDeviceHideFromList"),
            IsCheckable = true,
            IsChecked = pref.HiddenInList
        };
        hideCardItem.Click += (_, _) =>
            _wirelessBatteryPluginService.UpdateDevicePreferences(deviceKey, p => p with { HiddenInList = !p.HiddenInList });
        items.Add(hideCardItem);

        if (live.Dpi is not null)
        {
            var hideDpiItem = new MenuItem
            {
                Header = Loc.Get("Settings.Plugins.BatteryDeviceHideDpi"),
                IsCheckable = true,
                IsChecked = pref.HideDpi
            };
            hideDpiItem.Click += (_, _) =>
                _wirelessBatteryPluginService.UpdateDevicePreferences(deviceKey, p => p with { HideDpi = !p.HideDpi });
            items.Add(hideDpiItem);
        }
    }

    private MenuItem BuildQuickWidgetSubmenu(
        string widgetInstanceId,
        WirelessBatteryPluginSettings settings)
    {
        var widgetMenu = new MenuItem
        {
            Header = Loc.Get("Main.Plugin.MenuWidgetSubmenu"),
            Icon = CreateQuickMenuGlyph("\uE770")
        };

        var document = _settingsCoordinator.Current.Layout;
        var profile = _layoutRuntimeService.ResolveProfile(document, _isVerticalLayout);
        if (LayoutElementQueryService.Find(profile, widgetInstanceId) is LayoutWidgetElement
            {
                Settings: WirelessBatteryWidgetSettings batteryWidget
            })
        {
            foreach (var (mode, labelKey) in new[]
                     {
                         (WirelessBatteryDisplayMode.IconAndPercent, "Settings.Layout.PropertyBatteryDisplayIconAndPercent"),
                         (WirelessBatteryDisplayMode.IconOnly, "Settings.Layout.PropertyBatteryDisplayIconOnly"),
                         (WirelessBatteryDisplayMode.PercentOnly, "Settings.Layout.PropertyBatteryDisplayPercentOnly")
                     })
            {
                var targetMode = mode;
                var modeItem = new MenuItem
                {
                    Header = Loc.Get(labelKey),
                    IsCheckable = true,
                    IsChecked = batteryWidget.DisplayMode == targetMode
                };
                modeItem.Click += (_, _) =>
                    UpdateWirelessBatteryWidgetLayout(widgetInstanceId, w => w with { DisplayMode = targetMode });
                widgetMenu.Items.Add(modeItem);
            }

            var styleMenu = new MenuItem
            {
                Header = Loc.Get("Settings.Layout.PropertyBatteryStyle"),
                Icon = CreateQuickMenuGlyph("\uE83F"),
                IsEnabled = batteryWidget.DisplayMode != WirelessBatteryDisplayMode.PercentOnly
            };
            foreach (var style in Enum.GetValues<WirelessBatteryIconStyle>())
            {
                var option = new MenuItem
                {
                    Header = Loc.Get($"Settings.Layout.PropertyBatteryStyle{style}"),
                    IsCheckable = true,
                    IsChecked = batteryWidget.IconStyle == style
                };
                option.Click += (_, _) =>
                    UpdateWirelessBatteryWidgetLayout(widgetInstanceId, w => w with { IconStyle = style });
                styleMenu.Items.Add(option);
            }
            widgetMenu.Items.Add(styleMenu);

            var fontSizeMenu = new MenuItem
            {
                Header = Loc.Get("Main.Plugin.MenuPercentFontSize"),
                IsEnabled = batteryWidget.DisplayMode != WirelessBatteryDisplayMode.IconOnly,
                Icon = CreateQuickMenuGlyph("\uE8E9")
            };
            foreach (var size in new[] { 10, 11, 12, 14, 16, batteryWidget.FontSizeDip }.Distinct().Order())
            {
                var targetSize = size;
                var sizeItem = new MenuItem
                {
                    Header = $"{targetSize} px",
                    IsCheckable = true,
                    IsChecked = batteryWidget.FontSizeDip == targetSize
                };
                sizeItem.Click += (_, _) =>
                    UpdateWirelessBatteryWidgetLayout(widgetInstanceId, w => w with { FontSizeDip = targetSize });
                fontSizeMenu.Items.Add(sizeItem);
            }
            widgetMenu.Items.Add(fontSizeMenu);
            widgetMenu.Items.Add(CreateQuickMenuSeparator());
        }

        widgetMenu.Items.Add(CreateQuickMenuToggleItem(
            "Main.Plugin.MenuColorByBatteryLevel", settings.ColorByBatteryLevel,
            (current, value) => current with { ColorByBatteryLevel = value }));
        widgetMenu.Items.Add(CreateQuickMenuToggleItem(
            "Main.Plugin.MenuShowChargingIndicator", settings.ShowChargingIndicator,
            (current, value) => current with { ShowChargingIndicator = value }));
        return widgetMenu;
    }

    private MenuItem BuildQuickCardSubmenu(WirelessBatteryPluginSettings settings)
    {
        var cardMenu = new MenuItem
        {
            Header = Loc.Get("Main.Plugin.MenuCardSubmenu"),
            Icon = CreateQuickMenuGlyph("\uE8A0")
        };
        cardMenu.Items.Add(CreateQuickMenuToggleItem(
            "Main.Plugin.MenuOpenCardOnHover", settings.OpenCardOnHover,
            (current, value) => current with { OpenCardOnHover = value }));
        cardMenu.Items.Add(CreateQuickMenuToggleItem(
            "Main.Plugin.MenuShowTimeRemaining", settings.ShowTimeRemainingOnCard,
            (current, value) => current with { ShowTimeRemainingOnCard = value }));
        cardMenu.Items.Add(CreateQuickMenuToggleItem(
            "Main.Plugin.MenuShowChart", settings.ShowChartOnCard,
            (current, value) => current with { ShowChartOnCard = value }));
        cardMenu.Items.Add(CreateQuickMenuToggleItem(
            "Main.Plugin.MenuShowMouseDpi", settings.ShowMouseDpiOnCard,
            (current, value) => current with { ShowMouseDpiOnCard = value }));
        return cardMenu;
    }

    private void UpdateWirelessBatteryWidgetLayout(
        string widgetInstanceId,
        Func<WirelessBatteryWidgetSettings, WirelessBatteryWidgetSettings> update)
    {
        var document = _settingsCoordinator.Current.Layout;
        var profile = _layoutRuntimeService.ResolveProfile(document, _isVerticalLayout);
        if (LayoutElementQueryService.Find(profile, widgetInstanceId) is not LayoutWidgetElement
            {
                Settings: WirelessBatteryWidgetSettings current
            })
        {
            return;
        }

        if (LayoutPropertyEditService.TryUpdateWidgetSettings(
                profile,
                widgetInstanceId,
                update(current),
                out var updatedProfile))
        {
            _settingsCoordinator.UpdateLayout(document.WithProfile(updatedProfile));
        }
    }

    private MenuItem CreateQuickMenuItem(string header, string iconGlyph, Action onClick)
    {
        var item = new MenuItem
        {
            Header = header,
            Icon = CreateQuickMenuGlyph(iconGlyph)
        };
        item.Click += (_, _) => onClick();
        return item;
    }

    private MenuItem CreateQuickMenuToggleItem(
        string labelKey,
        bool isChecked,
        Func<WirelessBatteryPluginSettings, bool, WirelessBatteryPluginSettings> update)
    {
        var item = new MenuItem
        {
            Header = Loc.Get(labelKey),
            IsCheckable = true,
            IsChecked = isChecked,
            StaysOpenOnClick = true
        };
        item.Click += (_, _) => _wirelessBatteryPluginService.UpdateSettings(
            update(_wirelessBatteryPluginService.CurrentSettings, item.IsChecked));
        return item;
    }

    private Separator CreateQuickMenuSeparator()
    {
        return new Separator
        {
            Style = TryFindResource("MenuSeparatorStyle") as Style
        };
    }

    private TextBlock CreateQuickMenuGlyph(string glyph)
    {
        return new TextBlock
        {
            Text = glyph,
            FontFamily = TryFindResource("AppIconFontFamily") as FontFamily ?? new FontFamily("Segoe Fluent Icons"),
            FontSize = 13.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private void ScheduleWirelessBatteryHoverClose()
    {
        _wirelessBatteryHoverCloseTimer ??= CreateTimer(
            TimeSpan.FromMilliseconds(300),
            OnWirelessBatteryHoverCloseTick);
        _wirelessBatteryHoverCloseTimer.Stop();
        _wirelessBatteryHoverCloseTimer.Start();
    }

    private void OnWirelessBatteryHoverCloseTick(object? sender, EventArgs e)
    {
        _wirelessBatteryHoverCloseTimer?.Stop();
        if (!WirelessBatteryOpenedByHover || !WirelessBatteryPopup.IsOpen)
        {
            return;
        }

        var overPopup = WirelessBatteryPopup.Child is UIElement child && child.IsMouseOver;
        var overTarget = WirelessBatteryPopup.PlacementTarget is { IsMouseOver: true };
        if (overPopup || overTarget || HasOpenWirelessBatteryComboBox())
        {
            return;
        }

        WirelessBatteryPopup.IsOpen = false;
    }

    private bool HasOpenWirelessBatteryComboBox()
    {
        if (WirelessBatteryPopup.Child is not DependencyObject root) return false;
        return FindOpenComboBox(root);

        static bool FindOpenComboBox(DependencyObject parent)
        {
            if (parent is ComboBox { IsDropDownOpen: true }) return true;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                if (FindOpenComboBox(VisualTreeHelper.GetChild(parent, i))) return true;
            }
            return false;
        }
    }

    private void RefreshWirelessBattery_OnClick(object sender, RoutedEventArgs e)
    {
        _ = _wirelessBatteryPluginService.RequestRefreshAsync();
    }

    private void OpenWirelessBatterySettings_OnClick(object sender, RoutedEventArgs e)
    {
        WirelessBatteryPopup.IsOpen = false;
        (Application.Current as App)?.ShowSettingsWindow("WirelessBattery");
    }

    private async void CoolerSmart_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CoolerCard card })
        {
            if (!card.CanToggleSmart) return;
            if (card.SmartOn)
            {
                await card.ChangeOfficialModeAsync(null, null, _wirelessBatteryPluginService.SelectFixedCoolerModeAsync);
                return;
            }

            await card.ChangeOfficialModeAsync(1,
                _wirelessBatteryPluginService.SelectFlydigiSmartModeAsync);
        }
    }

    private async void CoolerSmartMode_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { DataContext: CoolerCard card, SelectedValue: int mode } ||
            e.AddedItems.Count == 0 || card.SelectedSmartMode == mode) return;
        await card.ChangeOfficialModeAsync(mode, _wirelessBatteryPluginService.SelectFlydigiSmartModeAsync);
    }

    private void CoolerSmartMode_DropDownClosed(object sender, EventArgs e)
    {
        if (WirelessBatteryOpenedByHover && _audioPopupCoordinator.IsWirelessBatteryOpen &&
            WirelessBatteryPopup.Child is UIElement child && !child.IsMouseOver)
        {
            ScheduleWirelessBatteryHoverClose();
        }
    }

    private async void CoolerGear_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CoolerCard.GearButton button })
        {
            await button.Card.SelectAsync(button.Gear, _wirelessBatteryPluginService.SelectCoolerGearAsync);
        }
    }

    private void DpiPillButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: WirelessBatteryDpiPillItem pill })
        {
            return;
        }

        _ = _wirelessBatteryPluginService.SetDpiAsync(pill.DeviceKey, pill.SlotIndex, pill.Value, edit: false);
    }

    private void DpiStepDown_OnClick(object sender, RoutedEventArgs e)
    {
        AdjustEditableDpi(sender, -100);
    }

    private void DpiStepUp_OnClick(object sender, RoutedEventArgs e)
    {
        AdjustEditableDpi(sender, 100);
    }

    private void AdjustEditableDpi(object sender, int delta)
    {
        if (sender is not FrameworkElement { Tag: WirelessBatteryPopupItem card } ||
            card.ActiveDpiValue is not { } currentValue ||
            card.ActiveDpiSlot is not { } activeSlot)
        {
            return;
        }

        var nextValue = Math.Clamp(currentValue + delta, 100, 30_000);
        if (nextValue != currentValue)
        {
            _ = _wirelessBatteryPluginService.SetDpiAsync(card.DeviceKey, activeSlot, nextValue, edit: true);
        }
    }

    private WirelessBatteryCardGesture? _cardGesture;
    private WirelessBatteryCardFace? _cardDropTarget;

    private void CardPin_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: WirelessBatteryPopupItem card }) return;
        var settings = _wirelessBatteryPluginService.CurrentSettings;
        _wirelessBatteryPluginService.UpdateSettings(settings.SetDevicePinned(card.DeviceKey, !settings.IsDevicePinned(card.DeviceKey)));
    }

    private void CardPage_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WirelessBatteryPopupItem card }) card.Face.ToggleChart();
    }

    private void Card_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { DataContext: WirelessBatteryPopupItem card } ||
            WirelessBatteryCardGesture.IsInteractive(e.OriginalSource as DependencyObject)) return;
        var list = WirelessBatteryDeviceList;
        if (!list.CaptureMouse()) return;
        _cardGesture = new WirelessBatteryCardGesture(card.DeviceKey, e.GetPosition(list));
        e.Handled = true;
    }

    private WirelessBatteryPopupItem? CardAt(Point position)
    {
        var list = WirelessBatteryDeviceList;
        if (!new Rect(WirelessBatteryScrollViewer.RenderSize).Contains(list.TranslatePoint(position, WirelessBatteryScrollViewer)))
            return null;
        var hit = list.InputHitTest(position) as DependencyObject;
        return hit is not null && ItemsControl.ContainerFromElement(list, hit) is FrameworkElement { DataContext: WirelessBatteryPopupItem card }
            ? card : null;
    }

    private void CardList_OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_cardGesture is not { } gesture) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelCardGesture();
            return;
        }
        var position = e.GetPosition(WirelessBatteryDeviceList);
        gesture.Move(position);
        if (!gesture.Moved) return;
        var target = CardAt(position);
        var settings = _wirelessBatteryPluginService.CurrentSettings;
        var allowed = target is not null && !settings.IsDevicePinned(gesture.DeviceKey) &&
            !settings.IsDevicePinned(target.DeviceKey) && !StringComparer.OrdinalIgnoreCase.Equals(gesture.DeviceKey, target.DeviceKey);
        var face = allowed ? target!.Face : null;
        if (_cardDropTarget != face)
        {
            if (_cardDropTarget is not null) _cardDropTarget.IsDropTarget = false;
            _cardDropTarget = face;
            if (face is not null) face.IsDropTarget = true;
        }
        WirelessBatteryDeviceList.Cursor = allowed ? Cursors.SizeAll : Cursors.No;
    }

    private void CardList_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_cardGesture is not { } gesture) return;
        var position = e.GetPosition(WirelessBatteryDeviceList);
        gesture.Move(position);
        var target = CardAt(position);
        CancelCardGesture();
        e.Handled = true;
        if (target is null || WirelessBatteryOpenedByHover) return;
        if (!gesture.Moved)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(gesture.DeviceKey, target.DeviceKey)) target.Face.ToggleChart();
            return;
        }

        // Only commit on release, against the latest device list and pin states.
        var settings = _wirelessBatteryPluginService.CurrentSettings;
        var visible = settings.GetCardDevices(_lastWirelessBatterySnapshot.Devices, false, null);
        var swapped = settings.SwapUnpinnedDevices(gesture.DeviceKey, target.DeviceKey, visible.Select(d => d.Key).ToArray());
        if (!ReferenceEquals(settings, swapped)) _wirelessBatteryPluginService.UpdateSettings(swapped);
    }

    private void CardList_OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == WirelessBatteryDeviceList) CancelCardGesture();
    }

    private void CancelCardGesture()
    {
        if (_cardGesture is null) return;
        _cardGesture = null;
        if (_cardDropTarget is not null) _cardDropTarget.IsDropTarget = false;
        _cardDropTarget = null;
        WirelessBatteryDeviceList.ClearValue(CursorProperty);
        if (WirelessBatteryDeviceList.IsMouseCaptured) WirelessBatteryDeviceList.ReleaseMouseCapture();
    }

    private void WirelessBatteryPopup_OnClosed(object? sender, EventArgs e)
    {
        _wirelessBatteryHoverOpenTimer?.Stop();
        _wirelessBatteryHoverCloseTimer?.Stop();
        if (_wirelessBatteryHoverOwner is not null) _wirelessBatteryHoverOwner.IsHoverCardOpen = false;
        _wirelessBatteryHoverOwner = null;
        _pendingWirelessBatteryHoverTarget = null;
        CancelCardGesture();
        WirelessBatteryDeviceList.ItemsSource = null;
        WirelessBatteryPopup.PlacementTarget = null;
        UpdateMouseHookState();
        ScheduleCollapse();
    }

    private void SizeWirelessBatteryPopup(int count)
    {
        var workArea = SystemParameters.WorkArea.Size;
        if (TryGetTargetWorkArea(out var bounds, out var scale) && scale > 0)
        {
            workArea = new Size(bounds.Width / scale, bounds.Height / scale);
        }

        // Reserve the shadow and the popup gap. Keep a readable minimum card width
        // and scroll horizontally only when both rows cannot fit the monitor.
        const double chrome = 14; // padding and borders
        var desiredWidth = WirelessBatteryCardPanel.RowWidth(count, WirelessBatteryOpenedByHover ? 354 : 353) + chrome;
        var availableWidth = Math.Max(1, workArea.Width - 40);
        WirelessBatteryPopupRoot.Width = Math.Min(availableWidth, desiredWidth);
        WirelessBatteryPopupRoot.MaxHeight = Math.Max(1, workArea.Height - 40);
        var minimumWidth = WirelessBatteryCardPanel.RowWidth(count, 260);
        var overflow = minimumWidth + chrome + SystemParameters.VerticalScrollBarWidth > availableWidth;
        WirelessBatteryDeviceList.Width = overflow ? minimumWidth : double.NaN;
        WirelessBatteryScrollViewer.HorizontalScrollBarVisibility = overflow
            ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
    }

    private void RefreshWirelessBatteryPopupItems(WirelessDeviceBatterySnapshot snapshot, bool telemetryOnly = false)
    {
        var settings = _wirelessBatteryPluginService.CurrentSettings;
        var target = (WirelessBatteryPopup.PlacementTarget as FrameworkElement)?.DataContext as WirelessBatteryViewModel;
        var visibleDevices = snapshot.IsPluginInstalled && snapshot.IsPluginEnabled
            ? settings.GetCardDevices(snapshot.Devices, WirelessBatteryOpenedByHover, target?.DeviceKey)
            : Array.Empty<WirelessDeviceBatteryInfo>();
        // Keep the same button instances through both heartbeats and regular battery polls.
        // Replacing ItemsSource while a button owns mouse capture drops the click.
        var cards = WirelessBatteryDeviceList.ItemsSource as ObservableCollection<WirelessBatteryPopupItem>;
        var sameOrder = cards is not null && cards.Count == visibleDevices.Count &&
            cards.Select(c => c.DeviceKey).SequenceEqual(visibleDevices.Select(d => d.Key), StringComparer.Ordinal);
        if (sameOrder && (telemetryOnly || _cardGesture is not null || WirelessBatteryDeviceList.IsMouseCaptureWithin))
        {
            for (var i = 0; i < visibleDevices.Count; i++) cards![i].Cooler?.Update(visibleDevices[i].Cooler);
            return;
        }

        if (!sameOrder) CancelCardGesture();
        SizeWirelessBatteryPopup(visibleDevices.Count);
        if (visibleDevices.Count == 0)
        {
            WirelessBatteryDeviceList.ItemsSource = null;
            WirelessBatteryEmptyText.Text = Loc.Get(snapshot switch
            {
                { IsPluginInstalled: false } => "Main.Plugin.WirelessBatteryNotInstalled",
                { IsPluginEnabled: false } => "Main.Plugin.WirelessBatteryDisabled",
                { Devices.Count: 0 } => "Main.Plugin.WirelessBatteryNoDevice",
                _ when WirelessBatteryOpenedByHover && target?.DeviceKey is null => "Main.Plugin.WirelessBatteryOffline",
                _ => "Main.Plugin.WirelessBatteryAllHidden"
            });
            WirelessBatteryEmptyText.Visibility = Visibility.Visible;
            return;
        }

        var inactivePillBg = TryFindResource("MenuHoverBrush") as Brush
            ?? new SolidColorBrush(Color.FromArgb(45, 128, 128, 128));
        var inactivePillFg = TryFindResource("MenuPrimaryTextBrush") as Brush
            ?? Brushes.White;
        var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        WirelessBatteryEmptyText.Visibility = Visibility.Collapsed;
        var next = sameOrder ? cards! : new ObservableCollection<WirelessBatteryPopupItem>();
        for (var i = 0; i < visibleDevices.Count; i++)
        {
            var device = visibleDevices[i];
            var existing = cards?.FirstOrDefault(c => StringComparer.OrdinalIgnoreCase.Equals(c.DeviceKey, device.Key));
            var face = existing?.Face ?? new WirelessBatteryCardFace();
            face.Update(settings, device);
            var cooler = device.IsCooler ? existing?.Cooler ?? new CoolerCard(device.Key, device.Cooler) : null;
            cooler?.Update(device.Cooler);
            if (cooler is not null)
                _ = cooler.RefreshOfficialModeAsync(_wirelessBatteryPluginService.ReadFlydigiSmartModeAsync);
            var iconKind = settings.ResolveIconKind(device.Key, device.Kind);
            if (sameOrder && cooler is not null && existing?.Cooler == cooler &&
                existing.Name == settings.ResolveDisplayName(device) && existing.IsEarbuds == (iconKind == "earbuds") &&
                existing.IconGlyph == WirelessBatteryViewModel.ResolveGlyphForKind(iconKind)) continue;
            var item = WirelessBatteryPopupItem.FromDevice(device, settings, iconKind, nowSec,
                inactivePillBg, inactivePillFg, cooler, face, overview: !WirelessBatteryOpenedByHover);
            if (sameOrder) next[i] = item;
            else next.Add(item);
        }
        if (!sameOrder) WirelessBatteryDeviceList.ItemsSource = next;
    }

    private sealed record WirelessBatteryDpiPillItem(
        string DeviceKey,
        int SlotIndex,
        int Value,
        string Label,
        bool IsActive,
        Brush PillBackground,
        Brush PillForeground,
        FontWeight PillWeight);

    private sealed record WirelessBatteryPopupItem(
        string DeviceKey,
        string Name,
        string IconGlyph,
        bool IsEarbuds,
        string StatusText,
        string PercentText,
        double PercentValue,
        int? CurrentPercent,
        bool IsCharging,
        bool IsAsleep,
        bool IsConnected,
        Visibility ChargingVisibility,
        string RelativeTimeText,
        string? BudsSummary,
        Visibility BudsVisibility,
        string TimeRemainingText,
        Visibility TimeRemainingVisibility,
        string ViaText,
        Visibility ViaVisibility,
        Brush AccentBrush,
        IReadOnlyList<WirelessBatteryDpiPillItem> DpiStages,
        Visibility DpiVisibility,
        Visibility DpiEditButtonVisibility,
        int? ActiveDpiSlot,
        int? ActiveDpiValue,
        IReadOnlyList<BatteryHistoryChartPoint>? History12h,
        double? DischargeRatePerHour,
        double? ChargeRatePerHour,
        long ReferenceTimestamp,
        int LowThreshold,
        string ChartTitle,
        string PastLabel,
        string NowLabel,
        string FutureLabel,
        Visibility ChartVisibility,
        double CardOpacity,
        CoolerCard? Cooler,
        WirelessBatteryCardFace Face)
    {
        public string OverviewStatus => IsAsleep ? Loc.Get("Main.Plugin.BatterySleep") : StatusText;
        public string OverviewTime => IsAsleep ? Loc.Get("Main.Plugin.BatteryWake") : RelativeTimeText;
        public bool HasForecast => IsConnected && !IsAsleep && (IsCharging
            ? CurrentPercent < 100 && ChargeRatePerHour is > 0
            : CurrentPercent > 0 && DischargeRatePerHour is > 0);
        public string OverviewRemaining => TimeRemainingVisibility == Visibility.Visible ? TimeRemainingText : string.Empty;
        public Visibility BatteryVisibility => Cooler is null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CoolerVisibility => Cooler is null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility BatteryProgressVisibility => CurrentPercent is >= 0 and <= 100 ? Visibility.Visible : Visibility.Collapsed;
        public double BatteryPercentFontSize => CurrentPercent is >= 0 and <= 100 ? 25 : 16;

        internal static WirelessBatteryPopupItem FromDevice(
            WirelessDeviceBatteryInfo device,
            WirelessBatteryPluginSettings settings,
            string iconKind,
            long nowSec,
            Brush inactivePillBackground,
            Brush inactivePillForeground,
            CoolerCard? cooler,
            WirelessBatteryCardFace face,
            bool overview)
        {
            var pref = settings.GetDevicePreferences(device.Key);
            var displayName = settings.ResolveDisplayName(device);
            var threshold = settings.ResolveLowThreshold(device.Key);
            var status = FormatStatus(device);
            var percent = FormatLevel(device);
            var percentValue = device.Percent is { } pctVal ? Math.Clamp(pctVal, 0, 100) : 0.0;
            var accentColor = BatteryHistoryChartControl.ResolveBatteryColor(device.Percent, device.Charging, threshold);
            if (overview && accentColor == Color.FromRgb(22, 163, 74)) accentColor = Color.FromRgb(21, 163, 86);
            var accentBrush = new SolidColorBrush(accentColor);
            if (accentBrush.CanFreeze)
            {
                accentBrush.Freeze();
            }

            string? budsSummary = null;
            if (device.Buds is { } buds)
            {
                var parts = new List<string>();
                if (buds.Left is { } left) parts.Add($"L {left}%{(buds.LeftCharging ? " ⚡" : string.Empty)}");
                if (buds.Right is { } right) parts.Add($"R {right}%{(buds.RightCharging ? " ⚡" : string.Empty)}");
                if (buds.CasePercent is { } casePct) parts.Add($"Case {casePct}%{(buds.CaseCharging ? " ⚡" : string.Empty)}");
                if (parts.Count > 0)
                {
                    budsSummary = string.Join(" / ", parts);
                }
            }

            var relativeTime = FormatRelativeTime(device.MeasuredAt, nowSec);
            var timeRemaining = FormatRemainingText(device);
            var showRemaining = settings.EnableHistoryAndForecast && settings.ShowTimeRemainingOnCard && !string.IsNullOrWhiteSpace(timeRemaining);

            var dpiPills = new List<WirelessBatteryDpiPillItem>();
            int? activeSlot = null;
            int? activeValue = null;
            var showDpi = device.Connected && !device.Asleep && settings.ShowMouseDpiOnCard &&
                !pref.HideDpi &&
                device.Dpi is { Stages.Count: > 0 } dpi;
            if (showDpi && device.Dpi is { } dpiInfo)
            {
                var activeBg = accentBrush;
                var activeFg = Brushes.White;
                for (var i = 0; i < dpiInfo.Stages.Count; i++)
                {
                    var stageValue = dpiInfo.Stages[i];
                    var isActive = i == dpiInfo.Active;
                    if (isActive)
                    {
                        activeSlot = i;
                        activeValue = stageValue;
                    }

                    dpiPills.Add(new WirelessBatteryDpiPillItem(
                        device.Key,
                        i,
                        stageValue,
                        stageValue.ToString(),
                        isActive,
                        isActive ? activeBg : inactivePillBackground,
                        isActive ? activeFg : inactivePillForeground,
                        isActive ? FontWeights.SemiBold : FontWeights.Normal));
                }
            }

            var showChart = settings.EnableHistoryAndForecast &&
                settings.ShowChartOnCard &&
                device.Percent.HasValue;
            var chartPoints = showChart && device.History12h is { Count: > 0 }
                ? device.History12h
                    .Select(pt => new BatteryHistoryChartPoint(pt.Timestamp, pt.Level, pt.Charging, pt.IsSegmentStart))
                    .ToArray()
                : null;

            return new WirelessBatteryPopupItem(
                device.Key,
                displayName,
                WirelessBatteryViewModel.ResolveGlyphForKind(iconKind),
                iconKind == "earbuds",
                status,
                percent,
                percentValue,
                device.Percent,
                device.Charging,
                device.Asleep,
                device.Connected,
                device.Charging ? Visibility.Visible : Visibility.Collapsed,
                relativeTime,
                budsSummary,
                string.IsNullOrWhiteSpace(budsSummary) ? Visibility.Collapsed : Visibility.Visible,
                timeRemaining,
                showRemaining ? Visibility.Visible : Visibility.Collapsed,
                device.Via ?? string.Empty,
                device.IsCooler || string.IsNullOrWhiteSpace(device.Via) ? Visibility.Collapsed : Visibility.Visible,
                accentBrush,
                dpiPills,
                dpiPills.Count > 0 ? Visibility.Visible : Visibility.Collapsed,
                showDpi && device.Dpi?.Editable == true && activeSlot.HasValue
                    ? Visibility.Visible
                    : Visibility.Collapsed,
                activeSlot,
                activeValue,
                chartPoints,
                device.Stats?.DischargeRatePerHour,
                device.Stats?.ChargeRatePerHour,
                nowSec,
                threshold,
                Loc.Get("Main.Plugin.WirelessBatteryChartTitle"),
                Loc.Get("Main.Plugin.WirelessBatteryChartPast"),
                Loc.Get("Main.Plugin.WirelessBatteryChartNow"),
                Loc.Get("Main.Plugin.WirelessBatteryChartFuture"),
                showChart ? Visibility.Visible : Visibility.Collapsed,
                !device.IsCooler && !device.Connected ? 0.55 : device.Asleep ? 0.78 : 1.0,
                cooler, face);
        }

        internal static string FormatStatus(WirelessDeviceBatteryInfo device) => device switch
        {
            { IsCooler: true } => CoolerCard.ModeText(device.Cooler),
            { Charging: true } => Loc.Get("Main.Plugin.WirelessBatteryCharging"),
            { Asleep: true } => Loc.Get("Main.Plugin.WirelessBatteryAsleep"),
            { Connected: true } => Loc.Get("Main.Plugin.WirelessBatteryConnected"),
            _ => Loc.Get("Main.Plugin.WirelessBatteryOffline")
        };

        internal static string FormatLevel(WirelessDeviceBatteryInfo device) => WirelessBatteryLevelText.Format(device);

        private static string FormatRelativeTime(long? measuredAt, long nowSec)
        {
            if (measuredAt is not { } ts || ts <= 0)
            {
                return string.Empty;
            }

            var diff = Math.Max(0, nowSec - ts);
            if (diff < 60)
            {
                return Loc.Get("Main.Plugin.WirelessBatteryTimeJustNow");
            }

            if (diff < 3600)
            {
                return Loc.Get("Main.Plugin.WirelessBatteryTimeMinutesAgo", diff / 60);
            }

            if (diff < 86400)
            {
                return Loc.Get("Main.Plugin.WirelessBatteryTimeHoursAgo", diff / 3600);
            }

            return Loc.Get("Main.Plugin.WirelessBatteryTimeDaysAgo", diff / 86400);
        }

        internal static string FormatRemainingText(WirelessDeviceBatteryInfo device)
        {
            if (!device.Connected || device.Asleep || !device.Percent.HasValue)
            {
                return string.Empty;
            }

            if (device.Full)
            {
                return Loc.Get("Main.Plugin.WirelessBatteryFullCharged");
            }

            if (device.Charging)
            {
                if (device.Stats?.ToFullHours is { } toFull and > 0.01)
                {
                    return Loc.Get("Main.Plugin.WirelessBatteryToFullPrefix", FormatDuration(toFull));
                }

                return Loc.Get("Main.Plugin.WirelessBatteryRemainingNotEnoughData");
            }

            if (device.Stats?.RemainingHours is { } rem and > 0.01)
            {
                var duration = FormatDuration(rem);
                return device.Stats.EarlyEstimate
                    ? Loc.Get("Main.Plugin.WirelessBatteryRemainingEarlyPrefix", duration)
                    : Loc.Get("Main.Plugin.WirelessBatteryRemainingPrefix", duration);
            }

            return Loc.Get("Main.Plugin.WirelessBatteryRemainingNotEnoughData");
        }

        private static string FormatDuration(double hours)
        {
            var totalMinutes = Math.Max(1, (int)Math.Round(hours * 60.0));
            var h = totalMinutes / 60;
            var m = totalMinutes % 60;
            if (h <= 0)
            {
                return Loc.Get("Main.Plugin.WirelessBatteryDurationMinutes", m);
            }

            if (m == 0)
            {
                return Loc.Get("Main.Plugin.WirelessBatteryDurationHours", h);
            }

            return Loc.Get("Main.Plugin.WirelessBatteryDurationHoursMinutes", h, m);
        }
    }
}
