using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AFMedia.Layout.Models;

namespace AFMedia.LayoutEditor.Wpf.ViewModels;

/// <summary>
/// Observable tree projection for containers, slots and functional components.
/// The immutable layout element remains the source of truth; this type owns only
/// editor selection and expansion state.
/// </summary>
public sealed partial class LayoutTreeItemViewModel : ObservableObject
{
    public LayoutTreeItemViewModel(
        string id,
        string labelResourceKey,
        string displayName,
        LayoutEditorNodeKind kind,
        object? model,
        LayoutTreeItemViewModel? parent = null,
        string? iconGlyph = null,
        string? tooltipText = null,
        bool canRemove = true)
    {
        InstanceId = id;
        LabelResourceKey = labelResourceKey;
        DisplayName = displayName;
        Kind = kind;
        Model = model;
        Parent = parent;
        IconGlyph = iconGlyph ?? ResolveDefaultIcon(kind);
        TooltipText = string.IsNullOrWhiteSpace(tooltipText) ? displayName : tooltipText;
        CanRemove = canRemove;
    }

    public string InstanceId { get; }
    public string LabelResourceKey { get; }
    public string DisplayName { get; }
    public LayoutEditorNodeKind Kind { get; }
    public object? Model { get; }
    public LayoutTreeItemViewModel? Parent { get; }
    public string IconGlyph { get; }
    public string TooltipText { get; }
    public bool CanRemove { get; }
    public bool IsSlot => Kind == LayoutEditorNodeKind.Slot;
    public ObservableCollection<LayoutTreeItemViewModel> Children { get; } = [];

    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    private bool isExpanded = true;

    [ObservableProperty]
    private bool isEnabled = true;

    private static string ResolveDefaultIcon(LayoutEditorNodeKind kind) => kind switch
    {
        LayoutEditorNodeKind.Container => "\uE737",
        LayoutEditorNodeKind.Slot => "\uE8A0",
        LayoutEditorNodeKind.CollapseContainer => "\uE740",
        _ => "\uE7C3"
    };
}

public enum LayoutEditorNodeKind
{
    Container,
    Slot,
    Widget,
    CollapseContainer
}
