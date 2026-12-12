using System.IO;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Models;
using AFMedia.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ConfigurationTransferServiceTests
{
    private string _root = null!;
    private string _originalRoot = null!;

    [TestInitialize]
    public void Initialize()
    {
        _originalRoot = ConfigurationDataPathService.RootDirectory;
        _root = Path.Combine(Path.GetTempPath(), "af-media-transfer-" + Guid.NewGuid().ToString("N"));
        Configure("source");
    }

    [TestCleanup]
    public void Cleanup()
    {
        ConfigurationDataPathService.Configure(_originalRoot);
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public void ExportAndImport_WithOnlySettingsChecked_UpdatesSettingsAndPreservesLayoutEditor()
    {
        var exportedPath = ExportCustomizedPackage(out var exportedSettings, out _);

        Configure("target-settings-only");
        var targetCoordinator = new SettingsCoordinator();
        var initialTargetLayout = targetCoordinator.Current.Layout with
        {
            Horizontal = targetCoordinator.Current.Layout.Horizontal with
            {
                Surface = targetCoordinator.Current.Layout.Horizontal.Surface with
                {
                    GapDip = 9
                }
            }
        };
        targetCoordinator.UpdateLayout(initialTargetLayout);
        var existingPreviewConfig = new LayoutPreviewConfiguration(
            "保留配置",
            DateTimeOffset.UnixEpoch,
            initialTargetLayout);
        LayoutPreviewConfigurationService.Save([existingPreviewConfig], "保留配置");

        var result = ConfigurationTransferService.ImportFromFile(
            exportedPath,
            targetCoordinator,
            new ConfigurationImportOptions(ImportSettings: true, ImportLayoutEditor: false));

        Assert.IsTrue(result.ImportedSettings);
        Assert.IsFalse(result.ImportedLayoutEditor);
        Assert.AreEqual(exportedSettings.Theme, targetCoordinator.Current.Theme);
        Assert.AreEqual(exportedSettings.Font, targetCoordinator.Current.Font);
        Assert.AreEqual(exportedSettings.Language, targetCoordinator.Current.Language);
        Assert.AreEqual(exportedSettings.Window.NoMediaTitle, targetCoordinator.Current.Window.NoMediaTitle);
        Assert.AreEqual(exportedSettings.Placement.ManualOffsetDip, targetCoordinator.Current.Placement.ManualOffsetDip);
        Assert.AreEqual(9, targetCoordinator.Current.Layout.Horizontal.Surface.GapDip);
        var savedPreviewState = LayoutPreviewConfigurationService.LoadState();
        Assert.HasCount(1, savedPreviewState.Configurations);
        Assert.AreEqual("保留配置", savedPreviewState.Configurations[0].Name);
        Assert.AreEqual("保留配置", savedPreviewState.ActiveConfigurationName);
    }

    [TestMethod]
    public void ExportAndImport_WithOnlyLayoutEditorChecked_UpdatesLayoutEditorAndPreservesSettings()
    {
        var exportedPath = ExportCustomizedPackage(out _, out var exportedLayout);

        Configure("target-layout-only");
        var targetCoordinator = new SettingsCoordinator();
        targetCoordinator.UpdateLanguage(AppLanguage.ZhTw);
        targetCoordinator.UpdateTheme(ThemeSettings.Default with { MenuThemeMode = MenuThemeMode.Light });

        var result = ConfigurationTransferService.ImportFromFile(
            exportedPath,
            targetCoordinator,
            new ConfigurationImportOptions(ImportSettings: false, ImportLayoutEditor: true));

        Assert.IsFalse(result.ImportedSettings);
        Assert.IsTrue(result.ImportedLayoutEditor);
        Assert.AreEqual(AppLanguage.ZhTw, targetCoordinator.Current.Language);
        Assert.AreEqual(MenuThemeMode.Light, targetCoordinator.Current.Theme.MenuThemeMode);
        Assert.AreEqual(
            exportedLayout.Horizontal.Surface.GapDip,
            targetCoordinator.Current.Layout.Horizontal.Surface.GapDip);
        var savedPreviewState = LayoutPreviewConfigurationService.LoadState();
        Assert.HasCount(1, savedPreviewState.Configurations);
        Assert.AreEqual("导出预设", savedPreviewState.Configurations[0].Name);
        Assert.AreEqual("导出预设", savedPreviewState.ActiveConfigurationName);
    }

    [TestMethod]
    public void ExportAndImport_WithBothOptionsChecked_RestoresSettingsAndLayoutEditor()
    {
        var exportedPath = ExportCustomizedPackage(out var exportedSettings, out var exportedLayout);

        Configure("target-both");
        var targetCoordinator = new SettingsCoordinator();

        var result = ConfigurationTransferService.ImportFromFile(
            exportedPath,
            targetCoordinator,
            new ConfigurationImportOptions(ImportSettings: true, ImportLayoutEditor: true));

        Assert.IsTrue(result.ImportedSettings);
        Assert.IsTrue(result.ImportedLayoutEditor);
        Assert.AreEqual(exportedSettings.Theme, targetCoordinator.Current.Theme);
        Assert.AreEqual(exportedSettings.Font, targetCoordinator.Current.Font);
        Assert.AreEqual(exportedSettings.Language, targetCoordinator.Current.Language);
        Assert.AreEqual(exportedSettings.Window.NoMediaTitle, targetCoordinator.Current.Window.NoMediaTitle);
        Assert.AreEqual(
            exportedLayout.Horizontal.Surface.GapDip,
            targetCoordinator.Current.Layout.Horizontal.Surface.GapDip);
        Assert.IsNotNull(result.LayoutPreviewState);
        Assert.AreEqual("导出预设", result.LayoutPreviewState.ActiveConfigurationName);
    }

    private string ExportCustomizedPackage(
        out ApplicationSettings exportedSettings,
        out LayoutDocument exportedLayout)
    {
        Configure("source");
        var sourceCoordinator = new SettingsCoordinator();
        sourceCoordinator.UpdateTheme(ThemeSettings.Default with
        {
            MenuThemeMode = MenuThemeMode.Dark,
            EnhancedReadability = true
        });
        sourceCoordinator.UpdateFont(new FontSettings(
            LatinFontPreset.Consolas,
            CjkFontPreset.KaiTi,
            700));
        sourceCoordinator.UpdateLanguage(AppLanguage.EnUs);
        sourceCoordinator.UpdatePlacement(
            (PlacementSettings.Default with { PositionLocked = true, ManualOffsetDip = 168 })
            .WithMonitorPlacement("GSM5BBF#1", new ScreenPlacementState(168, 12, -2)));
        sourceCoordinator.UpdateWindow(sourceCoordinator.Current.Window with
        {
            HostMode = WindowHostMode.Floating,
            NoMediaTitle = "自定义无媒体标题",
            NoMediaSubtitle = "自定义无媒体副标题",
            AlwaysOnTop = true
        });
        exportedLayout = sourceCoordinator.Current.Layout with
        {
            Horizontal = sourceCoordinator.Current.Layout.Horizontal with
            {
                Surface = sourceCoordinator.Current.Layout.Horizontal.Surface with
                {
                    GapDip = 11
                }
            }
        };
        sourceCoordinator.UpdateLayout(exportedLayout);
        var previewState = new LayoutPreviewConfigurationState(
            [new LayoutPreviewConfiguration("导出预设", DateTimeOffset.UnixEpoch, exportedLayout)],
            "导出预设");
        LayoutPreviewConfigurationService.Save(previewState.Configurations, previewState.ActiveConfigurationName);
        exportedSettings = sourceCoordinator.Current;

        var exportPath = Path.Combine(_root, "exported-config.json");
        ConfigurationTransferService.ExportToFile(exportPath, sourceCoordinator, previewState);
        return exportPath;
    }

    private void Configure(string folder) =>
        ConfigurationDataPathService.Configure(Path.Combine(_root, folder, "data"));
}
