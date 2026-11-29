using System.Text;
using System.Text.Json;

namespace SoundView.Core.Configuration;

public sealed record DeploymentPathSettings(string RootDirectory, string LogDirectory, bool IsInstalled)
{
    public string? InstanceId { get; init; }
    public bool AllowLegacyMigration { get; init; } = true;
    internal bool UsesSoundViewInstallationMarker { get; init; }

    public string SoundViewDataDirectory => GetProductDataDirectory("SoundView", "AudioRoute");
    public string AfMediaDataDirectory => GetProductDataDirectory("AF Media", "AFMediaBar");

    private string GetProductDataDirectory(string currentName, string legacyName)
    {
        var legacyDirectory = Path.Combine(RootDirectory, legacyName);
        if (InstanceId is null)
        {
            return legacyDirectory;
        }

        var currentDirectory = Path.Combine(RootDirectory, currentName);
        var preferredDirectory = UsesSoundViewInstallationMarker ? currentDirectory : legacyDirectory;
        var alternateDirectory = UsesSoundViewInstallationMarker ? legacyDirectory : currentDirectory;
        return Directory.Exists(preferredDirectory) || !Directory.Exists(alternateDirectory)
            ? preferredDirectory
            : alternateDirectory;
    }
}

/// <summary>
/// Resolves the shared data directory without creating or migrating files.
/// This source is also compiled into AF Media so both processes follow the same rules.
/// </summary>
public static class DeploymentPaths
{
    public const string LegacyRootDirectory = @"F:\音频自动切换\AUTO-FOLLOW-data";
    public const string InstallationMarkerFileName = "SoundView-install.ini";
    private const string LegacyInstallationMarkerFileName = "autofollow-install.ini";

    public static DeploymentPathSettings Resolve() => Resolve(
        AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        LegacyRootDirectory);

    public static DeploymentPathSettings Resolve(
        string baseDirectory,
        string localApplicationDataDirectory,
        string legacyRootDirectory)
    {
        var programDirectory = NormalizeDirectory(baseDirectory);
        var markerPath = FindInstallationMarker(programDirectory);
        if (markerPath is not null)
        {
            return ReadInstalledSettings(markerPath);
        }

        var legacyDirectory = NormalizeDirectory(legacyRootDirectory);
        var dataDirectory = HasLegacyConfiguration(legacyDirectory)
            ? legacyDirectory
            : Path.Combine(NormalizeDirectory(localApplicationDataDirectory), "AUTO FOLLOW");
        return new(dataDirectory, Path.Combine(GetProductDirectory(programDirectory), "logs"), IsInstalled: false);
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
        (File.Exists(Path.Combine(directory, "SoundView.exe"))
            && File.Exists(Path.Combine(directory, "app", "SoundView.dll")))
        || (File.Exists(Path.Combine(directory, "AUTO FOLLOW.exe"))
            && File.Exists(Path.Combine(directory, "app", "AUTO FOLLOW.dll")))
        || (File.Exists(Path.Combine(directory, "AudioRoute.App.exe"))
            && File.Exists(Path.Combine(directory, "app", "AudioRoute.App.dll")));

    private static bool IsMediaDirectory(string directory)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
        return string.Equals(name, "AF Media", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "MediaBar", StringComparison.OrdinalIgnoreCase);
    }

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

        var legacyMarkerPath = Path.Combine(directory, LegacyInstallationMarkerFileName);
        return MarkerExists(legacyMarkerPath) ? legacyMarkerPath : null;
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
            string? migrateLegacySettings = null;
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
                else if (string.Equals(key, "MigrateLegacySettings", StringComparison.OrdinalIgnoreCase))
                {
                    if (migrateLegacySettings is not null)
                    {
                        throw InvalidMarker(markerPath, "MigrateLegacySettings is specified more than once.");
                    }

                    migrateLegacySettings = value;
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

                if (migrateLegacySettings is not null and not "0" and not "1")
                {
                    throw InvalidMarker(markerPath, "MigrateLegacySettings must be 0 or 1.");
                }

                var localDataDirectory = Path.Combine(Path.GetDirectoryName(markerPath)!, "data");
                return new(localDataDirectory, Path.Combine(localDataDirectory, "logs"), IsInstalled: true)
                {
                    InstanceId = installationId.ToString("D").ToUpperInvariant(),
                    AllowLegacyMigration = migrateLegacySettings == "1",
                    UsesSoundViewInstallationMarker = string.Equals(Path.GetFileName(markerPath),
                        InstallationMarkerFileName, StringComparison.OrdinalIgnoreCase)
                };
            }

            if (schemaVersion != "1")
            {
                throw InvalidMarker(markerPath, "SchemaVersion must be 1 or 2.");
            }

            if (string.IsNullOrWhiteSpace(dataDirectory)
                || !Path.IsPathFullyQualified(dataDirectory)
                || dataDirectory.IndexOfAny(Path.GetInvalidPathChars()) >= 0
                || dataDirectory.IndexOfAny(['*', '?']) >= 0
                || dataDirectory.IndexOf(':', 2) >= 0)
            {
                throw InvalidMarker(markerPath, "DataDirectory must be a valid absolute directory path.");
            }

            var installedDataDirectory = Path.GetFullPath(dataDirectory);
            return new(installedDataDirectory, Path.Combine(installedDataDirectory, "logs"), IsInstalled: true);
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

    private static bool HasLegacyConfiguration(string directory)
    {
        if (IsConfigurationFile(Path.Combine(directory, "AudioRoute", "settings.json")))
        {
            return true;
        }

        var profilesDirectory = Path.Combine(directory, "AFMediaBar", "profiles");
        return Directory.Exists(profilesDirectory)
            && Directory.EnumerateFiles(profilesDirectory, "*.json").Any(IsConfigurationFile);
    }

    private static bool IsConfigurationFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            return document.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
