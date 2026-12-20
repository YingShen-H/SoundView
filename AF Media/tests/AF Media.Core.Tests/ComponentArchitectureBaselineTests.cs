using AFMedia.Layout.Defaults;
using AFMedia.Layout.Model;
using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;
using AFMedia.Layout.Runtime;
using AFMedia.Layout.Serialization;
using AFMedia.Models;
using AFMedia.Services;
using AFMedia.Components.Abstractions;
using AFMedia.Components;
using AFMedia.Components.BuiltIn;
using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Components.BuiltIn.Layout;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.BuiltIn.Playback;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Components.Plugins;
using ComponentMetricKind = AFMedia.Components.BuiltIn.System.MetricKind;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace AFMedia.Core.Tests;

/// <summary>
/// Phase-0 contracts for the componentized layout baseline. These tests lock
/// current structure before introducing new MVVM/component assemblies.
/// </summary>
[TestClass]
public sealed class ComponentArchitectureBaselineTests
{
    [TestMethod]
    public void LayoutTypeIdsAreCompatibilityAliasesOfComponentTypeIds()
    {
        var registry = new BuiltInComponentRegistry();
        var aliases = new[]
        {
            BuiltInWidgetTypeIds.Artwork,
            BuiltInWidgetTypeIds.MediaText,
            BuiltInWidgetTypeIds.Lyrics,
            BuiltInWidgetTypeIds.MediaSource,
            BuiltInWidgetTypeIds.Command,
            BuiltInWidgetTypeIds.Metrics,
            BuiltInWidgetTypeIds.CpuTemperature,
            BuiltInWidgetTypeIds.GpuTemperature,
            BuiltInWidgetTypeIds.Spectrum,
            BuiltInWidgetTypeIds.Separator
        };

        foreach (var alias in aliases)
        {
            Assert.IsTrue(registry.TryGet(alias, out var definition), alias);
            Assert.AreEqual(alias, definition.Metadata.TypeId, alias);
        }
    }

    [TestMethod]
    public void SchemaSettingsMapToComponentSettingsForEverySupportedWidget()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var catalog = new BuiltInWidgetCatalog();

        foreach (var descriptor in catalog.Items)
        {
            var widget = new LayoutWidgetElement(
                $"mapping-{descriptor.TypeId}",
                true,
                LayoutGeometry.Auto,
                descriptor.TypeId,
                LayoutComponentCatalog.CreateDefaultSettings(descriptor.TypeId));

            Assert.IsTrue(ComponentDefinitionAdapter.TryMapSettings(widget, out var mapped), descriptor.TypeId);
            Assert.AreEqual(descriptor.TypeId, mapped.TypeId, descriptor.TypeId);
        }
    }

    [TestMethod]
    public void CommandSchemaSettingsMapToDedicatedAudioComponentTypes()
    {
        var output = new LayoutWidgetElement(
            "mapping-output",
            true,
            LayoutGeometry.Auto,
            BuiltInWidgetTypeIds.Command,
            new CommandWidgetSettings(MediaCommandKind.SelectOutputDevice, 24));
        var volume = output with
        {
            InstanceId = "mapping-volume",
            Settings = new CommandWidgetSettings(MediaCommandKind.AdjustVolume, 24)
        };
        var input = output with
        {
            InstanceId = "mapping-input",
            Settings = new CommandWidgetSettings(MediaCommandKind.SelectInputDevice, 24)
        };

        Assert.IsTrue(ComponentDefinitionAdapter.TryMapSettings(output, out var outputSettings));
        Assert.IsTrue(ComponentDefinitionAdapter.TryMapSettings(volume, out var volumeSettings));
        Assert.IsTrue(ComponentDefinitionAdapter.TryMapSettings(input, out var inputSettings));
        Assert.AreEqual(ComponentTypeIds.OutputDevice, outputSettings.TypeId);
        Assert.AreEqual(ComponentTypeIds.Volume, volumeSettings.TypeId);
        Assert.AreEqual(ComponentTypeIds.InputDevice, inputSettings.TypeId);
    }

    [TestMethod]
    public void Schema5TypeResolverKeepsLegacyCommandForPlaybackCommands()
    {
        var mapper = new Schema5ComponentSettingsMapper();
        var playback = new LayoutWidgetElement(
            "mapping-playback",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.PlaybackCommand,
            new CommandWidgetSettings(MediaCommandKind.PlayPause, 24));

        Assert.IsTrue(mapper.TryMapSettings(playback, out var settings));
        Assert.AreEqual(ComponentTypeIds.PlaybackCommand, settings.TypeId);
    }

    [TestMethod]
    public void SchemaMapperIsAnInjectableConversionBoundary()
    {
        var mapper = new Schema5ComponentSettingsMapper(new BuiltInComponentRegistry());
        var widget = new LayoutWidgetElement(
            "mapper-boundary",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.MediaText,
            new MediaTextWidgetSettings(MediaTextKind.Title, true, 14, 1));

        Assert.IsTrue(mapper.TryMapSettings(widget, out var settings));
        Assert.AreEqual(ComponentTypeIds.MediaText, settings.TypeId);
        Assert.IsTrue(mapper.TryCreateDefaultSettings(ComponentTypeIds.MediaText, out var defaults));
        Assert.IsInstanceOfType<MediaTextWidgetSettings>(defaults);
    }

    [TestMethod]
    public void SchemaMapperRejectsUnknownTypes()
    {
        var mapper = new Schema5ComponentSettingsMapper();
        var widget = new LayoutWidgetElement(
            "mapper-unknown",
            true,
            LayoutGeometry.Auto,
            "unknown.component",
            new MediaTextWidgetSettings(MediaTextKind.Title, false, 14, 1));

        Assert.IsFalse(mapper.TryMapSettings(widget, out _));
        Assert.IsFalse(mapper.TryCreateDefaultSettings("unknown.component", out _));
    }

    [TestMethod]
    public void SchemaMapperRejectsKnownTypesWithIncompatibleSchemaSettings()
    {
        var mapper = new Schema5ComponentSettingsMapper();
        var incompatible = new LayoutWidgetElement(
            "mapper-incompatible",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.Spectrum,
            new MediaTextWidgetSettings(MediaTextKind.Title, false, 14, 1));

        Assert.IsFalse(mapper.TryMapSettings(incompatible, out _));

        var invalidOutput = new LayoutWidgetElement(
            "mapper-invalid-output",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.OutputDevice,
            new CommandWidgetSettings(MediaCommandKind.PlayPause, 24));

        Assert.IsFalse(mapper.TryMapSettings(invalidOutput, out _));
    }

    [TestMethod]
    public void SchemaMapperRoundTripsComponentSettingsThroughSchemaFiveBoundary()
    {
        var mapper = new Schema5ComponentSettingsMapper();
        var settings = new IComponentSettings[]
        {
            new ArtworkSettings(8, true, false),
            new MediaTextSettings(MediaTextContentKind.TitleAndArtist, true, 16, 2, 700),
            new MediaTextSettings(MediaTextContentKind.Artist, false, 14, 1),
            new AFMedia.Components.BuiltIn.Media.LyricsSettings(
                AFMedia.Components.BuiltIn.Media.LyricsDisplayMode.CurrentLine,
                AFMedia.Components.BuiltIn.Media.LyricsTransitionKind.SlideUp,
                18,
                -250,
                true,
                650),
            new AFMedia.Components.BuiltIn.Media.LyricsSettings(),
            new MediaSourceSettings(12, 1, 550),
            new MediaSourceSettings(11, 1),
            new PlaybackCommandSettings(PlaybackCommandKind.Next, 28),
            new OutputDeviceSettings(30),
            new InputDeviceSettings(28),
            new VolumeSettings(32),
            new SpectrumSettings(7, 24, 80),
            new MetricsSettings(ComponentMetricKind.SystemCpu, true, 750, [ComponentMetricKind.SystemCpu, ComponentMetricKind.SystemGpu],
                FontSizeDip: 18, FontWeight: 700),
            new DedicatedMetricSettings(ComponentTypeIds.SystemMemory, ComponentMetricKind.SystemMemory,
                FontSizeDip: 16, FontWeight: 650),
            new DedicatedMetricSettings(ComponentTypeIds.SystemCpu, ComponentMetricKind.SystemCpu),
            new DedicatedMetricSettings(ComponentTypeIds.SystemGpu, ComponentMetricKind.SystemGpu),
            new DedicatedMetricSettings(ComponentTypeIds.ProcessMemory, ComponentMetricKind.ProcessMemory),
            new DedicatedMetricSettings(ComponentTypeIds.GameFps, ComponentMetricKind.GameFps, RefreshIntervalMilliseconds: 500),
            new DedicatedMetricSettings(ComponentTypeIds.CpuTemperature, ComponentMetricKind.CpuTemperature),
            new DedicatedMetricSettings(ComponentTypeIds.GpuTemperature, ComponentMetricKind.GpuTemperature),
            new SeparatorSettings(2, 24)
        };

        foreach (var original in settings)
        {
            Assert.IsTrue(mapper.TryMapToSchema5(original, out var typeId, out var schemaSettings), original.TypeId);
            var widget = new LayoutWidgetElement(
                $"roundtrip-{original.TypeId}",
                true,
                LayoutGeometry.Auto,
                typeId,
                schemaSettings);

            Assert.IsTrue(mapper.TryMapSettings(widget, out var restored), original.TypeId);
            Assert.AreEqual(original.TypeId, restored.TypeId, original.TypeId);
            if (original is MetricsSettings expectedMetrics && restored is MetricsSettings actualMetrics)
            {
                Assert.AreEqual(expectedMetrics.Metric, actualMetrics.Metric, original.TypeId);
                Assert.AreEqual(expectedMetrics.OpenTaskManagerOnClick, actualMetrics.OpenTaskManagerOnClick, original.TypeId);
                Assert.AreEqual(expectedMetrics.RefreshIntervalMilliseconds, actualMetrics.RefreshIntervalMilliseconds, original.TypeId);
                CollectionAssert.AreEqual(expectedMetrics.EffectiveCycleMetrics.ToArray(), actualMetrics.EffectiveCycleMetrics.ToArray(), original.TypeId);
                Assert.AreEqual(expectedMetrics.FontSizeDip, actualMetrics.FontSizeDip, original.TypeId);
                Assert.AreEqual(expectedMetrics.FontWeight, actualMetrics.FontWeight, original.TypeId);
            }
            else if (original is MediaTextSettings expectedText && restored is MediaTextSettings actualText)
            {
                Assert.AreEqual(expectedText.TextKind, actualText.TextKind, original.TypeId);
                Assert.AreEqual(expectedText.EnableMarquee, actualText.EnableMarquee, original.TypeId);
                Assert.AreEqual(expectedText.FontSizeDip, actualText.FontSizeDip, original.TypeId);
                Assert.AreEqual(expectedText.MaxLines, actualText.MaxLines, original.TypeId);
                Assert.AreEqual(expectedText.FontWeight, actualText.FontWeight, original.TypeId);
            }
            else if (original is LyricsSettings expectedLyrics && restored is LyricsSettings actualLyrics)
            {
                Assert.AreEqual(expectedLyrics.DisplayMode, actualLyrics.DisplayMode, original.TypeId);
                Assert.AreEqual(expectedLyrics.Transition, actualLyrics.Transition, original.TypeId);
                Assert.AreEqual(expectedLyrics.FontSizeDip, actualLyrics.FontSizeDip, original.TypeId);
                Assert.AreEqual(expectedLyrics.OffsetMilliseconds, actualLyrics.OffsetMilliseconds, original.TypeId);
                Assert.AreEqual(expectedLyrics.EnableArcScroll, actualLyrics.EnableArcScroll, original.TypeId);
                Assert.AreEqual(expectedLyrics.FontWeight, actualLyrics.FontWeight, original.TypeId);
            }
            else if (original is MediaSourceSettings expectedSource && restored is MediaSourceSettings actualSource)
            {
                Assert.AreEqual(expectedSource.FontSizeDip, actualSource.FontSizeDip, original.TypeId);
                Assert.AreEqual(expectedSource.MaxLines, actualSource.MaxLines, original.TypeId);
                Assert.AreEqual(expectedSource.FontWeight, actualSource.FontWeight, original.TypeId);
            }
            else
            {
                Assert.AreEqual(original, restored, original.TypeId);
            }
        }
    }

    [TestMethod]
    public void OlderSchemaFiveTextSettingsUseStableComponentFontWeightDefaults()
    {
        var options = CreateSchemaOptions();
        var mediaText = JsonSerializer.Deserialize<MediaTextWidgetSettings>(
            """{"textKind":"title","enableMarquee":true,"fontSizeDip":14,"maxLines":1}""",
            options);
        var lyrics = JsonSerializer.Deserialize<LyricsWidgetSettings>(
            """{"displayMode":"currentAndNext","transition":"fade","fontSizeDip":14,"offsetMilliseconds":0,"enableArcScroll":false}""",
            options);

        Assert.IsNotNull(mediaText);
        Assert.IsNotNull(lyrics);
        Assert.AreEqual(600, mediaText.FontWeight);
        Assert.AreEqual(600, lyrics.FontWeight);
    }

    [TestMethod]
    public void SchemaMapperHasCodecForEveryRegisteredFunctionalComponent()
    {
        var registry = CompositeComponentRegistry.CreateDefault();
        var mapper = new Schema5ComponentSettingsMapper(registry);

        foreach (var definition in registry.Items.Where(item => item.Kind == ComponentKind.Functional))
        {
            Assert.IsTrue(
                mapper.TryCreateDefaultSettings(definition.Metadata.TypeId, out var schemaSettings),
                definition.Metadata.TypeId);
            var componentSettings = definition.CreateDefaultSettings();
            Assert.IsTrue(
                mapper.TryMapToSchema5(componentSettings, out var typeId, out _),
                definition.Metadata.TypeId);
            Assert.AreEqual(definition.Metadata.TypeId, typeId, definition.Metadata.TypeId);
            Assert.IsNotNull(schemaSettings, definition.Metadata.TypeId);
        }
    }

    [TestMethod]
    public void SchemaMapperRejectsARegistryWithMissingFunctionalCodec()
    {
        var registry = new TestComponentRegistry(
            new BuiltInComponentRegistry().Items
                .Append(new UnmappedDefinition())
                .ToArray());

        var exception = Assert.Throws<InvalidOperationException>(() => new Schema5ComponentSettingsMapper(registry));
        StringAssert.Contains(exception.Message, "test.unmapped");
    }

    private sealed class TestComponentRegistry(IReadOnlyList<IComponentDefinition> items) : IComponentRegistry
    {
        public IReadOnlyList<IComponentDefinition> Items { get; } = items;

        public bool TryGet(string typeId, out IComponentDefinition definition)
        {
            definition = Items.FirstOrDefault(item => item.Metadata.TypeId == typeId)!;
            return definition is not null;
        }
    }

    private sealed class UnmappedDefinition : IComponentDefinition
    {
        public ComponentMetadata Metadata { get; } = new(
            "test.unmapped", "test", "test", ComponentCategory.Layout,
            ComponentCapabilities.Display, true, true, true, true, false);
        public ComponentKind Kind => ComponentKind.Functional;
        public IComponentSettings CreateDefaultSettings() => new UnmappedSettings();
        public ComponentMeasureResult Measure(IComponentSettings settings, ComponentMeasureContext context) =>
            new(1, 1, 1, 1, true);
        public IReadOnlyList<ComponentValidationIssue> Validate(IComponentSettings settings) => [];
        public bool IsInteractive(IComponentSettings settings) => false;
    }

    private sealed record UnmappedSettings : IComponentSettings
    {
        public string TypeId => "test.unmapped";
    }
    [TestMethod]
    public void BuiltInComponentIdsAreUniqueAndHavePositiveDefaults()
    {
        var catalog = new BuiltInWidgetCatalog();
        var ids = catalog.Items.Select(item => item.TypeId).ToArray();

        Assert.HasCount(ids.Length, ids.Distinct(StringComparer.Ordinal));

        foreach (var descriptor in catalog.Items)
        {
            var settings = LayoutComponentCatalog.CreateDefaultSettings(descriptor.TypeId);
            var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
            var widget = new LayoutWidgetElement(
                $"baseline-{descriptor.TypeId}",
                true,
                LayoutGeometry.Auto,
                descriptor.TypeId,
                settings,
                GridBounds: descriptor.DefaultBounds);

            var measured = WidgetMeasurementService.MeasureRequiredCells(profile, widget);

            Assert.IsNotNull(settings, descriptor.TypeId);
            Assert.IsGreaterThan(0, measured.Width, descriptor.TypeId);
            Assert.IsGreaterThan(0, measured.Height, descriptor.TypeId);
            Assert.IsGreaterThanOrEqualTo(descriptor.MinimumBounds.Width, 1);
            Assert.IsGreaterThanOrEqualTo(descriptor.MinimumBounds.Height, 1);
        }
    }

    [TestMethod]
    public void BuiltInWidgetCatalogAcceptsTheSharedComponentRegistry()
    {
        var registry = new BuiltInComponentRegistry();
        var catalog = new BuiltInWidgetCatalog(registry);

        var expectedCount = registry.Items.Count(definition => definition.Kind == ComponentKind.Functional &&
                definition.Metadata.TypeId is
                    ComponentTypeIds.Artwork or
                    ComponentTypeIds.MediaText or
                    ComponentTypeIds.Lyrics or
                    ComponentTypeIds.MediaSource or
                    ComponentTypeIds.PlaybackCommand or
                    ComponentTypeIds.Metrics or
                    ComponentTypeIds.SystemMemory or
                    ComponentTypeIds.SystemCpu or
                    ComponentTypeIds.SystemGpu or
                    ComponentTypeIds.ProcessMemory or
                    ComponentTypeIds.GameFps or
                    ComponentTypeIds.CpuTemperature or
                    ComponentTypeIds.GpuTemperature or
                    ComponentTypeIds.Spectrum or
                    ComponentTypeIds.WirelessBattery or
                    ComponentTypeIds.Separator);
        Assert.HasCount(expectedCount, catalog.Items);
        Assert.IsTrue(catalog.TryGet(ComponentTypeIds.MediaText, out _));
        Assert.IsTrue(catalog.TryGet(ComponentTypeIds.Lyrics, out _));
        Assert.IsTrue(catalog.TryGet(ComponentTypeIds.CpuTemperature, out _));
        Assert.IsTrue(catalog.TryGet(ComponentTypeIds.GpuTemperature, out _));
        Assert.IsFalse(catalog.TryGet(ComponentTypeIds.WirelessBattery, out _));

        var pluginCatalog = new PluginWidgetCatalog();
        Assert.HasCount(1, pluginCatalog.Items);
        Assert.IsTrue(pluginCatalog.TryGet(ComponentTypeIds.WirelessBattery, out var wirelessBattery));
        Assert.AreEqual(AFMedia.Layout.Ports.LayoutComponentCategory.Plugin, wirelessBattery.Category);
    }

    [TestMethod]
    public void LayoutCatalogRejectsUnknownTypeIdsInsteadOfCreatingFallbackSettings()
    {
        Assert.Throws<ArgumentException>(() => LayoutComponentCatalog.CreateDefaultSettings("unknown.component"));
    }

    [TestMethod]
    public void LayoutGridGeometryServiceMatchesRuntimeFacadeForBodyBounds()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;

        Assert.AreEqual(
            LayoutRuntimeService.CalculateBodyGridBounds(profile),
            LayoutGridGeometryService.CalculateBodyGridBounds(profile));
    }

    [TestMethod]
    public void LayoutProfileSelectorMatchesRuntimeFacade()
    {
        var document = LayoutDefaultTemplates.LoadDocument();

        Assert.AreEqual(
            LayoutRuntimeService.ResolveProfileKey(true),
            LayoutProfileSelector.ResolveProfileKey(true));
        Assert.AreEqual(
            new LayoutRuntimeService().ResolveProfile(document, false),
            LayoutProfileSelector.ResolveProfile(document, false));
    }

    [TestMethod]
    public void LayoutComponentFeatureQueryProjectsEnabledRuntimeCapabilities()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var features = LayoutComponentFeatureQueryService.Resolve(profile);

        Assert.Contains(AFMedia.Layout.Models.MetricKind.SystemMemory, features.RequestedMetrics);
        Assert.Contains(AFMedia.Layout.Models.MetricKind.SystemCpu, features.RequestedMetrics);
        Assert.Contains(AFMedia.Layout.Models.MetricKind.SystemGpu, features.RequestedMetrics);
        Assert.Contains(AFMedia.Layout.Models.MetricKind.CpuTemperature, features.RequestedMetrics);
        Assert.Contains(AFMedia.Layout.Models.MetricKind.GpuTemperature, features.RequestedMetrics);
        Assert.IsTrue(features.SpectrumEnabled);
        Assert.IsTrue(features.OutputDeviceEnabled);
        Assert.IsTrue(features.InputDeviceEnabled);
        Assert.IsTrue(features.VolumeEnabled);
        Assert.IsFalse(features.OpenTaskManagerOnClick);
        Assert.AreEqual(1000, features.MinimumMetricRefreshIntervalMilliseconds);
    }

    [TestMethod]
    public void DedicatedFpsWidgetRequestsOnlyGameFrameSampling()
    {
        var baseProfile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var widget = new LayoutWidgetElement(
            "fps-feature",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.GameFps,
            new DedicatedMetricWidgetSettings(false, 500),
            GridBounds: new LayoutGridRect(0, 0, 5, 3));
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        {
            GridBounds = new LayoutGridRect(0, 0, 5, 3),
            PrimarySlot = new LayoutSlot("fps", [widget])
        };
        var profile = baseProfile with { Containers = [container], CollapseContainers = [] };

        var features = LayoutComponentFeatureQueryService.Resolve(profile);

        Assert.HasCount(1, features.RequestedMetrics);
        Assert.Contains(AFMedia.Layout.Models.MetricKind.GameFps, features.RequestedMetrics);
        Assert.AreEqual(500, features.MinimumMetricRefreshIntervalMilliseconds);
        var runtimeSettings = LayoutRuntimeService.ResolveComponentSettings(profile, MetricSettings.Default);
        Assert.IsTrue(runtimeSettings.ShowGameFps);
        Assert.IsFalse(runtimeSettings.ShowSystemMemory);
    }

    [TestMethod]
    public void DedicatedTemperatureWidgetsRequestOnlyTheirTemperatureSampling()
    {
        var baseProfile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var cpuWidget = new LayoutWidgetElement(
            "cpu-temperature-feature",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.CpuTemperature,
            new DedicatedMetricWidgetSettings(false, 750),
            GridBounds: new LayoutGridRect(0, 0, 5, 3));
        var gpuWidget = cpuWidget with
        {
            InstanceId = "gpu-temperature-feature",
            TypeId = ComponentTypeIds.GpuTemperature
        };
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        {
            GridBounds = new LayoutGridRect(0, 0, 5, 3),
            PrimarySlot = new LayoutSlot("temperatures", [cpuWidget, gpuWidget])
        };
        var profile = baseProfile with { Containers = [container], CollapseContainers = [] };

        var features = LayoutComponentFeatureQueryService.Resolve(profile);
        var runtimeSettings = LayoutRuntimeService.ResolveComponentSettings(profile, MetricSettings.Default);

        Assert.HasCount(2, features.RequestedMetrics);
        Assert.Contains(AFMedia.Layout.Models.MetricKind.CpuTemperature, features.RequestedMetrics);
        Assert.Contains(AFMedia.Layout.Models.MetricKind.GpuTemperature, features.RequestedMetrics);
        Assert.AreEqual(750, features.MinimumMetricRefreshIntervalMilliseconds);
        Assert.IsTrue(runtimeSettings.ShowCpuTemperature);
        Assert.IsTrue(runtimeSettings.ShowGpuTemperature);
        Assert.IsFalse(runtimeSettings.ShowSystemMemory);
    }

    [TestMethod]
    public void LayoutComponentFeatureQueryReturnsNoMetricIntervalWhenMetricsAreAbsent()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal with
        {
            Containers = LayoutDefaultTemplates.LoadDocument().Horizontal.Containers
                .Select(container => container with
                {
                    PrimarySlot = container.PrimarySlot with
                    {
                        Children = container.PrimarySlot.Children
                            .Where(child => child is not LayoutWidgetElement widget ||
                                (!IsMetricType(widget.TypeId) && widget.TypeId != ComponentTypeIds.Spectrum))
                            .ToArray()
                    },
                    SecondarySlot = container.SecondarySlot with
                    {
                        Children = container.SecondarySlot.Children
                            .Where(child => child is not LayoutWidgetElement widget ||
                                (!IsMetricType(widget.TypeId) && widget.TypeId != ComponentTypeIds.Spectrum))
                            .ToArray()
                    },
                    TriggeredSlot = container.TriggeredSlot is null
                        ? null
                        : container.TriggeredSlot with
                    {
                        Children = container.TriggeredSlot.Children
                            .Where(child => child is not LayoutWidgetElement widget ||
                                (!IsMetricType(widget.TypeId) && widget.TypeId != ComponentTypeIds.Spectrum))
                            .ToArray()
                    }
                }).ToArray()
        };

        var features = LayoutComponentFeatureQueryService.Resolve(profile);

        Assert.IsEmpty(features.RequestedMetrics);
        Assert.IsNull(features.MinimumMetricRefreshIntervalMilliseconds);
        Assert.IsFalse(features.SpectrumEnabled);
    }

    [TestMethod]
    public void DefaultProfilesHaveContainerRootsAndContainedWidgets()
    {
        var document = LayoutDefaultTemplates.LoadDocument();

        foreach (var profile in new[] { document.Horizontal, document.Vertical })
        {
            Assert.IsNotEmpty(profile.Containers);
            Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(profile));

            foreach (var container in profile.Containers)
            {
                var bounds = container.GridBounds ??
                    throw new AssertFailedException(container.InstanceId);
                AssertSlotContained(bounds, container.PrimarySlot);
                AssertSlotContained(bounds, container.SecondarySlot);
                if (container.ContainerKind == LayoutContainerKind.HoverSwitch)
                {
                    AssertSlotContained(
                        bounds,
                        container.TriggeredSlot ?? LayoutSlot.Empty("triggered"));
                }
            }

            foreach (var collapse in profile.CollapseContainers)
            {
                AssertSlotContained(collapse.GridBounds, collapse.ExpandedSlot);
            }
        }
    }

    [TestMethod]
    public void FunctionalComponentsCannotBeAddedAtProfileRoot()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var result = LayoutGridConstraintService.TryAddWidget(
            profile,
            "root",
            LayoutSlotKind.Primary,
            LayoutGridConstraintService.CreateWidget(BuiltInWidgetTypeIds.Command));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.ContainerNotFound, result.Failure);
    }

    [TestMethod]
    public void SeparatorAdapterPreservesSchemaSettingsAndMeasurement()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var defaults = LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.Separator);
        Assert.AreEqual(new SeparatorWidgetSettings(1, 22), defaults);

        var widget = new LayoutWidgetElement(
            "separator-adapter",
            true,
            LayoutGeometry.Auto,
            BuiltInWidgetTypeIds.Separator,
            new SeparatorWidgetSettings(8, 32));

        Assert.AreEqual((1, 4), WidgetMeasurementService.MeasureRequiredCells(profile, widget));
    }

    [TestMethod]
    public void MigratedDefinitionsPreserveAllSchemaFiveDefaultSettingTypes()
    {
        Assert.IsInstanceOfType<ArtworkWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.Artwork));
        Assert.IsInstanceOfType<MediaTextWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.MediaText));
        Assert.IsInstanceOfType<LyricsWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.Lyrics));
        Assert.IsInstanceOfType<MediaTextWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.MediaSource));
        Assert.IsInstanceOfType<CommandWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.Command));
        Assert.IsInstanceOfType<MetricsWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.Metrics));
        Assert.IsInstanceOfType<DedicatedMetricWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.SystemMemory));
        Assert.IsInstanceOfType<DedicatedMetricWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.SystemCpu));
        Assert.IsInstanceOfType<DedicatedMetricWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.SystemGpu));
        Assert.IsInstanceOfType<DedicatedMetricWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.ProcessMemory));
        Assert.IsInstanceOfType<DedicatedMetricWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.GameFps));
        Assert.IsInstanceOfType<SpectrumWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.Spectrum));
        Assert.IsInstanceOfType<SeparatorWidgetSettings>(LayoutComponentCatalog.CreateDefaultSettings(BuiltInWidgetTypeIds.Separator));
    }

    private static bool IsMetricType(string typeId) =>
        typeId == ComponentTypeIds.Metrics || DedicatedMetricTypes.TryGetMetric(typeId, out _);

    [TestMethod]
    public void SchemaFiveDocumentRoundTripsPolymorphicDiscriminators()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        var horizontal = document.Horizontal;
        var hover = horizontal.Containers.Single(item => item.InstanceId == "media-interaction");
        var nearBounds = new LayoutGridRect(
            0,
            0,
            hover.GridBounds!.Width,
            hover.GridBounds.Height - 1);
        document = document with
        {
            Horizontal = horizontal with
            {
                Containers = horizontal.Containers.Select(item => item.InstanceId == hover.InstanceId
                    ? item with
                    {
                        SecondarySlot = item.SecondarySlot with { GridBounds = nearBounds }
                    }
                    : item).ToArray()
            }
        };
        var options = CreateSchemaOptions();
        var json = JsonSerializer.Serialize(document, options);
        var restored = JsonSerializer.Deserialize<LayoutDocument>(json, options);

        Assert.IsNotNull(restored);
        Assert.AreEqual(LayoutDocument.CurrentSchemaVersion, restored.SchemaVersion);
        Assert.AreEqual(
            JsonSerializer.Serialize(document, options),
            JsonSerializer.Serialize(restored, options));
        StringAssert.Contains(json, "\"containerKind\": \"static\"");
        StringAssert.Contains(json, "\"type\": \"command\"");
        Assert.AreEqual(nearBounds,
            restored.Horizontal.Containers.Single(item => item.InstanceId == hover.InstanceId)
                .SecondarySlot.GridBounds);
    }

    [TestMethod]
    public void SchemaFiveLayoutWithoutTriggeredFieldsKeepsHoverContainersUsable()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        var hover = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        {
            InstanceId = "hover-compat",
            GridBounds = new LayoutGridRect(0, 0, 4, 4)
        };
        document = document with
        {
            Horizontal = document.Horizontal with
            {
                Containers = [hover],
                CollapseContainers = []
            }
        };

        var json = JsonNode.Parse(JsonSerializer.Serialize(document, CreateSchemaOptions()))!.AsObject();
        foreach (var profileName in new[] { "horizontal", "vertical" })
        {
            foreach (var container in json[profileName]!["containers"]!.AsArray()
                .Select(item => item!.AsObject()))
            {
                container.Remove("triggeredSlot");
                container.Remove("applicationTriggers");
            }
        }

        var restored = JsonSerializer.Deserialize<LayoutDocument>(json.ToJsonString(), CreateSchemaOptions());
        Assert.IsNotNull(restored);

        var normalized = LayoutDocumentNormalizer.Normalize(restored);
        var restoredHover = normalized.Horizontal.Containers.Single(item => item.InstanceId == hover.InstanceId);
        Assert.IsNotNull(restoredHover.TriggeredSlot);
        Assert.IsEmpty(restoredHover.TriggeredSlot.Children);
        Assert.IsNull(restoredHover.SecondarySlot.GridBounds);
        Assert.AreEqual(new LayoutGridRect(0, 0, 4, 4),
            restoredHover.SecondarySlot.ResolveBounds(restoredHover.GridBounds!));
        Assert.IsEmpty(restoredHover.ApplicationTriggers);
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(normalized.Horizontal));
    }

    [TestMethod]
    public void SchemaFiveRejectsUnknownWidgetSettingsDiscriminator()
    {
        var json = """
            {"schemaVersion":5,"horizontal":{"key":"horizontal","layoutMode":"horizontal","surface":{"lengthScalePercent":100,"thicknessScalePercent":100,"gapDip":4,"cornerRadiusDip":6,"sizeToContent":true,"edgeCollapseEnabled":false},"grid":{"columns":48,"rows":24,"cellSizeDip":8},"containers":[],"collapseContainers":[]},"vertical":{"key":"vertical","layoutMode":"vertical","surface":{"lengthScalePercent":100,"thicknessScalePercent":100,"gapDip":4,"cornerRadiusDip":6,"sizeToContent":true,"edgeCollapseEnabled":false},"grid":{"columns":48,"rows":24,"cellSizeDip":8},"containers":[{"instanceId":"c","enabled":true,"geometry":{"margin":{"left":0,"top":0,"right":0,"bottom":0}},"containerKind":"static","orientation":"automatic","contentAlignment":"center","secondaryContentAlignment":"center","trigger":"always","proximityDip":0,"animation":{"enabled":true,"durationMilliseconds":220,"delayMilliseconds":0,"easing":"easeOut"},"primarySlot":{"slotId":"p","children":[{"kind":"widget","instanceId":"w","enabled":true,"geometry":{"margin":{"left":0,"top":0,"right":0,"bottom":0}},"typeId":"builtin.command","settings":{"type":"future-widget","value":1}}]},"secondarySlot":{"slotId":"s","children":[]},"gridBounds":{"x":0,"y":0,"width":4,"height":4}}],"collapseContainers":[]}}
            """;

        Assert.Throws< JsonException>(() => JsonSerializer.Deserialize<LayoutDocument>(json, CreateSchemaOptions()));
    }

    [TestMethod]
    public void SchemaFiveWidgetSettingsDiscriminatorsRoundTripEverySupportedType()
    {
        var settings = new WidgetSettings[]
        {
            new ArtworkWidgetSettings(6, true, false),
            new MediaTextWidgetSettings(MediaTextKind.Title, true, 14, 1),
            new LyricsWidgetSettings(
                AFMedia.Layout.Models.LyricsDisplayMode.CurrentAndNext,
                AFMedia.Layout.Models.LyricsTransitionKind.Fade,
                14,
                0),
            new CommandWidgetSettings(MediaCommandKind.PlayPause, 24),
            new MetricsWidgetSettings(AFMedia.Layout.Models.MetricKind.SystemCpu, false, 500, [AFMedia.Layout.Models.MetricKind.SystemCpu, AFMedia.Layout.Models.MetricKind.SystemMemory]),
            new SpectrumWidgetSettings(9, 30, 75),
            new SeparatorWidgetSettings(1, 22)
        };
        var options = CreateSchemaOptions();

        foreach (var original in settings)
        {
            var json = JsonSerializer.Serialize<WidgetSettings>(original, options);
            var restored = JsonSerializer.Deserialize<WidgetSettings>(json, options);

            Assert.IsNotNull(restored, original.GetType().Name);
            Assert.AreEqual(original.GetType(), restored.GetType(), original.GetType().Name);
            Assert.AreEqual(json, JsonSerializer.Serialize<WidgetSettings>(restored, options), original.GetType().Name);
        }
    }

    [TestMethod]
    public void SpectrumSettingsAcceptTwentyBandsAndKeepNineAsTheDefault()
    {
        var definition = new SpectrumDefinition();

        Assert.AreEqual(9, definition.CreateDefault().BandCount);
        Assert.IsEmpty(definition.Validate(new SpectrumSettings(BandCount: 20)));
        Assert.IsTrue(definition.Validate(new SpectrumSettings(BandCount: 21))
            .Any(issue => issue.Code == "Spectrum.InvalidBandCount"));
    }

    [TestMethod]
    public void SchemaFiveSpectrumSettingsRoundTripTwentyBands()
    {
        WidgetSettings original = new SpectrumWidgetSettings(20, 30, 75);
        var options = CreateSchemaOptions();

        var json = JsonSerializer.Serialize(original, options);
        var restored = JsonSerializer.Deserialize<WidgetSettings>(json, options);

        Assert.AreEqual(original, restored);
    }

    [TestMethod]
    public void SchemaFiveLayoutElementDiscriminatorsRoundTripWidgetAndContainer()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var widget = profile.Containers
            .SelectMany(container => container.PrimarySlot.Children)
            .OfType<LayoutWidgetElement>()
            .First();
        var elements = new LayoutElement[] { widget, profile.Containers.First() };
        var options = CreateSchemaOptions();

        foreach (var original in elements)
        {
            var json = JsonSerializer.Serialize<LayoutElement>(original, options);
            var restored = JsonSerializer.Deserialize<LayoutElement>(json, options);

            Assert.IsNotNull(restored, original.GetType().Name);
            Assert.AreEqual(original.GetType(), restored.GetType(), original.GetType().Name);
            Assert.AreEqual(json, JsonSerializer.Serialize<LayoutElement>(restored, options), original.GetType().Name);
        }
    }

    private static JsonSerializerOptions CreateSchemaOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    private static void AssertSlotContained(LayoutGridRect ownerBounds, LayoutSlot slot)
    {
        foreach (var widget in slot.Children.OfType<LayoutWidgetElement>())
        {
            var bounds = widget.GridBounds ??
                throw new AssertFailedException(widget.InstanceId);
            Assert.IsTrue(ownerBounds.Contains(new LayoutGridRect(
                ownerBounds.X + bounds.X,
                ownerBounds.Y + bounds.Y,
                bounds.Width,
                bounds.Height)));
        }

        foreach (var nested in slot.Children.OfType<LayoutContainerElement>())
        {
            Assert.Fail($"Nested container is not part of the current supported slot model: {nested.InstanceId}");
        }
    }
}
