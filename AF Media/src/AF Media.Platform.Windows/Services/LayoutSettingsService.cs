using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Serialization;
using AFMedia.Models;

namespace AFMedia.Services;

/// <summary>
/// 持有 schema 5 布局文档的 JSON 存储、恢复和原子写入；注册表仍由各旧设置服务负责。
/// Owns schema-5 JSON storage, recovery, and atomic writes while existing settings services retain registry ownership.
/// </summary>
public static class LayoutSettingsService
{
    private const string LayoutDirectoryName = "profiles";
    private const string LayoutFileName = "layout.json";
    private const string BackupFileName = "layout.json.bak";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    static LayoutSettingsService()
    {
        SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    }

    public static string LayoutFilePath => Path.Combine(
        ConfigurationDataPathService.GetAfMediaProfilesDirectory(),
        LayoutFileName);

    public static LayoutDocument Load(
        WindowSettings legacyWindowSettings,
        MetricSettings legacyMetricSettings)
    {
        var path = LayoutFilePath;
        if (!File.Exists(path))
        {
            var migrated = LayoutDefaultTemplates.LoadDocument();
            TrySaveAfterMigration(migrated, "layout-settings-initial-migration");
            DiagnosticsLogService.Write("layout-settings-loaded", details: $"Path={path};Source=legacy");
            return migrated;
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            using var jsonDocument = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            var schemaVersion = jsonDocument.RootElement.TryGetProperty(
                "schemaVersion",
                out var schemaElement)
                ? schemaElement.GetInt32()
                : 1;
            LayoutDocument document;
            const bool migratedLegacyDocument = false;
            if (schemaVersion == LayoutDocument.CurrentSchemaVersion)
            {
                document = JsonSerializer.Deserialize<LayoutDocument>(json, SerializerOptions)
                    ?? throw new InvalidDataException("Layout document is empty.");
            }
            else
            {
                // schema 1-4 和未来版本均不再作为正式兼容格式；保留文件后恢复 schema 5 默认档案。
                throw new InvalidDataException(
                    $"Unsupported layout schema version: {schemaVersion}.");
            }

            var normalized = LayoutDocumentNormalizer.Normalize(document);
            if (migratedLegacyDocument || !Equals(document, normalized))
            {
                TrySaveAfterMigration(normalized, "layout-settings-normalize");
            }

            DiagnosticsLogService.Write(
                "layout-settings-loaded",
                details: $"Path={path};Source=json;Schema={schemaVersion}");
            return normalized;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write(
                "layout-settings-read",
                exception,
                path);

            PreserveInvalidFile(path);
            var fallback = LayoutDefaultTemplates.LoadDocument();
            TrySaveAfterMigration(fallback, "layout-settings-recovery");
            DiagnosticsLogService.Write("layout-settings-loaded", details: $"Path={path};Source=recovery");
            return fallback;
        }
    }

    public static void Save(LayoutDocument document)
    {
        var normalized = LayoutDocumentNormalizer.Normalize(document);
        var path = LayoutFilePath;
        try
        {
            var json = JsonSerializer.Serialize(normalized, SerializerOptions);
            WriteLayoutFile(path, json);
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("layout-settings-write", exception, path);
            throw;
        }
    }

    public static int RemoveDeviceBindingsFromBackup(string deviceKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        var directory = Path.GetDirectoryName(LayoutFilePath)
            ?? throw new InvalidOperationException("Layout directory cannot be resolved.");
        var backupPath = Path.Combine(directory, BackupFileName);
        if (!File.Exists(backupPath)) return 0;
        LayoutDocument backup;
        try
        {
            backup = JsonSerializer.Deserialize<LayoutDocument>(File.ReadAllText(backupPath, Encoding.UTF8), SerializerOptions)
                ?? throw new InvalidDataException("Layout backup is empty.");
            backup = LayoutDocumentNormalizer.Normalize(backup);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            DiagnosticsLogService.Write("layout-settings-device-removal-backup-read", exception, backupPath);
            throw new IOException("The layout backup could not be read; device removal was not applied.", exception);
        }

        var result = WirelessBatteryDeviceLayoutRemoval.Remove(backup, deviceKey);
        if (result.RemovedWidgetCount == 0 && result.ClearedCarouselExclusionCount == 0) return 0;
        try
        {
            var json = JsonSerializer.Serialize(result.Document, SerializerOptions);
            var temporaryPath = $"{backupPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temporaryPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(temporaryPath, backupPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
            return result.RemovedWidgetCount;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("layout-settings-device-removal-backup-write", exception, backupPath);
            throw new IOException("The layout backup could not be updated; device removal was not applied.", exception);
        }
    }

    public static (LayoutDocument ActiveLayout, int RemovedWidgetCount, int ClearedCarouselExclusionCount)
        RemoveDeviceBindingsFromActiveAndBackup(string deviceKey, LayoutDocument activeLayout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        ArgumentNullException.ThrowIfNull(activeLayout);
        var path = LayoutFilePath;
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Layout directory cannot be resolved.");
        var backupPath = Path.Combine(directory, BackupFileName);
        var previousActive = File.Exists(path) ? ReadDeviceLayoutFile(path, "active") : null;
        var backup = File.Exists(backupPath) ? ReadDeviceLayoutFile(backupPath, "backup") : null;
        var activeResult = WirelessBatteryDeviceLayoutRemoval.Remove(activeLayout, deviceKey);
        var backupResult = backup is null ? null : WirelessBatteryDeviceLayoutRemoval.Remove(backup, deviceKey);
        var activeChanged = activeResult.RemovedWidgetCount > 0 || activeResult.ClearedCarouselExclusionCount > 0;
        var backupChanged = backupResult is { } b && (b.RemovedWidgetCount > 0 || b.ClearedCarouselExclusionCount > 0);
        if (!activeChanged && !backupChanged) return (activeLayout, 0, 0);

        var changedBackupJson = backupChanged ? JsonSerializer.Serialize(backupResult!.Document, SerializerOptions) : null;
        try
        {
            if (activeChanged)
                WriteLayoutFileWithoutRotatingBackup(path, JsonSerializer.Serialize(activeResult.Document, SerializerOptions));
            if (backupChanged)
                WriteLayoutFileWithoutRotatingBackup(backupPath, changedBackupJson!);
            return (activeResult.Document,
                activeResult.RemovedWidgetCount + (backupChanged ? backupResult!.RemovedWidgetCount : 0),
                activeResult.ClearedCarouselExclusionCount + (backupChanged ? backupResult!.ClearedCarouselExclusionCount : 0));
        }
        catch (Exception exception)
        {
            try
            {
                if (previousActive is not null) WriteLayoutFileWithoutRotatingBackup(path, JsonSerializer.Serialize(previousActive, SerializerOptions));
                else if (File.Exists(path)) File.Delete(path);
                if (backup is not null) WriteLayoutFileWithoutRotatingBackup(backupPath, JsonSerializer.Serialize(backup, SerializerOptions));
                else if (File.Exists(backupPath)) File.Delete(backupPath);
            }
            catch (Exception rollbackException)
            {
                DiagnosticsLogService.Write("layout-settings-device-removal-rollback", rollbackException, directory);
            }
            DiagnosticsLogService.Write("layout-settings-device-removal-write", exception, directory);
            throw new IOException("Active layout files could not be updated; device removal was not applied.", exception);
        }
    }

    private static LayoutDocument ReadDeviceLayoutFile(string path, string kind)
    {
        try
        {
            var document = JsonSerializer.Deserialize<LayoutDocument>(File.ReadAllText(path, Encoding.UTF8), SerializerOptions)
                ?? throw new InvalidDataException($"The {kind} layout is empty.");
            return LayoutDocumentNormalizer.Normalize(document);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            DiagnosticsLogService.Write($"layout-settings-device-removal-{kind}-read", exception, path);
            throw new IOException($"The {kind} layout could not be read; device removal was not applied.", exception);
        }
    }

    private static void WriteLayoutFileWithoutRotatingBackup(string path, string json)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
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

    internal static void WriteLayoutFile(
        string path,
        string json,
        Action<string, string, string>? replaceFile = null)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Layout directory cannot be resolved.");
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

            if (File.GetAttributes(path).HasFlag(FileAttributes.Encrypted))
            {
                OverwriteWithBackup(temporaryPath, path, backupPath);
                return;
            }

            try
            {
                (replaceFile ?? ReplaceFile)(temporaryPath, path, backupPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsLogService.Write(
                    "layout-settings-replace-fallback",
                    exception,
                    path);
                OverwriteWithBackup(temporaryPath, path, backupPath);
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
                    "layout-settings-temp-cleanup",
                    exception,
                    temporaryPath);
            }
        }
    }

    private static void ReplaceFile(string sourcePath, string destinationPath, string backupPath)
    {
        File.Replace(
            sourcePath,
            destinationPath,
            backupPath,
            ignoreMetadataErrors: true);
    }

    private static void OverwriteWithBackup(
        string temporaryPath,
        string destinationPath,
        string backupPath)
    {
        File.Copy(destinationPath, backupPath, overwrite: true);
        File.Copy(temporaryPath, destinationPath, overwrite: true);
    }

    private static void TrySaveAfterMigration(
        LayoutDocument document,
        string category)
    {
        try
        {
            Save(document);
        }
        catch (Exception exception)
        {
            // 迁移写入失败时仍返回内存中的有效布局，避免阻断启动。
            // Keep the valid in-memory layout when migration persistence fails so startup can continue.
            DiagnosticsLogService.Write(category, exception, LayoutFilePath);
        }
    }

    private static void PreserveInvalidFile(string path)
    {
        try
        {
            var preservedPath = $"{path}.invalid-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            File.Copy(path, preservedPath, overwrite: false);
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("layout-settings-preserve-invalid", exception, path);
        }
    }
}
