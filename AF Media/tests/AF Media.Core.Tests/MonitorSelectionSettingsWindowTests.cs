using System.IO;
using System.Windows;
using System.Windows.Controls;
using AFMedia.Components.BuiltIn;
using AFMedia.Interop;
using AFMedia.Layout.Widgets;
using AFMedia.Models;
using AFMedia.Services;
using AFMedia.Settings;
using SoundView.Core.Models;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MonitorSelectionSettingsWindowTests
{
    [STATestMethod]
    [DataRow(2070, false, 100, 50)]
    [DataRow(1919, false, null, null)]
    [DataRow(2070, true, 260, 80)]
    public void SelectingScreenAfterNumberGapBindsDeviceAndMigratesLegacyPosition(
        int legacyLeft, bool alreadySaved, int? migratedX, int? migratedY)
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var originalMigration = ConfigurationDataPathService.AllowLegacyMigration;
        var originalLocalSettings = ConfigurationDataPathService.UseLocalSettings;
        var root = Path.Combine(Path.GetTempPath(), "af-media-screen-options-" + Guid.NewGuid().ToString("N"));
        var application = Application.Current ?? new Application();
        var language = new ResourceDictionary
        {
            Source = new Uri("/AF Media;component/Resources/Languages/en-US.xaml", UriKind.Relative)
        };
        application.Resources.MergedDictionaries.Add(language);
        try
        {
            ConfigurationDataPathService.Configure(root, allowLegacyMigration: false, useLocalSettings: true);
            var legacyPlacement = new ScreenPlacementState(100, 24, 4);
            const string deskPlacementKey = "hardware:serial:desk";
            WindowSettingsService.Save(WindowSettings.Default with
            {
                PreferredScreenIndex = 2,
                FloatingLeft = legacyLeft,
                FloatingTop = 95
            });
            var savedPlacements = PlacementSettings.Default.WithScreenPlacement(2, legacyPlacement);
            var savedStablePlacement = new ScreenPlacementState(150, 28, 6)
            {
                FloatingOffsetXDip = 260,
                FloatingOffsetYDip = 80
            };
            if (alreadySaved)
            {
                savedPlacements = savedPlacements.WithMonitorPlacement(deskPlacementKey, savedStablePlacement);
            }
            PlacementSettingsService.Save(savedPlacements);
            IReadOnlyList<MonitorInfo> monitors =
            [
                new(@"\\.\DISPLAY1", "Internal display", 0, 0, 1920, 1080, true, new("serial:internal", "path:internal")),
                new(@"\\.\DISPLAY3", "Desk monitor", 1920, 0, 4480, 1440, false, new("serial:desk", "path:desk"))
            ];
            var catalog = new MonitorCatalogService(() => monitors);
            catalog.RefreshAsync().GetAwaiter().GetResult();
            var coordinator = new SettingsCoordinator();
            var registry = new BuiltInComponentRegistry();
            var window = new SettingsWindow(
                coordinator, new SettingsWindowViewModel(), registry, new Schema5ComponentSettingsMapper(registry),
                monitorCatalog: catalog)
            {
                MonitorWorkAreaProvider = deviceName => deviceName == @"\\.\DISPLAY3"
                    ? (new NativeMethods.Rect { Left = 1920, Top = 20, Right = 4480, Bottom = 1400 }, 1.5)
                    : null
            };
            try
            {
                var combo = (ComboBox)window.FindName("ScreenComboBox");
                var legacyOption = (ComboBoxItem)combo.SelectedItem;
                StringAssert.Contains((string)legacyOption.Content, "select again");
                Assert.IsFalse(legacyOption.IsEnabled);
                Assert.IsNull(coordinator.Current.Window.PreferredMonitor);

                combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().Single(item =>
                    (string)item.Content == "Screen 3 · Desk monitor · 2560 × 1440");

                Assert.AreEqual(3, coordinator.Current.Window.PreferredScreenIndex);
                Assert.AreEqual("serial:desk", coordinator.Current.Window.PreferredMonitor?.Identity.HardwareId);
                var placement = (alreadySaved ? savedStablePlacement : legacyPlacement) with
                {
                    FloatingOffsetXDip = migratedX,
                    FloatingOffsetYDip = migratedY
                };
                Assert.AreEqual(placement, coordinator.Current.Placement.GetMonitorPlacement(deskPlacementKey));
                Assert.AreEqual(placement, PlacementSettingsService.Load().GetMonitorPlacement(deskPlacementKey));
                Assert.AreEqual(coordinator.Current.Window.PreferredMonitor, WindowSettingsService.Load().PreferredMonitor);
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
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
