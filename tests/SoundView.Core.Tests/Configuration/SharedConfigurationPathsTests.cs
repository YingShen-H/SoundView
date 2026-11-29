using SoundView.Core.Configuration;
namespace SoundView.Core.Tests.Configuration;
public sealed class SharedConfigurationPathsTests
{
    [Fact]
    public void SettingsPathUsesCurrentInstalledDataDirectory()
    {
        var marker = Path.Combine(AppContext.BaseDirectory, DeploymentPaths.InstallationMarkerFileName);
        var prior = File.Exists(marker) ? File.ReadAllBytes(marker) : null;
        try
        {
            File.WriteAllText(marker, $"[Installation]\nSchemaVersion=2\nDataDirectory=data\nInstanceId={Guid.NewGuid():D}\n");
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "data", "SoundView", "settings.json"), SharedConfigurationPaths.GetSoundViewSettingsPath());
        }
        finally { if (prior is null) File.Delete(marker); else File.WriteAllBytes(marker, prior); }
    }
}
