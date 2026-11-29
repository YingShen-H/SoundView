using SoundView.Core.Configuration;

namespace SoundView.Core.Tests.Configuration;

public sealed class SharedConfigurationPathsTests
{
    [Fact]
    public void FreshInstallationDoesNotCopyLegacySettings()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"soundview-fresh-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "legacy.json");
            var target = Path.Combine(directory, "data", "settings.json");
            File.WriteAllText(source, "{\"oldProfile\":true}");
            Assert.False(ConfigurationFileMigration.TryCopyIfMissing(target, source, allowLegacyMigration: false));
            Assert.False(File.Exists(target));
            Assert.True(ConfigurationFileMigration.TryCopyIfMissing(target, source, allowLegacyMigration: true));
            Assert.Equal(File.ReadAllText(source), File.ReadAllText(target));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SettingsPathUsesInstalledDataDirectoryFromUtf8Marker()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"soundview-installed-{Guid.NewGuid():N}");
        var markerPath = Path.Combine(AppContext.BaseDirectory, "autofollow-install.ini");
        var previousMarker = File.Exists(markerPath) ? File.ReadAllBytes(markerPath) : null;
        try
        {
            File.WriteAllText(markerPath,
                $"[Installation]\nSchemaVersion=1\nDataDirectory={directory}\n",
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            Assert.Equal(
                Path.Combine(directory, "AudioRoute", "settings.json"),
                SharedConfigurationPaths.GetSoundViewSettingsPath());
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            if (previousMarker is null)
            {
                File.Delete(markerPath);
            }
            else
            {
                File.WriteAllBytes(markerPath, previousMarker);
            }
        }
    }

    [Fact]
    public void SettingsPathUsesSoundViewDirectoryForNewInstallation()
    {
        var markerPath = Path.Combine(AppContext.BaseDirectory, DeploymentPaths.InstallationMarkerFileName);
        try
        {
            File.WriteAllText(markerPath,
                $"[Installation]\nSchemaVersion=2\nDataDirectory=data\nInstanceId={Guid.NewGuid():D}\n");

            Assert.Equal(
                Path.Combine(AppContext.BaseDirectory, "data", "SoundView", "settings.json"),
                SharedConfigurationPaths.GetSoundViewSettingsPath());
        }
        finally
        {
            File.Delete(markerPath);
        }
    }

    [Fact]
    public void CopyIfMissingDoesNotOverwriteExistingTarget()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"soundview-paths-{Guid.NewGuid():N}");
        var source = Path.Combine(directory, "legacy.json");
        var target = Path.Combine(directory, "shared", "settings.json");
        Directory.CreateDirectory(directory);

        try
        {
            File.WriteAllText(source, "legacy");
            Assert.True(ConfigurationFileMigration.CopyIfMissing(target, source));
            Assert.Equal("legacy", File.ReadAllText(target));

            File.WriteAllText(source, "new-legacy");
            Assert.False(ConfigurationFileMigration.CopyIfMissing(target, source));
            Assert.Equal("legacy", File.ReadAllText(target));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
