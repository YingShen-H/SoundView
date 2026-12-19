using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.BuiltIn.Playback;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Components.Wpf.BuiltIn.Artwork;
using AFMedia.Components.Wpf.BuiltIn.Metrics;
using AFMedia.Components.Wpf.BuiltIn.InputDevice;
using AFMedia.Components.Wpf.BuiltIn.OutputDevice;
using AFMedia.Components.Wpf.BuiltIn.PlaybackCommand;
using AFMedia.Components.Wpf.BuiltIn.Spectrum;
using AFMedia.Components.Wpf.BuiltIn.Volume;
using AFMedia.Components.Wpf.Controls;
using AFMedia.Components.Wpf;
using AFMedia.Components.Wpf.Composition;
using AFMedia.Layout.Defaults;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.LayoutEditor.Wpf.Views;
using AFMedia.Models;
using AFMedia.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ComponentMetricKind = AFMedia.Components.BuiltIn.System.MetricKind;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ComponentViewModelTests
{
    [STATestMethod]
    public void BatteryFitsShortTaskbarCellsWithoutLeavingHiddenContentOrPadding()
    {
        foreach (var mode in Enum.GetValues<WirelessBatteryDisplayMode>())
        foreach (var style in Enum.GetValues<WirelessBatteryIconStyle>())
        foreach (var (width, height, font) in new[] { (64, 16, 11), (8, 8, 24), (80, 40, 11) })
        {
            var model = new WirelessBatteryViewModel("mouse", new WirelessBatterySettings(
                DeviceCategory: WirelessDeviceCategory.Mouse, DisplayMode: mode, FontSizeDip: font, IconStyle: style))
            {
                IsConnected = true, IsCharging = true, DisplayText = "100%", BatteryPercent = 100
            };
            var view = new WirelessBatteryView { DataContext = model };
            var size = new Size(width, height);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();

            var button = (Button)view.FindName("BatteryButton");
            var panel = FindVisualChildren<StackPanel>(view).Single();
            var visible = panel.Children.OfType<FrameworkElement>().Where(e => e.Visibility == Visibility.Visible).ToList();
            var context = $"{mode}, {style}, {width}x{height}";
            Assert.HasCount(mode == WirelessBatteryDisplayMode.IconAndPercent ? 3 : 1, visible, context);
            if (mode == WirelessBatteryDisplayMode.PercentOnly) Assert.AreEqual("100%", ((TextBlock)visible.Single()).Text);
            if (mode == WirelessBatteryDisplayMode.IconOnly) Assert.IsInstanceOfType<Grid>(visible.Single());
            var frame = new Rect(size);
            frame.Inflate(0.05, 0.05);
            foreach (var visual in visible.Append(button))
            {
                var content = visual.TransformToAncestor(view).TransformBounds(new Rect(visual.RenderSize));
                Assert.IsTrue(content.Width > 0 && content.Height > 0 && frame.Contains(content), $"{context}: {content}");
            }
            if (mode != WirelessBatteryDisplayMode.IconAndPercent && width == 80)
            {
                Assert.AreEqual(visible.Single().ActualWidth, button.ActualWidth, 0.1, context);
                Assert.AreEqual(visible.Single().ActualHeight, button.ActualHeight, 0.1, context);
            }
        }
    }

    [STATestMethod]
    public void ArtworkViewClipsImageContentToConfiguredCornerRadius()
    {
        var view = new ArtworkView
        {
            DataContext = new ArtworkViewModel("art", new ArtworkSettings(CornerRadiusDip: 12))
        };

        view.Measure(new Size(40, 40));
        view.Arrange(new Rect(0, 0, 40, 40));
        view.UpdateLayout();

        var button = view.FindName("ArtworkButton") as Button;
        Assert.IsNotNull(button);
        button.ApplyTemplate();
        var clipHost = button.Template.FindName("PART_ArtworkClipHost", button) as Grid;
        Assert.IsNotNull(clipHost);
        var clip = clipHost.Clip as RectangleGeometry;
        Assert.IsNotNull(clip);
        Assert.AreEqual(12d, clip.RadiusX);
        Assert.AreEqual(12d, clip.RadiusY);
        Assert.AreEqual(new Rect(0, 0, 40, 40), clip.Rect);
    }

    [STATestMethod]
    public void ArtworkViewFillsItsHostAndKeepsContentCenteredWhenHostGrows()
    {
        _ = Application.Current ?? new Application();
        var view = new ArtworkView
        {
            DataContext = new ArtworkViewModel("art", new ArtworkSettings())
        };

        view.Measure(new Size(144, 96));
        view.Arrange(new Rect(0, 0, 144, 96));
        view.UpdateLayout();

        var button = Assert.IsInstanceOfType<Button>(view.FindName("ArtworkButton"));
        Assert.AreEqual(144d, button.ActualWidth, 0.01);
        Assert.AreEqual(96d, button.ActualHeight, 0.01);
        Assert.AreEqual(HorizontalAlignment.Stretch, button.HorizontalAlignment);
        Assert.AreEqual(VerticalAlignment.Stretch, button.VerticalAlignment);
    }

    [TestMethod]
    public void ArtworkViewModelUsesHalfCellInsetWhenFullFrameIsDisabled()
    {
        var viewModel = new ArtworkViewModel(
            "art",
            new ArtworkSettings(FullFrame: false));

        viewModel.ContentInsetDip = 4;

        Assert.AreEqual(new Thickness(4), viewModel.ContentMargin);
    }

    [STATestMethod]
    public void ArtworkViewKeepsTheOuterFrameAndUsesAnIndependentInsetFrame()
    {
        _ = Application.Current ?? new Application();
        var viewModel = new ArtworkViewModel("art", new ArtworkSettings(FullFrame: false))
        {
            ContentInsetDip = 4
        };
        var view = new ArtworkView { DataContext = viewModel };

        view.Measure(new Size(144, 96));
        view.Arrange(new Rect(0, 0, 144, 96));
        view.UpdateLayout();

        var button = Assert.IsInstanceOfType<Button>(view.FindName("ArtworkButton"));
        var inset = Assert.IsInstanceOfType<Border>(
            button.Template.FindName("PART_ArtworkInsetFrame", button));

        Assert.AreEqual(144d, button.ActualWidth, 0.01);
        Assert.AreEqual(96d, button.ActualHeight, 0.01);
        Assert.AreEqual(new Thickness(4), inset.Padding);
    }

    [STATestMethod]
    public void ArtworkViewUsesMonochromeStarTrailPlaceholder()
    {
        _ = Application.Current ?? new Application();
        var view = new ArtworkView
        {
            DataContext = new ArtworkViewModel("art", new ArtworkSettings())
        };

        view.Measure(new Size(40, 40));
        view.Arrange(new Rect(0, 0, 40, 40));
        view.UpdateLayout();

        var button = Assert.IsInstanceOfType<Button>(view.FindName("ArtworkButton"));
        button.ApplyTemplate();
        var clipHost = Assert.IsInstanceOfType<Grid>(
            button.Template.FindName("PART_ArtworkClipHost", button));
        var placeholder = Assert.IsInstanceOfType<StarTrailArtworkMark>(
            FindVisualChildren<StarTrailArtworkMark>(clipHost).Single());
        Assert.IsInstanceOfType<Grid>(placeholder.Parent);
        Assert.AreEqual(HorizontalAlignment.Stretch, placeholder.HorizontalAlignment);
        Assert.AreEqual(VerticalAlignment.Stretch, placeholder.VerticalAlignment);
        Assert.AreEqual(40d, placeholder.RenderSize.Width, 0.01);
        Assert.AreEqual(40d, placeholder.RenderSize.Height, 0.01);
    }

    [STATestMethod]
    public void ArtworkViewAppliesTheConfiguredCornerRadiusToTheInsetContent()
    {
        _ = Application.Current ?? new Application();
        var viewModel = new ArtworkViewModel("art", new ArtworkSettings(CornerRadiusDip: 6, FullFrame: false))
        {
            ContentInsetDip = 4
        };
        var view = new ArtworkView { DataContext = viewModel };

        view.Measure(new Size(40, 40));
        view.Arrange(new Rect(0, 0, 40, 40));
        view.UpdateLayout();

        var button = Assert.IsInstanceOfType<Button>(view.FindName("ArtworkButton"));
        var contentHost = Assert.IsInstanceOfType<Grid>(
            button.Template.FindName("PART_ArtworkContentHost", button));
        var clip = Assert.IsInstanceOfType<RectangleGeometry>(contentHost.Clip);
        var inset = Assert.IsInstanceOfType<Border>(
            button.Template.FindName("PART_ArtworkInsetFrame", button));

        Assert.AreEqual(new Rect(0, 0, 32, 32), clip.Rect);
        Assert.AreEqual(6d, clip.RadiusX, 0.01);
        Assert.AreEqual(6d, clip.RadiusY, 0.01);
    }

    [TestMethod]
    public void ArtworkViewModelUsesZeroInsetWhenFullFrameIsEnabled()
    {
        var viewModel = new ArtworkViewModel(
            "art",
            new ArtworkSettings(FullFrame: true));

        viewModel.ContentInsetDip = 0;

        Assert.AreEqual(new Thickness(0), viewModel.ContentMargin);
    }

    [TestMethod]
    public void ComponentCommandsReturnTheActualAnchorToTheCoordinatorBoundary()
    {
        var anchor = new object();
        object? artworkAnchor = null;
        object? commandAnchor = null;
        object? deviceAnchor = null;
        object? volumeAnchor = null;

        var artwork = new ArtworkViewModel("art", new ArtworkSettings(), value => artworkAnchor = value);
        var command = new PlaybackCommandViewModel("cmd", new PlaybackCommandSettings(), (_, value) => commandAnchor = value);
        var output = new OutputDeviceViewModel("out", new OutputDeviceSettings(), value => deviceAnchor = value);
        var volume = new VolumeViewModel("vol", new VolumeSettings(), value => volumeAnchor = value);

        artwork.OpenSourceCommand.Execute(anchor);
        command.InvokeCommand.Execute(anchor);
        output.SelectCommand.Execute(anchor);
        volume.OpenPopupCommand.Execute(anchor);

        Assert.AreSame(anchor, artworkAnchor);
        Assert.AreSame(anchor, commandAnchor);
        Assert.AreSame(anchor, deviceAnchor);
        Assert.AreSame(anchor, volumeAnchor);
    }

    [TestMethod]
    public void VolumeHoverReturnsStateAndAnchorToTheCoordinatorBoundary()
    {
        var anchor = new object();
        var requests = new List<(bool IsHovered, object? Anchor)>();
        var volume = new VolumeViewModel(
            "vol",
            new VolumeSettings(),
            hoverRequested: (isHovered, value) => requests.Add((isHovered, value)));

        volume.RequestHover(true, anchor);
        volume.RequestHover(false, anchor);

        Assert.HasCount(2, requests);
        Assert.IsTrue(requests[0].IsHovered);
        Assert.IsFalse(requests[1].IsHovered);
        Assert.AreSame(anchor, requests[0].Anchor);
        Assert.AreSame(anchor, requests[1].Anchor);
    }

    [TestMethod]
    public void ConditionalActionsAndSpectrumWarningsFollowSettingsAndAvailability()
    {
        var artworkRequests = 0;
        var metricRequests = 0;
        var artwork = new ArtworkViewModel("art", new ArtworkSettings(OpenSourceOnClick: false), _ => artworkRequests++);
        var metrics = new MetricsViewModel("metrics", new MetricsSettings(OpenTaskManagerOnClick: false), () => metricRequests++);
        var spectrum = new SpectrumViewModel("spectrum", new SpectrumSettings());

        artwork.OpenSourceCommand.Execute(null);
        metrics.OpenTaskManagerCommand.Execute(null);
        spectrum.IsAudioAvailable = false;

        Assert.AreEqual(0, artworkRequests);
        Assert.AreEqual(0, metricRequests);
        Assert.AreEqual("Spectrum.AudioUnavailable", spectrum.WarningCode);
    }

    [TestMethod]
    public void SpectrumWithNineBarsKeepsActivityInTheLastSourceBand()
    {
        var spectrum = new SpectrumViewModel("spectrum", new SpectrumSettings(BandCount: 9));
        var source = new float[20];
        source[^1] = 1f;

        spectrum.SetValues(source);

        CollectionAssert.AreEqual(new float[] { 0, 0, 0, 0, 0, 0, 0, 0, 1 }, spectrum.Values.ToArray());
    }

    [TestMethod]
    public void SpectrumWithTwentyBarsKeepsAllTwentySourceBands()
    {
        var spectrum = new SpectrumViewModel("spectrum", new SpectrumSettings(BandCount: 20));
        var source = Enumerable.Range(1, 20).Select(value => value / 20f).ToArray();

        spectrum.SetValues(source);

        CollectionAssert.AreEqual(source, spectrum.Values.ToArray());
    }

    [TestMethod]
    public void SpectrumReusesValuesBufferAndSkipsNotificationsForUnchangedBands()
    {
        var spectrum = new SpectrumViewModel("spectrum", new SpectrumSettings(BandCount: 9));
        var source = Enumerable.Range(1, 20).Select(value => value / 20f).ToArray();
        var notifications = 0;
        spectrum.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SpectrumViewModel.Values) or nameof(SpectrumViewModel.ValuesRevision))
            {
                notifications++;
            }
        };

        spectrum.SetValues(source);
        var values = spectrum.Values;
        var revision = spectrum.ValuesRevision;
        spectrum.SetValues(source.ToArray());

        Assert.AreEqual(1, notifications);
        Assert.AreEqual(revision, spectrum.ValuesRevision);
        Assert.AreSame(values, spectrum.Values);

        Array.Fill(source, 0.1f, 17, 3);
        spectrum.SetValues(source);

        Assert.AreEqual(2, notifications);
        Assert.AreEqual(revision + 1, spectrum.ValuesRevision);
        Assert.AreSame(values, spectrum.Values);
        Assert.AreEqual(0.1f, spectrum.Values[spectrum.Values.Count - 1], 0.0001f);
    }

    [TestMethod]
    public void SpectrumClearingAndBandCountChangesUpdateTheReusedBuffer()
    {
        var spectrum = new SpectrumViewModel("spectrum", new SpectrumSettings(BandCount: 20));
        spectrum.SetValues(Enumerable.Repeat(0.75f, 20).ToArray());
        var values = spectrum.Values;
        var revision = spectrum.ValuesRevision;

        spectrum.SetValues(Array.Empty<float>());

        Assert.AreSame(values, spectrum.Values);
        Assert.IsEmpty(spectrum.Values);
        Assert.AreEqual(revision + 1, spectrum.ValuesRevision);

        var reduced = new SpectrumViewModel("reduced", new SpectrumSettings(BandCount: 9));
        reduced.SetValues(Enumerable.Repeat(0.75f, 20).ToArray());
        var reducedValues = reduced.Values;
        reduced.SetValues(Enumerable.Repeat(0.25f, 9).ToArray());

        Assert.AreSame(reducedValues, reduced.Values);
        Assert.HasCount(9, reduced.Values);
        Assert.IsTrue(reduced.Values.All(value => Math.Abs(value - 0.25f) < 0.0001f));
    }

    [STATestMethod]
    public void SpectrumBarsConsumesLatestThrottledValuesAndClearsSilenceImmediately()
    {
        _ = Application.Current ?? new Application();
        var bars = new SpectrumBars { BandCount = 1, RefreshRateHz = 20, BarBrush = Brushes.Black };
        bars.Measure(new Size(32, 24));
        bars.Arrange(new Rect(0, 0, 32, 24));

        bars.Values = new[] { 0.2f };
        bars.ValuesRevision = 1;
        bars.Values = new[] { 0.3f };
        bars.ValuesRevision = 2;
        bars.Values = new[] { 1f };
        bars.ValuesRevision = 3;
        PumpDispatcher(TimeSpan.FromMilliseconds(100));

        var drawing = RenderSpectrum(bars);
        Assert.IsNotNull(drawing);
        Assert.AreEqual(1, drawing.Children.Count);
        var finalHeight = drawing.Children[0].Bounds.Height;
        Assert.IsGreaterThan(13, finalHeight, $"Expected the latest peak to be drawn, got bar height {finalHeight}.");

        bars.Values = new[] { 0f };
        bars.ValuesRevision = 4;
        drawing = RenderSpectrum(bars);
        Assert.IsNotNull(drawing);
        Assert.IsLessThan(5, drawing.Children[0].Bounds.Height, "Silence should clear the rendered spectrum immediately.");
    }

    private static DrawingGroup RenderSpectrum(SpectrumBars bars)
    {
        var visual = new DrawingVisual();
        var onRender = typeof(SpectrumBars).GetMethod(
            "OnRender",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.IsNotNull(onRender);
        using (var drawingContext = visual.RenderOpen())
        {
            onRender.Invoke(bars, [drawingContext]);
        }

        return VisualTreeHelper.GetDrawing(visual)!;
    }
    private static void PumpDispatcher(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = duration
        };
        timeout.Tick += (_, _) =>
        {
            timeout.Stop();
            frame.Continue = false;
        };
        timeout.Start();
        Dispatcher.PushFrame(frame);
    }

    [STATestMethod]
    [DataRow(88d)]
    [DataRow(48d)]
    [DataRow(24d)]
    public void SpectrumBarsDrawTwentyBarsWithinTheAvailableWidth(double width)
    {
        const int height = 24;
        const double tolerance = 0.001;
        var bars = new SpectrumBars
        {
            BandCount = 20,
            Values = Enumerable.Repeat(0.5f, 20).ToArray(),
            BarBrush = Brushes.Black
        };
        bars.Measure(new Size(width, height));
        bars.Arrange(new Rect(0, 0, width, height));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(bars);

        var drawing = RenderSpectrum(bars);
        Assert.IsNotNull(drawing);
        Assert.AreEqual(20, drawing.Children.Count);
        foreach (var bar in drawing.Children)
        {
            var bounds = bar.Bounds;
            Assert.IsTrue(bounds.Width > 0 && bounds.Height > 0, $"Empty bar: {bounds}");
            Assert.IsTrue(bounds.Left >= -tolerance && bounds.Top >= -tolerance &&
                bounds.Right <= width + tolerance && bounds.Bottom <= height + tolerance,
                $"Bar {bounds} exceeds component size {width} x {height}.");
        }
    }

    [TestMethod]
    public void ViewFactoryCreatesAViewModelForEveryMigratedFunctionalSetting()
    {
        var settings = new AFMedia.Components.BuiltIn.BuiltInComponentRegistry().Items
            .Where(x => x.Kind == AFMedia.Components.Abstractions.ComponentKind.Functional)
            .Select(x => x.CreateDefaultSettings());

        foreach (var item in settings)
        {
            Assert.IsNotNull(ComponentViewFactory.Create("factory-test", item), item.TypeId);
        }
    }

    [TestMethod]
    public void LayoutCompositionBuildsContainerTreeAndSpecializedAudioViewModels()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var composition = new LayoutCompositionService(new ComponentInteractionCallbacks()).Compose(profile);

        Assert.HasCount(profile.Containers.Count, composition.Containers);
        Assert.HasCount(profile.CollapseContainers.Count, composition.CollapseContainers);
        Assert.IsTrue(composition.Components.Values.Any(x => x is OutputDeviceViewModel));
        Assert.IsTrue(composition.Components.Values.Any(x => x is VolumeViewModel));
        Assert.IsTrue(composition.Containers.All(x => x.ActiveSlotIndex == -1));
    }

    [TestMethod]
    public void LayoutCompositionUsesTheInjectedViewFactory()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var factory = new RecordingViewFactory();
        var composition = new LayoutCompositionService(
            new ComponentInteractionCallbacks(),
            viewFactory: factory).Compose(profile);

        var widgetCount = profile.Containers
            .SelectMany(container => container.PrimarySlot.Children
                .Concat(container.SecondarySlot.Children)
                .Concat(container.TriggeredSlot?.Children ?? []))
            .OfType<LayoutWidgetElement>()
            .Count(widget => widget.Enabled);

        Assert.AreEqual(widgetCount, factory.CreateCount);
        Assert.HasCount(widgetCount, composition.Components);
    }

    [STATestMethod]
    public void ComponentTemplateDictionaryLoadsAllFunctionalTemplates()
    {
        _ = Application.Current ?? new Application();
        var dictionary = new ResourceDictionary
        {
            Source = new Uri("/AF Media.Components.Wpf;component/ComponentTemplates.xaml", UriKind.RelativeOrAbsolute)
        };
        var viewModelTypes = new[]
        {
            typeof(ArtworkViewModel),
            typeof(AFMedia.Components.Wpf.BuiltIn.MediaText.MediaTextViewModel),
            typeof(AFMedia.Components.Wpf.BuiltIn.Lyrics.LyricsViewModel),
            typeof(AFMedia.Components.Wpf.BuiltIn.MediaSource.MediaSourceViewModel),
            typeof(PlaybackCommandViewModel),
            typeof(OutputDeviceViewModel),
            typeof(InputDeviceViewModel),
            typeof(VolumeViewModel),
            typeof(SpectrumViewModel),
            typeof(MetricsViewModel),
            typeof(AFMedia.Components.Wpf.BuiltIn.Separator.SeparatorViewModel)
        };

        foreach (var type in viewModelTypes)
        {
            Assert.IsInstanceOfType<DataTemplate>(dictionary[new DataTemplateKey(type)], type.Name);
        }
    }

    [STATestMethod]
    public void InteractiveComponentGlyphsUseTheSameCenteredViewport()
    {
        var views = new UserControl[]
        {
            new PlaybackCommandView(),
            new OutputDeviceView(),
            new InputDeviceView(),
            new VolumeView()
        };

        foreach (var view in views)
        {
            var button = Assert.IsInstanceOfType<Button>(view.Content, view.GetType().Name);
            var viewport = Assert.IsInstanceOfType<CenteredIconGlyph>(button.Content, view.GetType().Name);

            Assert.AreEqual(16d, viewport.Width, view.GetType().Name);
            Assert.AreEqual(16d, viewport.Height, view.GetType().Name);
            Assert.AreEqual(HorizontalAlignment.Center, viewport.HorizontalAlignment, view.GetType().Name);
            Assert.AreEqual(VerticalAlignment.Center, viewport.VerticalAlignment, view.GetType().Name);
        }
    }

    [STATestMethod]
    public void OutputSwitchHasATransparentCenterAndVisibleRaysAtTaskbarScale()
    {
        var view = new OutputDeviceView();
        var icon = (CenteredIconGlyph)((Button)view.Content).Content;
        foreach (var pixels in new[] { 16, 20, 24, 32 })
        foreach (var brush in new[] { Brushes.Black, Brushes.White })
        {
            icon.Foreground = brush;
            icon.Measure(new Size(16, 16));
            icon.Arrange(new Rect(0, 0, 16, 16));
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(pixels, pixels,
                pixels * 6, pixels * 6, PixelFormats.Pbgra32);
            bitmap.Render(icon);
            var data = new byte[pixels * pixels * 4];
            bitmap.CopyPixels(data, pixels * 4, 0);
            byte Alpha(int x, int y) => data[(y * pixels + x) * 4 + 3];
            var center = pixels / 2;
            Assert.AreEqual(0, Alpha(center, center), $"Star center at {pixels}px");
            Assert.AreEqual(0, Alpha(0, 0));
            Assert.IsTrue(Enumerable.Range(0, center).Any(y => Alpha(center, y) >= 128));
            Assert.IsTrue(Enumerable.Range(0, pixels / 5).Any(y => Alpha((int)(0.3 * pixels), y) > 0));
        }
    }

    [STATestMethod]
    public void MetricComponentsKeepTheConfiguredVisualFontSizeAcrossDifferentWidths()
    {
        var cases = new (ComponentMetricKind Metric, string Text, double Width)[]
        {
            (ComponentMetricKind.SystemMemory, "MEM 42%", 72),
            (ComponentMetricKind.SystemCpu, "CPU 18%", 64),
            (ComponentMetricKind.SystemGpu, "GPU 35%", 64),
            (ComponentMetricKind.ProcessMemory, "APP 620M", 72),
            (ComponentMetricKind.GameFps, "FPS 144", 56),
            (ComponentMetricKind.CpuTemperature, "CPU 65°C", 56),
            (ComponentMetricKind.GpuTemperature, "GPU 43°C", 56)
        };
        var renderedHeights = new List<double>();

        foreach (var item in cases)
        {
            var viewModel = new MetricsViewModel(
                $"metric-{item.Metric}",
                new DedicatedMetricSettings(
                    ComponentTypeIds.GameFps,
                    item.Metric,
                    FontSizeDip: 11));
            viewModel.Text = item.Text;
            var view = new MetricsView
            {
                DataContext = viewModel,
                Width = item.Width,
                Height = 24
            };

            view.Measure(new Size(item.Width, 24));
            view.Arrange(new Rect(0, 0, item.Width, 24));
            view.UpdateLayout();

            var button = Assert.IsInstanceOfType<Button>(view.Content, item.Metric.ToString());
            var text = Assert.IsInstanceOfType<TextBlock>(button.Content, item.Metric.ToString());
            var renderedBounds = text.TransformToAncestor(view)
                .TransformBounds(new Rect(text.RenderSize));

            Assert.AreEqual(11d, text.FontSize, item.Metric.ToString());
            Assert.AreEqual(FontWeights.Normal, text.FontWeight, item.Metric.ToString());
            renderedHeights.Add(renderedBounds.Height);
        }

        Assert.IsLessThan(
            0.01,
            renderedHeights.Max() - renderedHeights.Min(),
            $"Metric text heights differ: {string.Join(", ", renderedHeights)}");
    }

    [TestMethod]
    public void LayoutEditorViewModelProjectsContainersSlotsAndFunctionalComponents()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        using var viewModel = new LayoutEditorViewModel(document, profileKey: LayoutProfileKey.Vertical);

        Assert.AreEqual(LayoutProfileKey.Vertical, viewModel.ProfileKey);
        Assert.HasCount(document.Vertical.Containers.Sum(container =>
            container.ContainerKind == AFMedia.Layout.Models.LayoutContainerKind.HoverSwitch ? 3 : 1)
            + document.Vertical.CollapseContainers.Count, viewModel.Roots);
        Assert.IsTrue(viewModel.Roots.Any(x => x.Kind == LayoutEditorNodeKind.Container));
        Assert.IsTrue(viewModel.Roots.SelectMany(Descendants).Any(x => x.Kind == LayoutEditorNodeKind.Widget));
        Assert.IsNotEmpty(viewModel.Palette);

        var selected = viewModel.Roots
            .SelectMany(Descendants)
            .First(x => x.Kind == LayoutEditorNodeKind.Widget);
        viewModel.SelectNode(selected.InstanceId);

        Assert.AreEqual(selected.InstanceId, viewModel.Inspector.SelectedInstanceId);
        Assert.IsTrue(viewModel.Inspector.HasSelection);
    }

    [TestMethod]
    public void HoverContentEntriesAreDirectlySelectableWithoutAParentTreeNode()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        using var viewModel = new LayoutEditorViewModel(document);
        var ids = new[] { "media-interaction", "media-interaction::slot::secondary", "media-interaction::slot::triggered" };
        var labels = new[] { "Settings.Layout.EditorLeaveContent", "Settings.Layout.EditorNearContent", "Settings.Layout.EditorTriggeredContent" };
        for (var index = 0; index < ids.Length; index++)
        {
            var item = viewModel.Roots.SingleOrDefault(item => item.InstanceId == ids[index]);
            Assert.IsNotNull(item, "每种状态都应直接成为对象树入口。");
            Assert.IsNull(item.Parent);
            Assert.AreEqual(labels[index], item.LabelResourceKey);
            viewModel.SelectNode(item.InstanceId);
            Assert.IsTrue(item.IsSelected);
            Assert.IsTrue(viewModel.Inspector.HasSelection);
        }
        Assert.IsFalse(viewModel.Roots.Any(item => item.LabelResourceKey == "Settings.Layout.ContainerHoverSwitch"));
        Assert.AreSame(document, viewModel.Session.Document, "编辑入口扁平化不应修改已保存的布局。");
    }

    [TestMethod]
    public void LayoutEditorPaletteContainsBuiltInVariantsAndDynamicBatterySections()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        using var viewModel = new LayoutEditorViewModel(document, localize: key => key);

        Assert.HasCount(28, viewModel.Palette);
        Assert.HasCount(6, viewModel.PaletteGroups);
        Assert.IsTrue(viewModel.Palette.Select(x => x.Token).ToHashSet(StringComparer.Ordinal).IsSupersetOf(
        [
            "container:static",
            "container:hover",
            "container:edge",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.Command}|{(int)AFMedia.Layout.Models.MediaCommandKind.Previous}",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.Command}|{(int)AFMedia.Layout.Models.MediaCommandKind.PlayPause}",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.Command}|{(int)AFMedia.Layout.Models.MediaCommandKind.Next}",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.Command}|{(int)AFMedia.Layout.Models.MediaCommandKind.SelectSource}",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.Command}|{(int)AFMedia.Layout.Models.MediaCommandKind.SelectOutputDevice}",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.Command}|{(int)AFMedia.Layout.Models.MediaCommandKind.SelectInputDevice}",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.Command}|{(int)AFMedia.Layout.Models.MediaCommandKind.AdjustVolume}",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.MediaText}|{(int)AFMedia.Layout.Models.MediaTextKind.Title}",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.MediaText}|{(int)AFMedia.Layout.Models.MediaTextKind.Artist}",
            $"{AFMedia.Layout.Models.BuiltInWidgetTypeIds.MediaText}|{(int)AFMedia.Layout.Models.MediaTextKind.TitleAndArtist}",
            $"{AFMedia.Components.Abstractions.ComponentTypeIds.Lyrics}|{(int)AFMedia.Layout.Models.LyricsDisplayMode.CurrentLine}",
            $"{AFMedia.Components.Abstractions.ComponentTypeIds.Lyrics}|{(int)AFMedia.Layout.Models.LyricsDisplayMode.CurrentAndNext}",
            $"{AFMedia.Components.Abstractions.ComponentTypeIds.Lyrics}|{(int)AFMedia.Layout.Models.LyricsDisplayMode.FloatingThreeLine}",
            AFMedia.Components.Abstractions.ComponentTypeIds.SystemMemory,
            AFMedia.Components.Abstractions.ComponentTypeIds.SystemCpu,
            AFMedia.Components.Abstractions.ComponentTypeIds.SystemGpu,
             AFMedia.Components.Abstractions.ComponentTypeIds.ProcessMemory,
             AFMedia.Components.Abstractions.ComponentTypeIds.GameFps,
             AFMedia.Components.Abstractions.ComponentTypeIds.CpuTemperature,
             AFMedia.Components.Abstractions.ComponentTypeIds.GpuTemperature,
             $"{AFMedia.Components.Abstractions.ComponentTypeIds.WirelessBattery}|0"
         ]));
        Assert.DoesNotContain(
            AFMedia.Components.Abstractions.ComponentTypeIds.Metrics,
            viewModel.Palette.Select(x => x.Token));

        var groupNames = viewModel.PaletteGroups.ToDictionary(x => x.Category, x => x.DisplayName);
        Assert.AreEqual("Settings.Layout.CategoryMedia", groupNames[ComponentCategory.Media]);
        Assert.AreEqual("Settings.Layout.CategoryControls", groupNames[ComponentCategory.Playback]);
        Assert.AreEqual("Settings.Layout.CategoryAudio", groupNames[ComponentCategory.Audio]);
        Assert.AreEqual("Settings.Layout.CategorySystem", groupNames[ComponentCategory.System]);
        Assert.AreEqual("Settings.Layout.CategoryLayout", groupNames[ComponentCategory.Layout]);
        Assert.AreEqual("Settings.Layout.CategoryPlugins", groupNames[ComponentCategory.Plugin]);

        var pluginGroup = viewModel.PaletteGroups.Single(group => group.Category == ComponentCategory.Plugin);
        Assert.IsTrue(pluginGroup.IsBatteryGroup);
        Assert.IsEmpty(pluginGroup.ConnectedDevices);
        Assert.AreEqual("Settings.Layout.BatteryPaletteAutomatic", pluginGroup.Items.Single().DisplayName);
    }

    [TestMethod]
    public void ConnectedDevicePaletteItemsAreIndependentAndRefreshWithoutReplacement()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        using var viewModel = new LayoutEditorViewModel(document, localize: key =>
            key == "Settings.Layout.BatteryPaletteConnected" ? "Connected devices ({0})" : key);
        var first = new PaletteBatteryDevice("radio:one", "Mouse", WirelessDeviceCategory.Mouse);
        var second = first with { Key = "radio:two|usb" };
        var group = viewModel.PaletteGroups.Single(group => group.IsBatteryGroup);
        Assert.AreEqual("Connected devices (0)", group.ConnectedDevicesHeading);

        viewModel.SetConnectedBatteryDevices([first, second, second with { Key = "RADIO:TWO|USB" }]);
        var firstItem = group.ConnectedDevices.Single(item => item.BatteryDeviceKey == first.Key);
        var secondItem = group.ConnectedDevices.Single(item => item.BatteryDeviceKey == second.Key);
        Assert.AreNotEqual(firstItem.Token, secondItem.Token);
        Assert.AreNotEqual(firstItem.DisplayName, secondItem.DisplayName);
        Assert.DoesNotContain(first.Key, firstItem.DisplayName);
        Assert.AreEqual(WirelessBatteryMatchMode.SpecificDevice, firstItem.BatteryPreview!.MatchMode);
        Assert.AreEqual("radio:one", firstItem.BatteryPreview.TargetDeviceKey);
        Assert.AreEqual("radio:two|usb", secondItem.BatteryPreview!.TargetDeviceKey);
        Assert.AreEqual("Connected devices (2)", group.ConnectedDevicesHeading);
        Assert.HasCount(2, group.ConnectedDevices);

        viewModel.SetConnectedBatteryDevices([second, first]);
        Assert.AreSame(firstItem, group.ConnectedDevices[0]);
        Assert.AreSame(secondItem, group.ConnectedDevices[1]);
        viewModel.SetConnectedBatteryDevices([second]);
        Assert.AreSame(secondItem, group.ConnectedDevices.Single());
        Assert.DoesNotContain(firstItem, viewModel.Palette);
        Assert.AreEqual("Mouse", secondItem.DisplayName);
        viewModel.SetConnectedBatteryDevices([]);
        Assert.IsFalse(viewModel.Palette.Any(item => item.BatteryDeviceKey is not null));
        Assert.AreEqual("Connected devices (0)", group.ConnectedDevicesHeading);
        Assert.AreSame(document, viewModel.Session.Document);
        Assert.IsFalse(viewModel.CanUndo);
    }

    [TestMethod]
    public void LayoutEditorDocumentChangedFiresOncePerApplyUndoAndRedo()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        using var viewModel = new LayoutEditorViewModel(document);
        var changes = 0;
        viewModel.DocumentChanged += (_, _) => changes++;
        var changed = document with
        {
            Horizontal = document.Horizontal with
            {
                Surface = document.Horizontal.Surface with { GapDip = document.Horizontal.Surface.GapDip + 1 }
            }
        };

        Assert.IsTrue(viewModel.TryApply(_ => changed));
        viewModel.UndoCommand.Execute(null);
        viewModel.RedoCommand.Execute(null);

        Assert.AreEqual(3, changes);
    }

    [TestMethod]
    public void SelectingATreeNodeDoesNotRebuildTheBoundTree()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        using var viewModel = new LayoutEditorViewModel(document);
        var root = viewModel.Roots[0];
        var selected = root.Children
            .SelectMany(Descendants)
            .First(x => x.Kind == LayoutEditorNodeKind.Widget);

        viewModel.SelectNode(selected.InstanceId);

        Assert.AreSame(root, viewModel.Roots[0]);
        Assert.AreEqual(selected.InstanceId, viewModel.SelectedInstanceId);
        Assert.AreEqual(selected.InstanceId, viewModel.Inspector.SelectedInstanceId);
    }

    [TestMethod]
    public void LayoutInspectorLocalizesMinimumSizeAndValidationMessages()
    {
        var inspector = new LayoutInspectorViewModel(key => $"localized:{key}");
        inspector.SetSelection(
            "component",
            new object(),
            new ComponentMeasureResult(4, 3, 2, 1, true),
            [new ComponentValidationIssue("warning", "Component.Validation.Warning", true)]);

        Assert.AreEqual("localized:Settings.Layout.EditorMinimumSizeFormat", inspector.MinimumSizeText);
        Assert.HasCount(1, inspector.ValidationMessages);
        Assert.AreEqual("localized:Component.Validation.Warning", inspector.ValidationMessages[0]);
        Assert.IsTrue(inspector.HasWarning);
    }

    [TestMethod]
    public void WindowStateProjectionsRemainNativeHandleFreeAndTrackRecovery()
    {
        var viewModel = new MainWindowViewModel(WindowSettings.Default);

        viewModel.ApplyWindowSettings(WindowSettings.Default with
        {
            HostMode = WindowHostMode.Floating,
            LayoutMode = AFMedia.Layout.Models.PlayerLayoutMode.Vertical
        });
        viewModel.Placement.ApplyBounds(20, 30, 640, 180, 144);
        viewModel.ApplyPresentation(visible: true, expanded: false);
        viewModel.TaskbarHost.ApplySnapshot(nint.Zero, embedded: false, floating: true);
        viewModel.ApplyRecovery("dpi-changed");

        Assert.AreEqual(WindowHostMode.Floating, viewModel.Placement.Settings.HostMode);
        Assert.AreEqual(AFMedia.Layout.Models.PlayerLayoutMode.Vertical, viewModel.Placement.LayoutMode);
        Assert.AreEqual(1.5, viewModel.Placement.DpiScale, 0.001);
        Assert.IsTrue(viewModel.Placement.IsVisible);
        Assert.IsFalse(viewModel.Placement.IsExpanded);
        Assert.IsTrue(viewModel.TaskbarHost.IsFloating);
        Assert.IsTrue(viewModel.Placement.IsRecoveryPending);
        Assert.IsTrue(viewModel.TaskbarHost.IsRecoveryPending);

        viewModel.ApplyRecovery(null);
        Assert.IsFalse(viewModel.Placement.IsRecoveryPending);
        Assert.IsFalse(viewModel.TaskbarHost.IsRecoveryPending);
    }

    [STATestMethod]
    public void LayoutEditorViewsLoadWithTheirBindingContracts()
    {
        var editor = new LayoutEditorView();
        var tree = new LayoutTreeView();
        var palette = new ComponentPaletteView();
        var inspector = new LayoutInspectorView();

        Assert.IsNotNull(editor);
        Assert.IsNotNull(tree);
        Assert.IsNotNull(palette);
        Assert.IsNotNull(inspector);
    }

    [TestMethod]
    public void LayoutEditorViewModelUndoCommandRestoresThePreviousDocument()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        using var viewModel = new LayoutEditorViewModel(document);
        var changed = document with
        {
            Horizontal = document.Horizontal with
            {
                Surface = document.Horizontal.Surface with { GapDip = document.Horizontal.Surface.GapDip + 1 }
            }
        };

        Assert.IsTrue(viewModel.TryApply(_ => changed));
        Assert.IsTrue(viewModel.CanUndo);
        viewModel.UndoCommand.Execute(null);

        Assert.AreEqual(document, viewModel.Session.Document);
        Assert.IsTrue(viewModel.CanRedo);
    }


    [TestMethod]
    public void InputDeviceViewModelRaisesSelectAndWheelCallbacks()
    {
        object? selectedAnchor = null;
        int wheelDelta = 0;
        object? wheelAnchor = null;
        var input = new InputDeviceViewModel(
            "mic",
            new InputDeviceSettings(28),
            anchor => selectedAnchor = anchor,
            (delta, anchor) =>
            {
                wheelDelta = delta;
                wheelAnchor = anchor;
            });

        input.SelectCommand.Execute("btn");
        input.RequestWheel(120, "btn-wheel");

        Assert.AreEqual(28d, input.ButtonSizeDip);
        Assert.AreEqual("btn", selectedAnchor);
        Assert.AreEqual(120, wheelDelta);
        Assert.AreEqual("btn-wheel", wheelAnchor);
    }

    private static IEnumerable<LayoutTreeItemViewModel> Descendants(LayoutTreeItemViewModel item) =>
        new[] { item }.Concat(item.Children.SelectMany(Descendants));

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class RecordingViewFactory : IComponentViewFactory
    {
        internal int CreateCount { get; private set; }

        public ComponentViewModelBase? Create(
            string instanceId,
            IComponentSettings settings,
            Action<object?>? sourceRequested = null,
            Action<PlaybackCommandKind, object?>? commandRequested = null,
            Action<object?>? deviceRequested = null,
            Action<object?>? volumeRequested = null,
            Action<int, object?>? outputDeviceWheelRequested = null,
            Action<int, object?>? volumeWheelRequested = null,
            Action<bool, object?>? volumeHoverRequested = null,
            Action? metricsRequested = null,
            Action<object?>? inputDeviceRequested = null,
            Action<int, object?>? inputDeviceWheelRequested = null,
            Action<bool, object?>? inputDeviceHoverRequested = null,
            Action<object?>? wirelessBatteryRequested = null,
            Action<bool, object?>? wirelessBatteryHoverRequested = null,
            Action<string, object?>? wirelessBatteryContextMenuRequested = null)
        {
            CreateCount++;
            return ComponentViewFactory.Create(
                instanceId,
                settings,
                sourceRequested,
                commandRequested,
                deviceRequested,
                volumeRequested,
                outputDeviceWheelRequested,
                volumeWheelRequested,
                volumeHoverRequested,
                metricsRequested,
                inputDeviceRequested,
                inputDeviceWheelRequested,
                inputDeviceHoverRequested,
                wirelessBatteryRequested,
                wirelessBatteryHoverRequested,
                wirelessBatteryContextMenuRequested);
        }
    }
}
