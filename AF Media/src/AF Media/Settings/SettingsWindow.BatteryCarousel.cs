using System.Windows;
using System.Windows.Controls;
using AFMedia.Components.Plugins;
using AFMedia.Controls;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.Models;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;

public partial class SettingsWindow
{
    internal readonly record struct CarouselDeviceChoice(string Key, string Name, bool Included, bool Asleep, string? Kind);

    private sealed class CarouselDeviceList : StackPanel
    {
        public CarouselDeviceChoice[]? Choices { get; set; }
        public Button[] IconButtons { get; set; } = [];
    }

    private void AddWirelessBatteryCarouselProperties(
        Panel panel,
        LayoutWidgetElement widget,
        WirelessBatteryWidgetSettings battery)
    {
        AddCheckRow(panel, "Settings.Layout.PropertyBatteryAutoRotate", battery.AutoRotate,
            value => UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { AutoRotate = value }));
        AddSliderRow(panel, "Settings.Layout.PropertyBatteryRotationSeconds", battery.RotationSeconds,
            WirelessBatterySettings.MinimumRotationSeconds, WirelessBatterySettings.MaximumRotationSeconds,
            value => UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { RotationSeconds = value }),
            value => Loc.Get("Settings.Layout.UnitSeconds", value));

        panel.Children.Add(new TextBlock
        {
            Text = Loc.Get("Settings.Layout.PropertyBatteryCarouselDevices"),
            Margin = new Thickness(0, 8, 0, 2),
            TextWrapping = TextWrapping.Wrap
        });
        if (panel.Children[^1] is TextBlock title)
            title.SetResourceReference(TextBlock.FontWeightProperty, "SettingsDisplayFontWeight");

        var list = new CarouselDeviceList();
        PopulateBatteryCarouselDevices(list, widget, battery);
        panel.Children.Add(list);
    }

    private void RefreshBatteryCarouselDevices()
    {
        if (LayoutEditorPage.Visibility != Visibility.Visible ||
            LayoutPropertyHost.Child is not Panel properties ||
            _layoutEditorSelection?.Model is not LayoutWidgetElement { Settings: WirelessBatteryWidgetSettings battery } widget ||
            properties.Children.OfType<CarouselDeviceList>().FirstOrDefault() is not { } list)
        {
            return;
        }

        PopulateBatteryCarouselDevices(list, widget, battery);
        foreach (var button in list.IconButtons)
        {
            RefreshBatteryIconButton(button);
        }
    }

    private void PopulateBatteryCarouselDevices(
        CarouselDeviceList list, LayoutWidgetElement widget, WirelessBatteryWidgetSettings battery)
    {
        var choices = GetCarouselDeviceChoices(battery, _wirelessBatteryPluginService.CurrentSettings,
            _wirelessBatteryPluginService.CurrentSnapshot.Devices);
        if (list.Choices is not null && list.Choices.SequenceEqual(choices)) return;

        list.Choices = choices;
        list.Children.Clear();
        list.IconButtons = [];
        if (choices.Length == 0)
        {
            list.Children.Add(CreateEmptyHint("Settings.Layout.BatteryPaletteEmpty"));
            return;
        }

        var iconButtons = new List<Button>(choices.Length);
        foreach (var choice in choices)
        {
            var row = new Grid { Margin = new Thickness(12, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var check = new CheckBox
            {
                Content = new TextBlock { Text = choice.Name, TextWrapping = TextWrapping.Wrap },
                IsChecked = choice.Included,
                Opacity = choice.Asleep ? 0.6 : 1,
                Margin = new Thickness(0, 2, 8, 2),
                Style = TryFindResource("SettingsCheckBoxStyle") as Style,
                ToolTip = choice.Name
            };
            void SetIncluded(bool included) => UpdateWidget(widget, current =>
                SetCarouselDeviceIncluded((WirelessBatteryWidgetSettings)current, choice.Key, included));
            check.Checked += (_, _) => SetIncluded(true);
            check.Unchecked += (_, _) => SetIncluded(false);
            Grid.SetColumn(check, 0);
            row.Children.Add(check);

            var iconButton = CreateBatteryIconButton(choice.Key, choice.Kind, choice.Name);
            iconButtons.Add(iconButton);
            Grid.SetColumn(iconButton, 1);
            row.Children.Add(iconButton);
            list.Children.Add(row);
        }
        list.IconButtons = iconButtons.ToArray();
    }

    internal static CarouselDeviceChoice[] GetCarouselDeviceChoices(
        WirelessBatteryWidgetSettings battery,
        WirelessBatteryPluginSettings settings,
        IReadOnlyList<WirelessDeviceBatteryInfo> devices)
    {
        var visible = ComponentLayoutSurface.GetCarouselDevices(settings, devices);
        var labels = PaletteBatteryDevice.Labels(visible.Select(device => new PaletteBatteryDevice(
            device.Key, settings.ResolveDisplayName(device), device.ResolveCategory(), device.Via)));
        return visible
            .Select(device =>
            {
                var name = labels[device.Key];
                var excluded = battery.ExcludedDeviceKeys?.Contains(device.Key, StringComparer.OrdinalIgnoreCase) == true;
                return new CarouselDeviceChoice(device.Key, string.IsNullOrWhiteSpace(name) ? device.Key : name,
                    !excluded, device.Asleep, device.Kind);
            })
            .ToArray();
    }

    internal static WirelessBatteryWidgetSettings SetCarouselDeviceIncluded(
        WirelessBatteryWidgetSettings battery, string deviceKey, bool included)
    {
        // Edit the saved exclusions, including devices absent from the latest snapshot.
        var excluded = new HashSet<string>(battery.ExcludedDeviceKeys ?? [], StringComparer.OrdinalIgnoreCase);
        var changed = included ? excluded.Remove(deviceKey) : excluded.Add(deviceKey);
        if (!changed) return battery;
        return battery with { ExcludedDeviceKeys = excluded.Count == 0 ? null : excluded.ToArray() };
    }
}
