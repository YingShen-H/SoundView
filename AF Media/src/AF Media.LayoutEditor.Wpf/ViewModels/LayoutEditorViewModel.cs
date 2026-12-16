using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AFMedia.Components;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Layout.Editing;
using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;

namespace AFMedia.LayoutEditor.Wpf.ViewModels;

/// <summary>
/// Editor state coordinator for the WPF editor. It owns the session, selection,
/// tree and palette projections; canvas input remains in the existing WPF
/// controls and submits mutations through <see cref="LayoutEditorSession"/>.
/// </summary>
public sealed partial class LayoutEditorViewModel : ObservableObject, IDisposable
{
    private readonly IComponentRegistry _registry;
    private readonly IComponentSettingsMapper _settingsMapper;
    private readonly Func<string, string> _localize;
    private readonly Func<string, bool>? _isComponentAvailable;
    private LayoutDocument _lastDocument;
    private bool _selectionChanging;
    private bool _disposed;

    public LayoutEditorViewModel(
        LayoutDocument document,
        IComponentRegistry? registry = null,
        Func<string, string>? localize = null,
        LayoutProfileKey profileKey = LayoutProfileKey.Horizontal,
        IComponentSettingsMapper? settingsMapper = null,
        Func<string, bool>? isComponentAvailable = null)
    {
        _registry = registry ?? CompositeComponentRegistry.CreateDefault();
        _settingsMapper = settingsMapper ?? new Schema5ComponentSettingsMapper(_registry);
        _localize = localize ?? (key => key);
        _isComponentAvailable = isComponentAvailable;
        Inspector = new LayoutInspectorViewModel(_localize);
        Session = new LayoutEditorSession(document, profileKey);
        _lastDocument = document;
        ProfileKey = profileKey;
        Session.StateChanged += Session_OnStateChanged;
        RebuildPalette();
        RebuildTree();
    }

    public void RefreshPaletteAvailability() => RebuildPalette();

    public bool SetConnectedBatteryDevices(IEnumerable<PaletteBatteryDevice> devices)
    {
        var group = PaletteGroups.FirstOrDefault(group => group.IsBatteryGroup);
        if (group?.Carousel is not { } carousel) return false;
        var cards = group.ConnectedDevices;
        var byKey = devices.Where(device => !string.IsNullOrWhiteSpace(device.Key))
            .DistinctBy(device => device.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(device => device.Key, StringComparer.OrdinalIgnoreCase);

        // Keep stable cards in place, even if the next snapshot arrives in a different order.
        var changed = false;
        for (var index = cards.Count - 1; index >= 0; index--)
        {
            var item = cards[index];
            if (byKey.TryGetValue(item.BatteryDeviceKey!, out var device) &&
                item.BatteryDevice is { } existing && existing.Name == device.Name &&
                existing.Category == device.Category && existing.Via == device.Via)
            {
                byKey.Remove(device.Key);
                continue;
            }

            cards.RemoveAt(index);
            Palette.Remove(item);
            changed = true;
        }

        foreach (var device in byKey.Values)
        {
            var token = $"{ComponentTypeIds.WirelessBattery}|device:{device.Key}";
            var item = new ComponentPaletteItemViewModel(carousel.Definition, token, device.Name,
                _localize("Settings.Layout.BatteryPaletteDeviceHint"))
            {
                BatteryDevice = device,
                BatteryCategory = device.Category,
                BatteryStyles = carousel.BatteryStyles,
                IsArmed = string.Equals(token, ArmedPaletteToken, StringComparison.OrdinalIgnoreCase)
            };
            item.SetBatteryPreview(new WirelessBatteryWidgetSettings(WirelessBatteryMatchMode.SpecificDevice,
                device.Category, device.Key, device.Name));
            Palette.Add(item);
            cards.Add(item);
            changed = true;
        }

        if (changed)
        {
            var labels = PaletteBatteryDevice.Labels(cards.Select(item => item.BatteryDevice!));
            foreach (var card in cards) card.DisplayName = labels[card.BatteryDeviceKey!];
        }
        if (changed || group.ConnectedDevicesHeading.Length == 0)
            group.ConnectedDevicesHeading = string.Format(_localize("Settings.Layout.BatteryPaletteConnected"), cards.Count);
        return changed;
    }

    public LayoutEditorSession Session { get; }
    public ObservableCollection<LayoutTreeItemViewModel> Roots { get; } = [];
    public ObservableCollection<ComponentPaletteItemViewModel> Palette { get; } = [];
    public ObservableCollection<ComponentPaletteGroupViewModel> PaletteGroups { get; } = [];
    public LayoutInspectorViewModel Inspector { get; }
    public LayoutEditorErrorViewModel Error { get; } = new();
    public event EventHandler<LayoutDocumentChangedEventArgs>? DocumentChanged;

    [ObservableProperty]
    private LayoutProfileKey profileKey;

    [ObservableProperty]
    private string? selectedInstanceId;

    [ObservableProperty]
    private int selectedCategoryIndex;

    [ObservableProperty]
    private string? armedPaletteToken;

    public bool CanUndo => Session.CanUndo;
    public bool CanRedo => Session.CanRedo;
    public LayoutProfile CurrentProfile => Session.Document.Get(ProfileKey);

    partial void OnArmedPaletteTokenChanged(string? value)
    {
        foreach (var item in Palette)
        {
            item.IsArmed = !string.IsNullOrWhiteSpace(value) &&
                string.Equals(item.Token, value, StringComparison.Ordinal);
        }
    }

    public void SelectProfile(LayoutProfileKey key)
    {
        if (ProfileKey == key) return;
        ProfileKey = key;
        Session.SelectProfile(key);
        SelectedInstanceId = null;
    }

    public void SelectNode(string? instanceId)
    {
        var normalized = string.IsNullOrWhiteSpace(instanceId) ? null : instanceId;
        if (string.Equals(SelectedInstanceId, normalized, StringComparison.Ordinal) &&
            string.Equals(Session.SelectedInstanceId, normalized, StringComparison.Ordinal))
        {
            RefreshInspector();
            MarkSelected(Roots);
            return;
        }

        SelectedInstanceId = normalized;
        // Selection is editor-only state. Do not rebuild the bound tree while
        // WPF is generating TreeViewItem containers for the selection event.
        _selectionChanging = true;
        try
        {
            Session.Select(SelectedInstanceId);
        }
        finally
        {
            _selectionChanging = false;
        }
        RefreshInspector();
        MarkSelected(Roots);
    }

    public bool TryApply(Func<LayoutDocument, LayoutDocument?> mutation) => Session.TryApply(mutation);

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (Session.Undo()) RefreshProjections();
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (Session.Redo()) RefreshProjections();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Session.StateChanged -= Session_OnStateChanged;
    }

    private void Session_OnStateChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (_selectionChanging)
        {
            Error.Set(Session.LastError, Session.LastError is null ? null : "Settings.Layout.EditorAddFailed");
            return;
        }
        if (_lastDocument != Session.Document)
        {
            var previous = _lastDocument;
            _lastDocument = Session.Document;
            DocumentChanged?.Invoke(this, new LayoutDocumentChangedEventArgs(previous, Session.Document));
        }
        RefreshProjections();
    }

    private void RefreshProjections()
    {
        RebuildTree();
        RefreshInspector();
        Error.Set(Session.LastError, Session.LastError is null ? null : "Settings.Layout.EditorAddFailed");
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CurrentProfile));
    }

    private void RebuildPalette()
    {
        var preservedCategoryIndex = Math.Max(0, SelectedCategoryIndex);
        Palette.Clear();
        foreach (var definition in _registry.Items.OrderBy(x => x.Metadata.SortOrder))
        {
            if (definition.Metadata.TypeId == ComponentTypeIds.Metrics)
            {
                continue;
            }

            if (_isComponentAvailable is not null &&
                !_isComponentAvailable(definition.Metadata.TypeId))
            {
                continue;
            }

            if (definition.Metadata.TypeId == ComponentTypeIds.PlaybackCommand)
            {
                foreach (var command in new[]
                {
                    MediaCommandKind.Previous,
                    MediaCommandKind.PlayPause,
                    MediaCommandKind.Next,
                    MediaCommandKind.SelectSource
                })
                {
                    AddPaletteItem(
                        definition,
                        $"{ComponentTypeIds.PlaybackCommand}|{(int)command}",
                        GetCommandResourceKey(command));
                }
                continue;
            }

            if (definition.Metadata.TypeId == ComponentTypeIds.MediaText)
            {
                foreach (var kind in new[]
                {
                    MediaTextKind.Title,
                    MediaTextKind.Artist,
                    MediaTextKind.TitleAndArtist
                })
                {
                    AddPaletteItem(
                        definition,
                        $"{ComponentTypeIds.MediaText}|{(int)kind}",
                        GetMediaTextResourceKey(kind));
                }
                continue;
            }

            if (definition.Metadata.TypeId == ComponentTypeIds.Lyrics)
            {
                foreach (var mode in Enum.GetValues<LyricsDisplayMode>())
                {
                    AddPaletteItem(
                        definition,
                        $"{ComponentTypeIds.Lyrics}|{(int)mode}",
                        GetLyricsDisplayResourceKey(mode));
                }
                continue;
            }

            if (definition.Metadata.TypeId == ComponentTypeIds.WirelessBattery)
            {
                AddPaletteItem(definition, $"{ComponentTypeIds.WirelessBattery}|0",
                    "Settings.Layout.BatteryPaletteAutomatic", WirelessDeviceCategory.Any);
                continue;
            }

            var token = definition.Metadata.TypeId switch
            {
                ComponentTypeIds.StaticContainer => "container:static",
                ComponentTypeIds.HoverSwitchContainer => "container:hover",
                ComponentTypeIds.CollapseContainer => "container:edge",
                ComponentTypeIds.OutputDevice => $"{ComponentTypeIds.PlaybackCommand}|{(int)MediaCommandKind.SelectOutputDevice}",
                ComponentTypeIds.InputDevice => $"{ComponentTypeIds.PlaybackCommand}|{(int)MediaCommandKind.SelectInputDevice}",
                ComponentTypeIds.Volume => $"{ComponentTypeIds.PlaybackCommand}|{(int)MediaCommandKind.AdjustVolume}",
                _ => definition.Metadata.TypeId
            };
            AddPaletteItem(definition, token, definition.Metadata.NameResourceKey);
        }

        PaletteGroups.Clear();
        // Container definitions and the separator use two legacy enum values but
        // intentionally share one visible Layout tab in the editor.
        var groupsByCategory = Palette
            .GroupBy(x => NormalizePaletteCategory(x.Category))
            .ToDictionary(group => group.Key);
        // Keep the fixed two-row palette aligned with the visual order used by
        // the settings preview: controls, audio, system on top; layout and
        // media information, plus an independent plugin library tab, on the second row.
        foreach (var category in new[]
        {
            ComponentCategory.Playback,
            ComponentCategory.Audio,
            ComponentCategory.System,
            ComponentCategory.Layout,
            ComponentCategory.Media,
            ComponentCategory.Plugin
        })
        {
            if (groupsByCategory.TryGetValue(category, out var group))
            {
                PaletteGroups.Add(new ComponentPaletteGroupViewModel(
                    category,
                    _localize(GetCategoryResourceKey(category)),
                    group.ToArray()));
            }
        }

        SetConnectedBatteryDevices([]);
        OnArmedPaletteTokenChanged(ArmedPaletteToken);
        if (PaletteGroups.Count > 0)
        {
            SelectedCategoryIndex = Math.Clamp(preservedCategoryIndex, 0, PaletteGroups.Count - 1);
        }
    }

    private static ComponentCategory NormalizePaletteCategory(ComponentCategory category) =>
        category is ComponentCategory.Container or ComponentCategory.Layout
            ? ComponentCategory.Layout
            : category;

    private void AddPaletteItem(
        IComponentDefinition definition,
        string token,
        string nameResourceKey,
        WirelessDeviceCategory? batteryCategory = null) =>
        Palette.Add(new ComponentPaletteItemViewModel(
            definition,
            token,
            _localize(nameResourceKey),
            _localize(batteryCategory == WirelessDeviceCategory.Any
                ? "Settings.Layout.BatteryPaletteAutomaticDescription" : definition.Metadata.DescriptionResourceKey))
        {
            BatteryCategory = batteryCategory,
            BatteryStyles = batteryCategory.HasValue ? Enum.GetValues<WirelessBatteryIconStyle>()
                .ToDictionary(style => style, style => _localize($"Settings.Layout.PropertyBatteryStyle{style}")) : null
        });

    private static string GetCommandResourceKey(MediaCommandKind command) => command switch
    {
        MediaCommandKind.Previous => "Main.Control.Previous",
        MediaCommandKind.Next => "Main.Control.Next",
        MediaCommandKind.SelectSource => "Main.Menu.ShowSource",
        MediaCommandKind.AdjustVolume => "Main.Volume.Current",
        MediaCommandKind.SelectOutputDevice => "Main.Device.Output",
        MediaCommandKind.SelectInputDevice => "Main.Device.Input",
        _ => "Main.Control.Play"
    };

    private static string GetLyricsDisplayResourceKey(LyricsDisplayMode mode) => mode switch
    {
        LyricsDisplayMode.CurrentLine => "Settings.Layout.PropertyLyricsCurrentLine",
        LyricsDisplayMode.FloatingThreeLine => "Settings.Layout.PropertyLyricsFloatingThreeLine",
        _ => "Settings.Layout.PropertyLyricsCurrentAndNext"
    };

    private static string GetMediaTextResourceKey(MediaTextKind kind) => kind switch
    {
        MediaTextKind.Artist => "Settings.Layout.PropertyTextArtist",
        MediaTextKind.Source => "Settings.Layout.PropertyTextSource",
        MediaTextKind.TitleAndArtist => "Settings.Layout.PropertyTextTitleAndArtist",
        _ => "Settings.Layout.PropertyTextTitle"
    };

    private static string GetWirelessDeviceCategoryResourceKey(WirelessDeviceCategory category) => category switch
    {
        WirelessDeviceCategory.Mouse => "Settings.Layout.PropertyBatteryCategoryMouse",
        WirelessDeviceCategory.Headset => "Settings.Layout.PropertyBatteryCategoryHeadset",
        WirelessDeviceCategory.Earbuds => "Settings.Layout.PropertyBatteryCategoryEarbuds",
        WirelessDeviceCategory.Keyboard => "Settings.Layout.PropertyBatteryCategoryKeyboard",
        WirelessDeviceCategory.Gamepad => "Settings.Layout.PropertyBatteryCategoryGamepad",
        WirelessDeviceCategory.Speaker => "Settings.Layout.PropertyBatteryCategorySpeaker",
        WirelessDeviceCategory.Microphone => "Settings.Layout.PropertyBatteryCategoryMicrophone",
        WirelessDeviceCategory.Phone => "Settings.Layout.PropertyBatteryCategoryPhone",
        _ => "Settings.Layout.BatteryPaletteAutomatic"
    };

    private static string GetCategoryResourceKey(ComponentCategory category) => category switch
    {
        ComponentCategory.Container => "Settings.Layout.CategoryLayout",
        ComponentCategory.Media => "Settings.Layout.CategoryMedia",
        ComponentCategory.Playback => "Settings.Layout.CategoryControls",
        ComponentCategory.Audio => "Settings.Layout.CategoryAudio",
        ComponentCategory.System => "Settings.Layout.CategorySystem",
        ComponentCategory.Plugin => "Settings.Layout.CategoryPlugins",
        _ => "Settings.Layout.CategoryLayout"
    };

    private void RebuildTree()
    {
        Roots.Clear();
        var profile = CurrentProfile;
        foreach (var container in profile.Containers)
        {
            AddContainer(Roots, container, null);
        }
        foreach (var collapse in profile.CollapseContainers)
        {
            var label = _localize("Settings.Layout.ContainerAutoCollapse");
            var item = new LayoutTreeItemViewModel(
                collapse.InstanceId,
                "Settings.Layout.ContainerAutoCollapse",
                label,
                LayoutEditorNodeKind.CollapseContainer,
                collapse,
                iconGlyph: "\uE740",
                tooltipText: label,
                canRemove: true);
            AddSlot(item, collapse.ExpandedSlot);
            Roots.Add(item);
        }
        MarkSelected(Roots);
    }

    private void AddContainer(
        ICollection<LayoutTreeItemViewModel> items,
        LayoutContainerElement container,
        LayoutTreeItemViewModel? parent)
    {
        if (container.ContainerKind == LayoutContainerKind.HoverSwitch)
        {
            // Expose the content states directly; the switching owner remains in the document only.
            var leaveLabel = _localize("Settings.Layout.EditorLeaveContent");
            var leave = new LayoutTreeItemViewModel(
                container.InstanceId,
                "Settings.Layout.EditorLeaveContent",
                leaveLabel,
                LayoutEditorNodeKind.Container,
                container,
                parent,
                iconGlyph: "\uE8A0",
                tooltipText: leaveLabel,
                canRemove: true);
            AddSlotChildren(leave, container.PrimarySlot);
            items.Add(leave);
            items.Add(BuildSlot(parent, container.SecondarySlot,
                "Settings.Layout.EditorNearContent",
                LayoutSlotGeometry.GetSelectionId(container.InstanceId, LayoutSlotKind.Secondary)));
            items.Add(BuildSlot(parent, container.TriggeredSlot ?? LayoutSlot.Empty("triggered"),
                "Settings.Layout.EditorTriggeredContent",
                LayoutSlotGeometry.GetSelectionId(container.InstanceId, LayoutSlotKind.Triggered)));
            return;
        }

        var staticLabel = _localize("Settings.Layout.ContainerStatic");
        var item = new LayoutTreeItemViewModel(
            container.InstanceId,
            "Settings.Layout.ContainerStatic",
            staticLabel,
            LayoutEditorNodeKind.Container,
            container,
            parent,
            iconGlyph: "\uE737",
            tooltipText: staticLabel,
            canRemove: true);
        AddSlot(item, container.PrimarySlot, "Settings.Layout.EditorContent");
        items.Add(item);
    }

    private void AddSlot(
        LayoutTreeItemViewModel parent,
        LayoutSlot slot,
        string? labelResourceKey = null) =>
        parent.Children.Add(BuildSlot(parent, slot, labelResourceKey));

    private LayoutTreeItemViewModel BuildSlot(
        LayoutTreeItemViewModel? parent,
        LayoutSlot slot,
        string? labelResourceKey,
        string? selectionId = null)
    {
        var resolvedId = selectionId ?? slot.SlotId;
        var displayName = _localize(labelResourceKey ?? "Settings.Layout.EditorContent");
        var tooltipText = parent is not null ? $"{parent.DisplayName} · {displayName}" : displayName;
        var isIndependentSlot = LayoutSlotGeometry.TryParseSelectionId(resolvedId, out _, out _);
        var slotItem = new LayoutTreeItemViewModel(
            resolvedId,
            labelResourceKey ?? "Settings.Layout.EditorContent",
            displayName,
            LayoutEditorNodeKind.Slot,
            slot,
            parent,
            iconGlyph: "\uE8A0",
            tooltipText: tooltipText,
            canRemove: isIndependentSlot);
        AddSlotChildren(slotItem, slot);
        return slotItem;
    }

    private void AddSlotChildren(LayoutTreeItemViewModel slotItem, LayoutSlot slot)
    {
        foreach (var child in slot.Children)
        {
            switch (child)
            {
                case LayoutWidgetElement widget:
                    var widgetName = ResolveWidgetName(widget);
                    var tooltipText = $"{slotItem.DisplayName} · {widgetName}";
                    slotItem.Children.Add(new LayoutTreeItemViewModel(
                        widget.InstanceId,
                        $"Component:{widget.TypeId}",
                        widgetName,
                        LayoutEditorNodeKind.Widget,
                        widget,
                        slotItem,
                        iconGlyph: "\uE7C3",
                        tooltipText: tooltipText,
                        canRemove: true));
                    break;
                case LayoutContainerElement nested:
                    AddContainer(slotItem.Children, nested, slotItem);
                    break;
            }
        }
    }

    private string ResolveWidgetName(LayoutWidgetElement widget)
    {
        return widget.Settings switch
        {
            CommandWidgetSettings command => _localize(GetCommandResourceKey(command.Command)),
            MediaTextWidgetSettings text when widget.TypeId == ComponentTypeIds.MediaText =>
                _localize(GetMediaTextResourceKey(text.TextKind)),
            LyricsWidgetSettings lyrics when widget.TypeId == ComponentTypeIds.Lyrics =>
                _localize(GetLyricsDisplayResourceKey(lyrics.DisplayMode)),
            WirelessBatteryWidgetSettings battery when widget.TypeId == ComponentTypeIds.WirelessBattery =>
                FormatWirelessBatteryWidgetName(battery),
            _ when _settingsMapper.TryMapSettings(widget, out var settings) &&
                   _registry.TryGet(settings.TypeId, out var definition) =>
                _localize(definition.Metadata.NameResourceKey),
            _ => widget.TypeId
        };
    }

    private string FormatWirelessBatteryWidgetName(WirelessBatteryWidgetSettings battery)
    {
        var baseTitle = _localize("Settings.LayoutWidget.WirelessBatteryTitle");
        if (battery.MatchMode == WirelessBatteryMatchMode.ByCategory && battery.DeviceCategory == WirelessDeviceCategory.Any)
        {
            return _localize("Settings.Layout.BatteryPaletteAutomatic");
        }

        if (battery.MatchMode == WirelessBatteryMatchMode.SpecificDevice &&
            !string.IsNullOrWhiteSpace(battery.TargetDeviceName))
        {
            return $"{baseTitle} · {battery.TargetDeviceName}";
        }

        return battery.DeviceCategory == WirelessDeviceCategory.Any
            ? baseTitle
            : $"{baseTitle} · {_localize(GetWirelessDeviceCategoryResourceKey(battery.DeviceCategory))}";
    }

    private void RefreshInspector()
    {
        var model = SelectedInstanceId is null
            ? null
            : LayoutElementQueryService.Find(CurrentProfile, SelectedInstanceId);
        if (model is LayoutWidgetElement widget &&
            _settingsMapper.TryMapSettings(widget, out var mappedSettings) &&
            _registry.TryGet(mappedSettings.TypeId, out var definition))
        {
            var grid = LayoutGridSettings.Normalize(CurrentProfile.Grid);
            var context = new ComponentMeasureContext(
                grid.Columns,
                grid.Rows,
                grid.CellSizeDip,
                CurrentProfile.LayoutMode == PlayerLayoutMode.Vertical);
            var settings = mappedSettings;
            Inspector.SetSelection(
                widget.InstanceId,
                widget,
                definition.Measure(settings, context),
                definition.Validate(settings));
            return;
        }
        Inspector.SetSelection(SelectedInstanceId, model);
    }

    private void MarkSelected(IEnumerable<LayoutTreeItemViewModel> items)
    {
        foreach (var item in items)
        {
            item.IsSelected = string.Equals(item.InstanceId, SelectedInstanceId, StringComparison.Ordinal);
            MarkSelected(item.Children);
        }
    }
}

public sealed class LayoutDocumentChangedEventArgs(
    LayoutDocument previous,
    LayoutDocument current) : EventArgs
{
    public LayoutDocument Previous { get; } = previous;
    public LayoutDocument Current { get; } = current;
}
