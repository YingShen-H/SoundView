using System.IO;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ConfigurationDataPathServiceTests
{
    [TestMethod]
    [DataRow("autofollow-install.ini", false, "AFMediaBar")]
    [DataRow("SoundView-install.ini", false, "AF Media")]
    [DataRow("SoundView-install.ini", true, "AF Media")]
    public void SchemaTwoUsesItsInstalledFolderWithoutImportingProfiles(string markerFileName, bool managed, string profileDirectoryName)
    {
        var markerPath = Path.Combine(AppContext.BaseDirectory, markerFileName);
        var previousMarker = File.Exists(markerPath) ? File.ReadAllBytes(markerPath) : null;
        var original = ConfigurationDataPathService.RootDirectory;
        var root = Path.Combine(AppContext.BaseDirectory, "data");
        try
        {
            File.WriteAllText(markerPath,
                $"[Installation]\nSchemaVersion=2\nInstanceId={Guid.NewGuid():D}\nDataDirectory=data\n");

            ConfigurationDataPathService.Configure(managed ? root + Path.DirectorySeparatorChar : null);

            Assert.AreEqual(root, Path.TrimEndingDirectorySeparator(ConfigurationDataPathService.RootDirectory));
            Assert.IsTrue(ConfigurationDataPathService.UseLocalSettings);
            Assert.IsFalse(ConfigurationDataPathService.AllowLegacyMigration);
            Assert.AreEqual(Path.Combine(root, profileDirectoryName, "settings.json"), ConfigurationDataPathService.SettingsFilePath);
            Assert.AreEqual(Path.Combine(root, profileDirectoryName, "profiles", "layout.json"), ConfigurationDataPathService.LayoutFilePath);
            Assert.AreEqual(Path.Combine(root, profileDirectoryName, "profiles", "preview-configurations.json"),
                ConfigurationDataPathService.PreviewConfigurationFilePath);
            Assert.AreEqual(AFMedia.Models.AppLanguage.FollowSystem,
                LanguageSettingsService.Load(), "A fresh installation must not inherit the legacy global language.");
        }
        finally
        {
            if (previousMarker is null) File.Delete(markerPath);
            else File.WriteAllBytes(markerPath, previousMarker);
            ConfigurationDataPathService.Configure(original);
        }
    }

    [TestMethod]
    [DataRow("autofollow-install.ini", false, "legacy layout")]
    [DataRow("autofollow-install.ini", true, "legacy layout")]
    [DataRow("SoundView-install.ini", false, "legacy layout")]
    [DataRow("SoundView-install.ini", true, "current layout")]
    public void ExistingSchemaTwoInstallationPreservesSavedProfiles(string markerFileName, bool hasCurrentProfile, string expectedLayout)
    {
        var markerPath = Path.Combine(AppContext.BaseDirectory, markerFileName);
        var previousMarker = File.Exists(markerPath) ? File.ReadAllBytes(markerPath) : null;
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var originalMigration = ConfigurationDataPathService.AllowLegacyMigration;
        var originalLocalSettings = ConfigurationDataPathService.UseLocalSettings;
        var root = Path.Combine(AppContext.BaseDirectory, "data");
        var legacyDirectory = Path.Combine(root, "AFMediaBar");
        var currentDirectory = Path.Combine(root, "AF Media");
        var legacyProfiles = Path.Combine(legacyDirectory, "profiles");
        var currentProfiles = Path.Combine(currentDirectory, "profiles");
        Assert.IsFalse(Directory.Exists(legacyDirectory));
        Assert.IsFalse(Directory.Exists(currentDirectory));
        try
        {
            File.WriteAllText(markerPath,
                $"[Installation]\nSchemaVersion=2\nInstanceId={Guid.NewGuid():D}\nDataDirectory=data\n");
            Directory.CreateDirectory(legacyProfiles);
            var legacyLayout = Path.Combine(legacyProfiles, "layout.json");
            File.WriteAllText(legacyLayout, "legacy layout");
            File.WriteAllText(legacyLayout + ".bak", "legacy backup");
            File.WriteAllText(Path.Combine(legacyProfiles, "preview-configurations.json"), "saved previews");
            if (hasCurrentProfile)
            {
                Directory.CreateDirectory(currentProfiles);
                File.WriteAllText(Path.Combine(currentProfiles, "layout.json"), "current layout");
            }

            ConfigurationDataPathService.Configure(root);

            Assert.AreEqual(expectedLayout, File.ReadAllText(ConfigurationDataPathService.LayoutFilePath));
            if (hasCurrentProfile)
            {
                Assert.AreEqual("legacy layout", File.ReadAllText(legacyLayout));
                Assert.AreEqual("legacy backup", File.ReadAllText(legacyLayout + ".bak"));
            }
            else
            {
                Assert.AreEqual("legacy backup", File.ReadAllText(ConfigurationDataPathService.LayoutFilePath + ".bak"));
                Assert.AreEqual("saved previews", File.ReadAllText(ConfigurationDataPathService.PreviewConfigurationFilePath));
            }
        }
        finally
        {
            if (previousMarker is null) File.Delete(markerPath);
            else File.WriteAllBytes(markerPath, previousMarker);
            ConfigurationDataPathService.Configure(originalRoot, originalMigration, originalLocalSettings);
            if (Directory.Exists(legacyDirectory)) Directory.Delete(legacyDirectory, recursive: true);
            if (Directory.Exists(currentDirectory)) Directory.Delete(currentDirectory, recursive: true);
        }
    }

    [TestMethod]
    public void MigrationPreservesExistingLayoutAndPreviewConfigurationFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"af-media-existing-{Guid.NewGuid():N}");
        var profiles = Path.Combine(root, "AFMediaBar", "profiles");
        Directory.CreateDirectory(profiles);
        File.WriteAllText(Path.Combine(profiles, "layout.json"), "existing layout");
        File.WriteAllText(Path.Combine(profiles, "preview-configurations.json"), "existing previews");
        var original = ConfigurationDataPathService.RootDirectory;
        try
        {
            ConfigurationDataPathService.Configure(root);

            Assert.AreEqual("existing layout", File.ReadAllText(ConfigurationDataPathService.LayoutFilePath));
            Assert.AreEqual("existing previews", File.ReadAllText(ConfigurationDataPathService.PreviewConfigurationFilePath));
        }
        finally
        {
            ConfigurationDataPathService.Configure(original);
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void ExplicitRootTakesPriorityOverInvalidInstallationMarker()
    {
        var root = Path.Combine(Path.GetTempPath(), $"af-media-explicit-{Guid.NewGuid():N}");
        var markerPath = Path.Combine(AppContext.BaseDirectory, "autofollow-install.ini");
        var previousMarker = File.Exists(markerPath) ? File.ReadAllBytes(markerPath) : null;
        var original = ConfigurationDataPathService.RootDirectory;
        try
        {
            File.WriteAllText(markerPath, "[Installation]\nSchemaVersion=1\nDataDirectory=relative\n");

            ConfigurationDataPathService.Configure(root);

            Assert.AreEqual(root, ConfigurationDataPathService.RootDirectory);
            Assert.IsFalse(Directory.Exists(root));
            Assert.ThrowsExactly<InvalidDataException>(() => ConfigurationDataPathService.Configure(null));
        }
        finally
        {
            ConfigurationDataPathService.Configure(original);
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

    [TestMethod]
    public void ConfigureWithoutExplicitRootUsesInstallationMarker()
    {
        var root = Path.Combine(Path.GetTempPath(), $"af-media-installed-{Guid.NewGuid():N}");
        var markerPath = Path.Combine(AppContext.BaseDirectory, "autofollow-install.ini");
        var previousMarker = File.Exists(markerPath) ? File.ReadAllBytes(markerPath) : null;
        var original = ConfigurationDataPathService.RootDirectory;
        try
        {
            File.WriteAllText(markerPath, $"[Installation]\nSchemaVersion=1\nDataDirectory={root}\n");

            ConfigurationDataPathService.Configure(null);

            Assert.AreEqual(root, ConfigurationDataPathService.RootDirectory);
            Assert.AreEqual(Path.Combine(root, "AFMediaBar", "settings.json"), ConfigurationDataPathService.SettingsFilePath);
            Assert.IsFalse(ConfigurationDataPathService.UseLocalSettings);
            Assert.IsFalse(Directory.Exists(root));
        }
        finally
        {
            ConfigurationDataPathService.Configure(original);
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

    [TestMethod]
    public void ExplicitSharedRootKeepsLegacyDirectoryNamesEvenWithCurrentInstallationMarker()
    {
        var markerPath = Path.Combine(AppContext.BaseDirectory, "SoundView-install.ini");
        var previousMarker = File.Exists(markerPath) ? File.ReadAllBytes(markerPath) : null;
        var original = ConfigurationDataPathService.RootDirectory;
        var root = Path.Combine(Path.GetTempPath(), $"af-media-shared-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(markerPath,
                $"[Installation]\nSchemaVersion=2\nInstanceId={Guid.NewGuid():D}\nDataDirectory=data\n");

            ConfigurationDataPathService.Configure(root, allowLegacyMigration: false);

            Assert.AreEqual(root, ConfigurationDataPathService.RootDirectory);
            Assert.AreEqual(Path.Combine(root, "AFMediaBar", "settings.json"), ConfigurationDataPathService.SettingsFilePath);
            Assert.AreEqual(Path.Combine(root, "AFMediaBar", "profiles", "layout.json"), ConfigurationDataPathService.LayoutFilePath);
            Assert.IsFalse(Directory.Exists(root));
        }
        finally
        {
            if (previousMarker is null) File.Delete(markerPath);
            else File.WriteAllBytes(markerPath, previousMarker);
            ConfigurationDataPathService.Configure(original);
        }
    }

    [TestMethod]
    public void ConfigureUsesSharedRootForLayoutAndPreviewConfigurationFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"af-media-data-{Guid.NewGuid():N}");
        var original = ConfigurationDataPathService.RootDirectory;

        try
        {
            ConfigurationDataPathService.Configure(root);

            Assert.AreEqual(
                Path.Combine(root, "AFMediaBar", "profiles", "layout.json"),
                ConfigurationDataPathService.LayoutFilePath);
            Assert.AreEqual(
                Path.Combine(root, "AFMediaBar", "profiles", "preview-configurations.json"),
                ConfigurationDataPathService.PreviewConfigurationFilePath);
        }
        finally
        {
            ConfigurationDataPathService.Configure(original);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
