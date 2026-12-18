using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Serialization;

namespace AFMedia.Services;

/// <summary>
/// A named snapshot of both AF Media layout orientations.
/// </summary>
public sealed record LayoutPreviewConfiguration(
    string Name,
    DateTimeOffset UpdatedAt,
    LayoutDocument Layout);

public sealed record LayoutPreviewConfigurationState(
    IReadOnlyList<LayoutPreviewConfiguration> Configurations,
    string? ActiveConfigurationName);

/// <summary>
/// Reads and writes named preview layouts independently from the active layout.
/// </summary>
public static class LayoutPreviewConfigurationService
{
    public const string DefaultConfigurationName = "默认配置";
    private const string ConfigurationDirectoryName = "profiles";
    private const string ConfigurationFileName = "preview-configurations.json";
    private const string BackupFileName = "preview-configurations.json.bak";
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    static LayoutPreviewConfigurationService()
    {
        SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    }

    public static string ConfigurationFilePath => Path.Combine(
        ConfigurationDataPathService.GetAfMediaProfilesDirectory(),
        ConfigurationFileName);

    public static bool IsDefaultConfigurationName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        string.Equals(name.Trim(), DefaultConfigurationName, StringComparison.OrdinalIgnoreCase);

    public static bool IsBuiltInDefault(LayoutPreviewConfiguration? configuration) =>
        configuration is not null && IsDefaultConfigurationName(configuration.Name);

    public static LayoutPreviewConfiguration CreateDefaultConfiguration() => new(
        DefaultConfigurationName,
        DateTimeOffset.MinValue,
        LayoutDocumentNormalizer.Normalize(LayoutDefaultTemplates.LoadDocument()));

    public static IReadOnlyList<LayoutPreviewConfiguration> ExcludeBuiltInDefault(
        IEnumerable<LayoutPreviewConfiguration> configurations) =>
        Normalize(configurations.Where(configuration => !IsBuiltInDefault(configuration)));

    public static IReadOnlyList<LayoutPreviewConfiguration> MergeWithDefault(
        IEnumerable<LayoutPreviewConfiguration> configurations)
    {
        var customConfigurations = ExcludeBuiltInDefault(configurations);
        var merged = new List<LayoutPreviewConfiguration>(customConfigurations.Count + 1)
        {
            CreateDefaultConfiguration()
        };
        merged.AddRange(customConfigurations);
        return merged;
    }

    public static LayoutPreviewConfigurationState WithBuiltInDefault(
        LayoutPreviewConfigurationState state) => new(
        MergeWithDefault(state.Configurations),
        state.ActiveConfigurationName);

    public static LayoutPreviewConfigurationState LoadState()
    {
        if (!File.Exists(ConfigurationFilePath))
        {
            return new LayoutPreviewConfigurationState([], null);
        }

        try
        {
            return LoadStateFile(ConfigurationFilePath);
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write(
                "layout-preview-configurations-read",
                exception,
                ConfigurationFilePath);
            PreserveInvalidFile(ConfigurationFilePath);
            return new LayoutPreviewConfigurationState([], null);
        }
    }

    public static IReadOnlyList<LayoutPreviewConfiguration> Load() => LoadState().Configurations;

    public static bool AreLayoutsEquivalent(LayoutDocument left, LayoutDocument right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        var normalizedLeft = JsonSerializer.Serialize(
            LayoutDocumentNormalizer.Normalize(left),
            SerializerOptions);
        var normalizedRight = JsonSerializer.Serialize(
            LayoutDocumentNormalizer.Normalize(right),
            SerializerOptions);
        return string.Equals(normalizedLeft, normalizedRight, StringComparison.Ordinal);
    }

    public static string? ResolveInitialActiveName(
        LayoutPreviewConfigurationState state,
        LayoutDocument currentLayout)
    {
        // Older files and files written while the active selection was cleared
        // can contain no name (or an empty name). Treat that as missing state and
        // recover from the layout instead of permanently showing the placeholder.
        if (!string.IsNullOrWhiteSpace(state.ActiveConfigurationName))
        {
            var saved = state.Configurations.FirstOrDefault(configuration =>
                string.Equals(
                    configuration.Name,
                    state.ActiveConfigurationName.Trim(),
                    StringComparison.OrdinalIgnoreCase));
            if (saved is not null)
            {
                return saved.Name;
            }
        }

        var current = JsonSerializer.Serialize(
            LayoutDocumentNormalizer.Normalize(currentLayout),
            SerializerOptions);
        var matching = state.Configurations.FirstOrDefault(configuration =>
            JsonSerializer.Serialize(
                LayoutDocumentNormalizer.Normalize(configuration.Layout),
                SerializerOptions) == current);
        return matching?.Name ?? (state.Configurations.Count == 1
            ? state.Configurations[0].Name
            : null);
    }

    public static void Save(
        IEnumerable<LayoutPreviewConfiguration> configurations,
        string? activeConfigurationName)
    {
        try
        {
            SaveFile(ConfigurationFilePath, configurations, activeConfigurationName);
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write(
                "layout-preview-configurations-write",
                exception,
                ConfigurationFilePath);
            throw;
        }
    }

    public static int RemoveDeviceBindings(string deviceKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        var path = ConfigurationFilePath;
        var removed = RemoveDeviceBindingsFromFile(path, deviceKey);
        var backupPath = Path.Combine(Path.GetDirectoryName(path)!, BackupFileName);
        return removed + RemoveDeviceBindingsFromFile(backupPath, deviceKey);
    }

    internal static int RemoveDeviceBindingsFromFile(string path, string deviceKey)
    {
        if (!File.Exists(path)) return 0;
        LayoutPreviewConfigurationState state;
        try
        {
            state = LoadStateFile(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            DiagnosticsLogService.Write("layout-preview-configurations-device-removal-read", exception, path);
            throw new IOException("Saved layout configurations could not be read; device removal was not applied.", exception);
        }

        var removed = 0;
        var exclusions = 0;
        var cleaned = state.Configurations.Select(configuration =>
        {
            var result = WirelessBatteryDeviceLayoutRemoval.Remove(configuration.Layout, deviceKey);
            removed += result.RemovedWidgetCount;
            exclusions += result.ClearedCarouselExclusionCount;
            return result.RemovedWidgetCount == 0 && result.ClearedCarouselExclusionCount == 0
                ? configuration
                : configuration with { Layout = result.Document, UpdatedAt = DateTimeOffset.UtcNow };
        }).ToArray();
        if (removed == 0 && exclusions == 0) return 0;

        try
        {
            ReplaceFileAtomically(path, JsonSerializer.Serialize(new PreviewConfigurationDocument(
                CurrentSchemaVersion, Normalize(cleaned),
                NormalizeActiveName(state.ActiveConfigurationName, Normalize(cleaned))), SerializerOptions));
            return removed;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("layout-preview-configurations-device-removal-write", exception, path);
            throw new IOException("Saved layout configurations could not be updated; device removal was not applied.", exception);
        }
    }

    private static void ReplaceFileAtomically(string path, string json)
    {
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    internal static IReadOnlyList<LayoutPreviewConfiguration> LoadFile(string path) =>
        LoadStateFile(path).Configurations;

    internal static LayoutPreviewConfigurationState LoadStateFile(string path)
    {
        var json = File.ReadAllText(path, Encoding.UTF8);
        var document = JsonSerializer.Deserialize<PreviewConfigurationDocument>(json, SerializerOptions)
            ?? throw new InvalidDataException("Preview configuration file is empty.");
        if (document.SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported preview configuration schema version: {document.SchemaVersion}.");
        }

        var configurations = Normalize(document.Configurations ?? []);
        return new LayoutPreviewConfigurationState(
            configurations,
            NormalizeActiveName(document.ActiveConfigurationName, configurations));
    }

    internal static void SaveFile(
        string path,
        IEnumerable<LayoutPreviewConfiguration> configurations,
        string? activeConfigurationName)
    {
        var normalized = Normalize(configurations);
        var document = new PreviewConfigurationDocument(
            CurrentSchemaVersion,
            normalized,
            NormalizeActiveName(activeConfigurationName, normalized));
        WriteFile(path, JsonSerializer.Serialize(document, SerializerOptions));
    }

    internal static void WriteFile(string path, string json)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Preview configuration directory cannot be resolved.");
        Directory.CreateDirectory(directory);

        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var backupPath = Path.Combine(directory, BackupFileName);
        try
        {
            File.WriteAllText(
                temporaryPath,
                json,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            if (!File.Exists(path))
            {
                File.Move(temporaryPath, path);
                return;
            }

            try
            {
                File.Replace(
                    temporaryPath,
                    path,
                    backupPath,
                    ignoreMetadataErrors: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsLogService.Write(
                    "layout-preview-configurations-replace-fallback",
                    exception,
                    path);
                File.Copy(path, backupPath, overwrite: true);
                File.Copy(temporaryPath, path, overwrite: true);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception exception)
            {
                DiagnosticsLogService.Write(
                    "layout-preview-configurations-temp-cleanup",
                    exception,
                    temporaryPath);
            }
        }
    }

    private static IReadOnlyList<LayoutPreviewConfiguration> Normalize(
        IEnumerable<LayoutPreviewConfiguration> configurations)
    {
        var byName = new Dictionary<string, LayoutPreviewConfiguration>(StringComparer.OrdinalIgnoreCase);
        foreach (var configuration in configurations)
        {
            var name = configuration.Name.Trim();
            if (name.Length == 0)
            {
                continue;
            }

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

    private static string? NormalizeActiveName(
        string? activeConfigurationName,
        IReadOnlyList<LayoutPreviewConfiguration> configurations)
    {
        if (activeConfigurationName is null or "")
        {
            return activeConfigurationName;
        }

        if (IsDefaultConfigurationName(activeConfigurationName))
        {
            return DefaultConfigurationName;
        }

        return configurations
            .FirstOrDefault(configuration => string.Equals(
                configuration.Name,
                activeConfigurationName.Trim(),
                StringComparison.OrdinalIgnoreCase))?.Name ?? string.Empty;
    }

    private static void PreserveInvalidFile(string path)
    {
        try
        {
            File.Copy(
                path,
                $"{path}.invalid-{DateTime.UtcNow:yyyyMMddHHmmssfff}",
                overwrite: false);
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write(
                "layout-preview-configurations-preserve-invalid",
                exception,
                path);
        }
    }

    private sealed record PreviewConfigurationDocument(
        int SchemaVersion,
        IReadOnlyList<LayoutPreviewConfiguration> Configurations,
        string? ActiveConfigurationName = null);
}
