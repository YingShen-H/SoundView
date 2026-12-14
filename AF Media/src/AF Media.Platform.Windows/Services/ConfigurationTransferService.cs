using System.Collections.Immutable;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AFMedia.Layout.Serialization;
using AFMedia.Models;

namespace AFMedia.Services;

public sealed record ConfigurationExportSettings(
    MetricSettings Metrics,
    ThemeSettings Theme,
    FontSettings Font,
    AppLanguage Language,
    WindowSettings Window,
    PlacementSettings Placement);

public sealed record ConfigurationExportLayoutEditor(
    LayoutDocument Layout,
    IReadOnlyList<LayoutPreviewConfiguration> PreviewConfigurations,
    string? ActiveConfigurationName);

public sealed record ConfigurationExportPackage(
    int SchemaVersion,
    DateTimeOffset ExportedAt,
    ConfigurationExportSettings? Settings,
    ConfigurationExportLayoutEditor? LayoutEditor);

public readonly record struct ConfigurationImportOptions(
    bool ImportSettings = true,
    bool ImportLayoutEditor = true)
{
    public bool HasAnySelection => ImportSettings || ImportLayoutEditor;
}

public sealed record ConfigurationImportResult(
    bool ImportedSettings,
    bool ImportedLayoutEditor,
    LayoutPreviewConfigurationState? LayoutPreviewState);

/// <summary>
/// 负责 AF Media 配置（通用/外观/窗口/位置设置 + 布局编辑器与命名配置）的打包导出与按勾选项解耦导入。
/// Packs AF Media settings and layout-editor state into a single JSON file and imports selected sections independently.
/// </summary>
public static class ConfigurationTransferService
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    static ConfigurationTransferService()
    {
        SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    }

    public static ConfigurationExportPackage CreatePackage(
        ApplicationSettings currentSettings,
        LayoutPreviewConfigurationState? previewState = null)
    {
        var resolvedPreviewState = previewState ?? LayoutPreviewConfigurationService.LoadState();
        var normalizedWindow = NoMediaPresentationService.NormalizeSettings(
            currentSettings.Window with { EdgeAutoCollapse = false });
        var normalizedFont = currentSettings.Font with
        {
            Weight = FontSettings.NormalizeWeight(currentSettings.Font.Weight)
        };
        var normalizedLayout = LayoutDocumentNormalizer.Normalize(currentSettings.Layout);
        var normalizedConfigurations = NormalizePreviewConfigurations(resolvedPreviewState.Configurations);
        var normalizedActiveName = NormalizeActiveConfigurationName(
            resolvedPreviewState.ActiveConfigurationName,
            normalizedConfigurations);

        return new ConfigurationExportPackage(
            CurrentSchemaVersion,
            DateTimeOffset.Now,
            new ConfigurationExportSettings(
                currentSettings.Metrics,
                currentSettings.Theme,
                normalizedFont,
                currentSettings.Language,
                normalizedWindow,
                currentSettings.Placement),
            new ConfigurationExportLayoutEditor(
                normalizedLayout,
                normalizedConfigurations,
                normalizedActiveName));
    }

    public static void ExportToFile(
        string path,
        SettingsCoordinator coordinator,
        LayoutPreviewConfigurationState? previewState = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(coordinator);

        var package = CreatePackage(coordinator.Current, previewState);
        SavePackageToFile(path, package);
    }

    public static void SavePackageToFile(string path, ConfigurationExportPackage package)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(package);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new InvalidOperationException("Configuration export directory cannot be resolved.");
        Directory.CreateDirectory(directory);

        var json = SerializePackage(package);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(
                temporaryPath,
                json,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception)
                {
                    DiagnosticsLogService.Write("configuration-export-temp-cleanup", exception, temporaryPath);
                }
            }
        }
    }

    public static string SerializePackage(ConfigurationExportPackage package) =>
        JsonSerializer.Serialize(package, SerializerOptions);

    public static ConfigurationExportPackage LoadPackageFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var json = File.ReadAllText(path, Encoding.UTF8);
        return ParsePackage(json);
    }

    public static ConfigurationExportPackage ParsePackage(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("配置文件为空。");
        }

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("配置文件格式无效。");
        }

        // 兼容直接导入单份 schema 5 布局文档（layout.json）
        if (TryGetPropertyIgnoreCase(root, "horizontal", out _) &&
            TryGetPropertyIgnoreCase(root, "vertical", out _) &&
            !TryGetPropertyIgnoreCase(root, "settings", out _) &&
            !TryGetPropertyIgnoreCase(root, "layoutEditor", out _))
        {
            var standaloneLayout = DeserializeAndValidateLayout(json);
            return new ConfigurationExportPackage(
                CurrentSchemaVersion,
                DateTimeOffset.Now,
                Settings: null,
                LayoutEditor: new ConfigurationExportLayoutEditor(
                    standaloneLayout,
                    [],
                    null));
        }

        var schemaVersion = TryGetPropertyIgnoreCase(root, "schemaVersion", out var schemaElement) &&
            schemaElement.ValueKind == JsonValueKind.Number &&
            schemaElement.TryGetInt32(out var parsedSchema)
                ? parsedSchema
                : CurrentSchemaVersion;
        if (schemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException($"不支持的配置文件版本：{schemaVersion}。");
        }

        var parsed = JsonSerializer.Deserialize<ConfigurationExportPackage>(json, SerializerOptions)
            ?? throw new InvalidDataException("无法解析配置文件。");

        ConfigurationExportSettings? normalizedSettings = null;
        if (parsed.Settings is { } settings)
        {
            var normalizedWindow = NoMediaPresentationService.NormalizeSettings(
                settings.Window with
                {
                    EdgeAutoCollapse = false,
                    LengthScalePercent = Math.Clamp(settings.Window.LengthScalePercent, 70, 125),
                    ThicknessScalePercent = Math.Clamp(settings.Window.ThicknessScalePercent, 70, 125),
                    PreferredScreenIndex = Math.Max(0, settings.Window.PreferredScreenIndex)
                });
            var normalizedFont = settings.Font with
            {
                Weight = FontSettings.NormalizeWeight(settings.Font.Weight)
            };
            var normalizedPlacement = NormalizePlacement(settings.Placement);
            normalizedSettings = new ConfigurationExportSettings(
                settings.Metrics,
                settings.Theme,
                normalizedFont,
                Enum.IsDefined(typeof(AppLanguage), settings.Language)
                    ? settings.Language
                    : AppLanguage.FollowSystem,
                normalizedWindow,
                normalizedPlacement);
        }

        ConfigurationExportLayoutEditor? normalizedLayoutEditor = null;
        if (parsed.LayoutEditor is { } layoutEditor)
        {
            if (layoutEditor.Layout is null)
            {
                throw new InvalidDataException("配置文件中的布局编辑器数据缺少主布局文档。");
            }

            ValidateLayoutSchema(layoutEditor.Layout);
            var normalizedLayout = LayoutDocumentNormalizer.Normalize(layoutEditor.Layout);
            var normalizedPreviewConfigs = NormalizePreviewConfigurations(
                layoutEditor.PreviewConfigurations ?? []);
            var normalizedActiveName = NormalizeActiveConfigurationName(
                layoutEditor.ActiveConfigurationName,
                normalizedPreviewConfigs);
            normalizedLayoutEditor = new ConfigurationExportLayoutEditor(
                normalizedLayout,
                normalizedPreviewConfigs,
                normalizedActiveName);
        }

        if (normalizedSettings is null && normalizedLayoutEditor is null)
        {
            throw new InvalidDataException("配置文件中不包含可导入的设置或布局编辑器数据。");
        }

        return new ConfigurationExportPackage(
            CurrentSchemaVersion,
            parsed.ExportedAt == default ? DateTimeOffset.Now : parsed.ExportedAt,
            normalizedSettings,
            normalizedLayoutEditor);
    }

    public static ConfigurationImportResult ImportFromFile(
        string path,
        SettingsCoordinator coordinator,
        ConfigurationImportOptions options)
    {
        var package = LoadPackageFromFile(path);
        return ApplyPackage(package, coordinator, options);
    }

    public static ConfigurationImportResult ApplyPackage(
        ConfigurationExportPackage package,
        SettingsCoordinator coordinator,
        ConfigurationImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(coordinator);

        if (!options.HasAnySelection)
        {
            throw new InvalidOperationException("请至少勾选一项要导入的内容。");
        }

        var importSettings = options.ImportSettings && package.Settings is not null;
        var importLayoutEditor = options.ImportLayoutEditor && package.LayoutEditor is not null;
        if (!importSettings && !importLayoutEditor)
        {
            if (options.ImportSettings && package.Settings is null)
            {
                throw new InvalidDataException("所选配置文件不包含设置数据。");
            }

            if (options.ImportLayoutEditor && package.LayoutEditor is null)
            {
                throw new InvalidDataException("所选配置文件不包含布局编辑器数据。");
            }
        }

        LayoutPreviewConfigurationState? importedPreviewState = null;
        if (importLayoutEditor && package.LayoutEditor is { } layoutEditor)
        {
            var normalizedConfigs = NormalizePreviewConfigurations(layoutEditor.PreviewConfigurations ?? []);
            var normalizedActiveName = NormalizeActiveConfigurationName(
                layoutEditor.ActiveConfigurationName,
                normalizedConfigs);
            LayoutPreviewConfigurationService.Save(normalizedConfigs, normalizedActiveName);
            importedPreviewState = new LayoutPreviewConfigurationState(
                normalizedConfigs,
                normalizedActiveName);
        }

        coordinator.ApplyImportedConfiguration(
            importSettings ? package.Settings : null,
            importLayoutEditor ? package.LayoutEditor?.Layout : null);

        return new ConfigurationImportResult(
            importSettings,
            importLayoutEditor,
            importedPreviewState);
    }

    private static LayoutDocument DeserializeAndValidateLayout(string json)
    {
        var layout = JsonSerializer.Deserialize<LayoutDocument>(json, SerializerOptions)
            ?? throw new InvalidDataException("布局文档为空。");
        ValidateLayoutSchema(layout);
        return LayoutDocumentNormalizer.Normalize(layout);
    }

    private static void ValidateLayoutSchema(LayoutDocument layout)
    {
        if (layout.SchemaVersion != LayoutDocument.CurrentSchemaVersion)
        {
            throw new InvalidDataException($"不支持的布局文档版本：{layout.SchemaVersion}。");
        }
    }

    private static PlacementSettings NormalizePlacement(PlacementSettings placement)
    {
        var topOffset = Math.Clamp(placement.TaskbarTopOffsetDip, -20, 20);
        var screenPlacements = placement.ScreenPlacements?
            .Where(pair => pair.Key > 0)
            .ToImmutableDictionary(
                pair => pair.Key,
                pair => pair.Value with
                {
                    TaskbarTopOffsetDip = Math.Clamp(pair.Value.TaskbarTopOffsetDip, -20, 20)
                });
        var monitorPlacements = placement.MonitorPlacements?
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .ToImmutableDictionary(
                pair => pair.Key,
                pair => pair.Value with
                {
                    TaskbarTopOffsetDip = Math.Clamp(pair.Value.TaskbarTopOffsetDip, -20, 20)
                },
                StringComparer.Ordinal);
        return placement with
        {
            TaskbarTopOffsetDip = topOffset,
            ScreenPlacements = screenPlacements is { Count: > 0 } ? screenPlacements : null,
            MonitorPlacements = monitorPlacements is { Count: > 0 } ? monitorPlacements : null
        };
    }

    private static IReadOnlyList<LayoutPreviewConfiguration> NormalizePreviewConfigurations(
        IEnumerable<LayoutPreviewConfiguration> configurations)
    {
        var byName = new Dictionary<string, LayoutPreviewConfiguration>(StringComparer.OrdinalIgnoreCase);
        foreach (var configuration in configurations)
        {
            if (configuration is null || configuration.Layout is null)
            {
                continue;
            }

            var name = configuration.Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                continue;
            }

            ValidateLayoutSchema(configuration.Layout);
            byName[name] = configuration with
            {
                Name = name,
                Layout = LayoutDocumentNormalizer.Normalize(configuration.Layout)
            };
        }

        return byName.Values
            .OrderBy(configuration => configuration.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static string? NormalizeActiveConfigurationName(
        string? activeConfigurationName,
        IReadOnlyList<LayoutPreviewConfiguration> configurations)
    {
        if (activeConfigurationName is null or "")
        {
            return activeConfigurationName;
        }

        if (LayoutPreviewConfigurationService.IsDefaultConfigurationName(activeConfigurationName))
        {
            return LayoutPreviewConfigurationService.DefaultConfigurationName;
        }

        return configurations
            .FirstOrDefault(configuration => string.Equals(
                configuration.Name,
                activeConfigurationName.Trim(),
                StringComparison.OrdinalIgnoreCase))?.Name ?? string.Empty;
    }

    private static bool TryGetPropertyIgnoreCase(
        JsonElement element,
        string propertyName,
        out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
