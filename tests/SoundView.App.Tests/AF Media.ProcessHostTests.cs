using SoundView.App;

namespace SoundView.App.Tests;

public sealed class AfMediaProcessHostTests
{
    [Fact]
    public void ManagedAfMediaStartInfoCarriesTheSharedLogDirectory()
    {
        var startInfo = AfMediaProcessHost.BuildStartInfo(
            "F:\\音频自动切换\\AUTO-FOLLOW-test\\app\\AF Media\\SoundView.exe",
            "F:\\音频自动切换\\AUTO-FOLLOW-test\\logs",
            parentProcessId: 1234,
            dataDirectory: "F:\\音频自动切换\\AUTO-FOLLOW-data");

        Assert.False(startInfo.UseShellExecute);
        Assert.Equal("F:\\音频自动切换\\AUTO-FOLLOW-test\\app\\AF Media\\SoundView.exe", startInfo.FileName);
        Assert.Contains("--soundview-managed", startInfo.ArgumentList);
        Assert.Contains("--soundview-parent-pid=1234", startInfo.ArgumentList);
        Assert.Contains(
            "--soundview-log-directory=F:\\音频自动切换\\AUTO-FOLLOW-test\\logs",
            startInfo.ArgumentList);
        Assert.Contains(
            "--soundview-data-directory=F:\\音频自动切换\\AUTO-FOLLOW-data",
            startInfo.ArgumentList);
        Assert.Equal(
            "F:\\音频自动切换\\AUTO-FOLLOW-test\\app\\AF Media",
            startInfo.WorkingDirectory);
    }

    [Fact]
    public void RenamedPackagedHostHasPriorityOverLegacyAndDevelopmentCopies()
    {
        var root = Path.Combine(Path.GetTempPath(), "af-media-host-" + Guid.NewGuid().ToString("N"));
        try
        {
            var application = Path.Combine(root, "app");
            var expected = Path.Combine(application, "AF Media", "SoundView.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(expected)!);
            File.WriteAllText(expected, "new host");
            File.WriteAllText(Path.Combine(application, "AF Media", "AF Media.exe"), "previous host");
            var oldHost = Path.Combine(application, "MediaBar", "AudioRoute.App.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(oldHost)!);
            File.WriteAllText(oldHost, "legacy host");
            Assert.Equal(expected, AfMediaProcessHost.FindExecutable(application, root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("AF Media/AF Media.exe")]
    [InlineData("MediaBar/AudioRoute.App.exe")]
    [InlineData("MediaBar/AFMedia.exe")]
    public void ExistingLegacyHostsRemainUsableWithoutPublishingAnotherCopy(string relativePath)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-media-legacy-" + Guid.NewGuid().ToString("N"));
        try
        {
            var expected = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(expected)!);
            File.WriteAllText(expected, "legacy host");

            Assert.Equal(expected, AfMediaProcessHost.FindExecutable(root, root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DevelopmentLookupUsesTheRenamedProjectOutput()
    {
        var root = Path.Combine(Path.GetTempPath(), "af-media-development-" + Guid.NewGuid().ToString("N"));
        try
        {
            var expected = Path.Combine(root, "AF Media", "src", "AF Media", "bin", "Release",
                "net10.0-windows10.0.17763.0", "AF Media.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(expected)!);
            File.WriteAllText(expected, "development host");

            Assert.Equal(expected, AfMediaProcessHost.FindExecutable(Path.Combine(root, "main"), root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
