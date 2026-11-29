using SoundView.App.Services;

namespace SoundView.App.Tests.Services;

public sealed class DiagnosticsLogServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "SoundViewDiagnosticsTests",
        Guid.NewGuid().ToString("N"));

    public DiagnosticsLogServiceTests()
    {
        Directory.CreateDirectory(_directory);
        DiagnosticsLogService.ConfigureForTests(_directory, maxLogBytes: 256, maxArchives: 2);
    }

    [Fact]
    public void ConfiguredDirectoryIsSharedByBothProcessLogsAndExport()
    {
        var dataLogs = Path.Combine(_directory, "用户数据 logs");
        DiagnosticsLogService.Configure(dataLogs);
        DiagnosticsLogService.Write("installed-startup");
        File.WriteAllText(DiagnosticsLogService.AfMediaLogFilePath, "media-installed-startup");

        var exported = DiagnosticsLogService.ExportCombinedSnapshot(DiagnosticsLogService.AfMediaLogFilePath);

        Assert.Equal(dataLogs, DiagnosticsLogService.LogDirectory);
        Assert.Equal(Path.Combine(dataLogs, "soundview.log"), DiagnosticsLogService.LogFilePath);
        Assert.Equal(Path.Combine(dataLogs, "af-media.log"), DiagnosticsLogService.AfMediaLogFilePath);
        Assert.Equal(Path.Combine(dataLogs, "exports", "soundview-diagnostics.log"), exported);
        Assert.Contains("media-installed-startup", File.ReadAllText(exported));
        Assert.False(File.Exists(Path.Combine(_directory, "soundview.log")));
    }

    [Fact]
    public void WritesSoundViewLogWithProcessContext()
    {
        DiagnosticsLogService.Write("settings-opened", details: "Page=Settings");

        var path = Path.Combine(_directory, "soundview.log");
        var content = File.ReadAllText(path);

        Assert.False(File.Exists(Path.Combine(_directory, "auto-follow.log")));
        Assert.Contains("SoundView", content);
        Assert.Contains("settings-opened", content);
        Assert.Contains("Page=Settings", content);
        Assert.Contains($"PID={Environment.ProcessId}", content);
    }

    [Fact]
    public void RotatesAndKeepsOnlyConfiguredArchives()
    {
        for (var index = 0; index < 12; index++)
        {
            DiagnosticsLogService.Write("large-event", details: new string((char)('A' + index), 80));
        }

        Assert.True(File.Exists(Path.Combine(_directory, "soundview.log")));
        Assert.True(File.Exists(Path.Combine(_directory, "soundview.log.1")));
        Assert.True(File.Exists(Path.Combine(_directory, "soundview.log.2")));
        Assert.False(File.Exists(Path.Combine(_directory, "soundview.log.3")));

        var totalBytes = Directory
            .GetFiles(_directory, "soundview.log*")
            .Sum(path => new FileInfo(path).Length);
        Assert.True(totalBytes <= 256 * 3);
    }

    [Fact]
    public void ExportCombinesCurrentAndLegacySoundViewLogsWithAfMedia()
    {
        File.WriteAllText(Path.Combine(_directory, "auto-follow.log.1"), "legacy rotation");
        File.WriteAllText(Path.Combine(_directory, "auto-follow.log"), "legacy startup");
        DiagnosticsLogService.Write("route-applied", details: "Device=Display");
        var afMediaPath = Path.Combine(_directory, "af-media.log");
        File.WriteAllText(afMediaPath, "AF Media | spectrum-ready\n");

        var exportPath = DiagnosticsLogService.ExportCombinedSnapshot(afMediaPath);

        Assert.True(File.Exists(exportPath));
        Assert.Equal(
            Path.Combine(_directory, "exports", "soundview-diagnostics.log"),
            exportPath);
        Assert.Single(Directory.GetFiles(Path.Combine(_directory, "exports"), "*.log"));
        var content = File.ReadAllText(exportPath);
        Assert.Contains("legacy rotation", content);
        Assert.Contains("legacy startup", content);
        Assert.Contains("route-applied", content);
        Assert.Contains("AF Media | spectrum-ready", content);
    }

    [Fact]
    public void ExportOverwritesPreviousSnapshotAndLeavesOneFile()
    {
        var exportDirectory = Path.Combine(_directory, "exports");
        Directory.CreateDirectory(exportDirectory);
        File.WriteAllText(Path.Combine(exportDirectory, "autofollow-diagnostics.log"), "old snapshot");

        var afMediaPath = Path.Combine(_directory, "af-media.log");
        File.WriteAllText(afMediaPath, "AF Media | first snapshot\n");
        var firstPath = DiagnosticsLogService.ExportCombinedSnapshot(afMediaPath);

        File.WriteAllText(afMediaPath, "AF Media | latest snapshot\n");
        var secondPath = DiagnosticsLogService.ExportCombinedSnapshot(afMediaPath);

        Assert.Equal(firstPath, secondPath);
        var exports = Directory.GetFiles(exportDirectory, "*.log");
        Assert.Single(exports);
        Assert.Equal(secondPath, exports[0]);
        Assert.DoesNotContain("first snapshot", File.ReadAllText(secondPath), StringComparison.Ordinal);
        Assert.Contains("latest snapshot", File.ReadAllText(secondPath), StringComparison.Ordinal);
    }

    public void Dispose()
    {
        DiagnosticsLogService.ResetForTests();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
