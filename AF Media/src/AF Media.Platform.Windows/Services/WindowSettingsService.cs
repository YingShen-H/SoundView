using System.Text.Json;
using AFMedia.Models;
using SoundView.Core.Models;
using Microsoft.Win32;

namespace AFMedia.Services;

/// <summary>
/// 负责窗口模式、布局缩放和浮动坐标的读取与保存，并在读取时消费旧组件设置完成迁移。
/// Owns window mode, layout scale, and floating-coordinate persistence while consuming legacy component settings during migration.
/// </summary>
public static class WindowSettingsService
{
    private const string PreferredMonitorValueName = "PreferredMonitor";

    private static readonly string[] LegacyValueNames =
    [
        "AutoCollapse",
        "EdgeAutoCollapse",
        "ShowArtwork",
        "RoundedArtwork",
        "ArtworkCornerRadius",
        "ShowMediaInfo",
        "TaskbarLayout",
        "TaskbarScalePercent",
        "DisplayScalePercent"
    ];

    public static WindowSettings Load()
    {
        try
        {
            using var key = SettingsStoreKey.Open(writable: false);
            if (key is null)
            {
                return NoMediaPresentationService.NormalizeSettings(WindowSettings.Default);
            }

            var legacyScale = ReadDisplayScalePercent(key);
            var noMediaMode = ReadNoMediaMode(key);
            var hideMiddleContainerWhenNoMedia = ReadBoolean(
                key,
                "HideMiddleContainerWhenNoMedia",
                WindowSettings.Default.HideMiddleContainerWhenNoMedia);
            // 没有独立开关的旧配置中，触发模式优先于隐藏中间容器；其余配置沿用原来的有效显示状态。
            // Legacy trigger mode overrides middle hiding; otherwise preserve the previous effective visibility.
            var noMediaStateEnabled = ReadBoolean(
                key,
                "NoMediaStateEnabled",
                noMediaMode == NoMediaPresentationMode.TriggeredContainer || !hideMiddleContainerWhenNoMedia);
            var settings = NoMediaPresentationService.NormalizeSettings(new WindowSettings(
                ReadBoolean(key, "AlwaysOnTop", WindowSettings.Default.AlwaysOnTop),
                ReadHostMode(key),
                ReadPlayerLayoutMode(key),
                ReadScalePercent(key, "LengthScalePercent", legacyScale),
                ReadScalePercent(key, "ThicknessScalePercent", legacyScale),
                ReadBoolean(key, "AutoCollapse", WindowSettings.Default.AutoCollapse),
                // schema 3 将边缘折叠拆分为独立布局容器；忽略旧的整窗开关，避免整条窗口与边缘容器同时折叠。
                // Schema 3 models edge collapse as independent layout containers; ignore the legacy whole-window switch so both collapse systems cannot run together.
                false,
                ReadNullableInt(key, "FloatingLeft"),
                ReadNullableInt(key, "FloatingTop"),
                ReadBoolean(key, "ShowArtwork", WindowSettings.Default.ShowArtwork),
                ReadArtworkCornerRadius(key),
                ReadBoolean(key, "ShowMediaInfo", WindowSettings.Default.ShowMediaInfo),
                ReadInteger(key, "PreferredScreenIndex", WindowSettings.Default.PreferredScreenIndex))
            {
                PreferredMonitor = ReadPreferredMonitor(key),
                NoMediaTitle = ReadString(key, "NoMediaTitle", WindowSettings.Default.NoMediaTitle, 80),
                NoMediaSubtitle = ReadString(key, "NoMediaSubtitle", WindowSettings.Default.NoMediaSubtitle, 140),
                NoMediaMode = noMediaMode,
                NoMediaStateEnabled = noMediaStateEnabled,
                HideArtworkWhenNoMedia = ReadBoolean(
                    key,
                    "HideArtworkWhenNoMedia",
                    WindowSettings.Default.HideArtworkWhenNoMedia),
                HideMiddleContainerWhenNoMedia = hideMiddleContainerWhenNoMedia,
                HideTrailingContainerWhenNoMedia = ReadBoolean(
                    key,
                    "HideTrailingContainerWhenNoMedia",
                    WindowSettings.Default.HideTrailingContainerWhenNoMedia)
            });

            try
            {
                // 旧组件与旧整窗折叠值只参与本次布局迁移；读取后清理，避免 schema 3 继续出现双重配置来源。
                // Legacy component and whole-window-collapse values are used only for this layout migration, then removed so schema 3 has one source of truth.
                Save(settings);
            }
            catch (Exception exception)
            {
                DiagnosticsLogService.Write("window-settings-migration", exception);
                // 注册表规范化失败不应阻断启动；布局迁移仍可使用内存中的旧值。
                // A registry normalization failure must not block startup; layout migration can still use the in-memory legacy values.
            }

            return settings;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("window-settings-read", exception);
            return NoMediaPresentationService.NormalizeSettings(WindowSettings.Default);
        }
    }

    public static void Save(WindowSettings settings)
    {
        settings = NoMediaPresentationService.NormalizeSettings(settings);

        using var key = SettingsStoreKey.Open(writable: true)!;
        key.SetValue("AlwaysOnTop", settings.AlwaysOnTop ? 1 : 0, RegistryValueKind.DWord);
        key.SetValue("HostMode", (int)settings.HostMode, RegistryValueKind.DWord);
        key.SetValue("LayoutMode", (int)settings.LayoutMode, RegistryValueKind.DWord);
        key.SetValue("LengthScalePercent", settings.LengthScalePercent, RegistryValueKind.DWord);
        key.SetValue("ThicknessScalePercent", settings.ThicknessScalePercent, RegistryValueKind.DWord);
        key.SetValue("PreferredScreenIndex", Math.Max(0, settings.PreferredScreenIndex), RegistryValueKind.DWord);
        WritePreferredMonitor(key, settings.PreferredMonitor);
        key.SetValue("NoMediaTitle", NormalizeText(settings.NoMediaTitle, 80), RegistryValueKind.String);
        key.SetValue("NoMediaSubtitle", NormalizeText(settings.NoMediaSubtitle, 140), RegistryValueKind.String);
        key.SetValue("NoMediaMode", (int)settings.NoMediaMode, RegistryValueKind.DWord);
        key.SetValue("NoMediaStateEnabled", settings.NoMediaStateEnabled ? 1 : 0, RegistryValueKind.DWord);
        key.SetValue("HideArtworkWhenNoMedia", settings.HideArtworkWhenNoMedia ? 1 : 0, RegistryValueKind.DWord);
        key.SetValue("HideMiddleContainerWhenNoMedia", settings.HideMiddleContainerWhenNoMedia ? 1 : 0, RegistryValueKind.DWord);
        key.SetValue("HideTrailingContainerWhenNoMedia", settings.HideTrailingContainerWhenNoMedia ? 1 : 0, RegistryValueKind.DWord);
        key.DeleteValue("HideWhenNoMedia", throwOnMissingValue: false);
        if (settings.FloatingLeft is int left)
        {
            key.SetValue("FloatingLeft", left, RegistryValueKind.DWord);
        }
        else
        {
            key.DeleteValue("FloatingLeft", throwOnMissingValue: false);
        }
        if (settings.FloatingTop is int top)
        {
            key.SetValue("FloatingTop", top, RegistryValueKind.DWord);
        }
        else
        {
            key.DeleteValue("FloatingTop", throwOnMissingValue: false);
        }

        foreach (var legacyName in LegacyValueNames)
        {
            key.DeleteValue(legacyName, throwOnMissingValue: false);
        }
    }

    private static MonitorSelection? ReadPreferredMonitor(SettingsStoreKey key)
    {
        if (!key.GetValueNames().Contains(PreferredMonitorValueName, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            if (key.GetValue(PreferredMonitorValueName) is string json &&
                JsonSerializer.Deserialize<MonitorSelection>(json) is { Identity: not null } selection)
            {
                return MonitorSelectionService.NormalizeSelection(selection, []);
            }
        }
        catch (JsonException exception)
        {
            DiagnosticsLogService.Write("window-monitor-settings-read", exception);
        }

        // 保留固定模式的待确认状态，损坏身份不能重新解释为自动模式。
        // Invalid fixed selections stay pending until the user selects a monitor.
        return new MonitorSelection(string.Empty, new MonitorHardwareIdentity(null, null, true));
    }

    private static void WritePreferredMonitor(SettingsStoreKey key, MonitorSelection? selection)
    {
        if (selection is null)
        {
            key.DeleteValue(PreferredMonitorValueName, throwOnMissingValue: false);
            return;
        }

        key.SetValue(PreferredMonitorValueName, JsonSerializer.Serialize(selection), RegistryValueKind.String);
    }

    private static bool ReadBoolean(SettingsStoreKey? key, string name, bool defaultValue)
    {
        return key?.GetValue(name) switch
        {
            int value => value != 0,
            long value => value != 0,
            _ => defaultValue
        };
    }

    private static NoMediaPresentationMode ReadNoMediaMode(SettingsStoreKey? key)
    {
        var value = key?.GetValue("NoMediaMode");
        var mode = value switch
        {
            int number => number,
            long number => (int)number,
            _ => (int)WindowSettings.Default.NoMediaMode
        };
        return Enum.IsDefined(typeof(NoMediaPresentationMode), mode)
            ? (NoMediaPresentationMode)mode
            : WindowSettings.Default.NoMediaMode;
    }

    private static string ReadString(
        SettingsStoreKey? key,
        string name,
        string defaultValue,
        int maxLength)
    {
        return key?.GetValue(name) is string value
            ? NormalizeText(value, maxLength)
            : defaultValue;
    }

    private static string NormalizeText(string? value, int maxLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length <= maxLength
            ? normalized
            : normalized[..maxLength];
    }

    private static WindowHostMode ReadHostMode(SettingsStoreKey? key)
    {
        var value = key?.GetValue("HostMode") switch
        {
            int number => number,
            long number => (int)number,
            _ => (int)WindowSettings.Default.HostMode
        };
        return Enum.IsDefined(typeof(WindowHostMode), value)
            ? (WindowHostMode)value
            : WindowSettings.Default.HostMode;
    }

    private static PlayerLayoutMode ReadPlayerLayoutMode(SettingsStoreKey? key)
    {
        var value = ReadInteger(
            key,
            "LayoutMode",
            ReadInteger(
                key,
                "TaskbarLayout",
                (int)WindowSettings.Default.LayoutMode));
        return Enum.IsDefined(typeof(PlayerLayoutMode), value)
            ? (PlayerLayoutMode)value
            : WindowSettings.Default.LayoutMode;
    }

    private static int ReadDisplayScalePercent(SettingsStoreKey? key)
    {
        var value = ReadInteger(
            key,
            "DisplayScalePercent",
            ReadInteger(
                key,
                "TaskbarScalePercent",
                WindowSettings.Default.LengthScalePercent));
        return Math.Clamp(
            value,
            70,
            125);
    }

    private static int ReadScalePercent(SettingsStoreKey? key, string name, int fallback)
    {
        return Math.Clamp(ReadInteger(key, name, fallback), 70, 125);
    }

    private static int ReadArtworkCornerRadius(SettingsStoreKey? key)
    {
        var value = key?.GetValue("ArtworkCornerRadius") switch
        {
            int number => number,
            long number => (int)number,
            _ => int.MinValue
        };
        if (value != int.MinValue)
        {
            return Math.Clamp(value, 0, 20);
        }

        // Migrate the previous on/off option to the former default radius.
        return ReadBoolean(
            key,
            "RoundedArtwork",
            WindowSettings.Default.ArtworkCornerRadius > 0)
            ? WindowSettings.Default.ArtworkCornerRadius
            : 0;
    }

    private static int ReadInteger(SettingsStoreKey? key, string name, int defaultValue)
    {
        return key?.GetValue(name) switch
        {
            int value => value,
            long value => (int)value,
            _ => defaultValue
        };
    }

    private static int? ReadNullableInt(SettingsStoreKey? key, string name)
    {
        return key?.GetValue(name) switch
        {
            int value => value,
            long value => (int)value,
            _ => null
        };
    }
}
