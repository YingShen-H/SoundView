using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace AFMedia.Services;

/// <summary>
/// Owns the optional hardware-temperature helper and exposes its latest cached sample.
/// The UI thread never waits for a sensor read; unsupported sensors remain unavailable.
/// </summary>
internal sealed class HardwareTemperatureService : IDisposable
{
    private const string HelperFileName = "AF Media.TemperatureHelper.exe";
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);
    private readonly object _gate = new();
    private Process? _helper;
    private DateTimeOffset _retryAfter;
    private long? _sampleTick;
    private int? _cpuTemperatureCelsius;
    private int? _gpuTemperatureCelsius;
    private string? _lastError;
    private bool _disposed;

    internal HardwareTemperatureSnapshot Sample(bool includeCpu, bool includeGpu)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return default;
            }

            if (!includeCpu && !includeGpu)
            {
                StopHelperLocked();
                return default;
            }

            EnsureHelperStartedLocked();
            if (_sampleTick is not { } tick || Environment.TickCount64 - tick > 4000) return default;
            return new HardwareTemperatureSnapshot(
                includeCpu ? _cpuTemperatureCelsius : null,
                includeGpu ? _gpuTemperatureCelsius : null);
        }
    }

    private void EnsureHelperStartedLocked()
    {
        if (_helper is { HasExited: false })
        {
            return;
        }

        if (_helper is not null)
        {
            _helper.Dispose();
            _helper = null;
        }

        if (DateTimeOffset.UtcNow < _retryAfter)
        {
            return;
        }

        var helperPath = ResolveHelperPath();
        if (!File.Exists(helperPath))
        {
            ReportErrorLocked("The hardware-temperature helper was not found in the AF Media installation.");
            _retryAfter = DateTimeOffset.UtcNow + RetryDelay;
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = helperPath,
                WorkingDirectory = Path.GetDirectoryName(helperPath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("--parent-pid");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

            var helper = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };
            helper.OutputDataReceived += HelperOnOutputDataReceived;
            helper.ErrorDataReceived += HelperOnErrorDataReceived;
            helper.Exited += HelperOnExited;
            if (!helper.Start())
            {
                helper.Dispose();
                _retryAfter = DateTimeOffset.UtcNow + RetryDelay;
                return;
            }

            _helper = helper;
            helper.BeginOutputReadLine();
            helper.BeginErrorReadLine();
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ReportErrorLocked(exception.Message);
            _retryAfter = DateTimeOffset.UtcNow + RetryDelay;
        }
    }

    private void HelperOnOutputDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data) ||
            !TryParseSnapshot(e.Data, out var snapshot))
        {
            return;
        }

        lock (_gate)
        {
            if (ReferenceEquals(_helper, sender))
            {
                _sampleTick = Environment.TickCount64;
                _cpuTemperatureCelsius = snapshot.CpuTemperatureCelsius;
                _gpuTemperatureCelsius = snapshot.GpuTemperatureCelsius;
            }
        }
    }

    private void HelperOnErrorDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(e.Data))
        {
            lock (_gate)
            {
                ReportErrorLocked(e.Data);
            }
        }
    }

    private void HelperOnExited(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (sender is not Process process || !ReferenceEquals(_helper, process))
            {
                return;
            }

            _helper = null;
            _sampleTick = null;
            process.Dispose();
            _retryAfter = DateTimeOffset.UtcNow + RetryDelay;
        }
    }

    internal static string ResolveHelperPath(string? baseDirectory = null) =>
        CompanionExecutablePaths.Resolve(baseDirectory ?? AppContext.BaseDirectory, "Temperature", HelperFileName);

    internal static bool TryParseSnapshot(
        string json,
        out HardwareTemperatureSnapshot snapshot)
    {
        snapshot = default;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            snapshot = new HardwareTemperatureSnapshot(
                ReadTemperature(root, "cpu"),
                ReadTemperature(root, "gpu"));
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static int? ReadTemperature(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.Number ||
            !property.TryGetInt32(out var value) ||
            value is < -20 or > 150)
        {
            return null;
        }

        return value;
    }

    private void StopHelperLocked()
    {
        var helper = _helper;
        _helper = null;
        _retryAfter = default;
        _sampleTick = null;
        _cpuTemperatureCelsius = null;
        _gpuTemperatureCelsius = null;
        if (helper is null)
        {
            return;
        }

        helper.OutputDataReceived -= HelperOnOutputDataReceived;
        helper.ErrorDataReceived -= HelperOnErrorDataReceived;
        helper.Exited -= HelperOnExited;
        try
        {
            if (!helper.HasExited)
            {
                helper.Kill(entireProcessTree: true);
                helper.WaitForExit(1_000);
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            DiagnosticsLogService.Write("temperature-helper-stop", exception);
        }
        finally
        {
            helper.Dispose();
        }
    }

    private void ReportErrorLocked(string error)
    {
        if (string.Equals(_lastError, error, StringComparison.Ordinal))
        {
            return;
        }

        _lastError = error;
        DiagnosticsLogService.Write("hardware-temperature", details: error);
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
            StopHelperLocked();
        }
    }
}

internal readonly record struct HardwareTemperatureSnapshot(
    int? CpuTemperatureCelsius,
    int? GpuTemperatureCelsius);
