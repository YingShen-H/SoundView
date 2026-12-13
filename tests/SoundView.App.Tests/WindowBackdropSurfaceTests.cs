using SoundView.App.Services;
using SoundView.Core.Configuration;
using Microsoft.UI.Xaml;

namespace SoundView.App.Tests;

/// <summary>
/// 面板表面刷的回归测试：避免半透明根表面与 DWM 材质重复合成出接缝；原生背板或截图回退负责提供背景。
/// Regression tests for the panel surface brush: avoid duplicate composition seams between a
/// translucent root and DWM material; the native backdrop or snapshot fallback supplies the background.
/// </summary>
public sealed class WindowBackdropSurfaceTests
{
    [Fact]
    public void NativeBackdropPrefersWinUiSystemBackdropToKeepIslandTransparent()
    {
        Assert.Equal(
            new[]
            {
                WindowBackdropService.NativeBackdropStrategy.DesktopAcrylic,
                WindowBackdropService.NativeBackdropStrategy.AccentAcrylic,
                WindowBackdropService.NativeBackdropStrategy.DwmTransient,
            },
            WindowBackdropService.GetNativeBackdropApplicationOrder());
    }

    [Fact]
    public void NativeBackdropSuccessSkipsSnapshotFallback()
    {
        Assert.False(WindowBackdropService.ShouldUseSnapshotFallback(
            isBackdropEnabled: true,
            isNativeBackdropApplied: true));
    }

    [Fact]
    public void EnabledBackdropUsesSnapshotFallbackWhenNativeApplicationFails()
    {
        Assert.True(WindowBackdropService.ShouldUseSnapshotFallback(
            isBackdropEnabled: true,
            isNativeBackdropApplied: false));
    }

    [Fact]
    public void DisabledBackdropDoesNotUseSnapshotFallback()
    {
        Assert.False(WindowBackdropService.ShouldUseSnapshotFallback(
            isBackdropEnabled: false,
            isNativeBackdropApplied: false));
    }

    [Fact]
    public void LightThemeSurfaceIsFullyTransparent()
    {
        Assert.Equal(0, WindowBackdropService.GetBackdropSurfaceAlpha(ElementTheme.Light));
    }

    [Fact]
    public void DarkThemeSurfaceIsFullyTransparent()
    {
        Assert.Equal(0, WindowBackdropService.GetBackdropSurfaceAlpha(ElementTheme.Dark));
    }

    [Fact]
    public void NativeAcrylicIntensityTracksBlurRadius()
    {
        Assert.Equal(0.02f, WindowBackdropService.GetAcrylicTintOpacity(5), 3);
        Assert.Equal(0.24f, WindowBackdropService.GetAcrylicTintOpacity(60), 3);
        Assert.Equal(0.08f, WindowBackdropService.GetAcrylicLuminosityOpacity(5), 3);
        Assert.Equal(0.26f, WindowBackdropService.GetAcrylicLuminosityOpacity(60), 3);
    }

    [Fact]
    public void NativeAcrylicIntensityClampsSliderBounds()
    {
        Assert.Equal(
            WindowBackdropService.GetAcrylicTintOpacity(5),
            WindowBackdropService.GetAcrylicTintOpacity(-100));
        Assert.Equal(
            WindowBackdropService.GetAcrylicLuminosityOpacity(60),
            WindowBackdropService.GetAcrylicLuminosityOpacity(100));
    }

    [Fact]
    public void NativeAcrylicIntensityIsMonotonic()
    {
        Assert.True(WindowBackdropService.GetAcrylicTintOpacity(30)
            > WindowBackdropService.GetAcrylicTintOpacity(20));
        Assert.True(WindowBackdropService.GetAcrylicLuminosityOpacity(30)
            > WindowBackdropService.GetAcrylicLuminosityOpacity(20));
    }

    [Fact]
    public void MaterialModeUsesDistinctNativeAcrylicKinds()
    {
        Assert.Equal(
            Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicKind.Base,
            WindowBackdropService.GetAcrylicKind(BackdropMaterialMode.Acrylic));
        Assert.Equal(
            Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicKind.Thin,
            WindowBackdropService.GetAcrylicKind(BackdropMaterialMode.FrostedGlass));
    }

    [Fact]
    public void FrostedGlassUsesLighterMaterialProfile()
    {
        Assert.True(
            WindowBackdropService.GetAcrylicTintOpacity(60, BackdropMaterialMode.FrostedGlass)
            < WindowBackdropService.GetAcrylicTintOpacity(50, BackdropMaterialMode.Acrylic));
        Assert.True(
            WindowBackdropService.GetAcrylicLuminosityOpacity(60, BackdropMaterialMode.FrostedGlass)
            < WindowBackdropService.GetAcrylicLuminosityOpacity(50, BackdropMaterialMode.Acrylic));
        Assert.NotEqual(
            WindowBackdropService.BuildAccentColor(
                ElementTheme.Light,
                28,
                BackdropMaterialMode.Acrylic),
            WindowBackdropService.BuildAccentColor(
                ElementTheme.Light,
                28,
                BackdropMaterialMode.FrostedGlass));
    }

    [Fact]
    public void MaterialProfileClampsSliderBounds()
    {
        Assert.Equal(
            WindowBackdropService.GetAcrylicTintOpacity(5, BackdropMaterialMode.FrostedGlass),
            WindowBackdropService.GetAcrylicTintOpacity(-100, BackdropMaterialMode.FrostedGlass));
        Assert.Equal(
            WindowBackdropService.GetAcrylicLuminosityOpacity(60, BackdropMaterialMode.FrostedGlass),
            WindowBackdropService.GetAcrylicLuminosityOpacity(100, BackdropMaterialMode.FrostedGlass));
    }
    [Fact]
    public void VariableRadiusBackdropAndLiveRefreshFollowSystemPolicy()
    {
        var normalPolicy = new SoundView.Shared.SystemBackdropPolicy(true, true, false, 0, false);
        var energySaverPolicy = normalPolicy with { EnergySaverStatus = 1 };
        var highContrastPolicy = normalPolicy with { HighContrast = true };

        Assert.True(WindowBackdropService.ShouldUseVariableRadiusBackdrop(true, normalPolicy));
        Assert.True(WindowBackdropService.ShouldUseLiveBackdropRefresh(true, normalPolicy));
        Assert.True(WindowBackdropService.ShouldUseVariableRadiusBackdrop(true, energySaverPolicy));
        Assert.False(WindowBackdropService.ShouldUseLiveBackdropRefresh(true, energySaverPolicy));
        Assert.False(WindowBackdropService.ShouldUseVariableRadiusBackdrop(true, highContrastPolicy));
        Assert.False(WindowBackdropService.ShouldUseLiveBackdropRefresh(true, highContrastPolicy));
    }
}
