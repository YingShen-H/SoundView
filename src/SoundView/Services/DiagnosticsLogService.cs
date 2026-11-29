using System.Globalization;
using System.Text;
using SoundView.Core.Configuration;

namespace SoundView.App.Services;

/// <summary>
/// SoundView 的有界诊断日志。日志失败不能影响主程序运行。
/// </summary>
public static class DiagnosticsLogService
{
    private const string LogFileName = "soundview.log";
    private const string LegacyLogFileName = "auto-follow.log";
    private const string ExportDirectoryName = "exports";
    private const string ExportFileName = "soundview-diagnostics.log";
    private const long DefaultMaxLogBytes = 1_048_576;
    private const int DefaultMaxArchives = 2;
    private const int MaxFieldLength = 2_048;
    private const int MaxExceptionLength = 8_192;
    private static readonly object SyncRoot = new();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static string _logDirectory = GetDefaultLogDirectory();
    private static long _maxLogBytes = DefaultMaxLogBytes;
    private static int _maxArchives = DefaultMaxArchives;

    public static string LogDirectory
    {
        get
        {
            lock (SyncRoot)
            {
                return _logDirectory;
            }
        }
    }

    public static string AfMediaLogFilePath => Path.Combine(LogDirectory, "af-media.log");

    public static string LogFilePath
    {
        get
        {
            lock (SyncRoot)
            {
                return Path.Combine(_logDirectory, LogFileName);
            }
        }
    }

    public static void Configure(string? directory)
    {
        lock (SyncRoot)
        {
            try
            {
                _logDirectory = NormalizeDirectory(directory);
            }
            catch
            {
                _logDirectory = GetDefaultLogDirectory();
            }
        }
    }

    public static void Write(string category, Exception? exception = null, string? details = null)
    {
        try
        {
            lock (SyncRoot)
            {
                Directory.CreateDirectory(_logDirectory);
                var path = Path.Combine(_logDirectory, LogFileName);
                var entry = FormatEntry(category, exception, details);
                RotateIfNeeded(path, Encoding.UTF8.GetByteCount(entry));
                File.AppendAllText(path, entry, Utf8NoBom);
            }
        }
        catch
        {
            // 诊断日志不能成为新的崩溃源。
        }
    }

    public static string ExportCombinedSnapshot(string afMediaLogPath)
    {
        try
        {
            lock (SyncRoot)
            {
                Directory.CreateDirectory(_logDirectory);
                var exportDirectory = Path.Combine(_logDirectory, ExportDirectoryName);
                Directory.CreateDirectory(exportDirectory);
                var exportPath = Path.Combine(exportDirectory, ExportFileName);
                RemovePreviousExports(exportDirectory, exportPath);
                var builder = new StringBuilder();
                builder.AppendLine("SoundView diagnostics export");
                builder.Append("Created: ")
                    .AppendLine(DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
                builder.AppendLine();
                AppendLogSet(
                    builder,
                    "SoundView",
                    Path.Combine(_logDirectory, LegacyLogFileName),
                    Path.Combine(_logDirectory, LogFileName));
                AppendLogSet(builder, "AF Media", afMediaLogPath);
                File.WriteAllText(exportPath, builder.ToString(), Utf8NoBom);
                Write("diagnostics-export-created", details: $"Path={exportPath}");
                return exportPath;
            }
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static void ConfigureForTests(string directory, long maxLogBytes, int maxArchives)
    {
        lock (SyncRoot)
        {
            _logDirectory = NormalizeDirectory(directory);
            _maxLogBytes = Math.Max(1, maxLogBytes);
            _maxArchives = Math.Max(0, maxArchives);
        }
    }

    internal static void ResetForTests()
    {
        lock (SyncRoot)
        {
            _logDirectory = GetDefaultLogDirectory();
            _maxLogBytes = DefaultMaxLogBytes;
            _maxArchives = DefaultMaxArchives;
        }
    }

    private static string GetDefaultLogDirectory()
    {
        return Path.Combine(DeploymentPaths.GetProductDirectory(AppContext.BaseDirectory), "logs");
    }

    private static string NormalizeDirectory(string? directory)
    {
        return string.IsNullOrWhiteSpace(directory)
            ? GetDefaultLogDirectory()
            : Path.GetFullPath(directory.Trim());
    }

    private static void RotateIfNeeded(string path, int nextEntryBytes)
    {
        if (!File.Exists(path))
        {
            return;
        }

        var currentLength = new FileInfo(path).Length;
        if (currentLength == 0 || currentLength + nextEntryBytes <= _maxLogBytes)
        {
            return;
        }

        for (var index = _maxArchives; index >= 1; index--)
        {
            var source = index == 1 ? path : $"{path}.{index - 1}";
            var destination = $"{path}.{index}";
            if (File.Exists(destination))
            {
                File.Delete(destination);
            }

            if (File.Exists(source))
            {
                File.Move(source, destination);
            }
        }
    }

    private static void AppendLogSet(StringBuilder builder, string title, params string[] currentPaths)
    {
        builder.Append("===== ").Append(title).AppendLine(" =====");
        foreach (var path in currentPaths.SelectMany(EnumerateLogSet))
        {
            builder.Append("--- ").Append(Path.GetFileName(path)).AppendLine(" ---");
            try
            {
                builder.AppendLine(File.ReadAllText(path));
            }
            catch (IOException exception)
            {
                builder.Append("[读取失败] ").AppendLine(exception.Message);
            }
        }

        builder.AppendLine();
    }

    private static IEnumerable<string> EnumerateLogSet(string currentPath)
    {
        for (var index = _maxArchives; index >= 1; index--)
        {
            var archive = $"{currentPath}.{index}";
            if (File.Exists(archive))
            {
                yield return archive;
            }
        }

        if (File.Exists(currentPath))
        {
            yield return currentPath;
        }
    }

    private static void RemovePreviousExports(string directory, string currentPath)
    {
        foreach (var file in new DirectoryInfo(directory).GetFiles("*.log"))
        {
            if (!string.Equals(file.FullName, currentPath, StringComparison.OrdinalIgnoreCase))
            {
                file.Delete();
            }
        }
    }

    private static string FormatEntry(string category, Exception? exception, string? details)
    {
        var builder = new StringBuilder();
        var level = exception is null ? "INFO" : "ERROR";
        builder.Append('[')
            .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append("] Process=SoundView Level=")
            .Append(level)
            .Append(" PID=")
            .Append(Environment.ProcessId)
            .Append(" TID=")
            .Append(Environment.CurrentManagedThreadId)
            .Append(" Event=")
            .AppendLine(Sanitize(category));

        if (!string.IsNullOrWhiteSpace(details))
        {
            builder.Append("Details: ").AppendLine(Sanitize(details));
        }

        if (exception is not null)
        {
            builder.AppendLine("Exception:");
            AppendIndented(builder, exception.ToString(), MaxExceptionLength);
        }

        builder.AppendLine();
        return builder.ToString();
    }

    private static void AppendIndented(StringBuilder builder, string value, int maxLength)
    {
        var text = value.Length <= maxLength
            ? value
            : value[..maxLength] + Environment.NewLine + "[exception text truncated]";
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            builder.Append("  ").AppendLine(line);
        }
    }

    private static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sanitized = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        return sanitized.Length <= MaxFieldLength ? sanitized : sanitized[..MaxFieldLength];
    }
}
