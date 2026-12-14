using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Xml.Linq;
using AFMedia.LayoutEditor.Wpf.Views;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class ProductNamingResourceTests
{
    [STATestMethod]
    public void RenamedPackResourcesAndEditorNamespaceLoadAtRuntime()
    {
        _ = Application.Current ?? new Application();
        var icon = Application.GetResourceStream(new Uri("pack://application:,,,/AF Media;component/icon.ico"));
        Assert.IsNotNull(icon);
        using (icon.Stream) Assert.IsGreaterThan(0L, icon.Stream.Length);
        var dictionary = new ResourceDictionary
        {
            Source = new Uri("/AF Media;component/Resources/Themes/Settings.Fluent.xaml", UriKind.RelativeOrAbsolute)
        };
        Assert.IsInstanceOfType<Style>(dictionary["SettingsNavigationLabelStyle"]);
        var assembly = typeof(ComponentPaletteView).Assembly;
        Assert.AreEqual("AF Media.LayoutEditor.Wpf", assembly.GetName().Name);
        var palette = XamlReader.Parse("<editor:ComponentPaletteView xmlns:editor=\"urn:soundview:af-media:layout-editor\" />");
        Assert.IsInstanceOfType<ComponentPaletteView>(palette);
    }

    [TestMethod]
    public void SettingsWindowUsesRenamedAssembliesForEditorAndResources()
    {
        var settings = XDocument.Load(Path.Combine(FindRepositoryDirectory(), "src", "AF Media", "Settings", "SettingsWindow.xaml"));
        var declarations = settings.Root!.Attributes().Where(attribute => attribute.IsNamespaceDeclaration)
            .Select(attribute => attribute.Value).ToArray();

        CollectionAssert.Contains(declarations, "urn:soundview:af-media:layout-editor");
        Assert.AreEqual("{DynamicResource SoundViewWindowIcon}", (string?)settings.Root.Attribute("Icon"));
        var resourceSources = settings.Descendants().Attributes("Source").Select(attribute => attribute.Value).ToArray();
        CollectionAssert.Contains(resourceSources, "/AF Media;component/Resources/Themes/Settings.Fluent.xaml");
        CollectionAssert.Contains(resourceSources, "{DynamicResource SoundViewMenuIcon}");
    }

    [TestMethod]
    [DataRow(typeof(PresentMonPermissionService), "AF Media.PermissionHelper.exe")]
    [DataRow(typeof(HardwareTemperatureService), "AF Media.TemperatureHelper.exe")]
    public void HelperExecutableNamesMatchThePublishedProjects(Type serviceType, string expectedFileName)
    {
        var field = serviceType.GetField("HelperFileName", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.IsNotNull(field);
        Assert.AreEqual(expectedFileName, field.GetRawConstantValue());
    }

    private static string FindRepositoryDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "AF Media.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate AF Media.slnx from the test output directory.");
    }
}
