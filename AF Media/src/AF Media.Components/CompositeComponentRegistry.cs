using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn;
using AFMedia.Components.Plugins;

namespace AFMedia.Components;

/// <summary>
/// Combines multiple independent component registries (such as built-in and
/// plugin component libraries) into a unified lookup surface.
/// </summary>
public sealed class CompositeComponentRegistry : IComponentRegistry
{
    private readonly IReadOnlyList<IComponentDefinition> _items;
    private readonly IReadOnlyDictionary<string, IComponentDefinition> _itemsById;

    public CompositeComponentRegistry(params IComponentRegistry[] registries)
        : this((IEnumerable<IComponentRegistry>)registries)
    {
    }

    public CompositeComponentRegistry(IEnumerable<IComponentRegistry> registries)
    {
        ArgumentNullException.ThrowIfNull(registries);
        var list = new List<IComponentDefinition>();
        var byId = new Dictionary<string, IComponentDefinition>(StringComparer.Ordinal);
        foreach (var registry in registries)
        {
            if (registry is null)
            {
                continue;
            }

            foreach (var definition in registry.Items)
            {
                if (byId.TryAdd(definition.Metadata.TypeId, definition))
                {
                    list.Add(definition);
                }
            }
        }

        _items = list;
        _itemsById = byId;
    }

    public static CompositeComponentRegistry CreateDefault() =>
        new(new BuiltInComponentRegistry(), new PluginComponentRegistry());

    public IReadOnlyList<IComponentDefinition> Items => _items;

    public bool TryGet(string typeId, out IComponentDefinition definition) =>
        _itemsById.TryGetValue(typeId, out definition!);
}
