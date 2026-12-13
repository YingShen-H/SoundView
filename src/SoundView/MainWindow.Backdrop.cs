using Microsoft.UI.Dispatching;
using SoundView.Shared;
using SoundView.App.Services;
using SoundView.App.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace SoundView.App;

public sealed partial class MainWindow
{
    private readonly BackdropPolicyMonitor _backdropPolicyMonitor;
    private int _backdropRefreshQueued;
    private bool _isWindowClosed;
    private int _panelOperationVersion;
    private bool _panelOperationPending;
    private bool _snapshotWindowHidden;
    private RectInt32 _snapshotWindowRect;
    private CancellationTokenSource? _snapshotCaptureCancellation;
    private int _snapshotCaptureVersion;
    private int _snapshotImageRequestVersion;
    private Storyboard? _snapshotTransition;
    private CancellationTokenSource? _blurUpdateCancellation;
    private int _blurUpdateVersion;
    private bool _blurUpdatePendingAfterCapture;
    private readonly HashSet<string> _pendingSnapshotFiles = [];
    private static readonly TimeSpan HeaderContrastPollInterval = TimeSpan.FromMilliseconds(220);
    private readonly SnapshotCaptureSchedule _snapshotCaptureSchedule = new();
    private RectInt32? _snapshotCaptureBounds;
    private DispatcherQueueTimer? _headerContrastTimer;
    private int _headerContrastSampleInProgress;
    private bool _useLightHeaderLeftForeground;
    private bool _useLightHeaderRightForeground;
    private double _pureWhiteContrastFactor = 1.0;

    private void OnBackdropPolicyChanged(object? sender, EventArgs args)
    {
        if (Interlocked.Exchange(ref _backdropRefreshQueued, 1) != 0) return;
        if (_dispatcherQueue?.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _backdropRefreshQueued, 0);
            if (!_isWindowClosed) ApplyWindowBackdrop();
        }) != true)
        {
            Interlocked.Exchange(ref _backdropRefreshQueued, 0);
        }
    }

    private bool ShouldUseSnapshotBackdrop() =>
        !_isWindowClosed && WindowBackdropService.ShouldUseSnapshotFallback(
            LiveRouteState.IsWindowBackdropEnabled,
            WindowBackdropService.IsNativeBackdropApplied,
            _backdropPolicyMonitor.Current);

    private bool HasSnapshotCovering(RectInt32 target) =>
        DesktopSnapshotImage.Source is not null
        && _snapshotCaptureBounds is { } captureBounds
        && SnapshotViewportGeometry.Contains(captureBounds, target);

    private void ApplyWindowBackdrop()
    {
        if (_isWindowClosed) return;
        var policy = _backdropPolicyMonitor.Current;
        SettingsView.SetBackdropPolicy(policy);
        if (WindowBackdropService.Apply(this, LiveRouteState.IsWindowBackdropEnabled,
                RootSurface.ActualTheme, LiveRouteState.PanelBlurRadius,
                LiveRouteState.BackdropMaterialMode, policy))
        {
            ClearDesktopSnapshotBackdrop();
            // A transparent SolidColorBrush can make WinUI's custom popup surface opaque.
            // Keep the verified native path's null brush so live DWM remains visible.
            RootSurface.Background = null;
            RequestHeaderBackdropContrastUpdate();
            return;
        }

        if (ShouldUseSnapshotBackdrop())
        {
            UpdateSnapshotSurface();
            if (_snapshotCaptureSchedule.Request(
                    _panelOperationPending, !_isHiddenToTray, DesktopSnapshotImage.Source is not null)
                && NativeMethods.IsWindowVisible(_windowHandle))
            {
                _ = RunPanelTaskAsync(RefreshSnapshotForCurrentPanelAsync);
            }
            else if (DesktopSnapshotImage.Source is not null)
            {
                RequestBlurUpdate();
            }
            RequestHeaderBackdropContrastUpdate();
            return;
        }

        ClearDesktopSnapshotBackdrop();
        RootSurface.Background = WindowBackdropService.CreateFallbackSurfaceBrush();
        RequestHeaderBackdropContrastUpdate();
    }

    // Public/event entry points discard only this fault-observing wrapper, never a raw
    // async capture. A graphics/decoder failure must not become an async-void crash.
    private async Task RunPanelTaskAsync(Func<Task> operation)
    {
        try { await operation(); }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("backdrop-panel-operation-failed", exception);
        }
    }

    private int BeginPanelPreparation()
    {
        var operation = ++_panelOperationVersion;
        _panelOperationPending = true;
        CancelPendingSnapshotCapture();
        CancelPendingBlurUpdate();
        StopDeactivationMonitor();
        StopPanelAnimation(snapToTarget: false);
        _visibilityMotion = PanelVisibilityMotion.None;
        return operation;
    }

    private bool IsCurrentPanelOperation(int operation) =>
        !_isWindowClosed && operation == _panelOperationVersion && !_isHiddenToTray;

    private void CompletePanelPreparation(int operation)
    {
        if (_isWindowClosed || operation != _panelOperationVersion) return;
        _panelOperationPending = false;
        RestoreWindowAfterSnapshotCapture();
        if (!_isHiddenToTray)
        {
            StartDeactivationMonitor();
            if (_resizePendingDuringVisibilityMotion && _visibilityMotion == PanelVisibilityMotion.None)
            {
                _resizePendingDuringVisibilityMotion = false;
                if (_panelAnimator?.IsRunning != true)
                {
                    QueueDpiLayoutRefresh();
                }
            }
        }
        if (_blurUpdatePendingAfterCapture)
        {
            _blurUpdatePendingAfterCapture = false;
            RequestBlurUpdate();
        }
        if (_snapshotCaptureSchedule.CompletePreparation(
                ShouldUseSnapshotBackdrop(), !_isHiddenToTray, DesktopSnapshotImage.Source is not null))
        {
            // A native -> fallback transition may arrive while a canceled capture is
            // unwinding. Consume only that new request; a failed capture alone never retries.
            _ = RunPanelTaskAsync(RefreshSnapshotForCurrentPanelAsync);
        }
    }

    private async Task RefreshSnapshotForCurrentPanelAsync()
    {
        var operation = BeginPanelPreparation();
        try
        {
            await CaptureDesktopSnapshotAsync(GetCurrentWindowRect());
        }
        finally
        {
            CompletePanelPreparation(operation);
        }
    }

    private void ClearDesktopSnapshotBackdrop()
    {
        _snapshotCaptureSchedule.Clear();
        ++_snapshotImageRequestVersion;
        CancelPendingSnapshotCapture();
        CancelPendingBlurUpdate();
        _snapshotTransition?.Stop();
        _snapshotTransition = null;
        DesktopSnapshotImage.Source = null;
        PendingDesktopSnapshotImage.Source = null;
        PendingDesktopSnapshotImage.Opacity = 0;
        DesktopSnapshotImage.Width = double.NaN;
        DesktopSnapshotImage.Height = double.NaN;
        PendingDesktopSnapshotImage.Width = double.NaN;
        PendingDesktopSnapshotImage.Height = double.NaN;
        DesktopSnapshotImage.Visibility = Visibility.Collapsed;
        PendingDesktopSnapshotImage.Visibility = Visibility.Collapsed;
        DesktopSnapshotTint.Visibility = Visibility.Collapsed;
        AppWindow.Changed -= OnSnapshotViewportChanged;
        RootSurface.SizeChanged -= OnSnapshotViewportSizeChanged;
        _snapshotCaptureBounds = null;
        DesktopSnapshotHost.Clip = null;
        DeletePendingSnapshotFiles();
        DesktopSnapshotService.ReleaseSnapshot();
        if (!_panelOperationPending) RestoreWindowAfterSnapshotCapture();
    }

    private async Task CaptureDesktopSnapshotAsync(RectInt32 target)
    {
        if (!ShouldUseSnapshotBackdrop()) return;
        _snapshotCaptureSchedule.CaptureStarted();
        UpdateSnapshotSurface();
        CancelPendingSnapshotCapture();
        CancelPendingBlurUpdate();
        var version = ++_snapshotCaptureVersion;
        var cancellation = new CancellationTokenSource();
        _snapshotCaptureCancellation = cancellation;
        var radius = LiveRouteState.PanelBlurRadius;
        // Refreshing route rows can grow a freshly reopened panel after this capture.
        // Include the taskbar as well: the reveal animation starts below its resting
        // rectangle. Crop the selected monitor's strip by screen coordinates as the
        // window grows or switches from above to below a media-widget anchor.
        var captureBounds = SnapshotViewportGeometry.GetCaptureRegion(target, _panelDisplayArea?.OuterBounds);
        string? path = null;
        try
        {
            if (!_snapshotWindowHidden)
            {
                _snapshotWindowRect = GetCurrentWindowRect();
                _snapshotWindowHidden = true;
                // Keep the HWND alive outside every monitor. Unlike Hide/Show, parking
                // does not replay the native backdrop's opaque fade-in when restored.
                var wasNativeVisible = NativeMethods.IsWindowVisible(_windowHandle);
                ParkOffscreen();
                // A freshly created HWND can already be invisible. Parking does not show
                // it, so the eventual reveal must still call AppWindow.Show in that case.
                if (!wasNativeVisible) _isParkedOffscreen = false;
            }
            path = await DesktopSnapshotService.CaptureFileAsync(captureBounds, radius, cancellation.Token);
            if (path is null)
            {
                DiagnosticsLogService.Write("backdrop-snapshot-capture-failed",
                    details: $"Bounds={FormatRect(captureBounds)};Viewport={FormatRect(target)};{_backdropPolicyMonitor.Current}");
                return;
            }
            var image = await DecodeSnapshotImageAsync(path, cancellation.Token);
            if (version != _snapshotCaptureVersion || !ShouldUseSnapshotBackdrop()
                || _isHiddenToTray || _isWindowClosed) return;

            ++_snapshotImageRequestVersion;
            _snapshotTransition?.Stop();
            _snapshotTransition = null;
            PendingDesktopSnapshotImage.Source = null;
            PendingDesktopSnapshotImage.Opacity = 0;
            SetSnapshotImageBounds(captureBounds, target);
            DesktopSnapshotImage.Source = image;
            DesktopSnapshotImage.Opacity = 1;
            UpdateSnapshotSurface();
            RequestHeaderBackdropContrastUpdate(target);
            _blurUpdatePendingAfterCapture |= radius != LiveRouteState.PanelBlurRadius;
            DiagnosticsLogService.Write("backdrop-snapshot-ready",
                details: $"Bounds={FormatRect(captureBounds)};Viewport={FormatRect(target)};Strength={radius};{_backdropPolicyMonitor.Current}");
        }
        catch (OperationCanceledException) { }
        finally
        {
            DesktopSnapshotService.DeleteImageFile(path);
            if (ReferenceEquals(_snapshotCaptureCancellation, cancellation))
                _snapshotCaptureCancellation = null;
            cancellation.Dispose();
        }
    }

    private void UpdateSnapshotSurface()
    {
        var hasImage = DesktopSnapshotImage.Source is not null;
        DesktopSnapshotTint.Background = CreateBackdropTintBrush(
            RootSurface.ActualTheme, LiveRouteState.BackdropMaterialMode);
        DesktopSnapshotTint.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        DesktopSnapshotImage.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        PendingDesktopSnapshotImage.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        // Clear collapses the tint on hide/native recovery. Every capture rebuilds the
        // complete surface, including reopen; a failed capture retains an opaque floor.
        RootSurface.Background = hasImage
            ? WindowBackdropService.CreateBackdropSurfaceBrush(RootSurface.ActualTheme)
            : new SolidColorBrush(RootSurface.ActualTheme == ElementTheme.Light
                ? Windows.UI.Color.FromArgb(0xFF, 0xF9, 0xF9, 0xF9)
                : Windows.UI.Color.FromArgb(0xFF, 0x12, 0x16, 0x22));
    }

    private void SetSnapshotImageBounds(RectInt32 captureBounds, RectInt32 viewport)
    {
        if (_snapshotCaptureBounds is null)
        {
            AppWindow.Changed += OnSnapshotViewportChanged;
            RootSurface.SizeChanged += OnSnapshotViewportSizeChanged;
        }
        _snapshotCaptureBounds = captureBounds;
        UpdateSnapshotViewport(viewport);
    }

    private void OnSnapshotViewportChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange) UpdateSnapshotViewportForCurrentWindow();
    }

    private void OnSnapshotViewportSizeChanged(object sender, SizeChangedEventArgs args) =>
        UpdateSnapshotViewportForCurrentWindow();

    private void UpdateSnapshotViewportForCurrentWindow()
    {
        if (_snapshotWindowHidden || _isParkedOffscreen || _isHiddenToTray || _isWindowClosed) return;
        UpdateSnapshotViewport(GetCurrentWindowRect());
    }

    private void UpdateSnapshotViewport(RectInt32 viewport)
    {
        if (_snapshotCaptureBounds is not { } captureBounds) return;
        var dpi = RootSurface.XamlRoot?.RasterizationScale is > 0 and var rasterizationScale
            ? (uint)Math.Round(rasterizationScale * 96d)
            : _panelDpi;
        var scale = dpi == 0 ? 1d : dpi / 96d;
        var imageRect = SnapshotViewportGeometry.GetImageRect(captureBounds, viewport, dpi);
        // Canvas keeps the overscan image out of page measurement. Its explicit clip
        // reveals the desktop pixels under this HWND, never stretches the screenshot.
        var clip = DesktopSnapshotHost.Clip as RectangleGeometry ?? new RectangleGeometry();
        clip.Rect = new Windows.Foundation.Rect(0, 0, viewport.Width / scale, viewport.Height / scale);
        DesktopSnapshotHost.Clip = clip;
        foreach (var image in new[] { DesktopSnapshotImage, PendingDesktopSnapshotImage })
        {
            image.Width = imageRect.Width;
            image.Height = imageRect.Height;
            Canvas.SetLeft(image, imageRect.X);
            Canvas.SetTop(image, imageRect.Y);
        }
    }

    private void RestoreWindowAfterSnapshotCapture(bool allowDuringPreparation = false)
    {
        if (!_snapshotWindowHidden || (_panelOperationPending && !allowDuringPreparation) || _isHiddenToTray || _isWindowClosed) return;
        _snapshotWindowHidden = false;
        AppWindow.MoveAndResize(_snapshotWindowRect);
        ShowParkedWindow();
        UpdateSnapshotViewport(_snapshotWindowRect);
        _ignoreDeactivationUntil = DateTimeOffset.UtcNow.AddMilliseconds(250);
    }

    private void CancelPendingSnapshotCapture()
    {
        ++_snapshotCaptureVersion;
        _snapshotCaptureCancellation?.Cancel();
        _snapshotCaptureCancellation = null;
    }

    private void RequestBlurUpdate()
    {
        if (!ShouldUseSnapshotBackdrop() || _isHiddenToTray) return;
        if (_panelOperationPending || _snapshotCaptureCancellation is not null)
        {
            _blurUpdatePendingAfterCapture = true;
            return;
        }
        CancelPendingBlurUpdate();
        var version = ++_blurUpdateVersion;
        var cancellation = new CancellationTokenSource();
        _blurUpdateCancellation = cancellation;
        _ = ApplyBlurUpdateAsync(LiveRouteState.PanelBlurRadius, version, cancellation);
    }

    private async Task ApplyBlurUpdateAsync(int radius, int version, CancellationTokenSource cancellation)
    {
        string? path = null;
        try
        {
            path = await DesktopSnapshotService.UpdateBlurFileAsync(radius, cancellation.Token);
            if (path is null) return;
            var image = await DecodeSnapshotImageAsync(path, cancellation.Token);
            if (version != _blurUpdateVersion || !ShouldUseSnapshotBackdrop()
                || _isHiddenToTray || _isWindowClosed) return;
            SetSnapshotImageWhenReady(image);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            // Keep the last decoded frame on a transient GDI/file/decoder failure.
            DiagnosticsLogService.Write("backdrop-snapshot-update-failed", exception);
        }
        finally
        {
            DesktopSnapshotService.DeleteImageFile(path);
            if (ReferenceEquals(_blurUpdateCancellation, cancellation))
                _blurUpdateCancellation = null;
            cancellation.Dispose();
        }
    }

    private void CancelPendingBlurUpdate()
    {
        ++_blurUpdateVersion;
        _blurUpdateCancellation?.Cancel();
        _blurUpdateCancellation = null;
    }

    private async Task<BitmapImage> DecodeSnapshotImageAsync(string path, CancellationToken cancellation)
    {
        _pendingSnapshotFiles.Add(path);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            var image = new BitmapImage();
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var stream = file.AsRandomAccessStream();
            await image.SetSourceAsync(stream);
            cancellation.ThrowIfCancellationRequested();
            return image;
        }
        finally
        {
            _pendingSnapshotFiles.Remove(path);
            DesktopSnapshotService.DeleteImageFile(path);
        }
    }

    private void DeletePendingSnapshotFiles()
    {
        foreach (var path in _pendingSnapshotFiles) DesktopSnapshotService.DeleteImageFile(path);
        _pendingSnapshotFiles.Clear();
    }

    private void SetSnapshotImageWhenReady(BitmapImage image)
    {
        var requestVersion = ++_snapshotImageRequestVersion;
        _snapshotTransition?.Stop();
        PendingDesktopSnapshotImage.Source = image;
        PendingDesktopSnapshotImage.Opacity = 0;
        PendingDesktopSnapshotImage.Visibility = Visibility.Visible;
        var fadeIn = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(fadeIn, PendingDesktopSnapshotImage);
        Storyboard.SetTargetProperty(fadeIn, "Opacity");
        var transition = new Storyboard();
        transition.Children.Add(fadeIn);
        transition.Completed += (_, _) =>
        {
            if (requestVersion != _snapshotImageRequestVersion || !ShouldUseSnapshotBackdrop()
                || _isHiddenToTray || _isWindowClosed) return;
            DesktopSnapshotImage.Source = image;
            DesktopSnapshotImage.Opacity = 1;
            PendingDesktopSnapshotImage.Source = null;
            PendingDesktopSnapshotImage.Opacity = 0;
            _snapshotTransition = null;
        };
        _snapshotTransition = transition;
        transition.Begin();
    }

    private void EnsureHeaderContrastTimerStarted()
    {
        if (_isWindowClosed || _isHiddenToTray)
        {
            return;
        }

        if (_headerContrastTimer is null)
        {
            _headerContrastTimer = _dispatcherQueue?.CreateTimer();
            if (_headerContrastTimer is null)
            {
                return;
            }

            _headerContrastTimer.Interval = HeaderContrastPollInterval;
            _headerContrastTimer.IsRepeating = true;
            _headerContrastTimer.Tick += (_, _) =>
            {
                if (_isWindowClosed || _isHiddenToTray || _isParkedOffscreen || _snapshotWindowHidden)
                {
                    return;
                }

                RequestHeaderBackdropContrastUpdate();
            };
        }

        if (!_headerContrastTimer.IsRunning)
        {
            _headerContrastTimer.Start();
        }
    }

    private void StopHeaderContrastTimer() => _headerContrastTimer?.Stop();

    private bool IsBackdropSurfaceTranslucent() =>
        LiveRouteState.IsWindowBackdropEnabled
        && (WindowBackdropService.IsNativeBackdropApplied || DesktopSnapshotImage.Source is not null);

    private void SampleAndApplyHeaderBackdropContrastImmediate(RectInt32 targetBounds)
    {
        if (_isWindowClosed)
        {
            return;
        }

        if (!IsBackdropSurfaceTranslucent())
        {
            var darkTheme = RootSurface.ActualTheme == ElementTheme.Dark;
            ApplyHeaderBackdropContrastState(darkTheme, darkTheme, darkTheme ? 0.0 : 1.0);
            return;
        }

        if (HeaderBackdropContrastService.TrySampleZones(
                targetBounds,
                _panelDpi,
                out var leftLuminance,
                out var rightLuminance,
                out var surfaceLuminance))
        {
            var nextLeft = HeaderBackdropContrastService.ShouldUseLightForeground(
                leftLuminance,
                _useLightHeaderLeftForeground);
            var nextRight = HeaderBackdropContrastService.ShouldUseLightForeground(
                rightLuminance,
                _useLightHeaderRightForeground);
            var nextPureWhiteFactor = HeaderBackdropContrastService.CalculatePureWhiteContrastFactor(
                surfaceLuminance);
            ApplyHeaderBackdropContrastState(nextLeft, nextRight, nextPureWhiteFactor);
        }
    }

    private void RequestHeaderBackdropContrastUpdate(RectInt32? explicitBounds = null)
    {
        if (_isWindowClosed || _isHiddenToTray)
        {
            return;
        }

        if (!IsBackdropSurfaceTranslucent())
        {
            var darkTheme = RootSurface.ActualTheme == ElementTheme.Dark;
            ApplyHeaderBackdropContrastState(darkTheme, darkTheme, darkTheme ? 0.0 : 1.0);
            return;
        }

        if (Interlocked.CompareExchange(ref _headerContrastSampleInProgress, 1, 0) != 0)
        {
            return;
        }

        var bounds = explicitBounds ?? GetCurrentWindowRect();
        var dpi = _panelDpi;
        var currentLeft = _useLightHeaderLeftForeground;
        var currentRight = _useLightHeaderRightForeground;

        _ = Task.Run(() =>
        {
            try
            {
                if (!HeaderBackdropContrastService.TrySampleZones(
                        bounds,
                        dpi,
                        out var leftLuminance,
                        out var rightLuminance,
                        out var surfaceLuminance))
                {
                    return;
                }

                var nextLeft = HeaderBackdropContrastService.ShouldUseLightForeground(
                    leftLuminance,
                    currentLeft);
                var nextRight = HeaderBackdropContrastService.ShouldUseLightForeground(
                    rightLuminance,
                    currentRight);
                var nextPureWhiteFactor = HeaderBackdropContrastService.CalculatePureWhiteContrastFactor(
                    surfaceLuminance);

                _dispatcherQueue?.TryEnqueue(() =>
                {
                    if (!_isWindowClosed && !_isHiddenToTray)
                    {
                        ApplyHeaderBackdropContrastState(nextLeft, nextRight, nextPureWhiteFactor);
                    }
                });
            }
            finally
            {
                Interlocked.Exchange(ref _headerContrastSampleInProgress, 0);
            }
        });
    }

    private void ApplyHeaderBackdropContrastState(
        bool useLightLeft,
        bool useLightRight,
        double pureWhiteContrastFactor)
    {
        _useLightHeaderLeftForeground = useLightLeft;
        _useLightHeaderRightForeground = useLightRight;
        _pureWhiteContrastFactor = pureWhiteContrastFactor;
        RouteView.ApplyHeaderBackdropContrast(useLightLeft, useLightRight, pureWhiteContrastFactor);
        SettingsView.ApplyHeaderBackdropContrast(useLightLeft, pureWhiteContrastFactor);
    }
}

/// <summary>Coalesces new fallback requests received while panel preparation owns the HWND.</summary>
internal sealed class SnapshotCaptureSchedule
{
    private bool _requestedAfterPreparation;

    internal bool Request(bool preparationPending, bool isVisible, bool hasSnapshot)
    {
        if (!isVisible || hasSnapshot) return false;
        if (preparationPending)
        {
            _requestedAfterPreparation = true;
            return false;
        }
        _requestedAfterPreparation = false;
        return true;
    }

    internal bool CompletePreparation(bool useFallback, bool isVisible, bool hasSnapshot)
    {
        var requested = _requestedAfterPreparation;
        _requestedAfterPreparation = false;
        return requested && useFallback && isVisible && !hasSnapshot;
    }

    internal void CaptureStarted() => _requestedAfterPreparation = false;
    internal void Clear() => _requestedAfterPreparation = false;
}

internal static class SnapshotViewportGeometry
{
    internal static bool Contains(RectInt32 capture, RectInt32 viewport) =>
        viewport.Width > 0
        && viewport.Height > 0
        && viewport.X >= capture.X
        && viewport.Y >= capture.Y
        && viewport.X + viewport.Width <= capture.X + capture.Width
        && viewport.Y + viewport.Height <= capture.Y + capture.Height;

    internal static RectInt32 GetCaptureRegion(RectInt32 target, RectInt32? workArea)
    {
        if (workArea is not { Height: > 0 } bounds) return target;
        var top = Math.Min(target.Y, bounds.Y);
        var bottom = Math.Max(target.Y + target.Height, bounds.Y + bounds.Height);
        return new RectInt32(target.X, top, target.Width, bottom - top);
    }

    internal static Windows.Foundation.Rect GetImageRect(RectInt32 capture, RectInt32 viewport, uint dpi)
    {
        var scale = dpi == 0 ? 1d : dpi / 96d;
        return new Windows.Foundation.Rect(
            (capture.X - viewport.X) / scale,
            (capture.Y - viewport.Y) / scale,
            capture.Width / scale, capture.Height / scale);
    }
}
