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
    public void AppearanceFontWeightUpdatesComponentTextWithoutChangingComponentFontSizes()
    {
        var application = Application.Current ?? new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };
        var resourceKeys = new[]
        {
            "AppTextFontFamily", "AppDisplayFontFamily",
            "AppTextFontWeight", "AppDisplayFontWeight"
        };
        var previousResources = resourceKeys.ToDictionary(
            key => key,
            key => application.Resources.Contains(key) ? application.Resources[key] : null);
        var previousMainWindow = application.MainWindow;
        Window? hostWindow = null;

        try
        {
            ApplicationResourceCoordinator.ApplyFontResources(
                application,
                new FontSettings(LatinFontPreset.Verdana, CjkFontPreset.SimSun, 800));

            var mediaText = CreateView(
                new AFMedia.Components.Wpf.BuiltIn.MediaText.MediaTextView(),
                new MediaTextViewModel("media-text", new MediaTextSettings(FontSizeDip: 18)));
            var mediaSource = CreateView(
                new MediaSourceView(),
                new MediaSourceViewModel("media-source", new MediaSourceSettings(FontSizeDip: 12)));
            var lyrics = CreateView(
                new LyricsView(),
                new LyricsViewModel("lyrics", new LyricsSettings(FontSizeDip: 15)));
            var metrics = CreateView(
                new MetricsView(),
                new MetricsViewModel("metrics", new MetricsSettings(
                    MetricKind.GameFps, FontSizeDip: 13, FontWeight: 300)));
            var battery = CreateView(
                new WirelessBatteryView(),
                new WirelessBatteryViewModel("battery", new WirelessBatterySettings(
                    FontSizeDip: 16, FontWeight: 300)));
            var chart = new BatteryHistoryChartControl();
            chart.SetResourceReference(BatteryHistoryChartControl.LabelFontWeightProperty, "AppTextFontWeight");
            var host = new StackPanel();
            host.Children.Add(mediaText);
            host.Children.Add(mediaSource);
            host.Children.Add(lyrics);
            host.Children.Add(metrics);
            host.Children.Add(battery);
            host.Children.Add(chart);
            hostWindow = new Window
            {
                Content = host,
                Width = 260,
                Height = 260,
                Left = -10000,
                Top = -10000,
                Opacity = 0,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None
            };
            application.MainWindow = hostWindow;
            hostWindow.Show();
            PumpDispatcher(application.Dispatcher);

            var mediaTextBlocks = Descendants<TextBlock>(mediaText).ToArray();
            Assert.IsTrue(mediaTextBlocks.Where(text => text.FontSize == 18).Any());
            Assert.IsTrue(mediaTextBlocks.All(text => Equals(text.FontFamily, application.Resources["AppDisplayFontFamily"]) ||
                Equals(text.FontFamily, application.Resources["AppTextFontFamily"])));
            Assert.IsTrue(mediaTextBlocks.Where(text => text.FontSize == 18).All(text =>
                text.FontWeight == FontWeights.ExtraBold));
            Assert.IsTrue(mediaTextBlocks.Where(text => text.FontSize == 15).Any());
            Assert.IsTrue(mediaTextBlocks.Where(text => text.FontSize == 15).All(text =>
                text.FontWeight == FontWeights.DemiBold));

            var sourceText = Descendants<TextBlock>(mediaSource).Single();
            Assert.AreEqual(12d, sourceText.FontSize);
            Assert.AreEqual(FontWeights.DemiBold, sourceText.FontWeight);

            var lyricText = Descendants<TextBlock>(lyrics).ToArray();
            Assert.IsTrue(lyricText.Where(text => text.FontSize == 15).All(text =>
                text.FontWeight == FontWeights.ExtraBold));
            Assert.IsTrue(lyricText.Where(text => text.FontSize == 13).All(text =>
                text.FontWeight == FontWeights.DemiBold));

            var metricsText = Descendants<TextBlock>(metrics).Single();
            Assert.AreEqual(13d, metricsText.FontSize);
            Assert.AreEqual(FontWeights.DemiBold, metricsText.FontWeight);

            var batteryText = Descendants<TextBlock>(battery).Single(text => text.Text == "--%");
            Assert.AreEqual(16d, batteryText.FontSize);
            Assert.AreEqual(FontWeights.DemiBold, batteryText.FontWeight);
            Assert.AreEqual(600, chart.LabelFontWeight.ToOpenTypeWeight());

            application.Dispatcher.Invoke(() => ApplicationResourceCoordinator.ApplyFontResources(
                application,
                new FontSettings(LatinFontPreset.Verdana, CjkFontPreset.SimSun, 400)));
            PumpDispatcher(application.Dispatcher);
            Assert.AreEqual(300, ((FontWeight)application.Resources["AppTextFontWeight"]).ToOpenTypeWeight());
            Assert.AreEqual(400, ((FontWeight)application.Resources["AppDisplayFontWeight"]).ToOpenTypeWeight());
            Assert.AreEqual(300, chart.LabelFontWeight.ToOpenTypeWeight());
            Assert.AreEqual(FontWeights.Light, sourceText.FontWeight);
            Assert.AreEqual(FontWeights.Light, metricsText.FontWeight);
            Assert.AreEqual(FontWeights.Light, batteryText.FontWeight);
            Assert.AreEqual(FontWeights.Light, sourceText.FontWeight);
            Assert.AreEqual(FontWeights.Light, metricsText.FontWeight);
            Assert.AreEqual(FontWeights.Light, batteryText.FontWeight);
            Assert.AreEqual(12d, sourceText.FontSize);
            Assert.AreEqual(13d, metricsText.FontSize);
            Assert.AreEqual(16d, batteryText.FontSize);
        }
        finally
        {
            hostWindow?.Close();
            application.MainWindow = previousMainWindow;
            foreach (var (key, value) in previousResources)
            {
                if (value is null) application.Resources.Remove(key);
                else application.Resources[key] = value;
            }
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
