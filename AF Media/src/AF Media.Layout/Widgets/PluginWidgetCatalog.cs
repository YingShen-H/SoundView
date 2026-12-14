using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Layout.Models;
using AFMedia.Layout.Ports;

namespace AFMedia.Layout.Widgets;

/// <summary>
/// Independent widget catalog dedicated to plugin-provided layout components.
/// </summary>
public sealed class PluginWidgetCatalog : IWidgetCatalog
{
    private readonly IReadOnlyList<WidgetDescriptor> _definitions;

    public PluginWidgetCatalog(IComponentRegistry? registry = null)
    {
        _definitions = CreateDefinitions(registry ?? new PluginComponentRegistry());
    }

    public IReadOnlyList<WidgetDescriptor> Items => _definitions;

    public bool TryGet(string typeId, out WidgetDescriptor descriptor)
    {
        descriptor = _definitions.FirstOrDefault(item =>
            string.Equals(item.TypeId, typeId, StringComparison.Ordinal))!;
        return descriptor is not null;
    }

    private static IReadOnlyList<WidgetDescriptor> CreateDefinitions(IComponentRegistry registry) =>
        registry.Items
            .Where(definition => definition.Kind == ComponentKind.Functional)
            .Select(definition =>
            {
                var result = definition.Measure(
                    definition.CreateDefaultSettings(),
                    new ComponentMeasureContext(48, 24, 8, false));
                return new WidgetDescriptor(
                    definition.Metadata.TypeId,
                    LayoutComponentCategory.Plugin,
                    (WidgetCapabilities)(int)definition.Metadata.Capabilities,
                    new LayoutGridRect(0, 0, result.PreferredWidth, result.PreferredHeight),
                    LayoutGridRect.Unit(0, 0),
                    definition.Metadata.SupportsCollapsedSlot);
            })
            .ToArray();
}
