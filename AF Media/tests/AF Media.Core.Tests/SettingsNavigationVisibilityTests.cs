using System.IO;
using System.Xml.Linq;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class SettingsNavigationVisibilityTests
{
    private static readonly XNamespace PresentationNamespace =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace XamlNamespace =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    [TestMethod]
    public void CollapsedNavigationHidesLabelsAndCentersIcons()
    {
        var repositoryDirectory = FindRepositoryDirectory();
        var settingsWindow = XDocument.Load(Path.Combine(
            repositoryDirectory,
            "src",
            "AF Media",
            "Settings",
            "SettingsWindow.xaml"));
        var theme = XDocument.Load(Path.Combine(
            repositoryDirectory,
            "src",
            "AF Media",
            "Resources",
            "Themes",
            "Settings.Fluent.xaml"));

        var navigationList = settingsWindow
            .Descendants(PresentationNamespace + "ListBox")
            .Single(element => (string?)element.Attribute(XamlNamespace + "Name") == "NavigationList");
        var labels = navigationList
            .Descendants(PresentationNamespace + "TextBlock")
            .Where(element => ((string?)element.Attribute("Text"))?.Contains(
                "Settings.Nav.",
                StringComparison.Ordinal) == true)
            .ToArray();

        Assert.HasCount(7, labels);
        Assert.IsTrue(labels.All(element =>
                (string?)element.Attribute("Style") == "{StaticResource SettingsNavigationLabelStyle}"),
            "Every settings navigation label must use the collapse-aware style.");

        var labelStyle = theme
            .Descendants(PresentationNamespace + "Style")
            .Single(element => (string?)element.Attribute(XamlNamespace + "Key") ==
                "SettingsNavigationLabelStyle");
        var collapsedLabelTrigger = labelStyle
            .Descendants(PresentationNamespace + "DataTrigger")
            .SingleOrDefault(IsCollapsedNavigationTrigger);
        Assert.IsNotNull(collapsedLabelTrigger,
            "Navigation labels must collapse when IsNavigationPaneExpanded is false.");
        Assert.IsTrue(collapsedLabelTrigger
            .Elements(PresentationNamespace + "Setter")
            .Any(setter => (string?)setter.Attribute("Property") == "Visibility" &&
                           (string?)setter.Attribute("Value") == "Collapsed"));

        var itemStyle = theme
            .Descendants(PresentationNamespace + "Style")
            .Single(element => (string?)element.Attribute(XamlNamespace + "Key") ==
                "SettingsNavigationItemStyle");
        var collapsedItemTrigger = itemStyle
            .Descendants(PresentationNamespace + "DataTrigger")
            .SingleOrDefault(IsCollapsedNavigationTrigger);
        Assert.IsNotNull(collapsedItemTrigger,
            "Navigation items must center icons when IsNavigationPaneExpanded is false.");
        Assert.IsTrue(collapsedItemTrigger
            .Elements(PresentationNamespace + "Setter")
            .Any(setter => (string?)setter.Attribute("Property") == "HorizontalContentAlignment" &&
                           (string?)setter.Attribute("Value") == "Center"));
    }

    [TestMethod]
    public void SidebarCategoriesAndPagesGroupControlsByFunction()
    {
        var repositoryDirectory = FindRepositoryDirectory();
        var settingsWindow = XDocument.Load(Path.Combine(
            repositoryDirectory,
            "src",
            "AF Media",
            "Settings",
            "SettingsWindow.xaml"));

        var navigationList = settingsWindow
            .Descendants(PresentationNamespace + "ListBox")
            .Single(element => (string?)element.Attribute(XamlNamespace + "Name") == "NavigationList");
        var navTags = navigationList
            .Elements(PresentationNamespace + "ListBoxItem")
            .Select(item => (string?)item.Attribute("Tag"))
            .ToArray();
        CollectionAssert.AreEqual(
            new[] { "General", "Layout", "LayoutEditor", "Appearance", "Performance", "Plugins", "WirelessBattery" },
            navTags);
        var wirelessBatteryNavItem = navigationList
            .Elements(PresentationNamespace + "ListBoxItem")
            .Single(item => (string?)item.Attribute("Tag") == "WirelessBattery");
        Assert.AreEqual("Collapsed", (string?)wirelessBatteryNavItem.Attribute("Visibility"));

        AssertPageContainsControls(settingsWindow, "GeneralPage",
            "LanguageFollowSystemRadioButton",
            "NoMediaStateEnabledCheckBox",
            "HideArtworkWhenNoMediaCheckBox",
            "HideMiddleContainerWhenNoMediaCheckBox",
            "HideTrailingContainerWhenNoMediaCheckBox");
        AssertPageContainsControls(settingsWindow, "LayoutPage",
            "TaskbarModeRadioButton",
            "ScreenComboBox",
            "AutomaticLayoutRadioButton",
            "AlwaysOnTopCheckBox",
            "AutomaticPlacementCheckBox",
            "LockPositionCheckBox");
        AssertPageContainsControls(settingsWindow, "AppearancePage",
            "FontLatinComboBox",
            "FontCjkComboBox",
            "FontWeightSlider",
            "AutomaticForegroundRadioButton",
            "EnhancedReadabilityCheckBox",
            "AutomaticMenuThemeRadioButton",
            "MenuBackdropCheckBox");
        AssertPageContainsControls(settingsWindow, "PerformancePage",
            "LowGpuModeCheckBox",
            "ConfigureFpsPermissionButton",
            "ImportSettingsCheckBox",
            "ImportLayoutEditorCheckBox",
            "ImportConfigurationButton",
            "ExportConfigurationButton",
            "ResetDefaultsButton");
        AssertPageContainsControls(settingsWindow, "PluginsPage",
            "ImportPluginZipButton",
            "ImportPluginFolderButton",
            "OpenPluginsFolderButton");
        AssertPageContainsControls(settingsWindow, "WirelessBatteryPage",
            "WirelessBatterySettingsPanel");
    }

    private static void AssertPageContainsControls(
        XDocument document,
        string pageName,
        params string[] controlNames)
    {
        var page = document
            .Descendants()
            .Single(element => (string?)element.Attribute(XamlNamespace + "Name") == pageName);
        var descendantNames = page
            .Descendants()
            .Select(element => (string?)element.Attribute(XamlNamespace + "Name"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToArray();
        foreach (var controlName in controlNames)
        {
            CollectionAssert.Contains(
                descendantNames,
                controlName,
                $"{pageName} should contain {controlName}.");
        }
    }

    private static bool IsCollapsedNavigationTrigger(XElement trigger) =>
        (string?)trigger.Attribute("Value") == "False" &&
        ((string?)trigger.Attribute("Binding"))?.Contains(
            "DataContext.IsNavigationPaneExpanded",
            StringComparison.Ordinal) == true;

    private static string FindRepositoryDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AF Media.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate AF Media.slnx from the test output directory.");
    }
}
