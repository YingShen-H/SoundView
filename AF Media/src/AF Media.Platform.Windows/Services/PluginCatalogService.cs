using System.IO.Compression;
using System.Text.Json;
using AFMedia.Models;

namespace AFMedia.Services;

/// <summary>
/// Discovers, imports, enables/disables, and uninstalls external AF Media plugins
/// stored under data\AF Media\plugins\&lt;pluginId&gt;\.
/// </summary>
public sealed class PluginCatalogService
{
    public const string HostedExecutableName = "SoundView.exe";
    private const string ManifestFileName = "plugin.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly object _gate = new();
    private readonly Func<string> _pluginsDirectoryProvider;
    private readonly Func<string> _stateFilePathProvider;

    public static PluginCatalogService Shared { get; } = new();

    public PluginCatalogService(
        Func<string>? pluginsDirectoryProvider = null,
        Func<string>? stateFilePathProvider = null)
    {
        _pluginsDirectoryProvider = pluginsDirectoryProvider ?? (() => ConfigurationDataPathService.PluginsDirectory);
        _stateFilePathProvider = stateFilePathProvider ?? (() => ConfigurationDataPathService.PluginsStateFilePath);
    }

    public event EventHandler? CatalogChanged;
    public event Func<string, Task>? BeforePluginUninstalling;

    public string PluginsDirectory => _pluginsDirectoryProvider();

    public IReadOnlyList<InstalledPluginInfo> GetInstalledPlugins()
    {
        lock (_gate)
        {
            var pluginsDir = _pluginsDirectoryProvider();
            if (!Directory.Exists(pluginsDir))
            {
                return [];
            }

            var state = LoadStateLocked();
            var items = new List<InstalledPluginInfo>();
            foreach (var directory in Directory.EnumerateDirectories(pluginsDir))
            {
                var manifestPath = Path.Combine(directory, ManifestFileName);
                if (!File.Exists(manifestPath))
                {
                    continue;
                }

                if (!TryReadManifest(manifestPath, out var manifest) || manifest is null)
                {
                    continue;
                }

                var hostedExe = Path.Combine(directory, HostedExecutableName);
                if (!File.Exists(hostedExe))
                {
                    var declaredExe = Path.Combine(directory, Path.GetFileName(manifest.EntryExecutable));
                    hostedExe = File.Exists(declaredExe) ? declaredExe : hostedExe;
                }

                state.Plugins.TryGetValue(manifest.Id, out var entry);
                items.Add(new InstalledPluginInfo(
                    manifest,
                    directory,
                    hostedExe,
                    entry?.Enabled ?? true,
                    entry?.InstalledAtUtc));
            }

            return items
                .OrderBy(item => item.EffectiveTitle, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
    }

    public InstalledPluginInfo? FindPlugin(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return null;
        }

        return GetInstalledPlugins()
            .FirstOrDefault(p => string.Equals(p.Manifest.Id, pluginId, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsCapabilityActive(string capability)
    {
        if (string.IsNullOrWhiteSpace(capability))
        {
            return false;
        }

        return GetInstalledPlugins().Any(plugin =>
            plugin.IsEnabled &&
            File.Exists(plugin.ExecutablePath) &&
            plugin.Manifest.Capabilities.Any(c =>
                string.Equals(c, capability, StringComparison.OrdinalIgnoreCase)));
    }

    public async Task<InstalledPluginInfo> ImportFromZipAsync(string zipFilePath)
    {
        if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
        {
            throw new FileNotFoundException("Plugin archive was not found.", zipFilePath);
        }

        var stagingRoot = Path.Combine(
            Path.GetTempPath(),
            "SoundView-PluginStage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        try
        {
            using (var archive = ZipFile.OpenRead(zipFilePath))
            {
                var fullRoot = Path.GetFullPath(stagingRoot);
                var rootPrefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
                    ? fullRoot
                    : fullRoot + Path.DirectorySeparatorChar;

                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        continue;
                    }

                    var relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    var destinationPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
                    if (!destinationPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("Plugin archive contains an unsafe entry path.");
                    }

                    var destinationDir = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(destinationDir))
                    {
                        Directory.CreateDirectory(destinationDir);
                    }

                    entry.ExtractToFile(destinationPath, overwrite: true);
                }
            }

            var payloadDirectory = ResolveManifestDirectory(stagingRoot);
            return await ImportValidatedDirectoryAsync(payloadDirectory).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
        }
    }

    public Task<InstalledPluginInfo> ImportFromDirectoryAsync(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            throw new DirectoryNotFoundException($"Plugin folder was not found: {directoryPath}");
        }

        var payloadDirectory = ResolveManifestDirectory(directoryPath);
        return ImportValidatedDirectoryAsync(payloadDirectory);
    }

    public void SetPluginEnabled(string pluginId, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return;
        }

        lock (_gate)
        {
            var state = LoadStateLocked();
            var existing = state.Plugins.TryGetValue(pluginId, out var current)
                ? current
                : new PluginStateEntry(enabled, DateTimeOffset.UtcNow);
            state.Plugins[pluginId] = existing with { Enabled = enabled };
            SaveStateLocked(state);
        }

        DiagnosticsLogService.Write("plugin-toggle", details: $"PluginId={pluginId};Enabled={enabled}");
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> UninstallPluginAsync(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return false;
        }

        var handlers = BeforePluginUninstalling;
        if (handlers is not null)
        {
            foreach (Func<string, Task> handler in handlers.GetInvocationList())
            {
                try
                {
                    await handler(pluginId).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    DiagnosticsLogService.Write("plugin-pre-uninstall-failed", exception, $"PluginId={pluginId}");
                }
            }
        }

        bool removed;
        lock (_gate)
        {
            var safeId = ValidatePluginId(pluginId);
            var targetDirectory = Path.Combine(_pluginsDirectoryProvider(), safeId);
            removed = DeleteDirectoryWithRetry(targetDirectory);

            var state = LoadStateLocked();
            if (state.Plugins.Remove(safeId))
            {
                SaveStateLocked(state);
            }
        }

        DiagnosticsLogService.Write("plugin-uninstall", details: $"PluginId={pluginId};Removed={removed}");
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    private async Task<InstalledPluginInfo> ImportValidatedDirectoryAsync(string sourceDirectory)
    {
        var manifestPath = Path.Combine(sourceDirectory, ManifestFileName);
        if (!TryReadManifest(manifestPath, out var manifest) || manifest is null)
        {
            throw new InvalidDataException("Invalid or missing plugin.json manifest.");
        }

        var safeId = ValidatePluginId(manifest.Id);
        var entryName = Path.GetFileName(manifest.EntryExecutable);
        if (string.IsNullOrWhiteSpace(entryName))
        {
            throw new InvalidDataException("plugin.json must declare a valid entryExecutable.");
        }

        var declaredEntryPath = Path.Combine(sourceDirectory, entryName);
        if (!File.Exists(declaredEntryPath))
        {
            throw new FileNotFoundException($"Plugin entry executable '{entryName}' was not found.", declaredEntryPath);
        }

        var handlers = BeforePluginUninstalling;
        if (handlers is not null)
        {
            foreach (Func<string, Task> handler in handlers.GetInvocationList())
            {
                await handler(safeId).ConfigureAwait(false);
            }
        }

        InstalledPluginInfo installed;
        lock (_gate)
        {
            var pluginsRoot = _pluginsDirectoryProvider();
            Directory.CreateDirectory(pluginsRoot);
            var targetDirectory = Path.Combine(pluginsRoot, safeId);
            if (Directory.Exists(targetDirectory) && !DeleteDirectoryWithRetry(targetDirectory))
            {
                throw new IOException($"Could not replace existing plugin folder '{targetDirectory}' because a file is still in use.");
            }

            CopyDirectoryRecursive(sourceDirectory, targetDirectory);

            // Normalize the hosted executable to SoundView.exe so Windows Task Manager
            // groups the plugin process under SoundView cleanly.
            var targetHostedExe = Path.Combine(targetDirectory, HostedExecutableName);
            var copiedEntryExe = Path.Combine(targetDirectory, entryName);
            if (!string.Equals(entryName, HostedExecutableName, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(copiedEntryExe))
            {
                File.Copy(copiedEntryExe, targetHostedExe, overwrite: true);
            }

            var state = LoadStateLocked();
            var now = DateTimeOffset.UtcNow;
            state.Plugins[safeId] = new PluginStateEntry(Enabled: true, InstalledAtUtc: now);
            SaveStateLocked(state);

            installed = new InstalledPluginInfo(
                manifest,
                targetDirectory,
                targetHostedExe,
                IsEnabled: true,
                now);
        }

        DiagnosticsLogService.Write(
            "plugin-import",
            details: $"PluginId={installed.Manifest.Id};Version={installed.Manifest.Version};Dir={installed.InstallDirectory}");
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        return installed;
    }

    private static string ResolveManifestDirectory(string candidateRoot)
    {
        if (File.Exists(Path.Combine(candidateRoot, ManifestFileName)))
        {
            return candidateRoot;
        }

        var subDirectories = Directory.GetDirectories(candidateRoot);
        if (subDirectories.Length == 1 &&
            File.Exists(Path.Combine(subDirectories[0], ManifestFileName)))
        {
            return subDirectories[0];
        }

        throw new InvalidDataException("plugin.json was not found in the selected package.");
    }

    private static bool TryReadManifest(string manifestPath, out PluginManifest? manifest)
    {
        try
        {
            var json = File.ReadAllText(manifestPath);
            manifest = JsonSerializer.Deserialize<PluginManifest>(json, JsonOptions);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id))
            {
                manifest = null;
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            DiagnosticsLogService.Write("plugin-manifest-read-failed", exception, manifestPath);
            manifest = null;
            return false;
        }
    }

    private static string ValidatePluginId(string pluginId)
    {
        var trimmed = pluginId.Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            trimmed.Contains("..") ||
            trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            trimmed.Contains(Path.DirectorySeparatorChar) ||
            trimmed.Contains(Path.AltDirectorySeparatorChar))
        {
            throw new InvalidDataException($"Invalid plugin identifier: '{pluginId}'.");
        }

        return trimmed;
    }

    private PluginsStateDocument LoadStateLocked()
    {
        var path = _stateFilePathProvider();
        if (!File.Exists(path))
        {
            return new PluginsStateDocument();
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<PluginsStateDocument>(json, JsonOptions) ?? new PluginsStateDocument();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            DiagnosticsLogService.Write("plugin-state-read-failed", exception, path);
            return new PluginsStateDocument();
        }
    }

    private void SaveStateLocked(PluginsStateDocument state)
    {
        var path = _stateFilePathProvider();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var target = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var targetSubDir = Path.Combine(destinationDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, targetSubDir);
        }
    }

    private static bool DeleteDirectoryWithRetry(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return true;
        }

        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(80);
            }
        }

        return !Directory.Exists(directory);
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup for temp staging folder.
        }
    }
}
