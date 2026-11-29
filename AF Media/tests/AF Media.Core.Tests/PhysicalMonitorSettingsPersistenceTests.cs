using System.IO;
using System.Text.Json.Nodes;
using AFMedia.Models;
using AFMedia.Services;
using SoundView.Core.Models;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PhysicalMonitorSettingsPersistenceTests
{
    private string _testRoot = null!;
    private string _originalRoot = null!;
    private bool _originalMigration;
    private bool _originalLocalSettings;

    [TestInitialize]
    public void Initialize()
    {
        _originalRoot = ConfigurationDataPathService.RootDirectory;
        _originalMigration = ConfigurationDataPathService.AllowLegacyMigration;
        _originalLocalSettings = ConfigurationDataPathService.UseLocalSettings;
        _testRoot = Path.Combine(Path.GetTempPath(), "af-media-monitor-settings-" + Guid.NewGuid().ToString("N"));
        Configure("A");
    }

    [TestCleanup]
    public void Cleanup()
    {
        ConfigurationDataPathService.Configure(_originalRoot, _originalMigration, _originalLocalSettings);
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, recursive: true);
        }
    }

    [TestMethod]
    public void MonitorIdentityAndFloatingPlacementsRoundTripAndStayInTheirInstallation()
    {
        var identity = new MonitorHardwareIdentity("serial:a", "PATH:A", true, ["serial:a", "serial:b"]);
        var selection = new MonitorSelection("My physical monitor", identity);
        var window = WindowSettings.Default with { PreferredScreenIndex = 8, PreferredMonitor = selection };
        var state = new ScreenPlacementState(200, 40, 4) { FloatingOffsetXDip = 320, FloatingOffsetYDip = 240 };
        var placement = PlacementSettings.Default.WithScreenPlacement(8, new(700, 30, 3))
            .WithMonitorPlacement("connection:PATH:A", state);

        WindowSettingsService.Save(window);
        PlacementSettingsService.Save(placement);

        Assert.AreEqual(selection, WindowSettingsService.Load().PreferredMonitor);
        Assert.AreEqual(8, WindowSettingsService.Load().PreferredScreenIndex);
        Assert.AreEqual(state, PlacementSettingsService.Load().GetMonitorPlacement("connection:PATH:A"));
        Assert.AreEqual(placement.GetScreenPlacement(8), PlacementSettingsService.Load().GetScreenPlacement(8));

        Configure("B");
        Assert.IsNull(WindowSettingsService.Load().PreferredMonitor);
        Assert.IsNull(PlacementSettingsService.Load().MonitorPlacements);
        WindowSettingsService.Save(WindowSettings.Default with { NoMediaTitle = "Independent B" });
        Configure("A");

        Assert.AreEqual(selection, WindowSettingsService.Load().PreferredMonitor);
        Assert.AreEqual(state, PlacementSettingsService.Load().GetMonitorPlacement("connection:PATH:A"));
    }

    [TestMethod]
    [DataRow("{broken json")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"DisplayName\":\"broken\",\"Identity\":null}")]
    [DataRow("{\"DisplayName\":\"broken\",\"Identity\":{\"HardwareId\":null,\"ConnectionId\":null}}")]
    public void CorruptIdentityRemainsPendingInsteadOfBecomingAutomatic(string corruptIdentity)
    {
        WindowSettingsService.Save(WindowSettings.Default);
        ReplaceStoredValue("PreferredMonitor", JsonValue.Create(corruptIdentity));

        var loaded = WindowSettingsService.Load();

        Assert.IsNotNull(loaded.PreferredMonitor);
        Assert.IsTrue(MonitorSelectionService.RequiresMonitorConfirmation(loaded));
        Assert.IsNull(MonitorSelectionService.Resolve(loaded,
            [new MonitorInfo(@"\\.\DISPLAY1", "New primary", 0, 0, 1920, 1080, true, new("serial:new", "path:new"))]));
        Assert.IsTrue(MonitorSelectionService.RequiresMonitorConfirmation(WindowSettingsService.Load()));
    }

    [TestMethod]
    public void WrongIdentityFieldTypeRemainsPending()
    {
        WindowSettingsService.Save(WindowSettings.Default);
        ReplaceStoredValue("PreferredMonitor", JsonValue.Create(123));

        Assert.IsTrue(MonitorSelectionService.RequiresMonitorConfirmation(WindowSettingsService.Load()));
    }

    [TestMethod]
    public void AmbiguousHardwareWithoutAConnectionDoesNotLoseItsSavedIdentity()
    {
        var selection = new MonitorSelection("Monitor with duplicate serial", new("serial:a", null, true, ["serial:a"]));
        WindowSettingsService.Save(WindowSettings.Default with { PreferredMonitor = selection });

        var loaded = WindowSettingsService.Load();

        Assert.AreEqual(selection, loaded.PreferredMonitor);
        Assert.IsTrue(MonitorSelectionService.RequiresMonitorConfirmation(loaded));
    }

    [TestMethod]
    public void SavingAutomaticSelectionClearsAnEarlierFixedIdentity()
    {
        WindowSettingsService.Save(WindowSettings.Default with
        {
            PreferredMonitor = new("Monitor A", new("serial:a", "PATH:A")),
            PreferredScreenIndex = 2
        });

        WindowSettingsService.Save(WindowSettings.Default);

        Assert.IsNull(WindowSettingsService.Load().PreferredMonitor);
        Assert.IsFalse(MonitorSelectionService.RequiresMonitorConfirmation(WindowSettingsService.Load()));
    }

    [TestMethod]
    public void LegacyNumbersAndPositionsRoundTripWithoutImplicitIdentityMigration()
    {
        WindowSettingsService.Save(WindowSettings.Default with { PreferredScreenIndex = 7 });
        PlacementSettingsService.Save(PlacementSettings.Default.WithScreenPlacement(7, new(250, 45, 6)));

        var loadedWindow = WindowSettingsService.Load();
        var loadedPlacement = PlacementSettingsService.Load();

        Assert.IsNull(loadedWindow.PreferredMonitor);
        Assert.IsTrue(MonitorSelectionService.RequiresMonitorConfirmation(loadedWindow));
        Assert.IsNull(loadedPlacement.MonitorPlacements);
        Assert.AreEqual(new ScreenPlacementState(250, 45, 6), loadedPlacement.GetScreenPlacement(7));
        Assert.AreEqual(ScreenPlacementState.FromSettings(loadedPlacement), loadedPlacement.GetMonitorPlacement("hardware:a"));

        PlacementSettingsService.Save(loadedPlacement.MigrateScreenPlacement(7, "hardware:a"));

        Assert.AreEqual(new ScreenPlacementState(250, 45, 6),
            PlacementSettingsService.Load().GetMonitorPlacement("hardware:a"));
    }

    [TestMethod]
    public void CorruptMonitorPlacementJsonPreservesLegacyAndGlobalPlacement()
    {
        PlacementSettingsService.Save((PlacementSettings.Default with { ManualOffsetDip = 77 })
            .WithScreenPlacement(7, new(250, 45, 6)));
        ReplaceStoredValue("MonitorPlacements", JsonValue.Create("{broken json"));

        var loaded = PlacementSettingsService.Load();

        Assert.AreEqual(77, loaded.ManualOffsetDip);
        Assert.AreEqual(new ScreenPlacementState(250, 45, 6), loaded.GetScreenPlacement(7));
        Assert.AreEqual(ScreenPlacementState.FromSettings(loaded), loaded.GetMonitorPlacement("hardware:a"));
    }

    [TestMethod]
    public void AutomaticPlacementCacheCanOnlyBeReusedOnItsSavedMonitor()
    {
        var cache = PlacementSettings.Default with
        {
            CachedAutomaticOffsetDip = 120,
            CachedTaskbarWidthDip = 2560,
            CachedPlayerWidthDip = 384,
            CachedTaskbarAlignment = TaskbarAlignment.Center
        };
        PlacementSettingsService.Save(cache);
        var legacy = PlacementSettingsService.Load();
        Assert.IsNull(legacy.GetCachedAutomaticOffsetDip("hardware:a", 2560, 384, TaskbarAlignment.Center));
        Assert.IsNull(legacy.GetCachedAutomaticOffsetDip(null, 2560, 384, TaskbarAlignment.Center));

        PlacementSettingsService.Save(cache with { CachedAutomaticMonitorKey = "hardware:a" });
        var loaded = PlacementSettingsService.Load();
        Assert.AreEqual(120, loaded.GetCachedAutomaticOffsetDip("hardware:a", 2562, 385, TaskbarAlignment.Center));
        Assert.IsNull(loaded.GetCachedAutomaticOffsetDip("hardware:b", 2560, 384, TaskbarAlignment.Center));
        Assert.IsNull(loaded.GetCachedAutomaticOffsetDip("hardware:a", 2563, 384, TaskbarAlignment.Center));
        Assert.IsNull(loaded.GetCachedAutomaticOffsetDip("hardware:a", 2560, 386, TaskbarAlignment.Center));
        Assert.IsNull(loaded.GetCachedAutomaticOffsetDip("hardware:a", 2560, 384, TaskbarAlignment.Left));
    }

    private void Configure(string installation) => ConfigurationDataPathService.Configure(
        Path.Combine(_testRoot, installation, "data"), allowLegacyMigration: false, useLocalSettings: true);

    private static void ReplaceStoredValue(string name, JsonNode? value)
    {
        var path = ConfigurationDataPathService.SettingsFilePath;
        var document = JsonNode.Parse(File.ReadAllText(path))!;
        document["Values"]![name] = value;
        File.WriteAllText(path, document.ToJsonString());
    }
}
