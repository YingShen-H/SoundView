using CommunityToolkit.Mvvm.ComponentModel;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Layout.Models;

namespace AFMedia.LayoutEditor.Wpf.ViewModels;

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
        DisplayName = displayName;
        Description = description;
    }

    public IComponentDefinition Definition { get; }
    public ComponentMetadata Metadata => Definition.Metadata;
    public string TypeId => Metadata.TypeId;
    public ComponentCategory Category => Metadata.Category;
    public string NameResourceKey => Metadata.NameResourceKey;
    public string DescriptionResourceKey => Metadata.DescriptionResourceKey;
    public string Token { get; }
    public string DisplayName { get; }
    public string Description { get; }
    public bool IsContainer => Definition.Kind == ComponentKind.Container;
    public WirelessDeviceCategory? BatteryCategory { get; init; }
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

public sealed record ComponentPaletteGroupViewModel(
    ComponentCategory Category,
    string DisplayName,
    IReadOnlyList<ComponentPaletteItemViewModel> Items)
{
    public IReadOnlyList<ComponentPaletteRowViewModel> Rows { get; } = BuildRows(Items);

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
