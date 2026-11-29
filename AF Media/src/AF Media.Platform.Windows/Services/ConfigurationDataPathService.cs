using SoundView.Core.Configuration;

namespace AFMedia.Services;

/// <summary>
/// Provides the shared installed or portable data directory for AF Media JSON configuration.
/// </summary>
public static class ConfigurationDataPathService
{
    public static string DefaultRootDirectory => RootDirectory;
    private const string LegacyAfMediaDirectoryName = "AFMediaBar";
    private static readonly object SyncRoot = new();
    private static string? _rootDirectory;
    private static string? _afMediaDataDirectory;
    private static bool _allowLegacyMigration = true;
    private static bool _useLocalSettings;
    private static bool _migrationAttempted;

    public static string RootDirectory
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureConfigured();
                return _rootDirectory!;
            }
        }
    }

    public static bool AllowLegacyMigration
    {
        get { lock (SyncRoot) { EnsureConfigured(); return _allowLegacyMigration; } }
    }

    public static bool UseLocalSettings
    {
        get { lock (SyncRoot) { EnsureConfigured(); return _useLocalSettings; } }
    }

    public static string SettingsFilePath
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureConfigured();
                return Path.Combine(_afMediaDataDirectory!, "settings.json");
            }
        }
    }

    public static string LayoutFilePath => Path.Combine(
        EnsureMigratedAndGetAfMediaProfilesDirectory(),
        "layout.json");

    public static string PreviewConfigurationFilePath => Path.Combine(
        EnsureMigratedAndGetAfMediaProfilesDirectory(),
        "preview-configurations.json");

    public static void Configure(string? rootDirectory, bool? allowLegacyMigration = null, bool? useLocalSettings = null)
    {
        lock (SyncRoot)
        {
            DeploymentPathSettings? deployment = null;
            if (string.IsNullOrWhiteSpace(rootDirectory))
            {
                deployment = DeploymentPaths.Resolve();
            }
            else if (!allowLegacyMigration.HasValue || !useLocalSettings.HasValue)
            {
                // An explicitly supplied shared root remains usable by legacy callers even
                // if their unrelated portable marker is invalid.
                try { deployment = DeploymentPaths.Resolve(); }
                catch (InvalidDataException) { }
            }

            var configuredRoot = string.IsNullOrWhiteSpace(rootDirectory)
                ? deployment!.RootDirectory
                : Path.GetFullPath(rootDirectory.Trim());
            _afMediaDataDirectory = deployment is not null && string.Equals(
                Path.TrimEndingDirectorySeparator(configuredRoot),
                Path.TrimEndingDirectorySeparator(deployment.RootDirectory),
                StringComparison.OrdinalIgnoreCase)
                ? deployment.AfMediaDataDirectory
                : Path.Combine(configuredRoot, LegacyAfMediaDirectoryName);
            _rootDirectory = configuredRoot;
            _allowLegacyMigration = allowLegacyMigration ?? deployment?.AllowLegacyMigration ?? true;
            _useLocalSettings = useLocalSettings ?? (deployment?.InstanceId is not null);
            _migrationAttempted = false;
        }
    }

    private static void EnsureConfigured()
    {
        if (_rootDirectory is not null) return;
        var deployment = DeploymentPaths.Resolve();
        _afMediaDataDirectory = deployment.AfMediaDataDirectory;
        _rootDirectory = deployment.RootDirectory;
        _allowLegacyMigration = deployment.AllowLegacyMigration;
        _useLocalSettings = deployment.InstanceId is not null;
    }

    public static string EnsureMigratedAndGetAfMediaProfilesDirectory()
    {
        string profilesDirectory;
        lock (SyncRoot)
        {
            EnsureConfigured();
            profilesDirectory = Path.Combine(_afMediaDataDirectory!, "profiles");
            if (_migrationAttempted || !_allowLegacyMigration)
            {
                return profilesDirectory;
            }

            _migrationAttempted = true;
        }

        var legacyDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            LegacyAfMediaDirectoryName,
            "profiles");
        try
        {
            Directory.CreateDirectory(profilesDirectory);
            TryCopyIfMissing(
                Path.Combine(profilesDirectory, "layout.json"),
                Path.Combine(legacyDirectory, "layout.json"));
            TryCopyIfMissing(
                Path.Combine(profilesDirectory, "preview-configurations.json"),
                Path.Combine(legacyDirectory, "preview-configurations.json"));
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write(
                "configuration-data-migration",
                exception,
                profilesDirectory);
        }

        return profilesDirectory;
    }

    private static void TryCopyIfMissing(string targetPath, string legacyPath)
    {
        if (File.Exists(targetPath) || !File.Exists(legacyPath))
        {
            return;
        }

        var temporaryPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(legacyPath, temporaryPath, overwrite: false);
            File.Move(temporaryPath, targetPath, overwrite: false);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
