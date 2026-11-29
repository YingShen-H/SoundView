using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Win32;
using AFMedia.Models;

namespace AFMedia.Services;

/// <summary>
/// 从注册表读取、迁移并保存任务栏组件的位置设置。
/// Reads, migrates, and saves taskbar component placement settings in the registry.
/// </summary>
public static class PlacementSettingsService
{
    private const int CurrentSettingsVersion = 2;
    private const string ScreenValuePrefix = "Screen.";
    private const string MonitorPlacementsValueName = "MonitorPlacements";
    private const string AutomaticMonitorKeyValueName = "CachedAutomaticMonitorKey";

    public static PlacementSettings Load()
    {
        try
        {
            using var currentKey = SettingsStoreKey.Open(writable: false);
            if (currentKey is null)
            {
                return PlacementSettings.Default;
            }

            var settings = new PlacementSettings(
                ReadBoolean(
                    currentKey,
                    "AutomaticPlacement",
                    PlacementSettings.Default.AutomaticPlacement),
                ReadBoolean(
                    currentKey,
                    "PositionLocked",
                    PlacementSettings.Default.PositionLocked),
                ReadBoolean(
                    currentKey,
                    "VerticalPositionLocked",
                    PlacementSettings.Default.VerticalPositionLocked),
                ReadInteger(
                    currentKey,
                    "ManualOffsetDip",
                    PlacementSettings.Default.ManualOffsetDip),
                ReadInteger(
                    currentKey,
                    "ManualVerticalOffsetDip",
                    PlacementSettings.Default.ManualVerticalOffsetDip),
                Math.Clamp(
                    ReadInteger(
                        currentKey,
                        "TaskbarTopOffsetDip",
                        PlacementSettings.Default.TaskbarTopOffsetDip),
                    -20,
                    20),
                ReadNullableInteger(
                    currentKey,
                    "CachedAutomaticOffsetDip"),
                ReadNullableInteger(
                    currentKey,
                    "CachedTaskbarWidthDip"),
                ReadNullableInteger(
                    currentKey,
                    "CachedPlayerWidthDip"),
                ReadTaskbarAlignment(
                    currentKey,
                    "CachedTaskbarAlignment"),
                ReadScreenPlacements(currentKey))
            {
                MonitorPlacements = ReadMonitorPlacements(currentKey),
                CachedAutomaticMonitorKey = currentKey.GetValue(AutomaticMonitorKeyValueName) as string
            };

            var settingsVersion = ReadInteger(
                currentKey,
                "PlacementSettingsVersion",
                0);
            if (settingsVersion < CurrentSettingsVersion && settings.AutomaticPlacement)
            {
                settings = settings with
                {
                    AutomaticPlacement = false,
                    ManualOffsetDip = settings.CachedAutomaticOffsetDip ??
                        settings.ManualOffsetDip
                };
            }

            if (settingsVersion < CurrentSettingsVersion ||
                HasMissingValues(currentKey))
            {
                try
                {
                    Save(settings);
                }
                catch (Exception exception)
                {
                    DiagnosticsLogService.Write("placement-settings-migration", exception);
                    // 迁移写入失败时仍使用已读取的旧设置，避免阻断启动。
                    // Keep the loaded legacy settings when migration cannot write, so startup continues.
                }
            }

            return settings;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("placement-settings-read", exception);
            return PlacementSettings.Default;
        }
    }

    public static void Save(PlacementSettings settings)
    {
        using var key = SettingsStoreKey.Open(writable: true)!;
        key.SetValue("AutomaticPlacement", settings.AutomaticPlacement ? 1 : 0, RegistryValueKind.DWord);
        key.SetValue("PositionLocked", settings.PositionLocked ? 1 : 0, RegistryValueKind.DWord);
        key.SetValue(
            "VerticalPositionLocked",
            settings.VerticalPositionLocked ? 1 : 0,
            RegistryValueKind.DWord);
        key.SetValue("ManualOffsetDip", settings.ManualOffsetDip, RegistryValueKind.DWord);
        key.SetValue(
            "ManualVerticalOffsetDip",
            settings.ManualVerticalOffsetDip,
            RegistryValueKind.DWord);
        key.SetValue(
            "TaskbarTopOffsetDip",
            settings.TaskbarTopOffsetDip,
            RegistryValueKind.DWord);
        key.SetValue("PlacementSettingsVersion", CurrentSettingsVersion, RegistryValueKind.DWord);
        key.DeleteValue(AutomaticMonitorKeyValueName, throwOnMissingValue: false);
        WriteNullableInteger(key, "CachedAutomaticOffsetDip", settings.CachedAutomaticOffsetDip);
        WriteNullableInteger(key, "CachedTaskbarWidthDip", settings.CachedTaskbarWidthDip);
        WriteNullableInteger(key, "CachedPlayerWidthDip", settings.CachedPlayerWidthDip);
        WriteNullableInteger(
            key,
            "CachedTaskbarAlignment",
            settings.CachedTaskbarAlignment is TaskbarAlignment alignment ? (int)alignment : null);
        if (!string.IsNullOrWhiteSpace(settings.CachedAutomaticMonitorKey))
        {
            key.SetValue(AutomaticMonitorKeyValueName, settings.CachedAutomaticMonitorKey, RegistryValueKind.String);
        }

        WriteScreenPlacements(key, settings.ScreenPlacements);
        WriteMonitorPlacements(key, settings.MonitorPlacements);
    }

    /// <summary>
    /// 按屏幕序号读取手动位置覆盖（Screen.&lt;n&gt;.Offset / .VerticalOffset / .TopOffset）。
    /// Reads per-screen placement overrides (Screen.&lt;n&gt;.Offset / .VerticalOffset / .TopOffset).
    /// </summary>
    private static ImmutableDictionary<int, ScreenPlacementState>? ReadScreenPlacements(SettingsStoreKey key)
    {
        var values = key.GetValueNames()
            .Where(name => name.StartsWith(ScreenValuePrefix, StringComparison.Ordinal))
            .ToArray();
        if (values.Length == 0)
        {
            return null;
        }

        var screens = values
            .Select(name => name.Substring(ScreenValuePrefix.Length))
            .Select(name => name.Split('.')[0])
            .Select(name => int.TryParse(name, out var parsed) ? parsed : 0)
            .Where(index => index > 0)
            .Distinct()
            .ToArray();
        if (screens.Length == 0)
        {
            return null;
        }

        var result = ImmutableDictionary.CreateBuilder<int, ScreenPlacementState>();
        foreach (var screenIndex in screens)
        {
            result[screenIndex] = new ScreenPlacementState(
                ReadInteger(key, ScreenValueName(screenIndex, "Offset"), 0),
                ReadInteger(key, ScreenValueName(screenIndex, "VerticalOffset"), 0),
                Math.Clamp(
                    ReadInteger(key, ScreenValueName(screenIndex, "TopOffset"), 0),
                    -20,
                    20));
        }

        return result.ToImmutable();
    }

    private static void WriteScreenPlacements(
        SettingsStoreKey key,
        ImmutableDictionary<int, ScreenPlacementState>? screenPlacements)
    {
        // 先清理全部按屏值再写入当前集合，避免已拔出屏幕的残留键越积越多。
        // Remove every per-screen value before writing so keys of unplugged screens
        // cannot accumulate.
        foreach (var name in key.GetValueNames()
                     .Where(name => name.StartsWith(ScreenValuePrefix, StringComparison.Ordinal))
                     .ToArray())
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }

        if (screenPlacements is null)
        {
            return;
        }

        foreach (var pair in screenPlacements)
        {
            if (pair.Key <= 0)
            {
                continue;
            }

            key.SetValue(ScreenValueName(pair.Key, "Offset"), pair.Value.ManualOffsetDip, RegistryValueKind.DWord);
            key.SetValue(ScreenValueName(pair.Key, "VerticalOffset"), pair.Value.ManualVerticalOffsetDip, RegistryValueKind.DWord);
            key.SetValue(ScreenValueName(pair.Key, "TopOffset"), pair.Value.TaskbarTopOffsetDip, RegistryValueKind.DWord);
        }
    }

    private static ImmutableDictionary<string, ScreenPlacementState>? ReadMonitorPlacements(SettingsStoreKey key)
    {
        if (key.GetValue(MonitorPlacementsValueName) is not string json)
        {
            return null;
        }

        try
        {
            var placements = JsonSerializer.Deserialize<Dictionary<string, ScreenPlacementState>>(json);
            return placements?.Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
                .ToImmutableDictionary(pair => pair.Key, pair => pair.Value with
                {
                    TaskbarTopOffsetDip = Math.Clamp(pair.Value.TaskbarTopOffsetDip, -20, 20)
                }, StringComparer.Ordinal);
        }
        catch (JsonException exception)
        {
            DiagnosticsLogService.Write("monitor-placement-settings-read", exception);
            return null;
        }
    }

    private static void WriteMonitorPlacements(
        SettingsStoreKey key, ImmutableDictionary<string, ScreenPlacementState>? placements)
    {
        if (placements is null || placements.Count == 0)
        {
            key.DeleteValue(MonitorPlacementsValueName, throwOnMissingValue: false);
            return;
        }

        key.SetValue(MonitorPlacementsValueName, JsonSerializer.Serialize(placements), RegistryValueKind.String);
    }

    private static string ScreenValueName(int screenIndex, string field) =>
        $"{ScreenValuePrefix}{screenIndex}.{field}";

    private static bool ReadBoolean(
        SettingsStoreKey? currentKey,
        string name,
        bool defaultValue)
    {
        return currentKey?.GetValue(name) is int value
            ? value != 0
            : defaultValue;
    }

    private static int ReadInteger(
        SettingsStoreKey? currentKey,
        string name,
        int defaultValue)
    {
        return currentKey?.GetValue(name) is int value
            ? value
            : defaultValue;
    }

    private static int? ReadNullableInteger(
        SettingsStoreKey? currentKey,
        string name)
    {
        return currentKey?.GetValue(name) is int value
            ? value
            : null;
    }

    private static TaskbarAlignment? ReadTaskbarAlignment(
        SettingsStoreKey? currentKey,
        string name)
    {
        return ReadNullableInteger(currentKey, name) is int value &&
            Enum.IsDefined(typeof(TaskbarAlignment), value)
                ? (TaskbarAlignment)value
                : null;
    }

    private static bool HasMissingValues(SettingsStoreKey key)
    {
        return key.GetValue("AutomaticPlacement") is not int ||
            key.GetValue("PositionLocked") is not int ||
            key.GetValue("ManualOffsetDip") is not int ||
            key.GetValue("TaskbarTopOffsetDip") is not int ||
            key.GetValue("PlacementSettingsVersion") is not int;
    }

    private static void WriteNullableInteger(SettingsStoreKey key, string name, int? value)
    {
        if (value.HasValue)
        {
            key.SetValue(name, value.Value, RegistryValueKind.DWord);
        }
        else
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }
    }
}
