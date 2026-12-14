using AFMedia.Components.Abstractions;

namespace AFMedia.Components.Plugins;

/// <summary>
/// Independent component registry dedicated to plugin-provided widgets.
/// </summary>
public sealed class PluginComponentRegistry : IComponentRegistry
{
    private static readonly IReadOnlyList<IComponentDefinition> Definitions =
    [
        new WirelessBatteryDefinition()
    ];

    private static readonly IReadOnlyDictionary<string, IComponentDefinition> DefinitionsById =
        Definitions.ToDictionary(
            definition => definition.Metadata.TypeId,
            StringComparer.Ordinal);

    public IReadOnlyList<IComponentDefinition> Items => Definitions;

    public bool TryGet(string typeId, out IComponentDefinition definition)
    {
        return DefinitionsById.TryGetValue(typeId, out definition!);
    }
}
