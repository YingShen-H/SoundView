using System.IO;
using System.Windows;
using System.Windows.Controls;
using AFMedia.Components.BuiltIn;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Widgets;
using AFMedia.Services;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LayoutPreviewConfigurationDefaultsTests
{
    [STATestMethod]
    public void LayoutConfigurationDropdown_AlwaysShowsNonDeletableDefaultConfiguration()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-media-default-preset-");
        var application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var language = new ResourceDictionary
        {
            Source = new Uri("/AF Media;component/Resources/Languages/zh-CN.xaml", UriKind.Relative)
        };
        application.Resources.MergedDictionaries.Add(language);
        try
        {
            ConfigurationDataPathService.Configure(root.FullName);
            var registry = new BuiltInComponentRegistry();
            var coordinator = new SettingsCoordinator();
            var window = new SettingsWindow(
                coordinator, new SettingsWindowViewModel(), registry, new Schema5ComponentSettingsMapper(registry));
            try
            {
                var navigation = (ListBox)window.FindName("NavigationList");
                navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "Layout"));
                var size = new Size(window.Width, window.Height);
                window.Measure(size);
                window.Arrange(new Rect(size));

                var combo = (ComboBox)window.FindName("LayoutPreviewConfigurationComboBox");
                Assert.AreEqual(2, combo.Items.Count);
                Assert.AreEqual(1, combo.SelectedIndex);

                var defaultItem = (ComboBoxItem)combo.Items[1];
                var defaultConfig = defaultItem.Tag as LayoutPreviewConfiguration;
                Assert.IsNotNull(defaultConfig);
                Assert.AreEqual(LayoutPreviewConfigurationService.DefaultConfigurationName, defaultConfig.Name);
                Assert.IsTrue(LayoutPreviewConfigurationService.IsBuiltInDefault(defaultConfig));
                Assert.IsTrue(LayoutPreviewConfigurationService.AreLayoutsEquivalent(
                    LayoutDefaultTemplates.LoadDocument(),
                    defaultConfig.Layout));
                Assert.IsFalse(((Grid)defaultItem.Content).Children.OfType<Button>().Any());

                var customLayout = LayoutDefaultTemplates.LoadDocument() with
                {
                    Horizontal = LayoutDefaultTemplates.LoadHorizontal() with
                    {
                        Surface = LayoutDefaultTemplates.LoadHorizontal().Surface with
                        {
                            GapDip = LayoutDefaultTemplates.LoadHorizontal().Surface.GapDip + 2
                        }
                    }
                };
                var customConfig = new LayoutPreviewConfiguration("日常", DateTimeOffset.UtcNow, customLayout);
                LayoutPreviewConfigurationService.Save(
                    [customConfig],
                    LayoutPreviewConfigurationService.DefaultConfigurationName);
                var reloadMethod = typeof(SettingsWindow).GetMethod(
                    "ReloadLayoutPreviewConfigurations",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.IsNotNull(reloadMethod);
                reloadMethod.Invoke(window, [null]);

                Assert.AreEqual(3, combo.Items.Count);
                Assert.AreEqual(1, combo.SelectedIndex);
                Assert.IsFalse(((Grid)((ComboBoxItem)combo.Items[1]).Content).Children.OfType<Button>().Any());
                Assert.IsTrue(((Grid)((ComboBoxItem)combo.Items[2]).Content).Children.OfType<Button>().Any());

                var pendingDeleteField = typeof(SettingsWindow).GetField(
                    "_pendingLayoutPreviewConfigurationDelete",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var confirmDeleteMethod = typeof(SettingsWindow).GetMethod(
                    "ConfirmLayoutPreviewConfigurationDelete",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.IsNotNull(pendingDeleteField);
                Assert.IsNotNull(confirmDeleteMethod);
                pendingDeleteField.SetValue(window, defaultConfig);
                confirmDeleteMethod.Invoke(window, null);
                Assert.AreEqual(3, combo.Items.Count);
                Assert.AreEqual(
                    LayoutPreviewConfigurationService.DefaultConfigurationName,
                    (((ComboBoxItem)combo.Items[1]).Tag as LayoutPreviewConfiguration)?.Name);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            application.Resources.MergedDictionaries.Remove(language);
            ConfigurationDataPathService.Configure(originalRoot);
            root.Delete(recursive: true);
        }
    }
}
