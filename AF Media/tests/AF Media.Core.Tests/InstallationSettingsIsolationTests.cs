using System.IO;
using AFMedia.Models;
using AFMedia.Services;
using Microsoft.Win32;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class InstallationSettingsIsolationTests
{
    private string _root = null!;
    private string _originalRoot = null!;
    private bool _originalMigration;
    private bool _originalLocalSettings;

    [TestInitialize]
    public void Initialize()
    {
        _originalRoot = ConfigurationDataPathService.RootDirectory;
        _originalMigration = ConfigurationDataPathService.AllowLegacyMigration;
        _originalLocalSettings = ConfigurationDataPathService.UseLocalSettings;
        _root = Path.Combine(Path.GetTempPath(), "af-media-isolated-" + Guid.NewGuid().ToString("N"));
        Configure("A");
    }

    [TestCleanup]
    public void Cleanup()
    {
        ConfigurationDataPathService.Configure(_originalRoot, _originalMigration, _originalLocalSettings);
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [TestMethod]
    public void ChangingWindowPositionPreservesTheEditedGridScale()
    {
        WindowSettingsService.Save(WindowSettings.Default with { LengthScalePercent = 125 });
        var coordinator = new SettingsCoordinator();
        var document = coordinator.Current.Layout;
        var expanded = LayoutRuntimeService.ExpandProfileForSurface(document.Horizontal with
        {
            Surface = document.Horizontal.Surface with { LengthScalePercent = 125 }
        });
        coordinator.UpdateLayout(document with { Horizontal = expanded });

        coordinator.UpdateWindow(coordinator.Current.Window with { FloatingLeft = 308 });

        Assert.AreEqual(100, coordinator.Current.Layout.Horizontal.Surface.LengthScalePercent);
        Assert.AreEqual(100, LayoutSettingsService.Load(coordinator.Current.Window, coordinator.Current.Metrics)
            .Horizontal.Surface.LengthScalePercent);
    }

    [TestMethod]
    public void FreshInstallationUsesDefaultsForEverySettingsService()
    {
        Assert.AreEqual(ThemeSettings.Default, ThemeSettingsService.Load());
        Assert.AreEqual(FontSettings.Default, FontSettingsService.Load());
        Assert.AreEqual(AppLanguage.FollowSystem, LanguageSettingsService.Load());
        Assert.AreEqual(MetricSettings.Default, MetricSettingsService.Load());
        Assert.AreEqual(PlacementSettings.Default, PlacementSettingsService.Load());
        Assert.AreEqual(NoMediaPresentationService.NormalizeSettings(WindowSettings.Default), WindowSettingsService.Load());
        Assert.IsFalse(File.Exists(ConfigurationDataPathService.LayoutFilePath));
        Assert.IsFalse(File.Exists(ConfigurationDataPathService.PreviewConfigurationFilePath));
    }

    [TestMethod]
    public void AllSettingsPersistInTheSelectedInstallationWithoutAffectingAnother()
    {
        var theme = ThemeSettings.Default with { MenuThemeMode = MenuThemeMode.Dark, EnhancedReadability = true };
        var font = FontSettings.Default with { Latin = LatinFontPreset.Consolas, Weight = 700 };
        var metrics = MetricSettings.Default with { LowGpuMode = !MetricSettings.Default.LowGpuMode };
        var placement = (PlacementSettings.Default with { PositionLocked = true, ManualOffsetDip = 214 })
            .WithScreenPlacement(2, new ScreenPlacementState(123, 7, 4));
        var window = WindowSettings.Default with
        {
            NoMediaTitle = "独立安装 A", NoMediaSubtitle = "独立配置", FloatingLeft = 123,
            FloatingTop = 456, HostMode = WindowHostMode.Floating, PreferredScreenIndex = 2
        };
        ThemeSettingsService.Save(theme);
        FontSettingsService.Save(font);
        LanguageSettingsService.Save(AppLanguage.EnUs);
        MetricSettingsService.Save(metrics);
        PlacementSettingsService.Save(placement);
        WindowSettingsService.Save(window);
        Assert.IsTrue(File.Exists(ConfigurationDataPathService.SettingsFilePath));

        Configure("B");
        Assert.AreEqual(ThemeSettings.Default, ThemeSettingsService.Load());
        Assert.AreEqual(FontSettings.Default, FontSettingsService.Load());
        Assert.AreEqual(AppLanguage.FollowSystem, LanguageSettingsService.Load());
        Assert.AreEqual(string.Empty, WindowSettingsService.Load().NoMediaTitle);
        LanguageSettingsService.Save(AppLanguage.ZhTw);

        Configure("A");
        Assert.AreEqual(theme, ThemeSettingsService.Load());
        Assert.AreEqual(font, FontSettingsService.Load());
        Assert.AreEqual(AppLanguage.EnUs, LanguageSettingsService.Load());
        Assert.AreEqual(metrics.LowGpuMode, MetricSettingsService.Load().LowGpuMode);
        var loadedPlacement = PlacementSettingsService.Load();
        Assert.AreEqual(placement.ManualOffsetDip, loadedPlacement.ManualOffsetDip);
        Assert.AreEqual(placement.GetScreenPlacement(2), loadedPlacement.GetScreenPlacement(2));
        var loadedWindow = WindowSettingsService.Load();
        Assert.AreEqual(window.NoMediaTitle, loadedWindow.NoMediaTitle);
        Assert.AreEqual(window.NoMediaSubtitle, loadedWindow.NoMediaSubtitle);
        Assert.AreEqual(window.FloatingLeft, loadedWindow.FloatingLeft);
        Assert.AreEqual(window.FloatingTop, loadedWindow.FloatingTop);
        Assert.AreEqual(window.HostMode, loadedWindow.HostMode);
        Assert.AreEqual(window.PreferredScreenIndex, loadedWindow.PreferredScreenIndex);
    }

    [TestMethod]
    public void MissingMainSettingsRecoverFromBackupWithoutImportingGlobalRegistry()
    {
        LanguageSettingsService.Save(AppLanguage.EnUs);
        var path = ConfigurationDataPathService.SettingsFilePath;
        File.Delete(path);
        Assert.AreEqual(AppLanguage.EnUs, LanguageSettingsService.Load());
        File.WriteAllText(path, "{broken json");
        Assert.AreEqual(AppLanguage.EnUs, LanguageSettingsService.Load());
        ThemeSettingsService.Save(ThemeSettings.Default with { MenuThemeMode = MenuThemeMode.Dark });
        Assert.AreEqual(AppLanguage.EnUs, LanguageSettingsService.Load());
        Assert.AreEqual(MenuThemeMode.Dark, ThemeSettingsService.Load().MenuThemeMode);
    }

    [TestMethod]
    public void CorruptMainAndBackupUseDefaultsRatherThanAnotherInstallationsSettings()
    {
        var path = ConfigurationDataPathService.SettingsFilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{broken json");
        File.WriteAllText(path + ".bak", "{}");
        ConfigurationDataPathService.Configure(ConfigurationDataPathService.RootDirectory, true, true);
        Assert.AreEqual(AppLanguage.FollowSystem, LanguageSettingsService.Load());
        Assert.AreEqual(ThemeSettings.Default, ThemeSettingsService.Load());
        LanguageSettingsService.Save(AppLanguage.EnUs);
        Assert.AreEqual(AppLanguage.EnUs, LanguageSettingsService.Load());
    }

    [TestMethod]
    [DataRow("{\"SchemaVersion\":999999999999999,\"Values\":{}}")]
    [DataRow("{\"SchemaVersion\":1.5,\"Values\":{}}")]
    [DataRow("{\"SchemaVersion\":1,\"Values\":{\"AppLanguage\":1,\"appLanguage\":2}}")]
    public void InvalidSchemaOrDuplicateValuesRecoverFromValidBackup(string invalidJson)
    {
        LanguageSettingsService.Save(AppLanguage.EnUs);
        var path = ConfigurationDataPathService.SettingsFilePath;
        File.WriteAllText(path, invalidJson);

        Assert.AreEqual(AppLanguage.EnUs, LanguageSettingsService.Load());
        ThemeSettingsService.Save(ThemeSettings.Default with { MenuThemeMode = MenuThemeMode.Dark });
        Assert.AreEqual(AppLanguage.EnUs, LanguageSettingsService.Load());
        Assert.AreEqual(MenuThemeMode.Dark, ThemeSettingsService.Load().MenuThemeMode);
    }

    [TestMethod]
    public void LegacyMigrationSnapshotsRegistryOnceWithoutModifyingIt()
    {
        using var registry = Registry.CurrentUser.OpenSubKey(@"Software\AFMediaBar", writable: false);
        var before = registry?.GetValueNames().Order().ToDictionary(name => name, name => registry.GetValue(name)?.ToString());
        var legacyLanguage = registry?.GetValue("AppLanguage") is int value && Enum.IsDefined(typeof(AppLanguage), value)
            ? (AppLanguage)value : AppLanguage.FollowSystem;
        ConfigurationDataPathService.Configure(ConfigurationDataPathService.RootDirectory, true, true);
        Assert.AreEqual(legacyLanguage, LanguageSettingsService.Load());
        Assert.IsTrue(File.Exists(ConfigurationDataPathService.SettingsFilePath));
        LanguageSettingsService.Save(AppLanguage.EnUs);
        ConfigurationDataPathService.Configure(ConfigurationDataPathService.RootDirectory, true, true);
        Assert.AreEqual(AppLanguage.EnUs, LanguageSettingsService.Load());
        using var afterRegistry = Registry.CurrentUser.OpenSubKey(@"Software\AFMediaBar", writable: false);
        var after = afterRegistry?.GetValueNames().Order().ToDictionary(name => name, name => afterRegistry.GetValue(name)?.ToString());
        if (before is not null && after is not null) CollectionAssert.AreEqual(before.ToArray(), after.ToArray());
        else Assert.AreEqual(before is null, after is null);
    }

    private void Configure(string installation) => ConfigurationDataPathService.Configure(
        Path.Combine(_root, installation, "data"), allowLegacyMigration: false, useLocalSettings: true);
}
