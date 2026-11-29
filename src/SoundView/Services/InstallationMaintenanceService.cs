using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SoundView.App.Services;

/// <summary>
/// Lets an installer request a normal exit from one installation without affecting
/// other copies of SoundView or forcibly terminating a process.
/// </summary>
internal static class InstallationMaintenanceService
{
    private static readonly string[] MediaBarExecutableNames =
    [
        "SoundView.exe",
        "AF Media.exe",
        "AF Media.TemperatureHelper.exe",
        "AF Media.PermissionHelper.exe",
        "AudioRoute.App.exe",
        "AFMedia.exe",
        "AFMediaTemperatureHelper.exe",
        "AFMediaPermissionHelper.exe",
        "PresentMon.exe",
    ];

    internal static bool IsShutdownRequest(IEnumerable<string> args) =>
        args.Contains("--shutdown-for-install", StringComparer.Ordinal);

    internal static string GetExitEventName(string executablePath)
    {
        var path = Path.GetFullPath(executablePath).ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(path));
        return @"Local\AUTO-FOLLOW.Exit." + Convert.ToHexString(hash);
    }

    internal static IDisposable ListenForShutdown(string executablePath, Action onShutdown) =>
        new ShutdownRegistration(GetExitEventName(executablePath), onShutdown);

    internal static int RequestShutdownAndWait(string executablePath, TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        var installationPaths = GetInstallationExecutablePaths(executablePath);
        var signaled = TrySignalShutdown(GetExitEventName(executablePath));
        var elapsed = Stopwatch.StartNew();

        while (HasRunningInstallationProcess(installationPaths))
        {
            // Older versions have no exit listener. Leave them running so setup
            // can ask the user to close them normally.
            if (!signaled)
            {
                return 2;
            }

            var remaining = timeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                return 1;
            }

            Thread.Sleep(remaining < TimeSpan.FromMilliseconds(50)
                ? remaining
                : TimeSpan.FromMilliseconds(50));
        }

        return 0;
    }

    internal static bool IsInstallationProcessPath(string? candidatePath, string executablePath) =>
        !string.IsNullOrWhiteSpace(candidatePath) &&
        GetInstallationExecutablePaths(executablePath).Contains(Path.GetFullPath(candidatePath));

    private static HashSet<string> GetInstallationExecutablePaths(string executablePath)
    {
        var mainExecutable = Path.GetFullPath(executablePath);
        var installationDirectory = Path.GetDirectoryName(mainExecutable)!;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { mainExecutable };
        foreach (var fileName in MediaBarExecutableNames)
        {
            paths.Add(Path.Combine(installationDirectory, "MediaBar", fileName));
            paths.Add(Path.Combine(installationDirectory, "app", "MediaBar", fileName));
            paths.Add(Path.Combine(installationDirectory, "AF Media", fileName));
            paths.Add(Path.Combine(installationDirectory, "app", "AF Media", fileName));
        }

        foreach (var role in new[] { "Temperature", "Permission", "PresentMon" })
        {
            paths.Add(Path.Combine(installationDirectory, "AF Media", "Helpers", role, "SoundView.exe"));
            paths.Add(Path.Combine(installationDirectory, "app", "AF Media", "Helpers", role, "SoundView.exe"));
        }

        return paths;
    }

    private static bool TrySignalShutdown(string eventName)
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(eventName);
            return signal.Set();
        }
        catch (Exception exception) when (
            exception is WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HasRunningInstallationProcess(HashSet<string> installationPaths)
    {
        var candidateNames = installationPaths
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = false;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (found || process.Id == Environment.ProcessId ||
                        !candidateNames.Contains(process.ProcessName))
                    {
                        continue;
                    }

                    var path = GetProcessExecutablePath(process.Id);
                    found = path is not null && installationPaths.Contains(path);
                }
                catch (Exception exception) when (
                    exception is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // A process can exit while the snapshot is being inspected.
                }
            }
        }

        return found;
    }

    private static string? GetProcessExecutablePath(int processId)
    {
        // Limited query access also works for elevated helpers, unlike MainModule.
        using var handle = OpenProcess(0x1000, false, processId);
        if (handle.IsInvalid)
        {
            return null;
        }

        var path = new StringBuilder(32768);
        var length = path.Capacity;
        return QueryFullProcessImageName(handle, 0, path, ref length)
            ? Path.GetFullPath(path.ToString())
            : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        SafeProcessHandle process, int flags, StringBuilder executablePath, ref int size);

    private sealed class ShutdownRegistration : IDisposable
    {
        private readonly EventWaitHandle _signal;
        private readonly RegisteredWaitHandle _registration;
        private int _disposed;

        internal ShutdownRegistration(string eventName, Action onShutdown)
        {
            ArgumentNullException.ThrowIfNull(onShutdown);
            _signal = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
            try
            {
                _registration = ThreadPool.RegisterWaitForSingleObject(
                    _signal,
                    (_, _) =>
                    {
                        if (Volatile.Read(ref _disposed) == 0)
                        {
                            onShutdown();
                        }
                    },
                    null,
                    Timeout.Infinite,
                    executeOnlyOnce: true);
            }
            catch
            {
                _signal.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _registration.Unregister(null);
            _signal.Dispose();
        }
    }
}
