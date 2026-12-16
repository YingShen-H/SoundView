using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AFMedia.Components.Wpf.Controls;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.Models;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;

public partial class SettingsWindow
{
    private sealed record BatteryIconButtonInfo(string Key, string? RecommendedKind);

    private ContextMenu? _batteryIconPicker;
    private Button? _batteryPropertyIconButton;

    private static string BatteryIconLabel(string? kind) => Loc.Get(kind switch
    {
        null => "Settings.Layout.BatteryIconRecommended",
        "cooler" => "Settings.Layout.PropertyBatteryIconCooler",
        "other" => "Settings.Layout.PropertyBatteryIconOther",
        _ => $"Settings.Layout.PropertyBatteryCategory{char.ToUpperInvariant(kind[0])}{kind[1..]}"
    });

    private WirelessDeviceIcon CreateBatteryIcon(string kind)
    {
        var icon = new WirelessDeviceIcon
        {
            Width = 18,
            Height = 18,
            FontFamily = TryFindResource("AppIconFontFamily") as FontFamily ?? new FontFamily("Segoe Fluent Icons"),
            FontSize = 15,
            IsEarbuds = kind == "earbuds",
            Glyph = WirelessBatteryViewModel.ResolveGlyphForKind(kind)
        };
        SetDynamicResource(icon, WirelessDeviceIcon.ForegroundProperty, "MenuPrimaryTextBrush");
        return icon;
    }

    private Button CreateBatteryIconButton(string key, string? kind, string label)
    {
        var button = new Button
        {
            Content = CreateBatteryIcon(_wirelessBatteryPluginService.CurrentSettings.ResolveIconKind(key, kind)),
            Width = 32,
            Height = 32,
            Margin = new Thickness(0),
            Padding = new Thickness(4),
            Tag = new BatteryIconButtonInfo(key, kind),
            ToolTip = Loc.Get("Settings.Layout.BatteryChangeIcon"),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        AutomationProperties.SetName(button, $"{label} · {button.ToolTip}");
        button.Click += (_, _) => OpenBatteryIconPicker(button, key);
        return button;
    }

    private void RefreshBatteryIconButton(Button button, string? recommendedKind = null)
    {
        if (button.Tag is not BatteryIconButtonInfo info) return;
        button.Content = CreateBatteryIcon(_wirelessBatteryPluginService.CurrentSettings.ResolveIconKind(
            info.Key, recommendedKind ?? GetBatteryRecommendedKind(info.Key) ?? info.RecommendedKind));
        button.Tag = info with { RecommendedKind = recommendedKind ?? GetBatteryRecommendedKind(info.Key) ?? info.RecommendedKind };
    }

    private string? GetBatteryRecommendedKind(string deviceKey) =>
        _wirelessBatteryPluginService.CurrentSnapshot.Devices
            .FirstOrDefault(device => string.Equals(device.Key, deviceKey, StringComparison.OrdinalIgnoreCase))?.Kind
        ?? _wirelessBatteryPluginService.GetKnownDevices()
            .FirstOrDefault(device => string.Equals(device.Key, deviceKey, StringComparison.OrdinalIgnoreCase))?.Kind;

    private void AddBatteryDeviceIconRow(Panel panel, WirelessBatteryWidgetSettings battery)
    {
        var row = CreatePropertyRow("Settings.Layout.PropertyBatteryIcon");
        var button = new Button
        {
            MinHeight = 32,
            Margin = new Thickness(0),
            Padding = new Thickness(8, 4, 8, 4),
            Style = TryFindResource("SettingsActionButtonStyle") as Style,
            ToolTip = Loc.Get("Settings.Layout.BatteryChangeIcon"),
            Tag = battery
        };
        AutomationProperties.SetAutomationId(button, "BatteryDeviceIcon");
        if (string.IsNullOrWhiteSpace(battery.TargetDeviceKey))
        {
            // Name-only bindings are ambiguous when devices share a model name.
            button.IsEnabled = false;
            button.Content = Loc.Get("Settings.Layout.PropertyBatterySelectDevice");
        }
        else
        {
            button.Click += (_, _) => OpenBatteryIconPicker(button, battery.TargetDeviceKey);
            _batteryPropertyIconButton = button;
            RefreshBatteryPropertyIcons();
        }
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        panel.Children.Add(row);
    }

    private void RefreshBatteryPropertyIcons()
    {
        if (_batteryPropertyIconButton is not { Tag: WirelessBatteryWidgetSettings { TargetDeviceKey: { } key } battery } button)
            return;

        var kind = _wirelessBatteryPluginService.CurrentSettings.ResolveIconKind(key,
            GetBatteryRecommendedKind(key) ?? battery.DeviceCategory.ToString());
        var name = BatteryIconLabel(kind);
        var content = new DockPanel();
        var arrow = new TextBlock
        {
            Text = "\uE70D",
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetDynamicResource(arrow, TextBlock.FontFamilyProperty, "AppIconFontFamily");
        SetDynamicResource(arrow, TextBlock.ForegroundProperty, "MenuSecondaryTextBrush");
        DockPanel.SetDock(arrow, Dock.Right);
        content.Children.Add(arrow);
        content.Children.Add(CreateBatteryIcon(kind));
        content.Children.Add(new TextBlock
        {
            Text = name,
            Margin = new Thickness(8, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        button.Content = content;
        AutomationProperties.SetName(button, $"{Loc.Get("Settings.Layout.PropertyBatteryIcon")} · {name}");
    }

    internal void OpenBatteryIconPicker(FrameworkElement anchor, string deviceKey)
    {
        if (string.IsNullOrWhiteSpace(deviceKey)) return;

        if (_batteryIconPicker is not null) _batteryIconPicker.IsOpen = false;
        var preference = _wirelessBatteryPluginService.CurrentSettings.GetDevicePreferences(deviceKey);
        var recommendedKind = GetBatteryRecommendedKind(deviceKey)
            ?? (anchor.Tag switch
            {
                BatteryIconButtonInfo iconInfo => iconInfo.RecommendedKind,
                WirelessBatteryWidgetSettings battery => battery.DeviceCategory.ToString(),
                _ => null
            });
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false,
            MinWidth = 188
        };
        foreach (var kind in WirelessDeviceIconCatalog.BuiltInKinds.Prepend<string?>(null))
        {
            var iconKind = kind ?? WirelessDeviceIconCatalog.NormalizeRecommended(recommendedKind);
            var label = BatteryIconLabel(kind);
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(CreateBatteryIcon(iconKind));
            header.Children.Add(new TextBlock { Text = label, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = kind == preference.IconKind
            };
            AutomationProperties.SetName(item, label);
            item.Click += (_, _) => _wirelessBatteryPluginService.UpdateDevicePreferences(deviceKey, current =>
                current with { IconKind = kind });
            menu.Items.Add(item);
        }

        _batteryIconPicker = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(menu, _batteryIconPicker)) _batteryIconPicker = null;
        };
        menu.IsOpen = true;
    }
}
