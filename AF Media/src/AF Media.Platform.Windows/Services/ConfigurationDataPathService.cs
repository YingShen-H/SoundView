using SoundView.Core.Configuration;

namespace AFMedia.Services;

/// <summary>Provides this deployment's JSON configuration paths without importing other installations.</summary>
public static class ConfigurationDataPathService
{
    private static readonly object SyncRoot = new();
    private static string? _rootDirectory;
    public static string DefaultRootDirectory => RootDirectory;

    public static string RootDirectory
    {
        get
        {
            lock (SyncRoot) return _rootDirectory ??= DeploymentPaths.Resolve().RootDirectory;
        }
    }

    public static string SettingsFilePath => Path.Combine(RootDirectory, "AF Media", "settings.json");
    public static string LayoutFilePath => Path.Combine(GetAfMediaProfilesDirectory(), "layout.json");
    public static string PreviewConfigurationFilePath => Path.Combine(GetAfMediaProfilesDirectory(), "preview-configurations.json");
    public static string PluginsDirectory => Path.Combine(RootDirectory, "AF Media", "plugins");
    public static string PluginsStateFilePath => Path.Combine(PluginsDirectory, "plugins-state.json");
    public static string WirelessBatterySettingsFilePath => Path.Combine(PluginsDirectory, "wireless-battery-settings.json");

    public static void Configure(string? rootDirectory)
    {
        lock (SyncRoot)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
            {
                _rootDirectory = DeploymentPaths.Resolve().RootDirectory;
                return;
            }
            if (!Path.IsPathFullyQualified(rootDirectory.Trim()))
                throw new ArgumentException("A fully qualified data directory is required.", nameof(rootDirectory));
            _rootDirectory = Path.GetFullPath(rootDirectory.Trim());
        }
    }

    public static string GetAfMediaProfilesDirectory() => Path.Combine(RootDirectory, "AF Media", "profiles");
}
