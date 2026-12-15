using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMedia.Components.Wpf.Controls;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.Models;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;

public partial class SettingsWindow
{
    private ContextMenu? _batteryIconPicker;

    internal void OpenBatteryIconPicker(FrameworkElement anchor, string deviceKey)
    {
        if (string.IsNullOrWhiteSpace(deviceKey)) return;

        if (_batteryIconPicker is not null) _batteryIconPicker.IsOpen = false;
        var preference = _wirelessBatteryPluginService.CurrentSettings.GetDevicePreferences(deviceKey);
        var recommendedKind = _wirelessBatteryPluginService.CurrentSnapshot.Devices
            .FirstOrDefault(device => string.Equals(device.Key, deviceKey, StringComparison.OrdinalIgnoreCase))?.Kind
            ?? _wirelessBatteryPluginService.GetKnownDevices()
                .FirstOrDefault(device => string.Equals(device.Key, deviceKey, StringComparison.OrdinalIgnoreCase))?.Kind;
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false,
            MinWidth = 188
        };
        foreach (var kind in WirelessDeviceIconCatalog.BuiltInKinds.Prepend<string?>(null))
        {
            var key = kind switch
            {
                null => "Settings.Layout.BatteryIconRecommended",
                "cooler" => "Settings.Layout.PropertyBatteryIconCooler",
                "other" => "Settings.Layout.PropertyBatteryIconOther",
                _ => $"Settings.Layout.PropertyBatteryCategory{char.ToUpperInvariant(kind[0])}{kind[1..]}"
            };
            var iconKind = kind ?? WirelessDeviceIconCatalog.NormalizeRecommended(recommendedKind);
            var icon = new WirelessDeviceIcon
            {
                Width = 18,
                Height = 18,
                FontFamily = TryFindResource("AppIconFontFamily") as FontFamily ?? new FontFamily("Segoe Fluent Icons"),
                FontSize = 15,
                IsEarbuds = iconKind == "earbuds",
                Glyph = WirelessBatteryViewModel.ResolveGlyphForKind(iconKind)
            };
            SetDynamicResource(icon, WirelessDeviceIcon.ForegroundProperty, "MenuPrimaryTextBrush");
            var label = Loc.Get(key);
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(icon);
            header.Children.Add(new TextBlock { Text = label, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = kind == preference.IconKind
            };
            System.Windows.Automation.AutomationProperties.SetName(item, label);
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
