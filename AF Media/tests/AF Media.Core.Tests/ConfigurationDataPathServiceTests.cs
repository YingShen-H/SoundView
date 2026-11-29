using System.IO;
using AFMedia.Services;
namespace AFMedia.Core.Tests;
[TestClass]
[DoNotParallelize]
public sealed class ConfigurationDataPathServiceTests
{
    [TestMethod]
    public void ExplicitRootUsesCurrentNamesAndNeverImportsOldProfiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "af-media-current-" + Guid.NewGuid().ToString("N"));
        var old = Path.Combine(root, "AFMediaBar", "profiles"); Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "layout.json"), "old layout");
        var original = ConfigurationDataPathService.RootDirectory;
        try
        {
            ConfigurationDataPathService.Configure(root);
            Assert.AreEqual(Path.Combine(root, "AF Media", "settings.json"), ConfigurationDataPathService.SettingsFilePath);
            Assert.AreEqual(Path.Combine(root, "AF Media", "profiles", "layout.json"), ConfigurationDataPathService.LayoutFilePath);
            Assert.IsFalse(File.Exists(ConfigurationDataPathService.LayoutFilePath));
            Assert.AreEqual("old layout", File.ReadAllText(Path.Combine(old, "layout.json")));
        }
        finally { ConfigurationDataPathService.Configure(original); Directory.Delete(root, true); }
    }

    [TestMethod]
    public void CurrentMarkerControlsStandaloneAndManagedPaths()
    {
        var marker = Path.Combine(AppContext.BaseDirectory, "SoundView-install.ini");
        var prior = File.Exists(marker) ? File.ReadAllBytes(marker) : null;
        var original = ConfigurationDataPathService.RootDirectory;
        try
        {
            File.WriteAllText(marker, $"[Installation]\nSchemaVersion=2\nInstanceId={Guid.NewGuid():D}\nDataDirectory=data\n");
            ConfigurationDataPathService.Configure(null);
            var root = ConfigurationDataPathService.RootDirectory;
            Assert.AreEqual(Path.Combine(AppContext.BaseDirectory, "data"), root);
            ConfigurationDataPathService.Configure(root);
            Assert.AreEqual(Path.Combine(root, "AF Media", "profiles", "preview-configurations.json"), ConfigurationDataPathService.PreviewConfigurationFilePath);
        }
        finally { ConfigurationDataPathService.Configure(original); if (prior is null) File.Delete(marker); else File.WriteAllBytes(marker, prior); }
    }

    [TestMethod]
    public void ExplicitRootBypassesInvalidMarkerButDefaultResolutionRejectsIt()
    {
        var marker = Path.Combine(AppContext.BaseDirectory, "SoundView-install.ini");
        var prior = File.Exists(marker) ? File.ReadAllBytes(marker) : null;
        var original = ConfigurationDataPathService.RootDirectory;
        try
        {
            File.WriteAllText(marker, "invalid");
            ConfigurationDataPathService.Configure(original);
            Assert.AreEqual(original, ConfigurationDataPathService.RootDirectory);
            Assert.ThrowsExactly<InvalidDataException>(() => ConfigurationDataPathService.Configure(null));
            Assert.ThrowsExactly<ArgumentException>(() => ConfigurationDataPathService.Configure("relative"));
        }
        finally { ConfigurationDataPathService.Configure(original); if (prior is null) File.Delete(marker); else File.WriteAllBytes(marker, prior); }
    }
}
