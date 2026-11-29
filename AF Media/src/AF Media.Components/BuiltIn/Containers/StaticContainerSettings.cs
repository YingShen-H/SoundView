using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Containers;

public sealed record StaticContainerSettings(
    ComponentFlowOrientation Orientation = ComponentFlowOrientation.Automatic,
    ComponentContentAlignment ContentAlignment = ComponentContentAlignment.Center) : IComponentSettings
{
    public string TypeId => ComponentTypeIds.StaticContainer;
}
