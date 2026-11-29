using System.Diagnostics;
using System.Globalization;
using AFMedia.Interop;

namespace AFMedia.Services;

/// <summary>
/// Runs the official PresentMon console collector only while an FPS widget is enabled.
/// The collector targets the foreground graphics process and remains outside AF Media.
/// </summary>
internal sealed class PresentMonFpsService : IDisposable
{
    // Not const: the session-name test asserts this value, and a const would make
    // that assertion constant-foldable, which MSTEST0032 rejects as always true.
    internal static readonly string TraceSessionName = "AFMediaFps";
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);
    private static readonly HashSet<string> IgnoredProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SoundView",
        "AF Media",
        "AUTO FOLLOW",
        "AFMedia",
        "AudioRoute.App",
        "PresentMon",
        "dwm",
        "explorer",
        "SearchHost",
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "ApplicationFrameHost",
        "SystemSettings",
        "Taskmgr"
    };

    private readonly object _gate = new();
    private readonly PresentMonCsvFpsCalculator _calculator = new();
    private Process? _collector;
    private int _targetProcessId;
    private DateTimeOffset _retryAfter;
    private string? _lastError;
    private bool _legacySessionCleanupAttempted;
    private bool _disposed;

    public int? Sample(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            if (!enabled)
            {
                StopCollectorLocked();
                return null;
            }

            var foregroundProcessId = ResolveForegroundProcessId();
            if (foregroundProcessId is int processId && processId != _targetProcessId)
            {
                StartCollectorLocked(processId);
            }
            else if ((_collector is null || _collector.HasExited) &&
                     _targetProcessId != 0 &&
                     DateTimeOffset.UtcNow >= _retryAfter)
            {
                StartCollectorLocked(_targetProcessId);
            }

            return _calculator.TryGetFramesPerSecond(out var fps) ? fps : null;
        }
    }

    private void StartCollectorLocked(int processId)
    {
        StopCollectorLocked(clearTarget: false);
        _targetProcessId = processId;
        _calculator.Reset();

        if (DateTimeOffset.UtcNow < _retryAfter)
        {
            return;
        }

        var executablePath = ResolvePresentMonPath();
        if (executablePath is null)
        {
            ReportError("The frame-rate collection helper was not found in the AF Media installation.");
            _retryAfter = DateTimeOffset.UtcNow + RetryDelay;
            return;
        }

        if (!_legacySessionCleanupAttempted)
        {
            _legacySessionCleanupAttempted = true;
            EtwTraceSessionService.StopLegacyPresentMonSessions();
        }

        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!
        };
        AddArguments(startInfo, processId);

        try
        {
            var collector = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };
            collector.OutputDataReceived += CollectorOnOutputDataReceived;
            collector.ErrorDataReceived += CollectorOnErrorDataReceived;
            collector.Exited += CollectorOnExited;
            if (!collector.Start())
            {
                collector.Dispose();
                _retryAfter = DateTimeOffset.UtcNow + RetryDelay;
                return;
            }

            _collector = collector;
            collector.BeginOutputReadLine();
            collector.BeginErrorReadLine();
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ReportError(exception.Message);
            _retryAfter = DateTimeOffset.UtcNow + RetryDelay;
        }
    }

    internal static void AddArguments(ProcessStartInfo startInfo, int processId)
    {
        string[] arguments =
        [
            "--process_id", processId.ToString(CultureInfo.InvariantCulture),
            "--output_stdout",
            "--v2_metrics",
            "--qpc_time_ms",
            "--exclude_dropped",
            "--no_track_gpu",
            "--no_track_input",
            "--no_track_display",
            "--no_console_stats",
            "--terminate_on_proc_exit",
            "--stop_existing_session",
            "--session_name", TraceSessionName
        ];
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
    }

    private void CollectorOnOutputDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (e.Data is { Length: > 0 } line)
        {
            _calculator.ProcessLine(line);
        }
    }

    private void CollectorOnErrorDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data))
        {
            return;
        }

        lock (_gate)
        {
            if (e.Data.Contains("access denied", StringComparison.OrdinalIgnoreCase))
            {
                _retryAfter = DateTimeOffset.UtcNow + RetryDelay;
            }

            ReportError(e.Data);
        }
    }

    private void CollectorOnExited(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (sender is not Process process || !ReferenceEquals(_collector, process))
            {
                return;
            }

            _collector = null;
            process.Dispose();
            EtwTraceSessionService.StopSession(TraceSessionName);
            if (_retryAfter <= DateTimeOffset.UtcNow)
            {
                _retryAfter = DateTimeOffset.UtcNow + RetryDelay;
            }
        }
    }

    private int? ResolveForegroundProcessId()
    {
        var window = NativeMethods.GetForegroundWindow();
        if (window == nint.Zero ||
            NativeMethods.GetWindowThreadProcessId(window, out var processId) == 0 ||
            processId == 0 ||
            processId == Environment.ProcessId)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById(checked((int)processId));
            return process.HasExited || IsIgnoredProcessName(process.ProcessName)
                ? null
                : process.Id;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static bool IsIgnoredProcessName(string processName) => IgnoredProcessNames.Contains(processName);

    internal static string? ResolvePresentMonPath(string? baseDirectory = null)
    {
        var path = CompanionExecutablePaths.Resolve(
            baseDirectory ?? AppContext.BaseDirectory, "PresentMon", "PresentMon.exe");
        return File.Exists(path) ? path : null;
    }

    private void StopCollectorLocked(bool clearTarget = true)
    {
        var collector = _collector;
        _collector = null;
        if (clearTarget)
        {
            _targetProcessId = 0;
            _retryAfter = default;
            _calculator.Reset();
        }

        if (collector is null)
        {
            return;
        }

        collector.OutputDataReceived -= CollectorOnOutputDataReceived;
        collector.ErrorDataReceived -= CollectorOnErrorDataReceived;
        collector.Exited -= CollectorOnExited;
        try
        {
            if (!collector.HasExited)
            {
                collector.Kill(entireProcessTree: true);
                collector.WaitForExit(1000);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            DiagnosticsLogService.Write("presentmon-stop", exception);
        }
        finally
        {
            collector.Dispose();
            EtwTraceSessionService.StopSession(TraceSessionName);
        }
    }

    private void ReportError(string error)
    {
        if (string.Equals(_lastError, error, StringComparison.Ordinal))
        {
            return;
        }

        _lastError = error;
        DiagnosticsLogService.Write("presentmon-fps", details: error);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopCollectorLocked();
        }
    }
}

internal sealed class PresentMonCsvFpsCalculator
{
    private const double WindowMilliseconds = 1000;
    private const long StaleMilliseconds = 2500;
    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<double>> _frameStartsBySwapChain = new(StringComparer.OrdinalIgnoreCase);
    private int _swapChainIndex = -1;
    private int _cpuStartIndex = -1;
    private long _lastFrameTick;

    internal void ProcessLine(string line)
    {
        var fields = ParseCsv(line);
        lock (_gate)
        {
            if (_cpuStartIndex < 0)
            {
                _swapChainIndex = FindColumn(fields, "SwapChainAddress");
                _cpuStartIndex = FindColumn(fields, "CPUStartQPCTime");
                return;
            }

            if (_swapChainIndex < 0 ||
                fields.Count <= Math.Max(_swapChainIndex, _cpuStartIndex) ||
                !double.TryParse(fields[_cpuStartIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out var frameStart))
            {
                return;
            }

            var swapChain = fields[_swapChainIndex];
            if (!_frameStartsBySwapChain.TryGetValue(swapChain, out var frames))
            {
                frames = new Queue<double>();
                _frameStartsBySwapChain[swapChain] = frames;
            }

            if (frames.Count > 0 && frameStart < frames.Peek())
            {
                frames.Clear();
            }

            frames.Enqueue(frameStart);
            while (frames.Count > 0 && frameStart - frames.Peek() > WindowMilliseconds)
            {
                frames.Dequeue();
            }

            _lastFrameTick = Environment.TickCount64;
        }
    }

    internal bool TryGetFramesPerSecond(out int framesPerSecond)
    {
        lock (_gate)
        {
            framesPerSecond = 0;
            if (_lastFrameTick == 0 || Environment.TickCount64 - _lastFrameTick > StaleMilliseconds)
            {
                return false;
            }

            var frames = _frameStartsBySwapChain.Values
                .Where(queue => queue.Count >= 2)
                .OrderByDescending(queue => queue.Count)
                .FirstOrDefault();
            if (frames is null)
            {
                return false;
            }

            var elapsed = frames.Last() - frames.Peek();
            if (elapsed < 200)
            {
                return false;
            }

            framesPerSecond = (int)Math.Clamp(
                Math.Round((frames.Count - 1) * 1000d / elapsed),
                1,
                1000);
            return true;
        }
    }

    internal void Reset()
    {
        lock (_gate)
        {
            _frameStartsBySwapChain.Clear();
            _swapChainIndex = -1;
            _cpuStartIndex = -1;
            _lastFrameTick = 0;
        }
    }

    private static int FindColumn(IReadOnlyList<string> fields, string name)
    {
        for (var index = 0; index < fields.Count; index++)
        {
            if (string.Equals(fields[index], name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private static IReadOnlyList<string> ParseCsv(string line)
    {
        var fields = new List<string>();
        var field = new System.Text.StringBuilder();
        var quoted = false;
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (character == '"')
            {
                if (quoted && index + 1 < line.Length && line[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (character == ',' && !quoted)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(character);
            }
        }

        fields.Add(field.ToString());
        return fields;
    }
}
