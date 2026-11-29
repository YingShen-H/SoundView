namespace SoundView.Core.Configuration;

/// <summary>
/// Shared on-disk configuration locations used by SoundView and its managed AF Media process.
/// </summary>
public static class SharedConfigurationPaths
{
    public static string RootDirectory => DeploymentPaths.Resolve().RootDirectory;

    public static string LogDirectory => DeploymentPaths.Resolve().LogDirectory;

    public static string DefaultRootDirectory => RootDirectory;

    public static string GetSoundViewSettingsPath() => Path.Combine(
        DeploymentPaths.Resolve().SoundViewDataDirectory,
        "settings.json");
}
