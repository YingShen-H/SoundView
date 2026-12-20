using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Components.BuiltIn;
using AFMedia.Layout.Widgets;
using AFMedia.Models;
using AFMedia.Services;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SettingsFontWeightWindowTests
{
    [STATestMethod]
    public void AppearanceFontWeightSliderUpdatesActualSettingsWindowTextAfterSaveDelay()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-media-settings-font-weight-window-");
        var application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var resourceKeys = new[]
        {
            "AppTextFontFamily", "AppDisplayFontFamily",
            "AppTextFontWeight", "AppDisplayFontWeight",
            "SettingsTextFontWeight", "SettingsDisplayFontWeight"
        };
        var previousResources = resourceKeys.ToDictionary(
            key => key,
            key => application.Resources.Contains(key) ? application.Resources[key] : null);
        var previousMergedDictionaries = application.Resources.MergedDictionaries.ToArray();
        SettingsWindow? window = null;
        SystemThemeService? themeService = null;
        ApplicationResourceCoordinator? resourceCoordinator = null;

        try
        {
            ConfigurationDataPathService.Configure(root.FullName);
            var coordinator = new SettingsCoordinator();
            coordinator.UpdateFont(coordinator.Current.Font with { Weight = 300 });
            themeService = new SystemThemeService(application);
            resourceCoordinator = new ApplicationResourceCoordinator(
                application,
                coordinator,
                themeService,
                () => null);
            resourceCoordinator.InitializeFontResources();

            var registry = new BuiltInComponentRegistry();
            window = new SettingsWindow(
                coordinator,
                new SettingsWindowViewModel(),
                registry,
                new Schema5ComponentSettingsMapper(registry));
            var navigation = (ListBox)window.FindName("NavigationList");
            navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>()
                .Single(item => Equals(item.Tag, "Appearance"));
            window.Show();
            PumpDispatcher(window.Dispatcher);

            Assert.AreEqual(TextFormattingMode.Ideal, TextOptions.GetTextFormattingMode(window));
            Assert.AreEqual(TextRenderingMode.Grayscale, TextOptions.GetTextRenderingMode(window));

            var slider = (Slider)window.FindName("FontWeightSlider");
            var preview = (TextBlock)window.FindName("FontPreviewText");
            var appearancePage = (StackPanel)window.FindName("AppearancePage");
            var pageTitle = appearancePage.Children.OfType<TextBlock>().First();
            var description = appearancePage.Children.OfType<TextBlock>().Skip(1).First();
            var rowTitleStyle = (Style)window.FindResource("SettingsRowTitleStyle");
            var rowDescriptionStyle = (Style)window.FindResource("SettingsRowDescriptionStyle");
            var rowTitle = Descendants<TextBlock>(appearancePage)
                .First(text => ReferenceEquals(text.Style, rowTitleStyle));
            var rowDescription = Descendants<TextBlock>(appearancePage)
                .Where(text => ReferenceEquals(text.Style, rowDescriptionStyle))
                .Skip(1)
                .First();
            Assert.AreEqual(300, coordinator.Current.Font.Weight);
            Assert.AreEqual(300, pageTitle.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(300, description.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(300, rowTitle.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(300, rowDescription.FontWeight.ToOpenTypeWeight());

            slider.Value = 900;
            Assert.AreEqual(900, preview.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(300, pageTitle.FontWeight.ToOpenTypeWeight(),
                "The real settings page should update through the save notification, not just the local preview.");
            PumpDispatcherFor(window.Dispatcher, TimeSpan.FromMilliseconds(380));

            Assert.AreEqual(900, coordinator.Current.Font.Weight);
            Assert.AreEqual(900, ((FontWeight)application.Resources["SettingsDisplayFontWeight"]).ToOpenTypeWeight());
            Assert.AreEqual(700, ((FontWeight)application.Resources["SettingsTextFontWeight"]).ToOpenTypeWeight());
            Assert.AreEqual(900, pageTitle.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(700, description.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(900, rowTitle.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(700, rowDescription.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(900, preview.FontWeight.ToOpenTypeWeight());

            slider.Value = 300;
            PumpDispatcherFor(window.Dispatcher, TimeSpan.FromMilliseconds(380));
            Assert.AreEqual(300, coordinator.Current.Font.Weight);
            Assert.AreEqual(300, pageTitle.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(300, description.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(300, rowTitle.FontWeight.ToOpenTypeWeight());
            Assert.AreEqual(300, rowDescription.FontWeight.ToOpenTypeWeight());
        }
        finally
        {
            window?.Close();
            resourceCoordinator?.Dispose();
            themeService?.Dispose();
            foreach (var (key, value) in previousResources)
            {
                if (value is null) application.Resources.Remove(key);
                else application.Resources[key] = value;
            }

            application.Resources.MergedDictionaries.Clear();
            foreach (var dictionary in previousMergedDictionaries)
            {
                application.Resources.MergedDictionaries.Add(dictionary);
            }

            ConfigurationDataPathService.Configure(originalRoot);
            root.Delete(recursive: true);
        }
    }

    private static void PumpDispatcher(Dispatcher dispatcher) =>
        dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void PumpDispatcherFor(Dispatcher dispatcher, TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = duration
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
    }
}
