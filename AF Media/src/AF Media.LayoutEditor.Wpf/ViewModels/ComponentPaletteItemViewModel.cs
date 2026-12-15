using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Layout.Models;

namespace AFMedia.LayoutEditor.Wpf.ViewModels;

public sealed record PaletteBatteryDevice(string Key, string Name, WirelessDeviceCategory Category, string? Via = null)
{
    // Device keys can be long hardware paths. Use the transport or a stable number in the UI.
    public static IReadOnlyDictionary<string, string> Labels(IEnumerable<PaletteBatteryDevice> devices)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in devices.GroupBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var duplicate = group.Count() > 1;
            var useConnection = duplicate && group.All(device => !string.IsNullOrWhiteSpace(device.Via)) &&
                group.Select(device => device.Via).Distinct(StringComparer.OrdinalIgnoreCase).Count() == group.Count();
            var index = 0;
            foreach (var device in group.OrderBy(device => device.Key, StringComparer.OrdinalIgnoreCase))
            {
                var suffix = useConnection ? device.Via : (++index).ToString();
                labels[device.Key] = duplicate ? $"{device.Name} · {suffix}" : device.Name;
            }
        }
        return labels;
    }
}

/// <summary>
/// Palette metadata is independent from WPF controls. The host decides how a
/// token is rendered and the constraint service decides whether placement is valid.
/// </summary>
public sealed partial class ComponentPaletteItemViewModel : ObservableObject
{
    public ComponentPaletteItemViewModel(
        IComponentDefinition definition,
        string token,
        string displayName,
        string description)
    {
        Definition = definition;
        Token = token;
        this.displayName = displayName;
        Description = description;
    }

    public IComponentDefinition Definition { get; }
    public ComponentMetadata Metadata => Definition.Metadata;
    public string TypeId => Metadata.TypeId;
    public ComponentCategory Category => Metadata.Category;
    public string NameResourceKey => Metadata.NameResourceKey;
    public string DescriptionResourceKey => Metadata.DescriptionResourceKey;
    public string Token { get; }
    [ObservableProperty] private string displayName;
    public string Description { get; }
    public bool IsContainer => Definition.Kind == ComponentKind.Container;
    public WirelessDeviceCategory? BatteryCategory { get; init; }
    public PaletteBatteryDevice? BatteryDevice { get; init; }
    public string? BatteryDeviceKey => BatteryDevice?.Key;
    public IReadOnlyDictionary<WirelessBatteryIconStyle, string>? BatteryStyles { get; init; }
    public WirelessBatteryWidgetSettings? BatteryPreview { get; private set; }
    public Action<WirelessBatteryIconStyle>? BatteryStyleRequested { get; set; }

    // Programmatic refresh (including undo) must not write the selection back to the document.
    public WirelessBatteryIconStyle BatteryIconStyle
    {
        get => BatteryPreview?.IconStyle ?? WirelessBatteryIconStyle.Plain;
        set
        {
            if (value != BatteryIconStyle) BatteryStyleRequested?.Invoke(value);
        }
    }

    public bool SetBatteryPreview(WirelessBatteryWidgetSettings settings)
    {
        if (BatteryPreview == settings) return false;
        BatteryPreview = settings;
        OnPropertyChanged(nameof(BatteryIconStyle));
        return true;
    }

    [ObservableProperty]
    private bool isArmed;

    public bool IsLong
    {
        get
        {
            if (BatteryCategory.HasValue) return true;
            var measurement = Definition.Measure(
                Definition.CreateDefaultSettings(),
                new ComponentMeasureContext(48, 24, 8, false));
            return measurement.PreferredWidth >= Math.Max(1, measurement.PreferredHeight) * 1.5;
        }
    }

    public bool Supports(LayoutProfile profile) => profile.LayoutMode switch
    {
        PlayerLayoutMode.Vertical => Metadata.SupportsVertical,
        _ => Metadata.SupportsHorizontal
    };
}

public sealed partial class ComponentPaletteGroupViewModel(
    ComponentCategory category,
    string displayName,
    IReadOnlyList<ComponentPaletteItemViewModel> items) : ObservableObject
{
    public ComponentCategory Category { get; } = category;
    public string DisplayName { get; } = displayName;
    public ComponentPaletteItemViewModel? Carousel { get; } = items.FirstOrDefault(item => item.BatteryCategory.HasValue);
    public bool IsBatteryGroup => Carousel is not null;
    public IReadOnlyList<ComponentPaletteRowViewModel> Rows { get; } = BuildRows(items);
    public ObservableCollection<ComponentPaletteItemViewModel> ConnectedDevices { get; } = [];
    [ObservableProperty] private string connectedDevicesHeading = string.Empty;
    public IReadOnlyList<ComponentPaletteItemViewModel> Items =>
        ConnectedDevices.Count == 0 ? items : [.. items, .. ConnectedDevices];

    private static IReadOnlyList<ComponentPaletteRowViewModel> BuildRows(
        IReadOnlyList<ComponentPaletteItemViewModel> items)
    {
        var rows = new List<ComponentPaletteRowViewModel>();
        var shortItems = items.Where(item => !item.IsLong).ToArray();
        for (var index = 0; index < shortItems.Length; index += 3)
        {
            rows.Add(new ComponentPaletteRowViewModel(
                false,
                shortItems.Skip(index).Take(3).ToArray()));
        }

        foreach (var item in items.Where(item => item.IsLong))
        {
            rows.Add(new ComponentPaletteRowViewModel(true, [item]));
        }

        return rows;
    }
}

public sealed record ComponentPaletteRowViewModel(
    bool IsLong,
    IReadOnlyList<ComponentPaletteItemViewModel> Items);
