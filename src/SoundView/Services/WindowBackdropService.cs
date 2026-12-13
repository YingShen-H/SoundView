using System.Runtime.InteropServices;
using SoundView.Core.Configuration;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;
using Windows.UI;
using SoundView.Shared;

namespace SoundView.App.Services;

/// <summary>
/// Window backdrop service. A borderless Win32 window is kept on the normal DWM composition
/// path so the desktop material remains live instead of being a stale screenshot. The caller
/// keeps its captured-image path as a compatibility fallback for systems where DWM rejects the
/// backdrop attribute.
/// </summary>
internal static class WindowBackdropService
{
    private const int DwmWindowAttributeSystemBackdropType = 38;
    private const int DwmSystemBackdropNone = 1;
    private const int DwmSystemBackdropTransientWindow = 3;
    private const int WindowCompositionAttributeAccentPolicy = 19;
    private const int AccentDisabled = 0;
    private const int AccentEnableAcrylicBlurBehind = 4;

    internal static bool IsSupported => SystemBackdropPolicy.Capture().NativeEffectsAllowed;
    internal static bool IsNativeBackdropApplied { get; private set; }

    internal enum NativeBackdropStrategy
    {
        AccentAcrylic,
        DesktopAcrylic,
        DwmTransient,
    }

    internal static IReadOnlyList<NativeBackdropStrategy> GetNativeBackdropApplicationOrder() =>
    [
        NativeBackdropStrategy.DesktopAcrylic,
        NativeBackdropStrategy.AccentAcrylic,
        NativeBackdropStrategy.DwmTransient,
    ];

    internal static bool Apply(
        Window window,
        bool isEnabled,
        ElementTheme theme,
        int blurRadius,
        BackdropMaterialMode materialMode,
        SystemBackdropPolicy? policy = null)
    {
        policy ??= SystemBackdropPolicy.Capture();
        var handle = WindowNative.GetWindowHandle(window);
        if (handle == IntPtr.Zero)
        {
            IsNativeBackdropApplied = false;
            return false;
        }

        if (!isEnabled || !policy.NativeEffectsAllowed)
        {
            DiagnosticsLogService.Write(
                isEnabled ? "backdrop-system-effects-disabled" : "backdrop-disabled",
                details: $"Enabled={isEnabled};Theme={theme};Strength={blurRadius};Mode={materialMode};{policy}");
            window.SystemBackdrop = null;
            Remove(handle);
            IsNativeBackdropApplied = false;
            return false;
        }

        // WinUI must own a SystemBackdrop so its hidden XAML island stays transparent.
        // Clearing only the application's root brush leaves an opaque island behind it.
        foreach (var strategy in GetNativeBackdropApplicationOrder())
        {
            if (!TryApplyNativeBackdrop(strategy, window, handle, theme, blurRadius, materialMode))
            {
                window.SystemBackdrop = null;
                Remove(handle);
                continue;
            }

            IsNativeBackdropApplied = true;
            DiagnosticsLogService.Write(
                "backdrop-applied",
                details: $"Method={strategy};ApiAccepted=True;SystemAllowsNative=True;Theme={theme};Strength={blurRadius};Mode={materialMode};{policy}");
            return true;
        }

        window.SystemBackdrop = null;
        Remove(handle);
        IsNativeBackdropApplied = false;
        DiagnosticsLogService.Write(
            "backdrop-snapshot-fallback",
            details: $"Reason=native-api-rejected;Theme={theme};Strength={blurRadius};Mode={materialMode};{policy}");
        return false;
    }

    private static bool TryApplyNativeBackdrop(
        NativeBackdropStrategy strategy,
        Window window,
        IntPtr handle,
        ElementTheme theme,
        int blurRadius,
        BackdropMaterialMode materialMode)
    {
        if (strategy != NativeBackdropStrategy.DesktopAcrylic &&
            window.SystemBackdrop is not NativeWindowBackdrop)
        {
            // The native fallbacks also need WinUI's transparent island surface.
            window.SystemBackdrop = new NativeWindowBackdrop();
        }

        return strategy switch
        {
            NativeBackdropStrategy.AccentAcrylic => TryApplyAccentAcrylic(
                handle,
                theme,
                blurRadius,
                materialMode),
            NativeBackdropStrategy.DesktopAcrylic => TryApplyAcrylicController(
                window,
                theme,
                blurRadius,
                materialMode),
            NativeBackdropStrategy.DwmTransient => TryApplyDwmTransientBackdrop(handle),
            _ => false,
        };
    }

    private sealed class NativeWindowBackdrop : SystemBackdrop { }

    private static bool TryApplyDwmTransientBackdrop(IntPtr handle)
    {
        var backdropType = DwmSystemBackdropTransientWindow;
        if (DwmSetWindowAttribute(
                handle,
                DwmWindowAttributeSystemBackdropType,
                ref backdropType,
                sizeof(int)) != 0)
        {
            return false;
        }

        var margins = new Margins(-1, -1, -1, -1);
        return DwmExtendFrameIntoClientArea(handle, ref margins) == 0;
    }

    internal static bool ShouldUseSnapshotFallback(
        bool isBackdropEnabled,
        bool isNativeBackdropApplied,
        SystemBackdropPolicy? policy = null) => isBackdropEnabled && !isNativeBackdropApplied
            && policy?.SnapshotFallbackAllowed != false;

    internal static bool ShouldUseVariableRadiusBackdrop(
        bool isBackdropEnabled,
        SystemBackdropPolicy? policy = null) =>
        isBackdropEnabled && policy?.SnapshotFallbackAllowed != false;

    internal static bool ShouldUseLiveBackdropRefresh(
        bool isBackdropEnabled,
        SystemBackdropPolicy? policy = null) =>
        ShouldUseVariableRadiusBackdrop(isBackdropEnabled, policy)
        && !(policy?.EnergySaverStatus > 0)
        && policy?.RemoteSession != true;

    internal static void EnsureTransparentIsland(Window window, bool isEnabled)
    {
        var handle = WindowNative.GetWindowHandle(window);
        IsNativeBackdropApplied = false;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        Remove(handle);
        if (!isEnabled)
        {
            window.SystemBackdrop = null;
            return;
        }

        if (window.SystemBackdrop is not NativeWindowBackdrop)
        {
            window.SystemBackdrop = new NativeWindowBackdrop();
        }
    }

    private static bool TryApplyAccentAcrylic(
        IntPtr handle,
        ElementTheme theme,
        int blurRadius,
        BackdropMaterialMode materialMode)
    {
        if (!SetAccentState(
                handle,
                AccentEnableAcrylicBlurBehind,
                BuildAccentColor(theme, blurRadius, materialMode)))
        {
            DiagnosticsLogService.Write("backdrop-accent-failed");
            return false;
        }

        var margins = new Margins(-1, -1, -1, -1);
        if (DwmExtendFrameIntoClientArea(handle, ref margins) != 0)
        {
            _ = SetAccentState(handle, AccentDisabled, 0);
            DiagnosticsLogService.Write("backdrop-accent-extend-failed");
            return false;
        }

        return true;
    }

    private static bool TryApplyAcrylicController(
        Window window,
        ElementTheme theme,
        int blurRadius,
        BackdropMaterialMode materialMode)
    {
        try
        {
            if (!DesktopAcrylicController.IsSupported())
            {
                DiagnosticsLogService.Write("backdrop-acrylic-unsupported");
                return false;
            }

            if (window.SystemBackdrop is AcrylicPanelBackdrop backdrop)
            {
                backdrop.Update(theme, blurRadius, materialMode);
            }
            else
            {
                var handle = WindowNative.GetWindowHandle(window);
                Remove(handle);
                var margins = new Margins(-1, -1, -1, -1);
                _ = DwmExtendFrameIntoClientArea(handle, ref margins);
                window.SystemBackdrop = new AcrylicPanelBackdrop(theme, blurRadius, materialMode);
            }

            return true;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("backdrop-acrylic-failed", exception);
            window.SystemBackdrop = null;
            return false;
        }
    }

    private static void Remove(IntPtr handle)
    {
        _ = SetAccentState(handle, AccentDisabled, 0);
        var backdropType = DwmSystemBackdropNone;
        _ = DwmSetWindowAttribute(
            handle,
            DwmWindowAttributeSystemBackdropType,
            ref backdropType,
            sizeof(int));

        var margins = new Margins(-1, -1, -1, -1);
        _ = DwmExtendFrameIntoClientArea(handle, ref margins);
    }

    internal static Brush CreateBackdropSurfaceBrush(ElementTheme actualTheme)
    {
        var color = actualTheme == ElementTheme.Light
            ? Color.FromArgb(0x00, 0xF9, 0xF9, 0xF9)
            : Color.FromArgb(0x00, 0x12, 0x16, 0x22);
        return new SolidColorBrush(color);
    }

    internal static byte GetBackdropSurfaceAlpha(ElementTheme actualTheme) => 0x00;

    internal static Brush? CreateFallbackSurfaceBrush()
    {
        return Application.Current?.Resources?["AcrylicInAppFillColorDefaultBrush"] as Brush;
    }

    internal static DesktopAcrylicKind GetAcrylicKind(BackdropMaterialMode materialMode)
    {
        return materialMode == BackdropMaterialMode.FrostedGlass
            ? DesktopAcrylicKind.Thin
            : DesktopAcrylicKind.Base;
    }

    internal static float GetAcrylicTintOpacity(int blurRadius)
    {
        return GetAcrylicTintOpacity(blurRadius, BackdropMaterialMode.Acrylic);
    }

    internal static float GetAcrylicTintOpacity(
        int blurRadius,
        BackdropMaterialMode materialMode)
    {
        var intensity = GetBlurIntensity(blurRadius);
        return materialMode == BackdropMaterialMode.FrostedGlass
            ? 0.01f + (0.12f * intensity)
            : 0.02f + (0.22f * intensity);
    }

    internal static float GetAcrylicLuminosityOpacity(int blurRadius)
    {
        return GetAcrylicLuminosityOpacity(blurRadius, BackdropMaterialMode.Acrylic);
    }

    internal static float GetAcrylicLuminosityOpacity(
        int blurRadius,
        BackdropMaterialMode materialMode)
    {
        var intensity = GetBlurIntensity(blurRadius);
        return materialMode == BackdropMaterialMode.FrostedGlass
            ? 0.04f + (0.12f * intensity)
            : 0.08f + (0.18f * intensity);
    }

    private static float GetBlurIntensity(int blurRadius)
    {
        return (Math.Clamp(blurRadius, 5, 60) - 5) / 55f;
    }

    internal static Color GetAcrylicTintColor(
        ElementTheme theme,
        BackdropMaterialMode materialMode)
    {
        if (materialMode == BackdropMaterialMode.FrostedGlass)
        {
            return theme == ElementTheme.Light
                ? Color.FromArgb(255, 239, 247, 255)
                : Color.FromArgb(255, 26, 38, 56);
        }

        return Colors.Black;
    }

    internal static uint BuildAccentColor(
        ElementTheme theme,
        int blurRadius,
        BackdropMaterialMode materialMode)
    {
        var color = materialMode == BackdropMaterialMode.FrostedGlass
            ? theme == ElementTheme.Light
                ? (R: (byte)239, G: (byte)247, B: (byte)255)
                : (R: (byte)26, G: (byte)38, B: (byte)56)
            : theme == ElementTheme.Light
                ? (R: (byte)249, G: (byte)249, B: (byte)249)
                : (R: (byte)18, G: (byte)22, B: (byte)34);
        // Accent's alpha is applied as a surface tint over the live blur. Keep it light enough
        // for desktop content to remain visible on compact panels; controls add their own
        // readability surfaces where needed.
        var alpha = materialMode == BackdropMaterialMode.FrostedGlass
            ? (byte)Math.Round(0x20 + (0x42 * GetBlurIntensity(blurRadius)))
            : (byte)Math.Round(0x35 + (0x55 * GetBlurIntensity(blurRadius)));
        return (uint)(alpha << 24 | color.B << 16 | color.G << 8 | color.R);
    }

    private static bool SetAccentState(IntPtr handle, int accentState, uint gradientColor)
    {
        var policy = new AccentPolicy
        {
            AccentState = accentState,
            AccentFlags = 0,
            GradientColor = gradientColor,
            AnimationId = 0,
        };
        var size = Marshal.SizeOf<AccentPolicy>();
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, pointer, fDeleteOld: false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WindowCompositionAttributeAccentPolicy,
                Data = pointer,
                SizeOfData = size,
            };
            return SetWindowCompositionAttribute(handle, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr windowHandle,
        int attribute,
        ref int value,
        int valueSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(
        IntPtr windowHandle,
        ref Margins margins);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowCompositionAttribute(
        IntPtr windowHandle,
        ref WindowCompositionAttributeData data);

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
        internal IntPtr Data;
        internal int SizeOfData;
    }

}
