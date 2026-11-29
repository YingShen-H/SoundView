using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using AFMedia.Models;
using SoundView.Shared;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace AFMedia.Services;

/// <summary>
/// Windows 11 亚克力背板的探测与应用；不支持时由调用方回退到纯色背景。
/// 这里用 Acrylic 而不是 Mica：Mica 只把壁纸的色调揉进窗口、不显示壁纸内容，面板看起来
/// 接近实心；Acrylic 会把窗口后面的画面模糊后透出来，观感对齐 Windows 11 快速设置面板。
/// Detects and applies the Windows 11 acrylic backdrop; callers fall back to a solid surface
/// when unsupported. Acrylic is used instead of Mica because Mica only folds the wallpaper's
/// tint into the window and never shows its content, which reads as nearly opaque, whereas
/// acrylic blurs and reveals what sits behind the window the way the Windows 11 quick settings
/// panel does.
/// </summary>
internal static class MenuBackdropService
{
    private const int DwmWindowAttributeSystemBackdropType = 38;
    private const int DwmSystemBackdropNone = 1;
    private const int WindowCompositionAttributeAccentPolicy = 19;
    private const int AccentDisabled = 0;
    private const int AccentEnableAcrylicBlurBehind = 4;
    private static readonly ConditionalWeakTable<Window, BackdropLogState> LastLogStates = new();

    internal static bool IsSupported => WindowBackdrop.IsSupported(WindowBackdropType.Acrylic);

    internal static bool ShouldEnable(
        ThemeSettings theme,
        bool isHighContrast,
        SystemBackdropPolicy? policy = null) =>
        theme.EnableMenuBackdrop && !isHighContrast &&
        (policy ?? SystemBackdropPolicy.Capture()).NativeEffectsAllowed && IsSupported;

    internal static string? GetStatusResourceKey(
        ThemeSettings theme,
        bool isHighContrast,
        SystemBackdropPolicy policy,
        bool? nativeSupported = null,
        bool apiAccepted = true)
    {
        if (!theme.EnableMenuBackdrop) return null;
        if (isHighContrast || policy.HighContrast) return "Settings.Appearance.BackdropHighContrast";
        if (!policy.TransparencyEnabled) return "Settings.Appearance.BackdropTransparencyDisabled";
        if (policy.EnergySaverStatus > 0) return "Settings.Appearance.BackdropEnergySaver";
        if (policy.RemoteSession) return "Settings.Appearance.BackdropRemoteSession";
        if (!policy.AdvancedEffectsEnabled) return "Settings.Appearance.BackdropEffectsDisabled";
        return !(nativeSupported ?? IsSupported) || !apiAccepted
            ? "Settings.Appearance.BackdropUnavailable"
            : null;
    }

    internal static bool Apply(
        Window window,
        bool enabled,
        bool useLightTheme,
        SystemBackdropPolicy? policy = null)
    {
        var effectivePolicy = policy ?? SystemBackdropPolicy.Capture();
        enabled &= effectivePolicy.NativeEffectsAllowed;
        var handle = new WindowInteropHelper(window).Handle;

        if (!enabled)
        {
            ConfigureWindowChrome(window, useBackdrop: false);
            if (handle != nint.Zero)
            {
                SetAccentState(handle, AccentDisabled, 0);
                RemoveDwmBackdrop(handle);
            }

            WindowBackdrop.RemoveBackdrop(window);
            LogResult(window, effectivePolicy, false, useLightTheme,
                effectivePolicy.NativeEffectsAllowed ? "disabled-or-unsupported" : effectivePolicy.Reason);

            return false;
        }

        // Do not set FluentWindow.WindowBackdropType here. WPF-UI handles that
        // dependency property by rebuilding WindowChrome, which can reuse a
        // Freezable with the wrong inheritance context when the window is loaded.
        // Calling the backdrop API directly avoids the exception and preserves
        // normal title-bar hit testing and dragging.
        // WPF's own composition background must still be cleared first; otherwise
        // it can cover the DWM backdrop even though ApplyBackdrop reports success.
        if (handle == nint.Zero || !WindowBackdrop.RemoveBackground(window))
        {
            LogResult(window, effectivePolicy, false, useLightTheme, "surface-unavailable");
            return false;
        }

        // The transient system backdrop follows Windows' inactive-material policy and can
        // become an opaque or empty surface after WM_ACTIVATE. Clear it and use the legacy
        // acrylic policy directly; that policy keeps sampling behind the window after it
        // loses focus. Leave FluentWindow.WindowBackdropType at None so WPF-UI does not
        // rebuild WindowChrome during a focus change.
        RemoveDwmBackdrop(handle);
        ConfigureWindowChrome(window, useBackdrop: false);
        if (!SetAccentState(
                handle,
                AccentEnableAcrylicBlurBehind,
                BuildAccentColor(useLightTheme)))
        {
            LogResult(window, effectivePolicy, false, useLightTheme,
                $"native-api-rejected;Win32Error={Marshal.GetLastWin32Error()}");
            return false;
        }

        try
        {
            if (useLightTheme)
            {
                WindowBackgroundManager.RemoveDarkThemeFromWindow(window);
            }
            else
            {
                WindowBackgroundManager.ApplyDarkThemeToWindow(window);
            }
        }
        catch (InvalidOperationException)
        {
            // The backdrop itself is usable even if the optional dark-mode hint
            // cannot be applied on a particular Windows build.
        }

        LogResult(window, effectivePolicy, true, useLightTheme, "native-request-accepted");
        return true;
    }

    private static void LogResult(
        Window window,
        SystemBackdropPolicy policy,
        bool apiAccepted,
        bool light,
        string reason)
    {
        // Repositioning/resizing can refresh the backdrop on every frame. Record only
        // meaningful transitions, and never equate API acceptance with visible glass.
        var details = $"Window={window.GetType().Name};Method=AccentAcrylic;" +
            $"ApiAccepted={apiAccepted};Light={light};Result={reason};{policy}";
        var state = LastLogStates.GetValue(window, static _ => new BackdropLogState());
        if (state.Details == details) return;
        state.Details = details;
        DiagnosticsLogService.Write("menu-backdrop", details: details);
    }

    private sealed class BackdropLogState
    {
        internal string? Details;
    }

    private static void RemoveDwmBackdrop(nint handle)
    {
        var backdropType = DwmSystemBackdropNone;
        _ = DwmSetWindowAttribute(
            handle,
            DwmWindowAttributeSystemBackdropType,
            ref backdropType,
            sizeof(int));

        var margins = new Margins(0, 0, 0, 0);
        _ = DwmExtendFrameIntoClientArea(handle, ref margins);
    }

    private static void ConfigureWindowChrome(Window window, bool useBackdrop)
    {
        if (window is not FluentWindow)
        {
            return;
        }

        var chrome = WindowChrome.GetWindowChrome(window);
        if (chrome is not null && !chrome.IsFrozen)
        {
            // FluentWindow initially creates this Freezable with a near-zero glass
            // frame. Mutating the existing instance avoids replacing its inheritance
            // context, which is what caused the previous Freezable exception.
            chrome.GlassFrameThickness = useBackdrop
                ? new Thickness(-1)
                : new Thickness(0.00001);
        }
    }

    private static uint BuildAccentColor(bool useLightTheme)
    {
        var color = useLightTheme
            ? (R: (byte)249, G: (byte)249, B: (byte)249)
            : (R: (byte)32, G: (byte)33, B: (byte)36);

        // SetWindowCompositionAttribute expects ABGR, not the WPF ARGB layout.
        // Keep enough color for readability while leaving the blurred scene visible.
        const byte alpha = 0xB0;
        return (uint)(alpha << 24 | color.B << 16 | color.G << 8 | color.R);
    }

    private static bool SetAccentState(nint handle, int accentState, uint gradientColor)
    {
        var policy = new AccentPolicy
        {
            AccentState = accentState,
            AccentFlags = 0,
            GradientColor = gradientColor,
            AnimationId = 0
        };
        var policySize = Marshal.SizeOf<AccentPolicy>();
        var policyPointer = Marshal.AllocHGlobal(policySize);
        try
        {
            Marshal.StructureToPtr(policy, policyPointer, fDeleteOld: false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WindowCompositionAttributeAccentPolicy,
                Data = policyPointer,
                SizeOfData = policySize
            };
            return SetWindowCompositionAttribute(handle, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(policyPointer);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowCompositionAttribute(
        nint window,
        ref WindowCompositionAttributeData data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        nint window,
        int attribute,
        ref int value,
        int valueSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(
        nint window,
        ref Margins margins);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins(int left, int right, int top, int bottom)
    {
        internal int Left = left;
        internal int Right = right;
        internal int Top = top;
        internal int Bottom = bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        internal int AccentState;
        internal int AccentFlags;
        internal uint GradientColor;
        internal int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        internal int Attribute;
        internal nint Data;
        internal int SizeOfData;
    }
}
