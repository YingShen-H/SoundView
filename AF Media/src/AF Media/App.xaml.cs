using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Adapters;
using AFMedia.Abstractions;
using AFMedia.Composition;
using AFMedia.Models;
using AFMedia.Services;
using AFMedia.Services.Lyrics;
using AFMedia.Services.Players;
using AFMedia.Services.Win32Api;
using AFMedia.Settings;
// System.Windows.Localization（枚举）与本地化帮助类同名，用别名消歧。
using Loc = AFMedia.Services.Localization;
using Microsoft.Extensions.DependencyInjection;

namespace AFMedia;

public partial class App : Application
{
    private const string SoundViewManagedArgument = "--soundview-managed";
    private const string SoundViewLogDirectoryArgument = "--soundview-log-directory=";
    private const string SoundViewDataDirectoryArgument = "--soundview-data-directory=";
    private const string ManagedBoundsMapPrefix = "AutoFollow.MediaBar.Bounds.";
    private const int ManagedBoundsMapSize = 32;
    private const int ManagedBoundsSequenceOffset = 0;
    private const int ManagedBoundsLeftOffset = 8;
    private const int ManagedBoundsTopOffset = 12;
    private const int ManagedBoundsRightOffset = 16;
    private const int ManagedBoundsBottomOffset = 20;
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _managedExitEvent;
    private RegisteredWaitHandle? _managedExitRegistration;
    private EventWaitHandle? _managedSettingsEvent;
    private RegisteredWaitHandle? _managedSettingsRegistration;
    private MemoryMappedFile? _managedBoundsFile;
    private long _managedBoundsSequence;
    private DispatcherTimer? _managedParentTimer;
    private ApplicationServiceHost? _serviceHost;
    private ApplicationExceptionCoordinator? _exceptionCoordinator;
#if DEBUG
    // 实时歌词调试状态：仅在歌词行变化时输出，避免 233ms 轮询刷屏。
    // Debug lyric state: prints only when the active line changes, to avoid spam from the 233ms poll.
    private string? _debugLyricsLrc;
    private IReadOnlyList<LrcLine> _debugLyricsLines = [];
    private int _debugLyricsLastIndex = -1;
#endif

    internal SystemThemeService? ThemeService => _serviceHost?.ThemeService;
    internal SettingsCoordinator SettingsCoordinator { get; private set; } = null!;
    internal bool IsSoundViewManaged { get; private set; }
    internal int? SoundViewParentProcessId { get; private set; }
    private bool _shutdownRequested;

    protected override void OnStartup(StartupEventArgs e)
    {
        IsSoundViewManaged = e.Args.Any(argument =>
            string.Equals(argument, SoundViewManagedArgument, StringComparison.OrdinalIgnoreCase)
            || string.Equals(argument, "--auto-follow-managed", StringComparison.OrdinalIgnoreCase));
        SoundViewParentProcessId = ParseParentProcessId(e.Args);
        try
        {
            ConfigurationDataPathService.Configure(ParseDataDirectory(e.Args));
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            DiagnosticsLogService.Write("configuration-path-invalid", exception);
            MessageBox.Show(
                $"无法读取 AF Media 的数据目录。请检查 SoundView 安装目录中的安装配置。\n\n{exception.Message}",
                "AF Media",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(2);
            return;
        }

        DiagnosticsLogService.Configure(ParseLogDirectory(e.Args));
        DiagnosticsLogService.Write(
            "startup",
            details: $"Managed={IsSoundViewManaged};ParentPID={SoundViewParentProcessId?.ToString() ?? "none"};Data={ConfigurationDataPathService.RootDirectory}");
        _exceptionCoordinator = new ApplicationExceptionCoordinator(
            Dispatcher,
            () => _shutdownRequested,
            reason => (MainWindow as MainWindow)?.RequestEnvironmentRecovery(reason));
        _exceptionCoordinator.Register();
        var mutexName = IsSoundViewManaged
            ? "AFMedia.AutoFollow.SingleInstance"
            : "AFMedia.SingleInstance";
        _singleInstanceMutex = new Mutex(true, mutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            _shutdownRequested = true;
            Shutdown();
            return;
        }

        base.OnStartup(e);
        try
        {
            // AF Media 的自启动开关已随产品合并进 SoundView 移除；
            // 这里清理旧版本可能残留的 Run 注册表值，避免开机时拉起孤儿媒体条。
            // The standalone auto-start toggle was removed when AF Media merged into
            // SoundView; clean any leftover Run values so no orphan media bar
            // launches at boot.
            if (ConfigurationDataPathService.AllowLegacyMigration)
                RemoveLegacyStartupRegistrations();
        }
        catch (Exception exception)
        {
            // A locked Run key must not prevent the application from starting.
            DiagnosticsLogService.Write("startup-registration-migration", exception);
        }

        _serviceHost = new ApplicationServiceHost(
            this,
            () => _shutdownRequested,
            window =>
            {
#if DEBUG
                window.MediaSessionService.SnapshotChanged += DebugOutputLyrics;
#endif
            },
            window =>
            {
#if DEBUG
                window.MediaSessionService.SnapshotChanged -= DebugOutputLyrics;
#endif
            });
        SettingsCoordinator = _serviceHost.SettingsCoordinator;
        _serviceHost.ResourceCoordinator.Initialize();
        _serviceHost.MainWindowCoordinator.Show();
        InitializeManagedLifetime();
    }

    private static string? ParseDataDirectory(string[] args) =>
        ReadManagedOption(args, SoundViewDataDirectoryArgument);

    internal void RequestShutdown()
    {
        if (_shutdownRequested)
        {
            return;
        }

        _shutdownRequested = true;
        _serviceHost?.MainWindowCoordinator.InvalidateRecovery();
        _serviceHost?.CancelShutdown();
        Shutdown();
    }

    internal void RecreateMainWindow()
    {
        _serviceHost?.MainWindowCoordinator.Recreate();
    }

    internal void ShowSettingsWindow()
    {
        if (_shutdownRequested || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        _serviceHost?.SettingsWindowCoordinator.Show();
    }

    internal void RequestMediaReconnect()
    {
        if (MainWindow is MainWindow window)
        {
            window.RequestMediaReconnect();
        }
    }

    internal void RequestSoundViewOpen()
    {
        if (SoundViewParentProcessId is not { } parentProcessId)
        {
            return;
        }

        PublishManagedOpenBounds(parentProcessId);
        try
        {
            // 唤起由本进程的点击触发，最后一次输入事件在 AF Media；不显式授予前台权限，
            // SoundView 的 SetForegroundWindow 会被系统拒绝，路由页无法激活，
            // 随后会在前台等待超时后被失焦逻辑收起。
            // The invocation originates from a click in this process, so only AF Media can
            // grant foreground rights; without this, SoundView's SetForegroundWindow is
            // denied and the route page collapses when the foreground wait times out.
            Interop.NativeMethods.AllowSetForegroundWindow((uint)parentProcessId);
            using var openEvent = EventWaitHandle.OpenExisting($"AutoFollow.MediaBar.Open.{parentProcessId}");
            openEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
        }
    }

    private void PublishManagedOpenBounds(int parentProcessId)
    {
        if (MainWindow is not MainWindow window ||
            window.GetSoundViewOpenBounds() is not { } bounds)
        {
            return;
        }

        try
        {
            // Keep the map open so SoundView can read it after the event wakes.
            _managedBoundsFile ??= MemoryMappedFile.CreateOrOpen(
                $"{ManagedBoundsMapPrefix}{parentProcessId}",
                ManagedBoundsMapSize);
            using var view = _managedBoundsFile.CreateViewAccessor(
                0,
                ManagedBoundsMapSize);
            view.Write(
                ManagedBoundsSequenceOffset,
                Interlocked.Increment(ref _managedBoundsSequence));
            view.Write(ManagedBoundsLeftOffset, bounds.Left);
            view.Write(ManagedBoundsTopOffset, bounds.Top);
            view.Write(ManagedBoundsRightOffset, bounds.Right);
            view.Write(ManagedBoundsBottomOffset, bounds.Bottom);
        }
        catch (Exception)
        {
            _managedBoundsFile?.Dispose();
            _managedBoundsFile = null;
        }
    }

#if DEBUG
    // 实时歌词调试：根据快照位置解析 LRC 并输出当前行（仅行变化时打印）。
    // Debug handler: resolves the active LRC line from the snapshot position.
    private void DebugOutputLyrics(object? sender, MediaSnapshot snapshot)
    {
        if (snapshot.Lyrics is not { } lyrics || string.IsNullOrWhiteSpace(lyrics.Lrc))
        {
            return;
        }

        if (!string.Equals(_debugLyricsLrc, lyrics.Lrc, StringComparison.Ordinal))
        {
            _debugLyricsLrc = lyrics.Lrc;
            _debugLyricsLines = LrcParser.Parse(lyrics.Lrc);
            _debugLyricsLastIndex = -1;
        }

        var index = LrcParser.FindIndex(
            _debugLyricsLines,
            TimeSpan.FromSeconds(snapshot.Position));
        if (index < 0 || index == _debugLyricsLastIndex)
        {
            return;
        }

        _debugLyricsLastIndex = index;
        Debug.WriteLine(
            $"[Lyrics][{lyrics.Source}] {_debugLyricsLines[index].Time:mm\\:ss} {_debugLyricsLines[index].Text}");
    }
#endif

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _shutdownRequested = true;
        _serviceHost?.MainWindowCoordinator.InvalidateRecovery();
        _serviceHost?.CancelShutdown();
        base.OnSessionEnding(e);
    }

    /// <summary>
    /// 删除旧版自启动功能可能残留的 Run 注册表值（含历次产品名迁移的旧值名）。
    /// Removes Run values the removed standalone auto-start toggle may have left
    /// behind, including names from earlier product renames.
    /// </summary>
    private static void RemoveLegacyStartupRegistrations()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            writable: true);
        if (key is null)
        {
            return;
        }

        foreach (var valueName in (string[])[
            "AF Media",
            "AF Media Bar",
            "AFShell",
            "TaskbarPlayer",
        ])
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DiagnosticsLogService.Write(
            "shutdown",
            details: $"ExitCode={e.ApplicationExitCode}");
        _shutdownRequested = true;
        _managedParentTimer?.Stop();
        _managedExitRegistration?.Unregister(null);
        _managedSettingsRegistration?.Unregister(null);
        _managedExitEvent?.Dispose();
        _managedSettingsEvent?.Dispose();
        _managedBoundsFile?.Dispose();
        _managedBoundsFile = null;
        _serviceHost?.CancelShutdown();
        _serviceHost?.Dispose();
        _serviceHost = null;
        _singleInstanceMutex?.Dispose();
        _exceptionCoordinator?.Dispose();
        _exceptionCoordinator = null;
        base.OnExit(e);
    }

    private void InitializeManagedLifetime()
    {
        if (!IsSoundViewManaged || SoundViewParentProcessId is not { } parentProcessId)
        {
            return;
        }

        _managedExitEvent = new EventWaitHandle(
            false,
            EventResetMode.ManualReset,
            $"AutoFollow.MediaBar.Exit.{parentProcessId}");
        _managedExitRegistration = ThreadPool.RegisterWaitForSingleObject(
            _managedExitEvent,
            (_, _) => Dispatcher.BeginInvoke(RequestShutdown),
            null,
            Timeout.Infinite,
            executeOnlyOnce: true);
        _managedSettingsEvent = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            $"AutoFollow.MediaBar.Settings.{parentProcessId}");
        _managedSettingsRegistration = ThreadPool.RegisterWaitForSingleObject(
            _managedSettingsEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowSettingsWindow),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
        _managedParentTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(2),
            DispatcherPriority.Background,
            (_, _) =>
            {
                try
                {
                    using var parent = Process.GetProcessById(parentProcessId);
                    if (parent.HasExited)
                    {
                        RequestShutdown();
                    }
                }
                catch (ArgumentException)
                {
                    RequestShutdown();
                }
            },
            Dispatcher);
        _managedParentTimer.Start();
    }

    private static int? ParseParentProcessId(IEnumerable<string> arguments)
    {
        var value = ReadManagedOption(arguments, "--soundview-parent-pid=");
        return int.TryParse(value, out var processId) && processId > 0 ? processId : null;
    }

    private static string? ParseLogDirectory(IEnumerable<string> arguments) =>
        ReadManagedOption(arguments, SoundViewLogDirectoryArgument);

    // Accept the previous host protocol while emitting only SoundView options.
    private static string? ReadManagedOption(IEnumerable<string> arguments, string prefix)
    {
        var values = arguments.ToArray();
        var current = values.FirstOrDefault(argument =>
            argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (current is not null) return current[prefix.Length..];
        var legacyPrefix = prefix.Replace("--soundview-", "--auto-follow-", StringComparison.Ordinal);
        var legacy = values.FirstOrDefault(argument =>
            argument.StartsWith(legacyPrefix, StringComparison.OrdinalIgnoreCase));
        return legacy is null ? null : legacy[legacyPrefix.Length..];
    }
}
