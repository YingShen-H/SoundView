using System.Windows;
using System.Windows.Media;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Components.Wpf.Controls;
using AFMedia.Controls;
using AFMedia.Layout.Runtime;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.Models;

namespace AFMedia.Settings;

public partial class SettingsWindow
{
    private readonly Dictionary<(LayoutProfileKey, string Token),
        (WirelessBatteryWidgetSettings? Source, WirelessBatteryIconStyle Style)> _batteryPaletteChoices = [];
    private readonly HashSet<ComponentLayoutSurface> _batteryPaletteSurfaces = [];

    private void ReleasePalettePreview(FrameworkElement preview)
    {
        if (preview is not ComponentLayoutSurface surface) return;
        _batteryPaletteSurfaces.Remove(surface);
        _layoutPaletteSurfaces.Remove(surface);
        surface.Dispose();
    }

    private static WirelessDeviceIcon? FindBatteryPaletteIcon(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is WirelessDeviceIcon icon) return icon;
            if (FindBatteryPaletteIcon(child) is { } nested) return nested;
        }
        return null;
    }

    private static bool IsBatteryPaletteDevice(WirelessBatteryPluginSettings settings, WirelessDeviceBatteryInfo device) =>
        (device.Connected || device.Asleep) && settings.GetDevicePreferences(device.Key).ShowInPalette;

    private void SyncBatteryPalette(bool telemetryOnly = false)
    {
        if (_layoutEditorViewModel is null) return;
        var settings = _wirelessBatteryPluginService.CurrentSettings;
        var devices = _wirelessBatteryPluginService.CurrentSnapshot.Devices
            .Where(device => IsBatteryPaletteDevice(settings, device))
            .Select(device => new PaletteBatteryDevice(device.Key, settings.ResolveDisplayName(device), device.ResolveCategory(), device.Via));
        var changed = _layoutEditorViewModel.SetConnectedBatteryDevices(devices);
        if (telemetryOnly && !changed) return;

        var items = _layoutEditorViewModel.Palette.Where(item => item.BatteryCategory.HasValue).ToArray();
        if (_layoutWidgetSettings is WirelessBatteryWidgetSettings &&
            !items.Any(item => item.Token == _layoutEditorViewModel.ArmedPaletteToken))
        {
            ClearLayoutPlacementTool();
            HideLayoutDrawGhost(_layoutEditorCanvas);
            LayoutEditorMessageText.Text = string.Empty;
        }
        if (items.Length == 0) return;

        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        var widgets = LayoutProfileQueryService.FindWidgets(profile, ComponentTypeIds.WirelessBattery)
            .Select(widget => widget.Settings).OfType<WirelessBatteryWidgetSettings>().ToArray();
        var selected = _layoutEditorSelection?.InstanceId is { } id
            ? LayoutElementQueryService.Find(profile, id) as LayoutWidgetElement : null;
        foreach (var item in items)
        {
            var source = ResolveBatterySource(item.BatteryDeviceKey, selected?.Settings as WirelessBatteryWidgetSettings, widgets);
            var key = (_layoutEditorProfileKey, item.Token);
            var preview = item.BatteryDevice is { } device
                ? CreateBatteryDeviceWidgetSettings(device, source)
                : source ?? new WirelessBatteryWidgetSettings();
            if (_batteryPaletteChoices.TryGetValue(key, out var choice))
            {
                // A new layout, undo or a taskbar edit supersedes a previous draft.
                if (choice.Source != source || (_layoutPlacementTool is null && selected is not null &&
                    ReferenceEquals(selected.Settings, source))) _batteryPaletteChoices.Remove(key);
                else preview = preview with { IconStyle = choice.Style };
            }

            item.BatteryStyleRequested = style => ChangeBatteryPaletteStyle(item, source, style);
            if (item.SetBatteryPreview(preview)) LayoutPaletteView.RefreshPreview(item);
        }
    }

    internal static WirelessBatteryWidgetSettings? ResolveBatterySource(
        string? deviceKey, WirelessBatteryWidgetSettings? selected, IEnumerable<WirelessBatteryWidgetSettings> widgets)
    {
        bool Matches(WirelessBatteryWidgetSettings settings) => deviceKey is null
            ? settings is { MatchMode: WirelessBatteryMatchMode.ByCategory, DeviceCategory: WirelessDeviceCategory.Any }
            : settings.MatchMode == WirelessBatteryMatchMode.SpecificDevice &&
              string.Equals(settings.TargetDeviceKey, deviceKey, StringComparison.OrdinalIgnoreCase);

        return selected is not null && Matches(selected) ? selected : widgets.FirstOrDefault(Matches);
    }

    private void ChangeBatteryPaletteStyle(ComponentPaletteItemViewModel item, WirelessBatteryWidgetSettings? source,
        WirelessBatteryIconStyle style)
    {
        var key = (_layoutEditorProfileKey, item.Token);
        if (_layoutPlacementTool is null && _layoutEditorSelection?.Model is LayoutWidgetElement
            { Settings: WirelessBatteryWidgetSettings selected } widget && selected == source)
        {
            _batteryPaletteChoices.Remove(key);
            UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { IconStyle = style });
            return;
        }

        _batteryPaletteChoices[key] = (source, style);
        SyncBatteryPalette();
        if (_layoutEditorViewModel?.ArmedPaletteToken == item.Token && _layoutWidgetSettings is WirelessBatteryWidgetSettings pending)
            _layoutWidgetSettings = pending with { IconStyle = style };
    }

    private static WirelessBatteryWidgetSettings CreateBatteryDeviceWidgetSettings(
        PaletteBatteryDevice device, WirelessBatteryWidgetSettings? source)
    {
        // A palette card always shows the icon and reading, including when its source is compact.
        var settings = new WirelessBatteryWidgetSettings(WirelessBatteryMatchMode.SpecificDevice,
            device.Category, device.Key, device.Name);
        return source is null ? settings : settings with
        {
            FontSizeDip = source.FontSizeDip,
            FontWeight = source.FontWeight,
            IconStyle = source.IconStyle
        };
    }

    private WirelessBatteryWidgetSettings? PaletteBatterySettings(string token)
    {
        var item = _layoutEditorViewModel?.Palette.FirstOrDefault(item => item.Token == token);
        if (item?.BatteryPreview is not { } settings) return null;
        if (item.BatteryDeviceKey is { } key)
        {
            // The device may be disconnected or unchecked before WPF processes the pending refresh.
            var preferences = _wirelessBatteryPluginService.CurrentSettings;
            var live = _wirelessBatteryPluginService.CurrentSnapshot.Devices.Any(device =>
                string.Equals(device.Key, key, StringComparison.OrdinalIgnoreCase) && IsBatteryPaletteDevice(preferences, device));
            return live ? settings : null;
        }

        // Rotation and exclusions belong to one carousel instance, never to the next one.
        return new WirelessBatteryWidgetSettings(DisplayMode: settings.DisplayMode,
            FontSizeDip: settings.FontSizeDip, FontWeight: settings.FontWeight, IconStyle: settings.IconStyle);
    }

    private void RefreshBatteryPreviews(bool telemetryOnly = false)
    {
        if (LayoutEditorPage.Visibility != Visibility.Visible) return;
        SyncBatteryPalette(telemetryOnly);
        var snapshot = _wirelessBatteryPluginService.CurrentSnapshot;
        var settings = _wirelessBatteryPluginService.CurrentSettings;
        foreach (var surface in _layoutPreviewSurfaces.Concat(_batteryPaletteSurfaces))
        {
            if (!telemetryOnly) surface.SetWirelessBatterySettings(settings);
            surface.SetWirelessBatterySnapshot(snapshot);
        }
    }
}
