using SoundView.App.Services;
using System.Diagnostics;
namespace SoundView.App.Tests.Services;
public sealed class InstallationMaintenanceServiceTests
{
    [Fact] public void ShutdownSwitchRequiresExactArgument() => Assert.True(InstallationMaintenanceService.IsShutdownRequest(["SoundView.exe", "--shutdown-for-install"]));
    [Theory]
    [InlineData("--shutdown-for-install=false")]
    [InlineData("prefix--shutdown-for-install")]
    [InlineData("--SHUTDOWN-FOR-INSTALL")]
    [InlineData("")]
    public void OtherArgumentsDoNotRequestShutdown(string value) => Assert.False(InstallationMaintenanceService.IsShutdownRequest([value]));
    [Fact]
    public void SamePathUsesStableEventAndOtherInstallGetsPrivateEvent()
    {
        var a = InstallationMaintenanceService.GetExitEventName(@"C:\Apps\SoundView\SoundView.exe");
        Assert.Equal(a, InstallationMaintenanceService.GetExitEventName(@"c:\apps\soundview\app\..\SoundView.exe"));
        Assert.StartsWith(@"Local\SoundView.Exit.", a);
        Assert.NotEqual(a, InstallationMaintenanceService.GetExitEventName(@"C:\Apps\SoundView-test\SoundView.exe"));
    }
    [Fact]
    public async Task ShutdownRequestSignalsOnlyTheMatchingInstallation()
    {
        var first = TemporaryExecutablePath(); var second = TemporaryExecutablePath();
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var unrelated = 0;
        using var a = InstallationMaintenanceService.ListenForShutdown(first, () => called.TrySetResult());
        using var b = InstallationMaintenanceService.ListenForShutdown(second, () => Interlocked.Increment(ref unrelated));
        Assert.Equal(0, InstallationMaintenanceService.RequestShutdownAndWait(first, TimeSpan.FromSeconds(2)));
        await called.Task.WaitAsync(TimeSpan.FromSeconds(2)); await Task.Delay(50);
        Assert.Equal(0, unrelated);
    }
    [Theory]
    [InlineData(@"C:\Apps\SoundView\SoundView.exe", true)]
    [InlineData(@"C:\Apps\SoundView\AF Media\SoundView.exe", true)]
    [InlineData(@"C:\Apps\SoundView\app\AF Media\SoundView.exe", true)]
    [InlineData(@"C:\Apps\SoundView\AF Media\Helpers\Temperature\SoundView.exe", true)]
    [InlineData(@"C:\Apps\SoundView\app\AF Media\Helpers\Permission\SoundView.exe", true)]
    [InlineData(@"C:\Apps\SoundView\MediaBar\AudioRoute.App.exe", false)]
    [InlineData(@"C:\Apps\SoundView-test\SoundView.exe", false)]
    [InlineData(@"C:\Apps\SoundView\AF Media\Helpers\Unknown\SoundView.exe", false)]
    [InlineData(@"C:\Apps\SoundView\data\AF Media\plugins\wireless-device-battery\SoundView.exe", true)]
    [InlineData(@"C:\Apps\SoundView\app\data\AF Media\plugins\another-plugin\SoundView.exe", true)]
    [InlineData(@"C:\Apps\SoundView-test\data\AF Media\plugins\wireless-device-battery\SoundView.exe", false)]
    [InlineData(@"C:\Apps\SoundView\data\AF Media\plugins-old\another-plugin\SoundView.exe", false)]
    [InlineData(@"C:\Apps\SoundView\data\AF Media\plugins\another-plugin\other.exe", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void ProcessScopeContainsOnlyCurrentInstallationBinaries(string? path, bool expected) =>
        Assert.Equal(expected, InstallationMaintenanceService.IsInstallationProcessPath(path, @"C:\Apps\SoundView\SoundView.exe"));
    [Fact]
    public void NoRunningInstallReturnsImmediately() => Assert.Equal(0, InstallationMaintenanceService.RequestShutdownAndWait(TemporaryExecutablePath(), TimeSpan.Zero));
    [Fact]
    public void ShutdownDoesNotWaitForItsOwnProcess()
    {
        Assert.Equal(0, InstallationMaintenanceService.RequestShutdownAndWait(Environment.ProcessPath!, TimeSpan.Zero));
        using var process = Process.GetCurrentProcess(); Assert.False(process.HasExited);
    }
    private static string TemporaryExecutablePath() => Path.Combine(Path.GetTempPath(), "SoundViewMaintenanceTests", Guid.NewGuid().ToString("N"), "SoundView.exe");
}
