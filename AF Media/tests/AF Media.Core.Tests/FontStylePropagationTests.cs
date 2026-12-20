using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Components.Plugins;
using AFMedia.Components.Wpf.BuiltIn.Lyrics;
using AFMedia.Components.Wpf.BuiltIn.MediaText;
using AFMedia.Components.Wpf.BuiltIn.MediaSource;
using AFMedia.Components.Wpf.BuiltIn.Metrics;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.Models;
using AFMedia.Services;
using System.Windows.Threading;
using MetricKind = AFMedia.Components.BuiltIn.System.MetricKind;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FontStylePropagationTests
{
    [STATestMethod]
    public void AppearanceFontWeightAffectsSettingsOnlyAndComponentWeightsRemainLocal()
    {
        var resources = new ResourceDictionary();
        Window? hostWindow = null;

        try
        {
            resources["AppTextFontWeight"] = FontWeights.Normal;
            resources["AppDisplayFontWeight"] = FontWeights.SemiBold;
            ApplicationResourceCoordinator.ApplyFontResources(
                resources,
                new FontSettings(LatinFontPreset.Verdana, CjkFontPreset.SimSun, 800));
            ApplicationResourceCoordinator.ApplySettingsFontResources(
                resources,
                new FontSettings(LatinFontPreset.Verdana, CjkFontPreset.SimSun, 800));

            var mediaText = CreateView(
                new AFMedia.Components.Wpf.BuiltIn.MediaText.MediaTextView(),
                new MediaTextViewModel("media-text", new MediaTextSettings(FontSizeDip: 18, FontWeight: 700)));
            var mediaSource = CreateView(
                new MediaSourceView(),
                new MediaSourceViewModel("media-source", new MediaSourceSettings(FontSizeDip: 12, FontWeight: 500)));
            var lyrics = CreateView(
                new LyricsView(),
                new LyricsViewModel("lyrics", new LyricsSettings(FontSizeDip: 15, FontWeight: 650)));
            var metrics = CreateView(
                new MetricsView(),
                new MetricsViewModel("metrics", new MetricsSettings(
                    MetricKind.GameFps, FontSizeDip: 13, FontWeight: 300)));
            var battery = CreateView(
                new WirelessBatteryView(),
                new WirelessBatteryViewModel("battery", new WirelessBatterySettings(
                    FontSizeDip: 16, FontWeight: 300)));
            var host = new StackPanel();
            host.Children.Add(mediaText);
            host.Children.Add(mediaSource);
            host.Children.Add(lyrics);
            host.Children.Add(metrics);
            host.Children.Add(battery);
            hostWindow = new Window
            {
                Content = host,
                Resources = resources,
                Width = 260,
                Height = 260,
                Left = -10000,
                Top = -10000,
                Opacity = 0,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None
            };
            ApplicationResourceCoordinator.ApplyFontResources(
                resources,
                new FontSettings(LatinFontPreset.Verdana, CjkFontPreset.SimSun, 800));
            hostWindow.Show();
            PumpDispatcher(hostWindow.Dispatcher);

            var mediaTextBlocks = Descendants<TextBlock>(mediaText).ToArray();
            Assert.IsTrue(mediaTextBlocks.Where(text => text.FontSize == 18).Any());
            Assert.IsTrue(mediaTextBlocks.All(text => Equals(text.FontFamily, resources["AppDisplayFontFamily"]) ||
                Equals(text.FontFamily, resources["AppTextFontFamily"])));
            var initialMediaTextWeights = mediaTextBlocks.Select(text => text.FontWeight).ToArray();
            Assert.IsTrue(initialMediaTextWeights.Contains(FontWeights.Bold));
            Assert.IsTrue(initialMediaTextWeights.Contains(FontWeights.Medium));
            Assert.IsTrue(mediaTextBlocks.Where(text => text.FontSize == 15).Any());

            var sourceText = Descendants<TextBlock>(mediaSource).Single();
            Assert.AreEqual(12d, sourceText.FontSize);
            var initialSourceWeight = sourceText.FontWeight;
            Assert.AreEqual(FontWeights.Medium, initialSourceWeight);

            var initialLyricsWeights = Descendants<TextBlock>(lyrics).Select(text => text.FontWeight).ToArray();
            Assert.IsTrue(initialLyricsWeights.All(weight => weight.ToOpenTypeWeight() == 650 || weight.ToOpenTypeWeight() == 450));

            var metricsText = Descendants<TextBlock>(metrics).Single();
            Assert.AreEqual(13d, metricsText.FontSize);
            var initialMetricsWeight = metricsText.FontWeight;
            Assert.AreEqual(FontWeights.Light, initialMetricsWeight);

            var batteryText = Descendants<TextBlock>(battery).Single(text => text.Text == "--%");
            Assert.AreEqual(16d, batteryText.FontSize);
            var initialBatteryWeight = batteryText.FontWeight;
            Assert.AreEqual(FontWeights.Light, initialBatteryWeight);

            ApplicationResourceCoordinator.ApplyFontResources(
                resources,
                new FontSettings(LatinFontPreset.Verdana, CjkFontPreset.SimSun, 400));
            ApplicationResourceCoordinator.ApplySettingsFontResources(
                resources,
                new FontSettings(LatinFontPreset.Verdana, CjkFontPreset.SimSun, 400));
            PumpDispatcher(hostWindow.Dispatcher);
            Assert.AreEqual(300, ((FontWeight)resources["SettingsTextFontWeight"]).ToOpenTypeWeight());
            Assert.AreEqual(400, ((FontWeight)resources["SettingsDisplayFontWeight"]).ToOpenTypeWeight());
            Assert.AreEqual(300, ((FontWeight)resources["AppTextFontWeight"]).ToOpenTypeWeight());
            Assert.AreEqual(400, ((FontWeight)resources["AppDisplayFontWeight"]).ToOpenTypeWeight());
            CollectionAssert.AreEqual(initialMediaTextWeights, mediaTextBlocks.Select(text => text.FontWeight).ToArray());
            CollectionAssert.AreEqual(initialLyricsWeights, Descendants<TextBlock>(lyrics).Select(text => text.FontWeight).ToArray());
            Assert.AreEqual(initialSourceWeight, sourceText.FontWeight);
            Assert.AreEqual(initialMetricsWeight, metricsText.FontWeight);
            Assert.AreEqual(initialBatteryWeight, batteryText.FontWeight);
            Assert.AreEqual(12d, sourceText.FontSize);
            Assert.AreEqual(13d, metricsText.FontSize);
            Assert.AreEqual(16d, batteryText.FontSize);
        }
        finally
        {
            hostWindow?.Close();
        }
    }

    private static TView CreateView<TView, TViewModel>(TView view, TViewModel viewModel)
        where TView : FrameworkElement
    {
        view.DataContext = viewModel;
        view.Measure(new Size(240, 48));
        view.Arrange(new Rect(0, 0, 240, 48));
        view.UpdateLayout();
        return view;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void PumpDispatcher(Dispatcher dispatcher) =>
        dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
}
