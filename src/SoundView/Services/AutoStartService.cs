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
    private const string LegacyValueName = "AUTO FOLLOW";

    internal static string GetValueName(string? instanceId) => instanceId is null
        ? ValueName
        : $"{ValueName} {Guid.Parse(instanceId).ToString("D").ToUpperInvariant()}";

    internal static IReadOnlyList<string> GetValuesToRemove(
        IEnumerable<KeyValuePair<string, string>> entries, string executablePath, bool enabling) => entries
        .Where(entry => IsProductValueName(entry.Key)
            && (enabling || MatchesOwnedExecutableCommand(entry.Value, executablePath)))
        .Select(entry => entry.Key)
        .ToArray();

    internal sealed record StartupMigration(string ValueName, string Command, IReadOnlyList<string> ValuesToRemove);

    internal static StartupMigration? GetStartupMigration(
        IEnumerable<KeyValuePair<string, string>> entries, string executablePath, string? instanceId)
    {
        var allEntries = entries.ToArray();
        var name = GetValueName(instanceId);
        // 静默迁移不能接管其他安装已经拥有的新名称启动项。
        if (allEntries.Any(entry => string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase)
            && !MatchesOwnedExecutableCommand(entry.Value, executablePath))) return null;

        var ownedEntries = allEntries.Where(entry => IsProductValueName(entry.Key)
            && MatchesOwnedExecutableCommand(entry.Value, executablePath)).ToArray();
        if (ownedEntries.Length == 0) return null;
        var preferred = ownedEntries.FirstOrDefault(entry =>
            string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase)
            && MatchesExecutableCommand(entry.Value, executablePath));
        if (preferred.Key is null) preferred = ownedEntries[0];

        var command = preferred.Value.Trim();
        var argumentStart = command[0] == '"' ? command.IndexOf('"', 1) + 1 : command.Length;
        if (command[0] != '"' && !GetOwnedExecutablePaths(executablePath).Any(path =>
            string.Equals(path, command, StringComparison.OrdinalIgnoreCase)))
        {
            argumentStart = 0;
            while (argumentStart < command.Length && !char.IsWhiteSpace(command[argumentStart])) argumentStart++;
        }
        var newCommand = $"\"{executablePath}\"{command[argumentStart..]}";
        var remove = ownedEntries.Where(entry => !string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Key).ToArray();
        return remove.Length == 0 && string.Equals(preferred.Key, name, StringComparison.Ordinal)
            && string.Equals(preferred.Value, newCommand, StringComparison.Ordinal)
            ? null : new(name, newCommand, remove);
    }

    public static void MigrateLegacyEntries()
    {
        try
        {
            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath)) return;
            using var key = OpenRunKey(writable: true);
            if (key is null) return;
            var entries = key.GetValueNames().Select(name =>
                new KeyValuePair<string, string>(name, key.GetValue(name) as string ?? string.Empty));
            var migration = GetStartupMigration(entries, executablePath, DeploymentPaths.Resolve().InstanceId);
            if (migration is null) return;

            // 写入成功后再删除旧名称；权限错误时保留原有启动项。
            key.SetValue(migration.ValueName, migration.Command);
            foreach (var name in migration.ValuesToRemove) key.DeleteValue(name, throwOnMissingValue: false);
        }
        catch
        {
            // 自启动迁移失败不能阻止正常启动。
        }
    }

    private static bool IsProductValueName(string name) =>
        IsValueNameForProduct(name, ValueName) || IsValueNameForProduct(name, LegacyValueName);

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
                key.SetValue(name, $"\"{executablePath}\"");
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

    private static RegistryKey? OpenRunKey(bool writable) =>
        Registry.CurrentUser.OpenSubKey(RunKeyPath, writable);

    private static bool MatchesCurrentExecutable(string value)
    {
        var executablePath = Environment.ProcessPath;
        return !string.IsNullOrWhiteSpace(executablePath) &&
            MatchesOwnedExecutableCommand(value, executablePath);
    }

    private static bool MatchesOwnedExecutableCommand(string? value, string executablePath)
    {
        return GetOwnedExecutablePaths(executablePath).Any(path => MatchesExecutableCommand(value, path));
    }

    private static IEnumerable<string> GetOwnedExecutablePaths(string executablePath)
    {
        yield return executablePath;
        var executableName = Path.GetFileName(executablePath);
        var isSoundView = string.Equals(executableName, "SoundView.exe", StringComparison.OrdinalIgnoreCase);
        if (!isSoundView && !string.Equals(executableName, "AUTO FOLLOW.exe",
            StringComparison.OrdinalIgnoreCase)) yield break;

        // 文件更名后只承接同一安装目录的旧入口，不影响其他安装的启动项。
        var directory = Path.GetDirectoryName(executablePath) ?? string.Empty;
        if (isSoundView) yield return Path.Combine(directory, "AUTO FOLLOW.exe");
        yield return Path.Combine(directory, "AudioRoute.App.exe");
    }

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
            // Preserve recognition of old bare-path entries, including spaces.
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
