using AFMedia.Layout.Models;
using AFMedia.Layout.Ports;
using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn;

namespace AFMedia.Layout.Widgets;

public sealed class BuiltInWidgetCatalog : IWidgetCatalog
{
    private readonly IReadOnlyList<WidgetDescriptor> _definitions;

    public BuiltInWidgetCatalog(IComponentRegistry? registry = null)
    {
        _definitions = CreateDefinitions(registry ?? new BuiltInComponentRegistry());
    }

    public IReadOnlyList<WidgetDescriptor> Items => _definitions;

    public bool TryGet(string typeId, out WidgetDescriptor descriptor)
    {
        descriptor = _definitions.FirstOrDefault(item =>
            string.Equals(item.TypeId, typeId, StringComparison.Ordinal))!;
        return descriptor is not null;
    }

    private static IReadOnlyList<WidgetDescriptor> CreateDefinitions(IComponentRegistry registry)
    {
        var supported = new HashSet<string>(StringComparer.Ordinal)
        {
            ComponentTypeIds.Artwork,
            ComponentTypeIds.MediaText,
            ComponentTypeIds.Lyrics,
            ComponentTypeIds.MediaSource,
            ComponentTypeIds.PlaybackCommand,
            ComponentTypeIds.Metrics,
            ComponentTypeIds.SystemMemory,
            ComponentTypeIds.SystemCpu,
            ComponentTypeIds.SystemGpu,
            ComponentTypeIds.ProcessMemory,
            ComponentTypeIds.GameFps,
            ComponentTypeIds.CpuTemperature,
            ComponentTypeIds.GpuTemperature,
            ComponentTypeIds.Spectrum,
            ComponentTypeIds.Separator
        };

        return registry.Items
            .Where(definition => definition.Kind == ComponentKind.Functional && supported.Contains(definition.Metadata.TypeId))
            .Select(definition =>
            {
                var result = definition.Measure(
                    definition.CreateDefaultSettings(),
                    new ComponentMeasureContext(48, 24, 8, false));
                return new WidgetDescriptor(
                    definition.Metadata.TypeId,
                    ToLayoutCategory(definition.Metadata.Category),
                    (WidgetCapabilities)(int)definition.Metadata.Capabilities,
                    new LayoutGridRect(0, 0, result.PreferredWidth, result.PreferredHeight),
                    LayoutGridRect.Unit(0, 0),
                    definition.Metadata.SupportsCollapsedSlot);
            })
            .ToArray();
    }

    private static LayoutComponentCategory ToLayoutCategory(ComponentCategory category) => category switch
    {
        ComponentCategory.Media => LayoutComponentCategory.Media,
        ComponentCategory.Playback => LayoutComponentCategory.Controls,
        ComponentCategory.Audio => LayoutComponentCategory.Audio,
        ComponentCategory.System => LayoutComponentCategory.System,
        ComponentCategory.Plugin => LayoutComponentCategory.Plugin,
        _ => LayoutComponentCategory.Layout
    };
}
