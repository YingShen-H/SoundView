using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Containers;

public sealed record CollapseContainerSettings(
    int TriggerThicknessDip = 6,
    int ProximityDip = 72,
    ComponentAnimationSettings? Animation = null) : IComponentSettings
{
    public string TypeId => ComponentTypeIds.CollapseContainer;
    public ComponentAnimationSettings EffectiveAnimation => Animation ?? new();
}
