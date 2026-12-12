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
public sealed class NoMediaModeComboBoxLayoutTests
{
    [STATestMethod]
    public void NoMediaModeComboBoxDoesNotClipSelectedCaptionAcrossFonts()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-media-nomedia-combo-");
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
                var rootGrid = (FrameworkElement)window.FindName("RootSurfaceGrid");
                var combo = (ComboBox)window.FindName("NoMediaModeComboBox");
                var size = new Size(window.Width, window.Height);

                foreach (var cjk in Enum.GetValues<CjkFontPreset>())
                {
                    application.Resources["AppTextFontFamily"] = new FontFamily(
                        FontSettings.ResolveText(LatinFontPreset.SegoeUi, cjk));
                    window.FontFamily = (FontFamily)application.Resources["AppTextFontFamily"];

                    for (var index = 0; index < combo.Items.Count; index++)
                    {
                        combo.SelectedIndex = index;
                        rootGrid.Measure(size);
                        rootGrid.Arrange(new Rect(size));
                        rootGrid.UpdateLayout();
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        combo.ApplyTemplate();
                        rootGrid.UpdateLayout();

                        var presenter = VisualDescendants(combo).OfType<ContentPresenter>().First();
                        var textBlock = VisualDescendants(presenter).OfType<TextBlock>().First();
                        var unclippedText = new TextBlock
                        {
                            Text = presenter.Content?.ToString() ?? string.Empty,
                            FontFamily = combo.FontFamily,
                            FontSize = combo.FontSize,
                            FontWeight = combo.FontWeight
                        };
                        unclippedText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

                        Assert.IsGreaterThanOrEqualTo(
                            unclippedText.DesiredSize.Height - 0.5,
                            presenter.ActualHeight,
                            $"Font {cjk} item {index}: ContentPresenter height ({presenter.ActualHeight}) clipped caption height ({unclippedText.DesiredSize.Height}).");
                        Assert.IsGreaterThanOrEqualTo(
                            textBlock.ActualHeight - 0.5,
                            presenter.ActualHeight,
                            $"Font {cjk} item {index}: ContentPresenter height ({presenter.ActualHeight}) clipped TextBlock height ({textBlock.ActualHeight}).");
                    }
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
            application.Resources.Remove("AppTextFontFamily");
            ConfigurationDataPathService.Configure(originalRoot);
            root.Delete(recursive: true);
        }
    }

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
