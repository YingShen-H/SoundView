using SoundView.App;
namespace SoundView.App.Tests;
public sealed class AfMediaProcessHostTests
{
    [Fact]
    public void ManagedStartInfoCarriesCurrentProtocolAndSharedDirectories()
    {
        const string executable = @"D:\Apps\SoundView\app\AF Media\SoundView.exe";
        const string logs = @"D:\Apps\SoundView\data\logs";
        const string data = @"D:\Apps\SoundView\data";
        var info = AfMediaProcessHost.BuildStartInfo(executable, logs, 1234, data);
        Assert.False(info.UseShellExecute);
        Assert.Equal(executable, info.FileName);
        Assert.Contains("--soundview-managed", info.ArgumentList);
        Assert.Contains("--soundview-parent-pid=1234", info.ArgumentList);
        Assert.Contains("--soundview-log-directory=" + logs, info.ArgumentList);
        Assert.Contains("--soundview-data-directory=" + data, info.ArgumentList);
        Assert.Equal(Path.GetDirectoryName(executable), info.WorkingDirectory);
    }
    [Fact]
    public void PackagedHostIsSelected()
    {
        var root = Path.Combine(Path.GetTempPath(), "soundview-host-" + Guid.NewGuid().ToString("N"));
        try
        {
            var expected = Path.Combine(root, "app", "AF Media", "SoundView.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(expected)!);
            File.WriteAllText(expected, "host");
            Assert.Equal(expected, AfMediaProcessHost.FindExecutable(Path.Combine(root, "app"), root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact]
    public void OldProductHostIsNeverLaunched()
    {
        var root = Path.Combine(Path.GetTempPath(), "soundview-no-old-host-" + Guid.NewGuid().ToString("N"));
        try
        {
            var old = Path.Combine(root, "MediaBar", "AudioRoute.App.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            File.WriteAllText(old, "old");
            Assert.Null(AfMediaProcessHost.FindExecutable(root, root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact]
    public void DevelopmentLookupUsesCurrentProjectOutput()
    {
        var root = Path.Combine(Path.GetTempPath(), "soundview-development-" + Guid.NewGuid().ToString("N"));
        try
        {
            var expected = Path.Combine(root, "AF Media", "src", "AF Media", "bin", "Release", "net10.0-windows10.0.17763.0", "AF Media.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(expected)!); File.WriteAllText(expected, "host");
            Assert.Equal(expected, AfMediaProcessHost.FindExecutable(Path.Combine(root, "main"), root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
