using System.Text;

namespace SoundView.Core.Configuration;

public sealed record DeploymentPathSettings(string RootDirectory, string LogDirectory, bool IsInstalled)
{
    public string? InstanceId { get; init; }
    public string SoundViewDataDirectory => Path.Combine(RootDirectory, "SoundView");
    public string AfMediaDataDirectory => Path.Combine(RootDirectory, "AF Media");

}

/// <summary>
/// Resolves the shared data directory without creating or migrating files.
/// This source is also compiled into AF Media so both processes follow the same rules.
/// </summary>
public static class DeploymentPaths
{
    public const string InstallationMarkerFileName = "SoundView-install.ini";

    public static DeploymentPathSettings Resolve() => Resolve(AppContext.BaseDirectory);

    public static DeploymentPathSettings Resolve(string baseDirectory)
    {
        var programDirectory = NormalizeDirectory(baseDirectory);
        var markerPath = FindInstallationMarker(programDirectory);
        if (markerPath is not null) return ReadInstalledSettings(markerPath);

        var dataDirectory = Path.Combine(GetProductDirectory(programDirectory), "data");
        return new(dataDirectory, Path.Combine(dataDirectory, "logs"), IsInstalled: false);
    }

    /// <summary>Returns the public entry directory for a consolidated publish, or the original directory.</summary>
    public static string GetProductDirectory(string baseDirectory)
    {
        var directory = NormalizeDirectory(baseDirectory);
        var applicationDirectory = directory;
        if (IsMediaDirectory(directory))
        {
            applicationDirectory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory))!;
        }

        if (string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(applicationDirectory)),
            "app", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(applicationDirectory)) is { } productDirectory
            && IsConsolidatedDeployment(productDirectory))
        {
            return productDirectory;
        }

        return directory;
    }

    private static bool IsConsolidatedDeployment(string directory) =>
        File.Exists(Path.Combine(directory, "SoundView.exe"))
        && File.Exists(Path.Combine(directory, "app", "SoundView.dll"));

    private static bool IsMediaDirectory(string directory) =>
        string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)),
            "AF Media", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new ArgumentException("A fully qualified directory path is required.", nameof(directory));
        }

        return Path.GetFullPath(directory);
    }

    private static string? FindInstallationMarker(string programDirectory)
    {
        if (FindInstallationMarkerInDirectory(programDirectory) is { } markerPath)
        {
            return markerPath;
        }

        var trimmedDirectory = Path.TrimEndingDirectorySeparator(programDirectory);
        if (IsMediaDirectory(trimmedDirectory)
            && Path.GetDirectoryName(trimmedDirectory) is { } parentDirectory
            && FindInstallationMarkerInDirectory(parentDirectory) is { } parentMarkerPath)
        {
            return parentMarkerPath;
        }

        var productDirectory = GetProductDirectory(programDirectory);
        return string.Equals(productDirectory, programDirectory, StringComparison.OrdinalIgnoreCase)
            ? null
            : FindInstallationMarkerInDirectory(productDirectory);
    }

    private static string? FindInstallationMarkerInDirectory(string directory)
    {
        var markerPath = Path.Combine(directory, InstallationMarkerFileName);
        if (MarkerExists(markerPath))
        {
            return markerPath;
        }

        return null;
    }

    private static bool MarkerExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static DeploymentPathSettings ReadInstalledSettings(string markerPath)
    {
        try
        {
            string? schemaVersion = null;
            string? dataDirectory = null;
            string? instanceId = null;
            var inInstallationSection = false;
            foreach (var rawLine in File.ReadLines(markerPath, new UTF8Encoding(false, throwOnInvalidBytes: true)))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inInstallationSection = string.Equals(
                        line[1..^1].Trim(), "Installation", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inInstallationSection)
                {
                    continue;
                }

                var separatorIndex = line.IndexOf('=');
                if (separatorIndex < 1)
                {
                    throw InvalidMarker(markerPath, "Expected a key=value entry in [Installation].");
                }

                var key = line[..separatorIndex].Trim();
                var value = line[(separatorIndex + 1)..].Trim();
                if (string.Equals(key, "SchemaVersion", StringComparison.OrdinalIgnoreCase))
                {
                    if (schemaVersion is not null)
                    {
                        throw InvalidMarker(markerPath, "SchemaVersion is specified more than once.");
                    }

                    schemaVersion = value;
                }
                else if (string.Equals(key, "DataDirectory", StringComparison.OrdinalIgnoreCase))
                {
                    if (dataDirectory is not null)
                    {
                        throw InvalidMarker(markerPath, "DataDirectory is specified more than once.");
                    }

                    dataDirectory = value;
                }
                else if (string.Equals(key, "InstanceId", StringComparison.OrdinalIgnoreCase))
                {
                    if (instanceId is not null)
                    {
                        throw InvalidMarker(markerPath, "InstanceId is specified more than once.");
                    }

                    instanceId = value;
                }
            }

            if (schemaVersion == "2")
            {
                if (!Guid.TryParseExact(instanceId, "D", out var installationId) || installationId == Guid.Empty)
                {
                    throw InvalidMarker(markerPath, "InstanceId must be a nonempty GUID in D format.");
                }

                if (!string.Equals(dataDirectory, "data", StringComparison.OrdinalIgnoreCase))
                {
                    throw InvalidMarker(markerPath, "Schema 2 DataDirectory must be data relative to the installation.");
                }

                var localDataDirectory = Path.Combine(Path.GetDirectoryName(markerPath)!, "data");
                return new(localDataDirectory, Path.Combine(localDataDirectory, "logs"), IsInstalled: true)
                {
                    InstanceId = installationId.ToString("D").ToUpperInvariant()
                };
            }

            throw InvalidMarker(markerPath, "SchemaVersion must be 2.");
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or DecoderFallbackException)
        {
            throw InvalidMarker(markerPath, "The installation data directory could not be read.", exception);
        }
    }

    private static InvalidDataException InvalidMarker(string markerPath, string reason, Exception? innerException = null) =>
        new($"Invalid installation marker '{markerPath}': {reason}", innerException);

}
