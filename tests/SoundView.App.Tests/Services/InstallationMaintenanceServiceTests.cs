using SoundView.App.Services;
using System.Diagnostics;

namespace SoundView.App.Tests.Services;

public sealed class InstallationMaintenanceServiceTests
{
    [Fact]
    public void ShutdownSwitchIsRecognizedAsACompleteArgument()
    {
        Assert.True(InstallationMaintenanceService.IsShutdownRequest(
            ["AudioRoute.App.exe", "--shutdown-for-install"]));
    }

    [Theory]
    [InlineData("--shutdown-for-install=false")]
    [InlineData("prefix--shutdown-for-install")]
    [InlineData("--SHUTDOWN-FOR-INSTALL")]
    [InlineData(" --shutdown-for-install ")]
    [InlineData("")]
    public void PartialOrDifferentSwitchesDoNotRequestShutdown(string argument)
    {
        Assert.False(InstallationMaintenanceService.IsShutdownRequest([argument]));
        Assert.False(InstallationMaintenanceService.IsShutdownRequest([]));
    }

    [Fact]
    public void SameExecutableUsesOneEventAcrossPathCaseAndDotSegments()
    {
        Assert.Equal(
            InstallationMaintenanceService.GetExitEventName(@"C:\Apps\AUTO FOLLOW\AudioRoute.App.exe"),
            InstallationMaintenanceService.GetExitEventName(@"c:\apps\AUTO FOLLOW\MediaBar\..\audioroute.app.EXE"));
    }

    [Fact]
    public void SeparateInstallationsHaveSeparatePrivateEventNames()
    {
        var installed = InstallationMaintenanceService.GetExitEventName(
            @"C:\Apps\AUTO FOLLOW\AudioRoute.App.exe");
        var test = InstallationMaintenanceService.GetExitEventName(
            @"C:\Apps\AUTO FOLLOW-test\AudioRoute.App.exe");

        Assert.StartsWith(@"Local\AUTO-FOLLOW.Exit.", installed);
        Assert.DoesNotContain("AUTO FOLLOW\\", installed, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(installed, test);
    }

    [Fact]
    public async Task RequestSignalsOnlyTheMatchingInstallationListener()
    {
        var installation = NewTemporaryExecutablePath();
        var separateInstallation = NewTemporaryExecutablePath();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unrelatedReceived = 0;
        using var listener = InstallationMaintenanceService.ListenForShutdown(
            installation, () => received.TrySetResult());
        using var unrelatedListener = InstallationMaintenanceService.ListenForShutdown(
            separateInstallation, () => Interlocked.Increment(ref unrelatedReceived));

        var exitCode = InstallationMaintenanceService.RequestShutdownAndWait(
            installation, TimeSpan.FromSeconds(2));
        await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(100);

        Assert.Equal(0, exitCode);
        Assert.Equal(0, Volatile.Read(ref unrelatedReceived));
    }

    [Fact]
    public async Task ListenerInvokesShutdownOnlyOnce()
    {
        var installation = NewTemporaryExecutablePath();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var listener = InstallationMaintenanceService.ListenForShutdown(installation, () =>
        {
            Interlocked.Increment(ref calls);
            received.TrySetResult();
        });
        using var signal = EventWaitHandle.OpenExisting(
            InstallationMaintenanceService.GetExitEventName(installation));

        signal.Set();
        await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
        signal.Set();
        await Task.Delay(100);

        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public void NoRunningInstallationReturnsSuccessWithoutAListener()
    {
        Assert.Equal(0, InstallationMaintenanceService.RequestShutdownAndWait(
            NewTemporaryExecutablePath(), TimeSpan.Zero));
    }

    [Theory]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AF Media\Helpers\Temperature\SoundView.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AF Media\Helpers\Permission\SoundView.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AF Media\Helpers\PresentMon\SoundView.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\Helpers\Temperature\SoundView.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\Helpers\Permission\SoundView.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\Helpers\PresentMon\SoundView.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW-test\app\AF Media\Helpers\Temperature\SoundView.exe", false)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\Helpers\Unknown\SoundView.exe", false)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AF Media\SoundView.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\SoundView.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW-test\app\AF Media\SoundView.exe", false)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AF Media\AF Media.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\AF Media.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\AF Media.TemperatureHelper.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\AF Media.PermissionHelper.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\PresentMon.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW-test\app\AF Media\AF Media.exe", false)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AudioRoute.App.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\MediaBar\AudioRoute.App.exe", true)]
    [InlineData(@"c:\apps\auto follow\mediabar\AFMedia.EXE", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\MediaBar\AFMediaTemperatureHelper.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\MediaBar\AFMediaPermissionHelper.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\MediaBar\PresentMon.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\MediaBar\AudioRoute.App.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\MediaBar\AFMedia.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\MediaBar\AFMediaTemperatureHelper.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\MediaBar\AFMediaPermissionHelper.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\MediaBar\PresentMon.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW-test\app\MediaBar\AFMedia.exe", false)]
    [InlineData(@"C:\Apps\AUTO FOLLOW-test\AudioRoute.App.exe", false)]
    [InlineData(@"C:\Apps\AUTO FOLLOW-test\MediaBar\AFMedia.exe", false)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\unins000.exe", false)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\MediaBar\Music.exe", false)]
    [InlineData(@"C:\Apps\Other\AFMedia.exe", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void WaitScopeIncludesOnlyExecutablesFromTheTargetInstallation(
        string? candidatePath, bool expected)
    {
        Assert.Equal(expected, InstallationMaintenanceService.IsInstallationProcessPath(
            candidatePath, @"C:\Apps\AUTO FOLLOW\AudioRoute.App.exe"));
    }

    [Theory]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AUTO FOLLOW.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\AF Media.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\AF Media.PermissionHelper.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\app\AF Media\AF Media.TemperatureHelper.exe", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW-test\AUTO FOLLOW.exe", false)]
    [InlineData(@"C:\Apps\AUTO FOLLOW-test\app\AF Media\AF Media.exe", false)]
    public void RenamedInstallationOnlyOwnsProcessesWithinItsOwnDirectory(string candidatePath, bool expected)
    {
        Assert.Equal(expected, InstallationMaintenanceService.IsInstallationProcessPath(
            candidatePath, @"C:\Apps\AUTO FOLLOW\AUTO FOLLOW.exe"));
    }

    [Fact]
    public void ShutdownRequestNeverWaitsForOrTerminatesItsOwnProcess()
    {
        var currentProcessPath = Environment.ProcessPath!;

        Assert.Equal(0, InstallationMaintenanceService.RequestShutdownAndWait(
            currentProcessPath, TimeSpan.Zero));
        using var current = Process.GetCurrentProcess();
        Assert.False(current.HasExited);
    }

    [Fact]
    public void RunningLegacyInstallationWithoutAnExitListenerReturnsFailure()
    {
        using var instance = TemporaryInstallationProcess.Start("AudioRoute.App.exe");

        var exitCode = InstallationMaintenanceService.RequestShutdownAndWait(
            instance.ExecutablePath, TimeSpan.Zero);

        Assert.NotEqual(0, exitCode);
        Assert.False(instance.Process.HasExited);
    }

    [Fact]
    public void CooperativeExitWaitsForTheTargetAndKeepsOtherSameNameInstancesRunning()
    {
        using var target = TemporaryInstallationProcess.Start("AudioRoute.App.exe");
        using var unrelated = TemporaryInstallationProcess.Start("AudioRoute.App.exe");
        using var listener = InstallationMaintenanceService.ListenForShutdown(
            target.ExecutablePath, target.ExitNormally);

        var exitCode = InstallationMaintenanceService.RequestShutdownAndWait(
            target.ExecutablePath, TimeSpan.FromSeconds(3));

        Assert.Equal(0, exitCode);
        Assert.True(target.Process.HasExited);
        Assert.False(unrelated.Process.HasExited);
    }

    [Fact]
    public void ExitRequestTimesOutWithoutTerminatingARunningMediaHelper()
    {
        using var helper = TemporaryInstallationProcess.Start(
            Path.Combine("MediaBar", "PresentMon.exe"));
        var mainExecutable = Path.Combine(helper.InstallationDirectory, "AudioRoute.App.exe");
        using var listener = InstallationMaintenanceService.ListenForShutdown(
            mainExecutable, () => { });

        var exitCode = InstallationMaintenanceService.RequestShutdownAndWait(
            mainExecutable, TimeSpan.FromMilliseconds(100));

        Assert.NotEqual(0, exitCode);
        Assert.False(helper.Process.HasExited);
    }

    private static string NewTemporaryExecutablePath() =>
        Path.Combine(Path.GetTempPath(), "AutoFollowMaintenanceTests",
            Guid.NewGuid().ToString("N"), "AudioRoute.App.exe");

    private sealed class TemporaryInstallationProcess : IDisposable
    {
        private TemporaryInstallationProcess(
            string installationDirectory, string executablePath, Process process)
        {
            InstallationDirectory = installationDirectory;
            ExecutablePath = executablePath;
            Process = process;
        }

        public string InstallationDirectory { get; }
        public string ExecutablePath { get; }
        public Process Process { get; }

        public static TemporaryInstallationProcess Start(string relativeExecutable)
        {
            var directory = Path.GetDirectoryName(NewTemporaryExecutablePath())!;
            var executablePath = Path.Combine(directory, relativeExecutable);
            Directory.CreateDirectory(Path.GetDirectoryName(executablePath)!);
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), executablePath);
            var process = Process.Start(new ProcessStartInfo(executablePath)
            {
                Arguments = "/d /q /c set /p AUTO_FOLLOW_TEST=",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            Assert.False(process.HasExited);
            return new TemporaryInstallationProcess(directory, executablePath, process);
        }

        public void ExitNormally() => Process.StandardInput.WriteLine("exit");

        public void Dispose()
        {
            if (!Process.HasExited)
            {
                ExitNormally();
                if (!Process.WaitForExit(3000))
                {
                    Process.Kill();
                    Process.WaitForExit(3000);
                }
            }

            Process.Dispose();
            Directory.Delete(InstallationDirectory, recursive: true);
        }
    }
}
