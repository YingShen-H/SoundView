using AFMedia.Components.Abstractions;
using AFMedia.Layout.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AFMedia.Components.Wpf.Composition;

public sealed partial class ContainerHostViewModel : ObservableObject
{
    public ContainerHostViewModel(
        string instanceId,
        IComponentSettings settings,
        object model,
        IReadOnlyList<ComponentViewModelBase> primary,
        IReadOnlyList<ComponentViewModelBase> secondary,
        IReadOnlyList<ComponentViewModelBase>? triggered = null)
    {
        InstanceId = instanceId;
        Settings = settings;
        Model = model;
        Primary = primary;
        Secondary = secondary;
        Triggered = triggered ?? [];
    }

    public string InstanceId { get; }
    public IComponentSettings Settings { get; }
    public object Model { get; }
    public IReadOnlyList<ComponentViewModelBase> Primary { get; }
    public IReadOnlyList<ComponentViewModelBase> Secondary { get; }
    public IReadOnlyList<ComponentViewModelBase> Triggered { get; }

    [ObservableProperty]
    private bool isPointerNear;

    [ObservableProperty]
    private bool isExpanded;

    [ObservableProperty]
    private int activeSlotIndex = -1;

    [ObservableProperty]
    private int transitionVersion;
}

public sealed record LayoutCompositionViewModel(
    LayoutProfile Profile,
    IReadOnlyList<ContainerHostViewModel> Containers,
    IReadOnlyList<ContainerHostViewModel> CollapseContainers,
    IReadOnlyDictionary<string, ComponentViewModelBase> Components);
