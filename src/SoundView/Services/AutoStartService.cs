using Microsoft.Win32;
using SoundView.Core.Configuration;

namespace SoundView.App.Services;

/// <summary>
/// 当前用户只指定一套 SoundView 自启；关闭时只移除此安装拥有的启动项。
/// </summary>
internal static class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public const string ValueName = "SoundView";

    internal static string BuildStartupCommand(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("Executable path is required.", nameof(executablePath));
        }

        return $"\"{executablePath}\" {AppLaunchArguments.SilentStartupArgument}";
    }

    internal static string GetValueName(string? instanceId) => instanceId is null
        ? ValueName
        : $"{ValueName} {Guid.Parse(instanceId).ToString("D").ToUpperInvariant()}";

    internal static IReadOnlyList<string> GetValuesToRemove(
        IEnumerable<KeyValuePair<string, string>> entries, string executablePath, bool enabling) => entries
        .Where(entry => IsProductValueName(entry.Key)
            && (enabling || MatchesOwnedExecutableCommand(entry.Value, executablePath)))
        .Select(entry => entry.Key)
        .ToArray();

    private static bool IsProductValueName(string name) =>
        IsValueNameForProduct(name, ValueName);

    private static bool IsValueNameForProduct(string name, string productName) =>
        string.Equals(name, productName, StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith(productName + " ", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(name[(productName.Length + 1)..], "D", out _));

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = OpenRunKey(writable: false);
                if (key is null) return false;
                return key.GetValueNames().Any(name => IsProductValueName(name)
                    && key.GetValue(name) is string value && MatchesCurrentExecutable(value));
            }
            catch
            {
                return false;
            }
        }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = OpenRunKey(writable: true);
            if (key is null)
            {
                return;
            }

            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                return;
            }

            var entries = key.GetValueNames()
                .Select(name => new KeyValuePair<string, string>(name, key.GetValue(name) as string ?? string.Empty))
                .ToArray();
            if (enabled)
            {
                // 先写入新所有者，写入失败时保留原有有效启动项。
                var name = GetValueName(DeploymentPaths.Resolve().InstanceId);
                key.SetValue(name, BuildStartupCommand(executablePath));
                foreach (var previousName in GetValuesToRemove(entries, executablePath, enabling: true))
                {
                    if (!string.Equals(previousName, name, StringComparison.OrdinalIgnoreCase))
                        key.DeleteValue(previousName, throwOnMissingValue: false);
                }
            }
            else
            {
                foreach (var name in GetValuesToRemove(entries, executablePath, enabling: false))
                    key.DeleteValue(name, throwOnMissingValue: false);
            }
        }
        catch
        {
            // 注册表写入失败不能影响功能。 / Registry failures must never break the app.
        }
    }

    /// <summary>
    /// 将旧版当前安装的自启动命令补上静默参数。
    /// This upgrades an older owned Run entry so the next Windows sign-in stays in the tray.
    /// </summary>
    internal static bool NormalizeCurrentExecutableCommand()
    {
        try
        {
            using var key = OpenRunKey(writable: true);
            var executablePath = Environment.ProcessPath;
            if (key is null || string.IsNullOrWhiteSpace(executablePath))
            {
                return false;
            }

            var desiredCommand = BuildStartupCommand(executablePath);
            var changed = false;
            foreach (var name in key.GetValueNames().Where(IsProductValueName))
            {
                var currentCommand = key.GetValue(name) as string;
                if (!MatchesCurrentExecutable(currentCommand) ||
                    string.Equals(currentCommand, desiredCommand, StringComparison.Ordinal))
                {
                    continue;
                }

                key.SetValue(name, desiredCommand);
                changed = true;
            }

            return changed;
        }
        catch
        {
            // Registry normalization is best effort and must never block startup.
            return false;
        }
    }

    private static RegistryKey? OpenRunKey(bool writable) =>
        Registry.CurrentUser.OpenSubKey(RunKeyPath, writable);

    private static bool MatchesCurrentExecutable(string? value)
    {
        var executablePath = Environment.ProcessPath;
        return !string.IsNullOrWhiteSpace(executablePath) &&
            MatchesOwnedExecutableCommand(value, executablePath);
    }

    private static bool MatchesOwnedExecutableCommand(string? value, string executablePath) =>
        MatchesExecutableCommand(value, executablePath);

    internal static bool MatchesExecutableCommand(string? value, string executablePath)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        var command = value.Trim();
        string candidate;
        if (command[0] == '"')
        {
            var closingQuote = command.IndexOf('"', 1);
            if (closingQuote <= 1 || (closingQuote + 1 < command.Length &&
                !char.IsWhiteSpace(command[closingQuote + 1])))
            {
                return false;
            }

            candidate = command[1..closingQuote];
        }
        else if (string.Equals(command, executablePath, StringComparison.OrdinalIgnoreCase))
        {
            // A bare executable path may contain spaces when it has no arguments.
            return true;
        }
        else
        {
            var argumentStart = 0;
            while (argumentStart < command.Length && !char.IsWhiteSpace(command[argumentStart]))
            {
                argumentStart++;
            }

            candidate = command[..argumentStart];
        }

        try
        {
            return string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(executablePath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
