using SoundView.Core.Configuration;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace SoundView.App.Services;

// A non-null SystemBackdrop keeps WinUI's hidden XAML island background transparent.
internal sealed class AcrylicPanelBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;
    private ElementTheme _theme;
    private int _blurRadius;
    private BackdropMaterialMode _materialMode;

    internal AcrylicPanelBackdrop(ElementTheme theme, int blurRadius, BackdropMaterialMode materialMode)
    {
        Update(theme, blurRadius, materialMode);
    }

    internal void Update(ElementTheme theme, int blurRadius, BackdropMaterialMode materialMode)
    {
        _theme = ResolveTheme(theme);
        _blurRadius = blurRadius;
        _materialMode = materialMode;

        if (_configuration is not null)
        {
            _configuration.Theme = _theme == ElementTheme.Light
                ? SystemBackdropTheme.Light
                : SystemBackdropTheme.Dark;
            PinInputActive();
        }

        ApplyRecipe();
        if (_controller is not null && _configuration is not null)
        {
            _controller.SetSystemBackdropConfiguration(_configuration);
        }
    }

    protected override void OnTargetConnected(
        ICompositionSupportsSystemBackdrop connectedTarget,
        XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);

        _configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        PinInputActive();
        _controller = new DesktopAcrylicController();
        try
        {
            ApplyRecipe();
            if (!_controller.AddSystemBackdropTarget(connectedTarget))
            {
                throw new InvalidOperationException("The system backdrop target rejected desktop acrylic.");
            }

            _controller.SetSystemBackdropConfiguration(_configuration);
        }
        catch
        {
            _controller.Dispose();
            _controller = null;
            _configuration = null;
            throw;
        }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop connectedTarget)
    {
        base.OnTargetDisconnected(connectedTarget);

        _controller?.RemoveSystemBackdropTarget(connectedTarget);
        _controller?.Dispose();
        _controller = null;
        _configuration = null;
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target,
        XamlRoot xamlRoot)
    {
        if (_controller is null || _configuration is null)
        {
            return;
        }

        _theme = _configuration.Theme switch
        {
            SystemBackdropTheme.Light => ElementTheme.Light,
            SystemBackdropTheme.Dark => ElementTheme.Dark,
            _ => ResolveTheme(ElementTheme.Default),
        };
        PinInputActive();
        ApplyRecipe();
        _controller.SetSystemBackdropConfiguration(_configuration);
    }

    private void PinInputActive()
    {
        if (_configuration is not null)
        {
            _configuration.IsInputActive = true;
        }
    }

    private void ApplyRecipe()
    {
        if (_controller is null)
        {
            return;
        }

        _controller.Kind = WindowBackdropService.GetAcrylicKind(_materialMode);
        _controller.TintColor = WindowBackdropService.GetAcrylicTintColor(_theme, _materialMode);
        _controller.TintOpacity = WindowBackdropService.GetAcrylicTintOpacity(_blurRadius, _materialMode);
        _controller.LuminosityOpacity = WindowBackdropService.GetAcrylicLuminosityOpacity(_blurRadius, _materialMode);
        _controller.FallbackColor = _theme == ElementTheme.Light
            ? Color.FromArgb(232, 243, 243, 243)
            : Color.FromArgb(232, 32, 32, 32);
    }

    private ElementTheme ResolveTheme(ElementTheme theme) => theme switch
    {
        ElementTheme.Light => ElementTheme.Light,
        ElementTheme.Dark => ElementTheme.Dark,
        _ => _configuration?.Theme switch
        {
            SystemBackdropTheme.Light => ElementTheme.Light,
            SystemBackdropTheme.Dark => ElementTheme.Dark,
            _ => Application.Current?.RequestedTheme == ApplicationTheme.Dark
                ? ElementTheme.Dark
                : ElementTheme.Light,
        },
    };
}
