using SoundView.Core.Configuration;

namespace SoundView.Core.Tests.Configuration;

public sealed class CurrentProductPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "soundview-current-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void PortableUsesItsOwnDataEvenWhenOldConfigurationExists()
    {
        var oldData = Path.Combine(_root, "old-data");
        Directory.CreateDirectory(Path.Combine(oldData, "AudioRoute"));
        File.WriteAllText(Path.Combine(oldData, "AudioRoute", "settings.json"), "{}");
        var program = Path.Combine(_root, "program");
        var paths = DeploymentPaths.Resolve(program);
        Assert.Equal(Path.Combine(program, "data"), paths.RootDirectory);
        Assert.Equal(Path.Combine(program, "data", "logs"), paths.LogDirectory);
        Assert.Equal(Path.Combine(program, "data", "SoundView"), paths.SoundViewDataDirectory);
        Assert.Equal(Path.Combine(program, "data", "AF Media"), paths.AfMediaDataDirectory);
        Assert.False(Directory.Exists(paths.RootDirectory));
    }

    [Fact]
    public void OldMarkerIsIgnored()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "autofollow-install.ini"),
            "[Installation]\nSchemaVersion=1\nDataDirectory=C:\\old-data\n");
        var paths = DeploymentPaths.Resolve(_root);
        Assert.False(paths.IsInstalled);
        Assert.Equal(Path.Combine(_root, "data"), paths.RootDirectory);
    }

    [Fact]
    public void CurrentMarkerNeverFallsBackToOldProductSubdirectories()
    {
        Directory.CreateDirectory(Path.Combine(_root, "data", "AudioRoute"));
        Directory.CreateDirectory(Path.Combine(_root, "data", "AFMediaBar"));
        File.WriteAllText(Path.Combine(_root, "SoundView-install.ini"),
            "[Installation]\nSchemaVersion=2\nInstanceId=ad3ed030-f795-42b3-bb0d-e8ea23da5b62\nDataDirectory=data\n");
        var paths = DeploymentPaths.Resolve(_root);
        Assert.Equal(Path.Combine(_root, "data", "SoundView"), paths.SoundViewDataDirectory);
        Assert.Equal(Path.Combine(_root, "data", "AF Media"), paths.AfMediaDataDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
