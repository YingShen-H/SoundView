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
using SoundView.Core.Models;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FontSelectionSettingsWindowTests
{
    [STATestMethod]
    public void FontSelectionAndDropdownShowTheSameNames()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var originalMigration = ConfigurationDataPathService.AllowLegacyMigration;
        var originalLocalSettings = ConfigurationDataPathService.UseLocalSettings;
        var root = Directory.CreateTempSubdirectory("af-media-font-options-");
        var application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var language = new ResourceDictionary
        {
            Source = new Uri("/AF Media;component/Resources/Languages/zh-CN.xaml", UriKind.Relative)
        };
        application.Resources.MergedDictionaries.Add(language);
        try
        {
            ConfigurationDataPathService.Configure(root.FullName, allowLegacyMigration: false, useLocalSettings: true);
            var registry = new BuiltInComponentRegistry();
            var coordinator = new SettingsCoordinator();
            var window = new SettingsWindow(
                coordinator, new SettingsWindowViewModel(), registry, new Schema5ComponentSettingsMapper(registry));
            try
            {
                var navigation = (ListBox)window.FindName("NavigationList");
                navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "Appearance"));
                var size = new Size(window.Width, window.Height);
                window.Measure(size);
                window.Arrange(new Rect(size));

                var latin = (ComboBox)window.FindName("FontLatinComboBox");
                var cjk = (ComboBox)window.FindName("FontCjkComboBox");
                latin.ApplyTemplate();
                cjk.ApplyTemplate();
                var preview = (TextBlock)window.FindName("FontPreviewText");
                AssertSelection("Segoe UI", "微软雅黑");

                latin.SelectedIndex = (int)LatinFontPreset.Verdana;
                cjk.SelectedIndex = (int)CjkFontPreset.SimSun;
                Assert.AreEqual(LatinFontPreset.Verdana, coordinator.Current.Font.Latin);
                Assert.AreEqual(CjkFontPreset.SimSun, coordinator.Current.Font.Cjk);
                Assert.AreEqual(FontSettings.ResolveText(LatinFontPreset.Verdana, CjkFontPreset.SimSun), preview.FontFamily.Source);
                AssertSelection("Verdana", "宋体");

                latin.SelectedIndex = (int)LatinFontPreset.SegoeUi;
                cjk.SelectedIndex = (int)CjkFontPreset.MicrosoftYaHei;
                AssertSelection("Segoe UI", "微软雅黑");
                Assert.AreEqual("Segoe UI", ((ComboBoxItem)latin.SelectedItem).Content);
                Assert.AreEqual("微软雅黑", ((ComboBoxItem)cjk.SelectedItem).Content);
                Assert.AreEqual("系统默认", ((ComboBoxItem)cjk.Items[(int)CjkFontPreset.SystemDefault]).Content);

                void AssertSelection(string latinName, string cjkName)
                {
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    Assert.AreEqual(latinName, ReadSelection(latin), "Latin font selection caption");
                    Assert.AreEqual(cjkName, ReadSelection(cjk), "CJK font selection caption");
                }
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            application.Resources.MergedDictionaries.Remove(language);
            ConfigurationDataPathService.Configure(originalRoot, originalMigration, originalLocalSettings);
            root.Delete(recursive: true);
        }
    }

    private static string ReadSelection(ComboBox combo) =>
        VisualDescendants(combo).OfType<ContentPresenter>().Select(presenter => presenter.Content).OfType<string>().Single();

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject element)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            var child = VisualTreeHelper.GetChild(element, index);
            yield return child;
            foreach (var descendant in VisualDescendants(child))
            {
                yield return descendant;
            }
        }
    }
}
