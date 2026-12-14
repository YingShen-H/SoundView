using AFMedia.Components.Abstractions;
using AFMedia.Components;
using AFMedia.Components.BuiltIn;
using AFMedia.Components.BuiltIn.Layout;
using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.Plugins;

namespace AFMedia.Components.Tests;

[TestClass]
public sealed class ComponentContractTests
{
    [TestMethod]
    public void BuiltInTypeIdsAreUniqueAndIncludeContainerAndFunctionalKinds()
    {
        var registry = new BuiltInComponentRegistry();
        Assert.AreEqual(registry.Items.Count, registry.Items.Select(x => x.Metadata.TypeId).Distinct(StringComparer.Ordinal).Count());
        Assert.IsTrue(registry.Items.Any(x => x.Kind == ComponentKind.Container));
        Assert.IsTrue(registry.Items.Any(x => x.Kind == ComponentKind.Functional));
    }

    [TestMethod]
    public void EveryDefinitionProvidesDefaultSettingsAndPositiveMeasurement()
    {
        var registry = new BuiltInComponentRegistry();
        var context = new ComponentMeasureContext(48, 24, 8, false);
        foreach (var definition in registry.Items)
        {
            var settings = definition.CreateDefaultSettings();
            Assert.AreEqual(definition.Metadata.TypeId, settings.TypeId);
            var result = definition.Measure(settings, context);
            Assert.IsTrue(result.PreferredWidth > 0 && result.PreferredHeight > 0);
            Assert.IsTrue(result.MinimumWidth > 0 && result.MinimumHeight > 0);
            Assert.IsEmpty(definition.Validate(settings));
        }
    }

    [TestMethod]
    public void EveryDefinitionOwnsTypedDefaultsAndSmallGridWarning()
    {
        var builtIn = new BuiltInComponentRegistry();
        var plugin = new PluginComponentRegistry();
        var composite = CompositeComponentRegistry.CreateDefault();
        Assert.HasCount(21, builtIn.Items);
        Assert.HasCount(1, plugin.Items);
        Assert.HasCount(22, composite.Items);
        Assert.AreEqual(ComponentCategory.Plugin, plugin.Items[0].Metadata.Category);

        foreach (var definition in composite.Items)
        {
            var settings = definition.CreateDefaultSettings();
            Assert.AreEqual(definition.Metadata.TypeId, settings.TypeId);
            var result = definition.Measure(settings, new ComponentMeasureContext(1, 1, 8, false));
            Assert.IsTrue(result.HasWarning, definition.Metadata.TypeId);
        }
    }

    [TestMethod]
    public void FunctionalComponentsNeverReportInteractionWithoutTheCapability()
    {
        var registry = new BuiltInComponentRegistry();
        foreach (var definition in registry.Items.Where(x => x.Kind == ComponentKind.Functional))
        {
            var expected = (definition.Metadata.Capabilities & ComponentCapabilities.Interactive) != 0;
            var actual = definition.IsInteractive(definition.CreateDefaultSettings());
            Assert.IsFalse(actual && !expected, definition.Metadata.TypeId);
        }
    }

    [TestMethod]
    public void SeparatorDefinitionOwnsSettingsMeasurementAndValidation()
    {
        var definition = new SeparatorDefinition();
        var settings = (SeparatorSettings)definition.CreateDefaultSettings();
        var measured = definition.Measure(settings, new ComponentMeasureContext(48, 24, 8, false));
        var verticalMeasured = definition.Measure(settings, new ComponentMeasureContext(24, 48, 8, true));

        Assert.AreEqual(ComponentTypeIds.Separator, settings.TypeId);
        Assert.AreEqual(1, measured.PreferredWidth);
        Assert.AreEqual(3, measured.PreferredHeight);
        Assert.AreEqual(3, verticalMeasured.PreferredWidth);
        Assert.AreEqual(1, verticalMeasured.PreferredHeight);
        Assert.IsEmpty(definition.Validate(settings));
        Assert.IsFalse(definition.IsInteractive(settings));
        Assert.IsNotEmpty(definition.Validate(new SeparatorSettings(0, 0)));
    }

    [TestMethod]
    public void EveryFunctionalComponentSupportsAllPersistentContainerModes()
    {
        var definitions = new BuiltInComponentRegistry().Items
            .Where(item => item.Kind == ComponentKind.Functional);

        foreach (var definition in definitions)
        {
            Assert.IsTrue(definition.Metadata.SupportsTaskbar, definition.Metadata.TypeId);
            Assert.IsTrue(definition.Metadata.SupportsFloating, definition.Metadata.TypeId);
            Assert.IsTrue(definition.Metadata.SupportsHorizontal, definition.Metadata.TypeId);
            Assert.IsTrue(definition.Metadata.SupportsVertical, definition.Metadata.TypeId);
        }
    }

    [TestMethod]
    public void LyricsDefinitionDefaultsToCurrentAndNextWithConfigurableTiming()
    {
        var definition = new LyricsDefinition();
        var settings = definition.CreateDefault();

        Assert.AreEqual(ComponentTypeIds.Lyrics, settings.TypeId);
        Assert.AreEqual(LyricsDisplayMode.CurrentAndNext, settings.DisplayMode);
        Assert.AreEqual(LyricsTransitionKind.Fade, settings.Transition);
        Assert.AreEqual(0, settings.OffsetMilliseconds);
        Assert.IsFalse(settings.EnableArcScroll);
        Assert.IsEmpty(definition.Validate(settings));
        var arcMeasured = definition.Measure(settings with { EnableArcScroll = true },
            new ComponentMeasureContext(48, 24, 8, false));
        Assert.IsGreaterThan(
            definition.Measure(settings, new ComponentMeasureContext(48, 24, 8, false)).PreferredHeight,
            arcMeasured.PreferredHeight);
        Assert.IsNotEmpty(definition.Validate(settings with { OffsetMilliseconds = 60_001 }));
    }

    [TestMethod]
    public void InputDeviceDefinitionOwnsSettingsMeasurementAndValidation()
    {
        var definition = new InputDeviceDefinition();
        var settings = definition.CreateDefault();
        var measured = definition.Measure(settings, new ComponentMeasureContext(48, 24, 8, false));

        Assert.AreEqual(ComponentTypeIds.InputDevice, settings.TypeId);
        Assert.AreEqual(ComponentCategory.Audio, definition.Metadata.Category);
        Assert.AreEqual(3, measured.PreferredWidth);
        Assert.AreEqual(3, measured.PreferredHeight);
        Assert.IsEmpty(definition.Validate(settings));
        Assert.IsNotEmpty(definition.Validate(new InputDeviceSettings(19)));
        Assert.IsNotEmpty(definition.Validate(new InputDeviceSettings(97)));
    }
}
