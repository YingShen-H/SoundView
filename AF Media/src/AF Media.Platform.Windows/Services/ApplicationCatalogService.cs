using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AFMedia.Services;

/// <summary>
/// 应用目录条目的来源，用于在“添加应用”选择窗里标注置信度。
/// Source of an application catalog entry, used to label confidence in the picker.
/// </summary>
public enum ApplicationCatalogSource
{
    /// <summary>该进程确实运行过（MuiCache），进程名可信度最高。</summary>
    RecentlyRun,

    /// <summary>来自开始菜单快捷方式的目标路径。</summary>
    StartMenu,

    /// <summary>来自注册表 App Paths，键名即进程名。</summary>
    AppPaths,

    /// <summary>用户在文件对话框里手动选择的 exe。</summary>
    File
}

/// <summary>
/// 一个可添加为应用触发条件的候选。
/// A single candidate that can be added as an application trigger.
/// </summary>
public sealed record ApplicationCatalogEntry(
    string DisplayName,
    string ProcessName,
    string? ExecutablePath,
    ApplicationCatalogSource Source,
    bool IsLauncher,
    bool ExecutableExists);

/// <summary>
/// 只读的应用目录：只扫描本地注册表与开始菜单，不启动任何程序、不联网。
/// Read-only application catalog: scans the local registry and Start Menu only; it never
/// launches a program and never touches the network.
/// </summary>
public sealed class ApplicationCatalogService
{
    private const string MuiCacheKeyPath =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";

    private static readonly string[] AppPathKeyPaths =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths"
    ];

    // 启动器进程本身能运行，但游戏通常由它派生另一个进程（例如 WeGame 启动三角洲行动）。
    // Launchers run themselves, but games are usually a separate process spawned by them
    // (WeGame starts DeltaForceClient-Win64-Shipping), so the resolved name is only a hint.
    private static readonly string[] LauncherTokens =
    [
        "steam",
        "wegame",
        "epicgames",
        "epiclauncher",
        "uplay",
        "ubisoftconnect",
        "battle.net",
        "battlenet",
        "origin",
        "eadesktop",
        "ealauncher",
        "goggalaxy",
        "galaxyclient",
        "riotclient",
        "launcher",
        "playnite",
        "heroic"
    ];

    // 安装器/更新器/卸载器会出现在历史与快捷方式里，但作为触发器没有意义。
    // Installers, updaters, and uninstallers show up in history and shortcuts but are
    // meaningless as triggers.
    private static readonly string[] InstallerTokens =
    [
        "unins",
        "setup",
        "install",
        "update",
        "upgrade",
        "patch",
        "repair",
        "redist"
    ];

    // 整个名字就是一个通用词时，作为触发条件容易误命中（任何叫 Launcher.exe 的进程都会触发），
    // 因此选择窗在确认前会额外提示一次。
    // A name that *is* a generic word alone matches unrelated processes (any Launcher.exe would
    // fire the trigger), so the picker asks for one extra confirmation.
    private static readonly string[] GenericProcessNames =
    [
        "launcher",
        "client",
        "game",
        "app",
        "application",
        "start",
        "starter",
        "startup",
        "boot",
        "bootstrapper",
        "loader",
        "play",
        "player",
        "run",
        "main",
        "program",
        "service",
        "host",
        "engine"
    ];

    public Task<IReadOnlyList<ApplicationCatalogEntry>> LoadAsync(CancellationToken cancellationToken)
    {
        // 快捷方式解析用 WScript.Shell（Apartment 线程模型的进程内 COM 服务器），
        // 必须在 STA 线程上调用；这里单独起一个线程，避免依赖 UI 线程的消息泵。
        // Shortcut resolution uses WScript.Shell, an apartment-threaded in-process COM
        // server, so it must run on an STA thread; a dedicated thread avoids depending
        // on the UI thread's message pump.
        return RunOnStaThreadAsync(() => Load(cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<ApplicationCatalogEntry> Load(CancellationToken cancellationToken)
    {
        var entries = new List<ApplicationCatalogEntry>();
        AddSource(entries, "application-catalog-muicache", ReadRecentlyRun);
        AddSource(entries, "application-catalog-start-menu", ReadStartMenuShortcuts);
        AddSource(entries, "application-catalog-app-paths", ReadAppPaths);
        cancellationToken.ThrowIfCancellationRequested();
        return Merge(entries);
    }

    private static void AddSource(
        List<ApplicationCatalogEntry> entries,
        string logEvent,
        Func<IEnumerable<ApplicationCatalogEntry>> read)
    {
        try
        {
            entries.AddRange(read());
        }
        catch (Exception exception)
        {
            // 任何单个数据源失败都不应让选择窗打不开；读不到的来源静默降级。
            // A single failing source must not break the picker; a source that cannot be
            // read simply degrades to nothing.
            DiagnosticsLogService.Write(logEvent, exception);
        }
    }

    private static IEnumerable<ApplicationCatalogEntry> ReadRecentlyRun()
    {
        using var key = Registry.CurrentUser.OpenSubKey(MuiCacheKeyPath, writable: false);
        if (key is null)
        {
            return [];
        }

        var values = new List<KeyValuePair<string, string>>();
        foreach (var name in key.GetValueNames())
        {
            if (name.EndsWith(".FriendlyAppName", StringComparison.OrdinalIgnoreCase))
            {
                values.Add(new KeyValuePair<string, string>(name, key.GetValue(name) as string ?? string.Empty));
            }
        }

        return ParseMuiCacheValues(values);
    }

    private static IEnumerable<ApplicationCatalogEntry> ReadStartMenuShortcuts()
    {
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
        };

        var entries = new List<ApplicationCatalogEntry>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var shortcutPath in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                var target = ResolveShortcutTarget(shortcutPath);
                var entry = CreateShortcutEntry(Path.GetFileNameWithoutExtension(shortcutPath), target);
                if (entry is not null)
                {
                    entries.Add(entry);
                }
            }
        }

        return entries;
    }

    private static IEnumerable<ApplicationCatalogEntry> ReadAppPaths()
    {
        var entries = new List<ApplicationCatalogEntry>();
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var keyPath in AppPathKeyPaths)
            {
                using var key = hive.OpenSubKey(keyPath, writable: false);
                if (key is null)
                {
                    continue;
                }

                foreach (var subKeyName in key.GetSubKeyNames())
                {
                    using var subKey = key.OpenSubKey(subKeyName, writable: false);
                    var target = subKey?.GetValue(null) as string;
                    var entry = CreateAppPathEntry(subKeyName, target);
                    if (entry is not null)
                    {
                        entries.Add(entry);
                    }
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// 把开始菜单快捷方式的显示名与目标路径转成候选；目标不是本地 exe 时返回 null。
    /// Converts a Start Menu shortcut name and target into a candidate; returns null when
    /// the target is not a local executable.
    /// </summary>
    internal static ApplicationCatalogEntry? CreateShortcutEntry(string shortcutName, string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return null;
        }

        var path = targetPath.Trim().Trim('"');
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var processName = NormalizeProcessName(path);
        if (processName.Length == 0 || IsInstallerLikeProcessName(processName))
        {
            return null;
        }

        var displayName = string.IsNullOrWhiteSpace(shortcutName) ? processName : shortcutName.Trim();
        return new ApplicationCatalogEntry(
            displayName,
            processName,
            path,
            ApplicationCatalogSource.StartMenu,
            IsLauncherExecutable(processName),
            File.Exists(path));
    }

    /// <summary>
    /// App Paths 的键名就是 exe 名，因此进程名可直接得到，置信度最高。
    /// An App Paths key name is the executable name, so the process name is exact.
    /// </summary>
    internal static ApplicationCatalogEntry? CreateAppPathEntry(string keyName, string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(keyName) || !keyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var processName = NormalizeProcessName(keyName);
        if (processName.Length == 0 || IsInstallerLikeProcessName(processName))
        {
            return null;
        }

        var path = string.IsNullOrWhiteSpace(targetPath) ? null : targetPath.Trim().Trim('"');
        return new ApplicationCatalogEntry(
            processName,
            processName,
            path,
            ApplicationCatalogSource.AppPaths,
            IsLauncherExecutable(processName),
            path is not null && File.Exists(path));
    }

    /// <summary>
    /// 解析 MuiCache 的 &lt;exe 路径&gt;.FriendlyAppName 值；这里只做纯数据处理，方便单元测试。
    /// Parses MuiCache's &lt;exe path&gt;.FriendlyAppName values as pure data so it stays testable.
    /// </summary>
    internal static IReadOnlyList<ApplicationCatalogEntry> ParseMuiCacheValues(
        IEnumerable<KeyValuePair<string, string>> values)
    {
        var entries = new List<ApplicationCatalogEntry>();
        foreach (var (name, friendlyName) in values)
        {
            const string suffix = ".FriendlyAppName";
            if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var path = name[..^suffix.Length];
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var processName = NormalizeProcessName(path);
            if (processName.Length == 0 || IsInstallerLikeProcessName(processName))
            {
                continue;
            }

            var displayName = string.IsNullOrWhiteSpace(friendlyName) ? processName : friendlyName.Trim();
            entries.Add(new ApplicationCatalogEntry(
                displayName,
                processName,
                path,
                ApplicationCatalogSource.RecentlyRun,
                IsLauncherExecutable(processName),
                File.Exists(path)));
        }

        return entries;
    }

    /// <summary>
    /// 按进程名去重合并，优先保留“路径存在、非启动器、来源更可信”的条目。
    /// Deduplicates by process name, preferring entries whose path exists, are not
    /// launchers, and come from a more trustworthy source.
    /// </summary>
    internal static IReadOnlyList<ApplicationCatalogEntry> Merge(IEnumerable<ApplicationCatalogEntry> entries)
    {
        var byProcessName = new Dictionary<string, ApplicationCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.ProcessName))
            {
                continue;
            }

            if (!byProcessName.TryGetValue(entry.ProcessName, out var existing) ||
                Rank(entry) > Rank(existing))
            {
                byProcessName[entry.ProcessName] = entry;
            }
        }

        return byProcessName.Values
            .OrderBy(entry => entry.IsLauncher)
            .ThenByDescending(entry => entry.ExecutableExists)
            .ThenBy(entry => entry.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static int Rank(ApplicationCatalogEntry entry)
    {
        var score = entry.Source switch
        {
            ApplicationCatalogSource.RecentlyRun => 3,
            ApplicationCatalogSource.AppPaths => 2,
            ApplicationCatalogSource.StartMenu => 1,
            _ => 0
        };
        if (entry.ExecutableExists)
        {
            score += 4;
        }

        if (!entry.IsLauncher)
        {
            score += 2;
        }

        return score;
    }

    internal static string NormalizeProcessName(string value)
    {
        var trimmed = value.Trim().Trim('"');
        return trimmed.Length == 0 ? string.Empty : Path.GetFileNameWithoutExtension(trimmed);
    }

    public static bool IsLauncherExecutable(string processName)
    {
        return LauncherTokens.Any(token => processName.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsInstallerLikeProcessName(string processName)
    {
        return InstallerTokens.Any(token => processName.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 判断进程名本身就是一个通用词（而不是“包含”通用词），用于选择窗的二次确认提示。
    /// Reports whether the process name is a generic word by itself (not merely containing one),
    /// which the picker uses to decide whether an extra confirmation is warranted.
    /// </summary>
    public static bool IsGenericProcessName(string processName)
    {
        var trimmed = processName.Trim();
        return GenericProcessNames.Any(name => string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ResolveShortcutTarget(string shortcutPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell", throwOnError: false);
            if (shellType is null)
            {
                return null;
            }

            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return null;
            }

            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                binder: null,
                target: shell,
                args: [shortcutPath]);
            if (shortcut is null)
            {
                return null;
            }

            return shortcut.GetType().InvokeMember(
                "TargetPath",
                BindingFlags.GetProperty,
                binder: null,
                target: shortcut,
                args: null) as string;
        }
        catch (Exception)
        {
            // 单个快捷方式解析失败就跳过它，不影响其余条目。
            // A single unreadable shortcut is skipped without affecting the rest.
            return null;
        }
        finally
        {
            ReleaseComObject(shortcut);
            ReleaseComObject(shell);
        }
    }

    private static void ReleaseComObject(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance))
        {
            Marshal.ReleaseComObject(instance);
        }
    }

    private static Task<T> RunOnStaThreadAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.TrySetResult(work());
            }
            catch (OperationCanceledException exception)
            {
                completion.TrySetCanceled(exception.CancellationToken);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        })
        {
            IsBackground = true,
            Name = "AFMedia.ApplicationCatalog"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken))
            : default;

        // 注册必须在任务结束后立刻释放，否则每次打开选择窗都会留下一个永久的回调。
        // The registration must be released once the task settles, otherwise every picker
        // session would leave a permanent callback behind on the token.
        _ = completion.Task.ContinueWith(
            _ => registration.Dispose(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return completion.Task;
    }
}
