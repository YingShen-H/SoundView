using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using SoundView.App.Services;
using SoundView.Core.Configuration;

namespace SoundView.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\SoundView.SingleInstance";
    private const uint MessageBoxOk = 0x00000000;
    private const uint MessageBoxInformation = 0x00000040;
    private Mutex? _singleInstanceMutex;
    private IDisposable? _installationShutdownListener;
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLineArguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
        var silentStartup = AppLaunchArguments.IsSilentStartup(commandLineArguments);
        if (InstallationMaintenanceService.IsShutdownRequest(commandLineArguments))
        {
            var executablePath = Environment.ProcessPath;
            var exitCode = string.IsNullOrWhiteSpace(executablePath)
                ? 2
                : InstallationMaintenanceService.RequestShutdownAndWait(executablePath, TimeSpan.FromSeconds(20));
            Environment.Exit(exitCode);
            return;
        }

        try
        {
            DiagnosticsLogService.Configure(SharedConfigurationPaths.LogDirectory);
            DiagnosticsLogService.Write(
                "configuration-paths",
                details: $"Program={AppContext.BaseDirectory};Data={SharedConfigurationPaths.RootDirectory};Logs={DiagnosticsLogService.LogDirectory}");
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            DiagnosticsLogService.Write("configuration-path-invalid", exception);
            NativeMethods.MessageBox(
                IntPtr.Zero,
                $"无法读取 SoundView 的数据目录。请检查安装目录中的安装配置。\n\n{exception.Message}",
                "SoundView",
                0x00000010);
            Environment.Exit(2);
            return;
        }

        DiagnosticsLogService.Write(
            "startup",
            details: $"Version={typeof(App).Assembly.GetName().Version};Args={string.Join(' ', commandLineArguments)}");
        if (!TryAcquireSingleInstance())
        {
            DiagnosticsLogService.Write("single-instance-blocked");
            if (!silentStartup)
            {
                NativeMethods.MessageBox(
                    IntPtr.Zero,
                    "SoundView 已打开。",
                    "SoundView",
                    MessageBoxOk | MessageBoxInformation);
            }
            Environment.Exit(0);
            return;
        }

        if (AutoStartService.NormalizeCurrentExecutableCommand())
        {
            DiagnosticsLogService.Write("startup-command-normalized");
        }

        _window = new MainWindow();
        if (_window is MainWindow mainWindow)
        {
            if (Environment.ProcessPath is { } executablePath)
            {
                _installationShutdownListener = InstallationMaintenanceService.ListenForShutdown(
                    executablePath,
                    () => mainWindow.DispatcherQueue.TryEnqueue(() =>
                    {
                        DiagnosticsLogService.Write("installation-shutdown-requested");
                        mainWindow.ExitApplication();
                    }));
                mainWindow.Closed += (_, _) =>
                {
                    _installationShutdownListener?.Dispose();
                    _installationShutdownListener = null;
                    _singleInstanceMutex?.Dispose();
                    _singleInstanceMutex = null;
                };
            }

            if (silentStartup)
            {
                mainWindow.StartInTray();
                DiagnosticsLogService.Write("startup-silent");
            }
            else
            {
                // 手动启动与托盘打开使用同一条显示路径：先读取托盘图标位置，
                // 再从图标上方弹出，避免窗口首次激活时落在默认左上角。
                // Manual launch and tray activation share the same show path so the
                // first frame is anchored above the tray icon instead of (0, 0).
                mainWindow.ShowFromTray();
            }
        }
    }

    private static void OnUnhandledException(
        object sender,
        Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        DiagnosticsLogService.Write("winui-unhandled", args.Exception);
    }

    private static void OnUnobservedTaskException(
        object? sender,
        UnobservedTaskExceptionEventArgs args)
    {
        DiagnosticsLogService.Write("task-unobserved", args.Exception);
        args.SetObserved();
    }

    private static void OnAppDomainUnhandledException(
        object sender,
        System.UnhandledExceptionEventArgs args)
    {
        DiagnosticsLogService.Write(
            "appdomain-unhandled",
            args.ExceptionObject as Exception,
            $"Terminating={args.IsTerminating}");
    }

    private bool TryAcquireSingleInstance()
    {
        _singleInstanceMutex = new Mutex(
            initiallyOwned: true,
            name: SingleInstanceMutexName,
            createdNew: out var createdNew);
        return createdNew;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int MessageBox(
            IntPtr windowHandle,
            string text,
            string caption,
            uint type);
    }
}
