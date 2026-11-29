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

public static class ConfigurationFileMigration
{
    public static bool CopyIfMissing(string targetPath, string legacyPath)
    {
        if (File.Exists(targetPath) || !File.Exists(legacyPath))
        {
            return false;
        }

        var directory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("Configuration target directory cannot be resolved.");
        Directory.CreateDirectory(directory);
        var temporaryPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(legacyPath, temporaryPath, overwrite: false);
            File.Move(temporaryPath, targetPath, overwrite: false);
            return true;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public static bool TryCopyIfMissing(string targetPath, string legacyPath, bool allowLegacyMigration = true)
    {
        if (!allowLegacyMigration)
        {
            return false;
        }

        try
        {
            return CopyIfMissing(targetPath, legacyPath);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
