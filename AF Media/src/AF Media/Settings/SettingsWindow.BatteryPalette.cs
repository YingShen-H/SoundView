using System.Windows;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Controls;
using AFMedia.Layout.Runtime;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.Models;

namespace AFMedia.Settings;

public partial class SettingsWindow
{
    private readonly Dictionary<(LayoutProfileKey, WirelessDeviceCategory),
        (WirelessBatteryWidgetSettings? Source, WirelessBatteryIconStyle Style)> _batteryPaletteChoices = [];
    private readonly Dictionary<ComponentLayoutSurface, WirelessBatteryWidgetSettings> _batteryPaletteSurfaces = [];
    private static readonly WirelessDeviceBatterySnapshot BatterySamples = CreateLayoutPreviewBatterySnapshot();

    private void ReleasePalettePreview(FrameworkElement preview)
    {
        if (preview is not ComponentLayoutSurface surface) return;
        _batteryPaletteSurfaces.Remove(surface);
        _layoutPaletteSurfaces.Remove(surface);
        surface.Dispose();
    }

    private void SyncBatteryPalette()
    {
        if (_layoutEditorViewModel is null) return;
        var items = _layoutEditorViewModel.Palette.Where(item => item.BatteryCategory.HasValue).ToArray();
        if (items.Length == 0) return;

        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        var widgets = LayoutProfileQueryService.FindWidgets(profile, ComponentTypeIds.WirelessBattery);
        var selected = _layoutEditorSelection?.InstanceId is { } id
            ? LayoutElementQueryService.Find(profile, id) as LayoutWidgetElement : null;
        var devices = _wirelessBatteryPluginService.CurrentSnapshot.Devices;
        foreach (var item in items)
        {
            var category = item.BatteryCategory!.Value;
            var source = ResolveBatterySource(category, selected?.Settings as WirelessBatteryWidgetSettings,
                widgets.Select(w => w.Settings).OfType<WirelessBatteryWidgetSettings>(), devices);
            var key = (_layoutEditorProfileKey, category);
            var preview = source ?? new WirelessBatteryWidgetSettings(DeviceCategory: category);
            if (_batteryPaletteChoices.TryGetValue(key, out var choice))
            {
                // A new layout, undo or a taskbar edit supersedes a previous draft.
                if (choice.Source != source || (_layoutPlacementTool is null && selected is not null &&
                    ReferenceEquals(selected.Settings, source))) _batteryPaletteChoices.Remove(key);
                else preview = preview with { IconStyle = choice.Style };
            }

            item.BatteryStyleRequested = style => ChangeBatteryPaletteStyle(category, source, style);
            if (item.SetBatteryPreview(preview)) LayoutPaletteView.RefreshPreview(item);
        }
    }

    internal static WirelessBatteryWidgetSettings? ResolveBatterySource(
        WirelessDeviceCategory category, WirelessBatteryWidgetSettings? selected,
        IEnumerable<WirelessBatteryWidgetSettings> widgets, IReadOnlyList<WirelessDeviceBatteryInfo> devices)
    {
        bool Matches(WirelessBatteryWidgetSettings settings)
        {
            if (settings.MatchMode == WirelessBatteryMatchMode.ByCategory) return settings.DeviceCategory == category;
            // A specific device with no known category must not take over the automatic card.
            if (category == WirelessDeviceCategory.Any) return false;
            var target = ComponentLayoutSurface.MatchWirelessDevice(new WirelessBatterySettings(
                settings.MatchMode, settings.DeviceCategory, settings.TargetDeviceKey, settings.TargetDeviceName), devices);
            return (target?.ResolveCategory() ?? settings.DeviceCategory) == category;
        }

        return selected is not null && Matches(selected) ? selected : widgets.FirstOrDefault(Matches);
    }

    private void ChangeBatteryPaletteStyle(WirelessDeviceCategory category, WirelessBatteryWidgetSettings? source,
        WirelessBatteryIconStyle style)
    {
        var key = (_layoutEditorProfileKey, category);
        if (_layoutPlacementTool is null && _layoutEditorSelection?.Model is LayoutWidgetElement
            { Settings: WirelessBatteryWidgetSettings selected } widget && selected == source)
        {
            _batteryPaletteChoices.Remove(key);
            UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { IconStyle = style });
            return;
        }

        _batteryPaletteChoices[key] = (source, style);
        SyncBatteryPalette();
        if (_layoutWidgetSettings is WirelessBatteryWidgetSettings pending && pending.DeviceCategory == category)
        {
            _layoutWidgetSettings = pending with { IconStyle = style };
        }
    }

    private WirelessBatteryWidgetSettings PaletteBatterySettings(WirelessDeviceCategory category, bool preview = false)
    {
        var settings = _layoutEditorViewModel?.Palette.FirstOrDefault(item => item.BatteryCategory == category)?.BatteryPreview
            ?? new WirelessBatteryWidgetSettings(DeviceCategory: category);
        // An existing device can supply the look, never its physical binding for a new category widget.
        return preview ? settings : settings with
        {
            MatchMode = WirelessBatteryMatchMode.ByCategory, DeviceCategory = category,
            TargetDeviceKey = null, TargetDeviceName = null, CombinedSize = null
        };
    }

    internal static WirelessDeviceBatterySnapshot BatteryPaletteSnapshot(
        WirelessBatteryWidgetSettings settings, WirelessDeviceBatterySnapshot live)
    {
        if (settings.MatchMode == WirelessBatteryMatchMode.SpecificDevice ||
            live.Devices.Any(device => settings.DeviceCategory == WirelessDeviceCategory.Any ||
                device.ResolveCategory() == settings.DeviceCategory)) return live;
        return BatterySamples;
    }

    private void RefreshBatteryPreviews()
    {
        if (LayoutEditorPage.Visibility != Visibility.Visible) return;
        SyncBatteryPalette();
        var snapshot = _wirelessBatteryPluginService.CurrentSnapshot;
        var settings = _wirelessBatteryPluginService.CurrentSettings;
        foreach (var surface in _layoutPreviewSurfaces)
        {
            surface.SetWirelessBatterySettings(settings);
            surface.SetWirelessBatterySnapshot(snapshot);
        }
        foreach (var (surface, battery) in _batteryPaletteSurfaces)
        {
            surface.SetWirelessBatterySettings(settings);
            surface.SetWirelessBatterySnapshot(BatteryPaletteSnapshot(battery, snapshot));
        }
    }
}
