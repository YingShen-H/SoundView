using AFMedia.Layout.Ports;

namespace AFMedia.Layout.Widgets;

public sealed class CompositeWidgetCatalog : IWidgetCatalog
{
    private readonly IReadOnlyList<WidgetDescriptor> _items;
    private readonly IReadOnlyDictionary<string, WidgetDescriptor> _byId;

    public CompositeWidgetCatalog(params IWidgetCatalog[] catalogs)
    {
        var list = new List<WidgetDescriptor>();
        var byId = new Dictionary<string, WidgetDescriptor>(StringComparer.Ordinal);
        foreach (var catalog in catalogs)
        {
            if (catalog is null)
            {
                continue;
            }

            foreach (var item in catalog.Items)
            {
                if (byId.TryAdd(item.TypeId, item))
                {
                    list.Add(item);
                }
            }
        }

        _items = list;
        _byId = byId;
    }

    public static CompositeWidgetCatalog CreateDefault() =>
        new(new BuiltInWidgetCatalog(), new PluginWidgetCatalog());

    public IReadOnlyList<WidgetDescriptor> Items => _items;

    public bool TryGet(string typeId, out WidgetDescriptor descriptor) =>
        _byId.TryGetValue(typeId, out descriptor!);
}
