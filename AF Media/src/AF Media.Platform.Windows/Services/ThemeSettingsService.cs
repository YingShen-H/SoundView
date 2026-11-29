using Microsoft.Win32;
using AFMedia.Models;

namespace AFMedia.Services;

/// <summary>
/// 负责主题模式和增强可读性设置的注册表读取、校验与保存。
/// Owns registry loading, validation, and persistence for theme and readability settings.
/// </summary>
public static class ThemeSettingsService
{

    public static ThemeSettings Load()
    {
        try
        {
            using var key = SettingsStoreKey.Open(writable: false);
            if (key is null)
            {
                return ThemeSettings.Default;
            }

            var mode = key.GetValue("TaskbarForegroundMode") is int modeValue &&
                Enum.IsDefined(typeof(TaskbarForegroundMode), modeValue)
                    ? (TaskbarForegroundMode)modeValue
                    : ThemeSettings.Default.TaskbarForegroundMode;
            var menuThemeMode = key.GetValue("MenuThemeMode") is int menuThemeModeValue &&
                Enum.IsDefined(typeof(MenuThemeMode), menuThemeModeValue)
                    ? (MenuThemeMode)menuThemeModeValue
                    : ThemeSettings.Default.MenuThemeMode;
            var enhancedReadability = key.GetValue("EnhancedTaskbarReadability") switch
            {
                int value => value != 0,
                long value => value != 0,
                _ => ThemeSettings.Default.EnhancedReadability
            };
            var enableMenuBackdrop = key.GetValue("MenuBackdropEnabled") switch
            {
                int value => value != 0,
                long value => value != 0,
                _ => ThemeSettings.Default.EnableMenuBackdrop
            };

            return new ThemeSettings(mode, menuThemeMode, enhancedReadability, enableMenuBackdrop);
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("theme-settings-read", exception);
            return ThemeSettings.Default;
        }
    }

    public static void Save(ThemeSettings settings)
    {
        using var key = SettingsStoreKey.Open(writable: true)!;
        key.SetValue(
            "TaskbarForegroundMode",
            (int)settings.TaskbarForegroundMode,
            RegistryValueKind.DWord);
        key.SetValue(
            "MenuThemeMode",
            (int)settings.MenuThemeMode,
            RegistryValueKind.DWord);
        key.SetValue(
            "EnhancedTaskbarReadability",
            settings.EnhancedReadability ? 1 : 0,
            RegistryValueKind.DWord);
        key.SetValue(
            "MenuBackdropEnabled",
            settings.EnableMenuBackdrop ? 1 : 0,
            RegistryValueKind.DWord);
    }
}
