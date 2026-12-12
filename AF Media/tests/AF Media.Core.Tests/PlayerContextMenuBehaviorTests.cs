using System.IO;
using AFMedia.Models;
using AFMedia.Services;
using SoundView.Core.Models;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class PlayerContextMenuBehaviorTests
{
    [TestMethod]
    public void HostModeCommandAlternatesBetweenTaskbarAndFloating()
    {
        Assert.AreEqual(
            WindowHostMode.Floating,
            WindowHostModeService.GetAlternateMode(WindowHostMode.Taskbar));
        Assert.AreEqual(
            WindowHostMode.Taskbar,
            WindowHostModeService.GetAlternateMode(WindowHostMode.Floating));
        Assert.AreEqual(
            WindowHostMode.Taskbar,
            WindowHostModeService.GetAlternateMode(
                WindowHostModeService.GetAlternateMode(WindowHostMode.Taskbar)));
    }

    [TestMethod]
    public void SelectingScreenStoresStableIdentityThatSurvivesDisplayReordering()
    {
        var first = new MonitorInfo(
            @"\\.\DISPLAY1", "Desk display", 0, 0, 1920, 1080, true,
            new("serial:desk", "path:desk"));
        var second = new MonitorInfo(
            @"\\.\DISPLAY3", "Studio display", 1920, 0, 3840, 2160, false,
            new("serial:studio", "path:studio"));

        var selectedSettings = MonitorSelectionService.SelectMonitor(
            WindowSettings.Default,
            second,
            displayNumber: 3,
            [first, second]);

        Assert.IsNotNull(selectedSettings);
        Assert.AreEqual(3, selectedSettings.Value.PreferredScreenIndex);
        Assert.AreEqual("serial:studio", selectedSettings.Value.PreferredMonitor?.Identity.HardwareId);
        Assert.AreEqual(second.Id,
            MonitorSelectionService.Resolve(selectedSettings.Value, [second, first])?.Id);
    }

    [TestMethod]
    public void SelectingScreenRejectsMonitorsWithoutAStableBindableIdentity()
    {
        var unbindable = new MonitorInfo(
            @"\\.\DISPLAY2", "Virtual display", 0, 0, 1280, 720, false);

        var selectedSettings = MonitorSelectionService.SelectMonitor(
            WindowSettings.Default,
            unbindable,
            displayNumber: 2,
            [unbindable]);

        Assert.IsNull(selectedSettings);
    }

    [TestMethod]
    public void SelectingStableMonitorDoesNotRequireWindowsDisplayOrdinal()
    {
        var monitor = new MonitorInfo(
            @"\\.\DISPLAY2", "Studio display", 0, 0, 2560, 1440, false,
            new("serial:studio", "path:studio"));

        var selectedSettings = MonitorSelectionService.SelectMonitor(
            WindowSettings.Default,
            monitor,
            displayNumber: 0,
            [monitor]);

        Assert.IsNotNull(selectedSettings);
        Assert.AreEqual(0, selectedSettings.Value.PreferredScreenIndex);
        Assert.AreEqual("serial:studio", selectedSettings.Value.PreferredMonitor?.Identity.HardwareId);
        Assert.AreEqual(monitor.Id, MonitorSelectionService.Resolve(selectedSettings.Value, [monitor])?.Id);
    }

    [TestMethod]
    public void PlayerContextMenuUsesHeaderCardIconsAndPairedExitSeparator()
    {
        var repositoryDirectory = FindAFMediaDirectory();
        var appXaml = File.ReadAllText(Path.Combine(repositoryDirectory, "src", "AF Media", "App.xaml"));
        var mainWindowXaml = File.ReadAllText(Path.Combine(repositoryDirectory, "src", "AF Media", "MainWindow.xaml"));
        var mainWindowCs = File.ReadAllText(Path.Combine(repositoryDirectory, "src", "AF Media", "MainWindow.xaml.cs"));

        StringAssert.Contains(appXaml, "x:Key=\"PlayerMenuHeaderItemStyle\"");
        StringAssert.Contains(appXaml, "ContextMenuShadowEffect");
        StringAssert.Contains(appXaml, "x:Static MenuItem.SeparatorStyleKey");
        StringAssert.Contains(mainWindowXaml, "Style=\"{StaticResource PlayerMenuHeaderItemStyle}\"");
        StringAssert.Contains(mainWindowXaml, "<Separator x:Name=\"ExitSeparator\" />");
        StringAssert.Contains(mainWindowXaml, "<MenuItem.Icon>");
        StringAssert.Contains(mainWindowCs, "ExitSeparator.Visibility = isSoundViewManaged");
    }

    [TestMethod]
    public void AudioDevicePopupsUseUnifiedContextMenuVisualStyle()
    {
        var repositoryDirectory = FindAFMediaDirectory();
        var appXaml = File.ReadAllText(Path.Combine(repositoryDirectory, "src", "AF Media", "App.xaml"));
        var mainWindowXaml = File.ReadAllText(Path.Combine(repositoryDirectory, "src", "AF Media", "MainWindow.xaml"));

        StringAssert.Contains(appXaml, "x:Key=\"DevicePopupListBoxStyle\"");
        StringAssert.Contains(appXaml, "HorizontalScrollBarVisibility=\"Disabled\"");

        var listStyleStart = appXaml.IndexOf("x:Key=\"OutputDeviceListItemStyle\"", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, listStyleStart);
        var listStyleSlice = appXaml[listStyleStart..];
        StringAssert.Contains(listStyleSlice, "x:Name=\"CheckGlyph\"");
        StringAssert.Contains(listStyleSlice, "x:Name=\"SelectionIndicator\"");
        StringAssert.Contains(listStyleSlice, "ContextMenuAccentBrush");
        StringAssert.Contains(listStyleSlice, "ContextMenuSelectionBrush");

        var inputPopupStart = mainWindowXaml.IndexOf("x:Name=\"InputDevicePopup\"", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, inputPopupStart);
        var inputPopupSlice = mainWindowXaml[inputPopupStart..];
        StringAssert.Contains(inputPopupSlice, "ContextMenuBackgroundBrush");
        StringAssert.Contains(inputPopupSlice, "ContextMenuBorderBrush");
        StringAssert.Contains(inputPopupSlice, "ContextMenuHeaderBrush");
        StringAssert.Contains(inputPopupSlice, "ContextMenuHeaderBorderBrush");
        StringAssert.Contains(inputPopupSlice, "ContextMenuShadowEffect");
        StringAssert.Contains(inputPopupSlice, "Style=\"{StaticResource DevicePopupListBoxStyle}\"");
        StringAssert.Contains(inputPopupSlice, "&#xE720;");
    }

    private static string FindAFMediaDirectory()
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
