using System.Globalization;
using System.Text;
using SoundView.Core.Configuration;

namespace AFMedia.Services;

/// <summary>
/// AF Media 的有界诊断日志。默认写入当前程序目录，托管启动时可由 SoundView 指定目录。
/// </summary>
public static class DiagnosticsLogService
{
    private const string LogFileName = "af-media.log";
    private const long MaxLogBytes = 1_048_576;
    private const int MaxArchives = 2;
    private const int MaxFieldLength = 2_048;
    private const int MaxExceptionLength = 8_192;
    private static readonly object SyncRoot = new();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static string _logDirectory = GetDefaultLogDirectory();

    public static string EnsureLogFile()
    {
        var path = GetLogFilePath();
        lock (SyncRoot)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path))
            {
                File.WriteAllText(path, string.Empty, Utf8NoBom);
            }
        }

        return path;
    }

    public static void Configure(string? directory)
    {
        lock (SyncRoot)
        {
            try
            {
                _logDirectory = string.IsNullOrWhiteSpace(directory)
                    ? GetDefaultLogDirectory()
                    : Path.GetFullPath(directory.Trim());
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
                var path = GetLogFilePath();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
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

    private static string GetDefaultLogDirectory()
    {
        try
        {
            return DeploymentPaths.Resolve().LogDirectory;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Keep error logging available when the installation marker itself is invalid.
            return Path.Combine(AppContext.BaseDirectory, "logs");
        }
    }

    private static string GetLogFilePath()
    {
        return Path.Combine(_logDirectory, LogFileName);
    }

    private static void RotateIfNeeded(string path, int nextEntryBytes)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            return;
        }

        if (new FileInfo(path).Length + nextEntryBytes <= MaxLogBytes)
        {
            return;
        }

        for (var index = MaxArchives; index >= 1; index--)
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

    private static string FormatEntry(string category, Exception? exception, string? details)
    {
        var builder = new StringBuilder();
        builder.Append('[')
            .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append("] Process=AF Media Level=")
            .Append(exception is null ? "INFO" : "ERROR")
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
