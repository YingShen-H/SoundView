using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace AFMedia.Services;

/// <summary>
/// Checks and configures the one-time Windows permission required by PresentMon ETW.
/// The main AF Media process remains unelevated; only the dedicated helper is elevated.
/// </summary>
public static class PresentMonPermissionService
{
    public const string PerformanceLogUsersSid = "S-1-5-32-559";
    public const int UacCancelledErrorCode = 1223;
    private const string HelperFileName = "AF Media.PermissionHelper.exe";

    public static bool IsCurrentUserInPerformanceLogUsers()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.Groups?.Any(group =>
                string.Equals(group.Value, PerformanceLogUsersSid, StringComparison.OrdinalIgnoreCase)) == true;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
            IdentityNotMappedException or
            UnauthorizedAccessException or
            Win32Exception)
        {
            DiagnosticsLogService.Write("fps-permission-check", exception);
            return false;
        }
    }

    public static bool IsHelperAvailable => File.Exists(ResolveHelperPath());

    public static async Task<PresentMonPermissionSetupResult> ConfigureAsync()
    {
        if (IsCurrentUserInPerformanceLogUsers())
        {
            return PresentMonPermissionSetupResult.AlreadyConfigured;
        }

        var userSid = ResolveCurrentUserSid();
        if (userSid is null)
        {
            return PresentMonPermissionSetupResult.Failed;
        }

        var helperPath = ResolveHelperPath();
        if (!File.Exists(helperPath))
        {
            DiagnosticsLogService.Write(
                "fps-permission-setup",
                details: "The permission helper was not found in the AF Media installation.");
            return PresentMonPermissionSetupResult.HelperUnavailable;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = helperPath,
                WorkingDirectory = Path.GetDirectoryName(helperPath)!,
                UseShellExecute = true,
                Verb = "runas"
            };
            startInfo.ArgumentList.Add("--user-sid");
            startInfo.ArgumentList.Add(userSid);
            using var helper = Process.Start(startInfo);
            if (helper is null)
            {
                return PresentMonPermissionSetupResult.Failed;
            }

            await helper.WaitForExitAsync().ConfigureAwait(true);
            if (helper.ExitCode == 0)
            {
                return PresentMonPermissionSetupResult.Configured;
            }

            DiagnosticsLogService.Write(
                "fps-permission-setup",
                details: $"The permission helper exited with code {helper.ExitCode}.");
            return PresentMonPermissionSetupResult.Failed;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == UacCancelledErrorCode)
        {
            return PresentMonPermissionSetupResult.Cancelled;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or Win32Exception)
        {
            DiagnosticsLogService.Write("fps-permission-setup", exception);
            return PresentMonPermissionSetupResult.Failed;
        }
    }

    internal static string ResolveHelperPath(string? baseDirectory = null) =>
        CompanionExecutablePaths.Resolve(baseDirectory ?? AppContext.BaseDirectory, "Permission", HelperFileName);

    private static string? ResolveCurrentUserSid()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
            UnauthorizedAccessException or
            Win32Exception)
        {
            DiagnosticsLogService.Write("fps-permission-check", exception);
            return null;
        }
    }
}

public enum PresentMonPermissionSetupResult
{
    AlreadyConfigured,
    Configured,
    Cancelled,
    HelperUnavailable,
    Failed
}
