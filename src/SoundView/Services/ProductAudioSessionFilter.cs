using SoundView.Platform.Audio;

namespace SoundView.App.Services;

/// <summary>
/// Prevents SoundView's own UI and AF Media loopback-capture sessions from
/// appearing as routable applications in the product's volume panel.
/// </summary>
internal static class ProductAudioSessionFilter
{
    private static readonly HashSet<string> OwnedExecutablePaths = CreateOwnedExecutablePaths(
        AppContext.BaseDirectory,
        Environment.ProcessPath);

    internal static IReadOnlyList<AudioSessionInfo> RemoveOwnedSessions(
        IReadOnlyList<AudioSessionInfo> sessions)
    {
        if (sessions.Count == 0)
        {
            return sessions;
        }

        return sessions
            .Where(session => NormalizePath(session.App.ExecutablePath) is not { } path ||
                !OwnedExecutablePaths.Contains(path))
            .ToArray();
    }

    internal static bool IsOwnedExecutablePath(
        string? candidatePath,
        string applicationBaseDirectory,
        string? currentProcessPath)
    {
        var candidate = NormalizePath(candidatePath);
        if (candidate is null)
        {
            return false;
        }

        return CreateOwnedExecutablePaths(applicationBaseDirectory, currentProcessPath)
            .Contains(candidate);
    }

    private static HashSet<string> CreateOwnedExecutablePaths(
        string applicationBaseDirectory,
        string? currentProcessPath)
    {
        var ownedPaths = new[]
        {
            currentProcessPath,
            Path.Combine(applicationBaseDirectory, "AF Media", "SoundView.exe"),
            Path.Combine(applicationBaseDirectory, "AF Media", "AF Media.exe"),
            Path.Combine(applicationBaseDirectory, "MediaBar", "AudioRoute.App.exe"),
            Path.Combine(applicationBaseDirectory, "MediaBar", "AFMedia.exe"),
        };
        return ownedPaths
            .Select(NormalizePath)
            .Where(path => path is not null)
            .Select(path => path!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
