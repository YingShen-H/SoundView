using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Threading;
using SoundView.Core.Configuration;
using Microsoft.UI.Dispatching;
using Windows.Graphics;

namespace SoundView.App;

internal sealed class AfMediaProcessHost : IDisposable
{
    private const string BoundsMapNamePrefix = "AutoFollow.MediaBar.Bounds.";
    private const int BoundsMapSize = 32;
    private const int BoundsSequenceOffset = 0;
    private const int BoundsLeftOffset = 8;
    private const int BoundsTopOffset = 12;
    private const int BoundsRightOffset = 16;
    private const int BoundsBottomOffset = 20;

    private readonly Action<RectInt32?> _openSoundView;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly int _parentProcessId = Environment.ProcessId;
    private readonly EventWaitHandle _openEvent;
    private readonly EventWaitHandle _exitEvent;
    private readonly EventWaitHandle _settingsEvent;
    private readonly RegisteredWaitHandle _openRegistration;
    private readonly DispatcherQueueTimer? _monitorTimer;
    private Process? _process;
    private bool _enabled;
    private bool _disposed;
    private bool _exitRequested;

    public AfMediaProcessHost(Action<RectInt32?> openSoundView)
    {
        _openSoundView = openSoundView;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _openEvent = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            $"AutoFollow.MediaBar.Open.{_parentProcessId}");
        _exitEvent = new EventWaitHandle(
            false,
            EventResetMode.ManualReset,
            $"AutoFollow.MediaBar.Exit.{_parentProcessId}");
        _settingsEvent = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            $"AutoFollow.MediaBar.Settings.{_parentProcessId}");
        _openRegistration = ThreadPool.RegisterWaitForSingleObject(
            _openEvent,
            (_, _) => DispatchOpenRequest(),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        if (_dispatcherQueue is not null)
        {
            _monitorTimer = _dispatcherQueue.CreateTimer();
            _monitorTimer.Interval = TimeSpan.FromSeconds(2);
            _monitorTimer.Tick += (_, _) => EnsureStarted();
        }
    }

    public bool IsRunning => _process is { HasExited: false };

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        _enabled = true;
        EnsureStarted();
        if (_monitorTimer is not null && !_monitorTimer.IsRunning)
        {
            _monitorTimer.Start();
        }
    }

    public void Stop()
    {
        _enabled = false;
        _monitorTimer?.Stop();
        RequestManagedExit();
    }

    public void OpenSettings()
    {
        if (!_enabled || _disposed)
        {
            return;
        }

        EnsureStarted();
        _settingsEvent.Set();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _enabled = false;
        _monitorTimer?.Stop();
        RequestManagedExit();
        _openRegistration.Unregister(null);
        _openEvent.Dispose();
        _settingsEvent.Dispose();
        _exitEvent.Dispose();
        _process?.Dispose();
        _process = null;
    }

    private void EnsureStarted()
    {
        if (!_enabled || _disposed || IsRunning)
        {
            return;
        }

        _process?.Dispose();
        _process = null;
        _exitEvent.Reset();
        _exitRequested = false;
        var executablePath = FindExecutable();
        if (executablePath is null)
        {
            Services.DiagnosticsLogService.Write("af-media-executable-missing");
            return;
        }

        var startInfo = BuildStartInfo(
            executablePath,
            Services.DiagnosticsLogService.LogDirectory,
            _parentProcessId,
            SharedConfigurationPaths.RootDirectory);
        var localDotnet = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SoundView",
            "dotnet");
        if (!Directory.Exists(localDotnet))
        {
            // Compatibility with an existing developer SDK installation.
            localDotnet = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoFollow", "dotnet");
        }
        if (Directory.Exists(localDotnet))
        {
            startInfo.Environment["DOTNET_ROOT"] = localDotnet;
            startInfo.Environment["DOTNET_ROOT_X64"] = localDotnet;
        }

        try
        {
            _process = Process.Start(startInfo);
            if (_process is not null)
            {
                _process.EnableRaisingEvents = true;
                _process.Exited += OnProcessExited;
                Services.DiagnosticsLogService.Write(
                    "af-media-started",
                    details: $"PID={_process.Id};Path={executablePath}");
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _process = null;
            Services.DiagnosticsLogService.Write("af-media-start-failed", exception, executablePath);
        }
    }

    internal static ProcessStartInfo BuildStartInfo(
        string executablePath,
        string logDirectory,
        int parentProcessId,
        string? dataDirectory = null)
    {
        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
        };
        startInfo.ArgumentList.Add("--soundview-managed");
        startInfo.ArgumentList.Add($"--soundview-parent-pid={parentProcessId}");
        startInfo.ArgumentList.Add($"--soundview-log-directory={Path.GetFullPath(logDirectory)}");
        startInfo.ArgumentList.Add(
            $"--soundview-data-directory={Path.GetFullPath(dataDirectory ?? SharedConfigurationPaths.RootDirectory)}");
        return startInfo;
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        if (sender is not Process process)
        {
            return;
        }

        try
        {
            Services.DiagnosticsLogService.Write(
                "af-media-exited",
                details: $"PID={process.Id};ExitCode={process.ExitCode};Expected={_exitRequested}");
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void RequestManagedExit()
    {
        var process = _process;
        _process = null;
        _exitRequested = true;
        _exitEvent.Set();

        if (process is null)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                if (!process.HasExited && !process.WaitForExit(2000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                process.Dispose();
            }
        });
    }

    private void DispatchOpenRequest()
    {
        var widgetBounds = TryGetSharedWidgetBounds() ?? TryEnumerateWidgetBounds();
        if (_dispatcherQueue is null || _dispatcherQueue.HasThreadAccess)
        {
            _openSoundView(widgetBounds);
            return;
        }

        _dispatcherQueue.TryEnqueue(() => _openSoundView(widgetBounds));
    }

    private RectInt32? TryGetSharedWidgetBounds()
    {
        try
        {
            // AF Media writes its current screen rectangle under the AUTO
            // FOLLOW parent PID immediately before signaling the open event.
            using var file = MemoryMappedFile.OpenExisting(
                GetSharedBoundsMapName(_parentProcessId),
                MemoryMappedFileRights.Read);
            using var view = file.CreateViewAccessor(
                0,
                BoundsMapSize,
                MemoryMappedFileAccess.Read);
            if (view.ReadInt64(BoundsSequenceOffset) <= 0)
            {
                return null;
            }

            return NormalizeSharedWidgetBounds(
                view.ReadInt32(BoundsLeftOffset),
                view.ReadInt32(BoundsTopOffset),
                view.ReadInt32(BoundsRightOffset),
                view.ReadInt32(BoundsBottomOffset));
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static string GetSharedBoundsMapName(int parentProcessId)
    {
        return $"{BoundsMapNamePrefix}{parentProcessId}";
    }

    internal static RectInt32? NormalizeSharedWidgetBounds(
        int left,
        int top,
        int right,
        int bottom)
    {
        if (right <= left || bottom <= top)
        {
            return null;
        }

        const int maximumDimension = 100_000;
        var width = right - left;
        var height = bottom - top;
        if (width > maximumDimension || height > maximumDimension)
        {
            return null;
        }

        return new RectInt32(left, top, width, height);
    }

    private RectInt32? TryEnumerateWidgetBounds()
    {
        try
        {
            if (_process is not { HasExited: false } process)
            {
                return null;
            }

            var candidates = new List<RectInt32>();
            var visited = new HashSet<IntPtr>();
            void CollectWindow(IntPtr window)
            {
                if (!visited.Add(window) ||
                    !NativeMethods.IsWindowVisible(window) ||
                    NativeMethods.GetWindowThreadProcessId(window, out var processId) == 0 ||
                    processId != (uint)process.Id ||
                    !NativeMethods.GetWindowRect(window, out var rect) ||
                    rect.Right <= rect.Left ||
                    rect.Bottom <= rect.Top)
                {
                    return;
                }

                candidates.Add(new RectInt32(
                    rect.Left,
                    rect.Top,
                    rect.Right - rect.Left,
                    rect.Bottom - rect.Top));
            }

            NativeMethods.EnumWindows((window, _) =>
            {
                CollectWindow(window);
                NativeMethods.EnumChildWindows(window, (child, _) =>
                {
                    CollectWindow(child);
                    return true;
                }, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);

            PointInt32? pointer = NativeMethods.GetCursorPos(out var point)
                ? new PointInt32(point.X, point.Y)
                : null;
            return SelectWidgetBounds(candidates, pointer);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    internal static RectInt32? SelectWidgetBounds(
        IEnumerable<RectInt32> candidates,
        PointInt32? pointer)
    {
        var visible = candidates
            .Where(bounds => bounds.Width > 0 && bounds.Height > 0)
            .ToArray();
        if (pointer is { } point)
        {
            var hit = visible
                .Where(bounds =>
                    point.X >= bounds.X && point.X < bounds.X + bounds.Width &&
                    point.Y >= bounds.Y && point.Y < bounds.Y + bounds.Height)
                .OrderBy(bounds => (long)bounds.Width * bounds.Height)
                .FirstOrDefault();
            if (hit.Width > 0 && hit.Height > 0)
            {
                return hit;
            }
        }

        return visible
            .OrderBy(bounds => bounds.Height)
            .ThenBy(bounds => bounds.Width)
            .Cast<RectInt32?>()
            .FirstOrDefault();
    }

    private static string? FindExecutable()
    {
        var sourceRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        return FindExecutable(AppContext.BaseDirectory, sourceRoot);
    }

    internal static string? FindExecutable(string applicationBaseDirectory, string sourceRoot)
    {
        var candidates = new[]
        {
            // The managed apphost shares the parent's basename so Task Manager
            // groups both processes; its assembly and UI remain AF Media.
            Path.Combine(applicationBaseDirectory, "AF Media", "SoundView.exe"),
            Path.Combine(applicationBaseDirectory, "AF Media", "AF Media.exe"),
            // Existing installations may still use the previous directory and apphost names.
            Path.Combine(applicationBaseDirectory, "MediaBar", "AudioRoute.App.exe"),
            Path.Combine(applicationBaseDirectory, "MediaBar", "AFMedia.exe"),
            Path.Combine(
                sourceRoot,
                "AF Media", "src", "AF Media", "bin", "Release",
                "net10.0-windows10.0.17763.0", "win-x64", "AF Media.exe"),
            Path.Combine(
                sourceRoot,
                "AF Media", "src", "AF Media", "bin", "Release",
                "net10.0-windows10.0.17763.0", "AF Media.exe"),
            Path.Combine(
                sourceRoot,
                "AF Media", "src", "AF Media", "bin", "Debug",
                "net10.0-windows10.0.17763.0", "AF Media.exe"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static class NativeMethods
    {
        internal delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool EnumChildWindows(
            IntPtr parentWindow,
            EnumWindowsProc callback,
            IntPtr parameter);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool IsWindowVisible(IntPtr windowHandle);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(
            IntPtr windowHandle,
            out uint processId);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool GetWindowRect(IntPtr windowHandle, out RECT rect);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool GetCursorPos(out POINT point);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct RECT
        {
            internal int Left;
            internal int Top;
            internal int Right;
            internal int Bottom;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct POINT
        {
            internal int X;
            internal int Y;
        }
    }
}
