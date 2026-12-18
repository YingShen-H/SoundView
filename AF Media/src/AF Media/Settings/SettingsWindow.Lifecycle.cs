using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Automation;
using AFMedia.Interop;
using AFMedia.Services;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;

internal static class SettingsWindowBackdropMessage
{
    internal const int DwmCompositionChanged = 0x031E;
    internal const int SettingChanged = 0x001A;
    internal const int ThemeChanged = 0x031A;

    internal static bool RequiresRefresh(int message) => message is
        DwmCompositionChanged or SettingChanged or ThemeChanged;
}

/// <summary>Handles shared settings actions and releases window-owned resources.</summary>
public partial class SettingsWindow
{
    private const double PreferredWindowWidth = 1080;
    private const double PreferredWindowHeight = 800;
    private const double PreferredMinimumWidth = 900;
    private const double PreferredMinimumHeight = 620;
    private const double WorkAreaMargin = 24;

    private void SettingsWindow_OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        _windowSource = HwndSource.FromHwnd(handle);
        _windowSource?.AddHook(SettingsWindowMessageHook);
        FitWindowToCurrentWorkArea(usePreferredSize: true);
        ApplyMenuBackdrop();
    }

    private nint SettingsWindowMessageHook(
        nint hwnd,
        int message,
        nint wParam,
        nint lParam,
        ref bool handled)
    {
        if (SettingsWindowBackdropMessage.RequiresRefresh(message))
        {
            // Refresh policy before the deferred material application; focus messages
            // deliberately do not enter this path because that caused reentrancy.
            _systemThemeService?.RefreshBackdropPolicy();
            QueueBackdropRefresh();
        }

        return nint.Zero;
    }

    private void SettingsWindow_OnDpiChanged(object sender, DpiChangedEventArgs e) =>
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                FitWindowToCurrentWorkArea(usePreferredSize: false);
                QueueBackdropRefresh();
            }));

    /// <summary>
    /// Keeps the settings surface inside the current monitor's working area. Win32
    /// reports physical pixels, so convert them back to WPF device-independent units
    /// before applying window constraints.
    /// </summary>
    private void FitWindowToCurrentWorkArea(bool usePreferredSize)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == nint.Zero)
        {
            return;
        }

        var monitor = NativeMethods.MonitorFromWindow(
            handle,
            NativeMethods.MonitorDefaultToNearest);
        var monitorInfo = NativeMethods.MonitorInfo.Create();
        if (monitor == nint.Zero || !NativeMethods.GetMonitorInfo(monitor, ref monitorInfo))
        {
            return;
        }

        var dpi = NativeMethods.GetDpiForWindow(handle);
        var dpiScale = dpi > 0 ? dpi / 96d : 1d;
        var availableWidth = Math.Max(
            1,
            monitorInfo.WorkArea.Width / dpiScale - WorkAreaMargin);
        var availableHeight = Math.Max(
            1,
            monitorInfo.WorkArea.Height / dpiScale - WorkAreaMargin);

        MinWidth = Math.Min(PreferredMinimumWidth, availableWidth);
        MinHeight = Math.Min(PreferredMinimumHeight, availableHeight);
        MaxWidth = availableWidth;
        MaxHeight = availableHeight;

        var requestedWidth = usePreferredSize ? PreferredWindowWidth : ActualWidth;
        var requestedHeight = usePreferredSize ? PreferredWindowHeight : ActualHeight;
        Width = Math.Clamp(requestedWidth, MinWidth, MaxWidth);
        Height = Math.Clamp(requestedHeight, MinHeight, MaxHeight);

        // A compact navigation rail leaves enough horizontal room for card content on
        // narrow high-DPI work areas. Users can still expand it manually afterwards.
        if (usePreferredSize && availableWidth < PreferredMinimumWidth)
        {
            _viewModel.IsNavigationPaneExpanded = false;
        }
    }

    private void ResetDefaults_OnClick(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            Loc.Get("Msg.ResetBody"),
            Loc.Get("Msg.ResetTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result == MessageBoxResult.Yes)
        {
            TryUpdate(() =>
            {
                _coordinator.ResetAll();
                ClearActiveLayoutPreviewConfiguration();
            });
        }
    }

    private void Reconnect_OnClick(object sender, RoutedEventArgs e)
    {
        (Application.Current as App)?.RequestMediaReconnect();
    }

    private void TryUpdate(Action update)
    {
        try
        {
            update();
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("save-settings", exception);
            MessageBox.Show(
                exception.Message,
                Loc.Get("Msg.SaveSettingsFailed"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            SyncFromSettings();
        }
    }

    /// <summary>
    /// 最小化等同于隐藏：任务栏不显示的窗口最小化时会在桌面残留一个小标题框；
    /// 先复位窗口状态再隐藏，下次由 SettingsWindowCoordinator.Show() 正常恢复。
    /// Minimizing behaves like hiding: a window without a taskbar button leaves a
    /// tiny caption box on the desktop when minimized; reset the state and hide so
    /// SettingsWindowCoordinator.Show() restores it cleanly next time.
    /// </summary>
    private void SettingsWindow_OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized)
        {
            return;
        }

        WindowState = WindowState.Normal;
        Hide();
    }

    private void SettingsWindow_OnClosed(object? sender, EventArgs e)
    {
        DiagnosticsLogService.Write("settings-closed");
        _isInitialized = false;
        _monitorCatalog.Changed -= MonitorCatalog_OnChanged;
        _pluginCatalogService.CatalogChanged -= PluginCatalog_OnCatalogChanged;
        _wirelessBatteryPluginService.SnapshotChanged -= WirelessBatteryPlugin_OnSnapshotChanged;
        _wirelessBatteryPluginService.SettingsChanged -= WirelessBatteryPlugin_OnSettingsChanged;
        if (_ownsWirelessBatteryPluginService)
        {
            _wirelessBatteryPluginService.Dispose();
        }
        CloseLayoutPreviewConfigurationDeletePopup();
        ClearSkinPreview();
        DisposeLayoutEditorSurfaces();
        // 编辑器表面释放后立即回收并修剪工作集，避免设置窗口关闭后常驻占用停留在峰值。
        // After the editor surfaces are disposed, collect and trim right away so the
        // resident footprint does not linger at its peak once settings close.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            MemoryCaretaker.CollectAndTrim()));
        _fontSaveTimer.Stop();
        _coordinator.Changed -= Coordinator_OnChanged;
        if (_systemThemeService is not null)
        {
            _systemThemeService.ThemeApplied -= SystemThemeService_OnThemeApplied;
        }
        _viewModel.PropertyChanged -= ViewModel_OnPropertyChanged;
        if (_windowSource is not null)
        {
            _windowSource.RemoveHook(SettingsWindowMessageHook);
            _windowSource = null;
        }
        SourceInitialized -= SettingsWindow_OnSourceInitialized;
        DpiChanged -= SettingsWindow_OnDpiChanged;
        IsVisibleChanged -= SettingsWindow_OnIsVisibleChanged;
        LocationChanged -= SettingsWindow_OnLocationChanged;
        SizeChanged -= SettingsWindow_OnSizeChanged;
        Closed -= SettingsWindow_OnClosed;
    }
}
