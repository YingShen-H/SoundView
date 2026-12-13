using System.Text;
using SoundView.App.ViewModels;
using SoundView.Core.Configuration;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Windows.Graphics;
using WinRT.Interop;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace SoundView.App;

public sealed partial class MainWindow : Window
{
    private const int PopupHeight = 640;
    private const int PopupMinimumHeight = 260;
    private const int PopupMargin = 8;
    private const int PopupVisibilityOffset = 24;
    private static readonly TimeSpan DeactivationPollInterval = TimeSpan.FromMilliseconds(75);
    private static readonly TimeSpan DeactivationGracePeriod = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan ForegroundActivationTimeout = TimeSpan.FromMilliseconds(750);

    // 逐帧驱动面板过渡的心跳。计时器只是节拍器，真正的进度由 PanelWindowAnimator
    // 按真实耗时算，所以偶尔丢一帧只会少一次插值，不会让整段运动变慢或走形。
    // The ticker is only a metronome: the animator derives progress from real elapsed
    // time, so a dropped tick costs one interpolation step and never slows the motion.
    private static readonly TimeSpan PanelAnimationFrameInterval = TimeSpan.FromMilliseconds(8);

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmcpRound = 2;
    private const int DwmwaBorderColor = 34;
    // DWM takes a COLORREF (0x00BBGGRR), not an ARGB XAML color. These muted
    // theme colors keep the system frame from becoming a bright white halo.
    private const int DwmLightBorderColor = unchecked((int)0x00AAA690); // #90A6AA
    private const int DwmDarkBorderColor = unchecked((int)0x003B3427); // #27343B
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsPopup = unchecked((long)0x80000000);
    private const long WsClipChildren = 0x02000000L;
    private const long WsDlgFrame = 0x00400000L;
    private const long WsThickFrame = 0x00040000L;
    private const long WsSysMenu = 0x00080000L;
    private const long WsMinimizeBox = 0x00020000L;
    private const long WsMaximizeBox = 0x00010000L;
    private const long WsBorder = 0x00800000L;
    private const long WsCaption = 0x00C00000L;
    private const long WsExAppWindow = 0x00040000L;
    private const long WsExToolWindow = 0x00000080L;
    private const int GclpHbrBackground = -10;
    private const int GclpStyle = -26;
    private const long CsVRedraw = 0x0001L;
    private const long CsHRedraw = 0x0002L;
    private const int BlackBrush = 4;
    private const uint WmSize = 0x0005;
    private const uint WmEraseBkgnd = 0x0014;
    private const uint WmWindowPosChanging = 0x0046;
    private const uint WmWindowPosChanged = 0x0047;

    // 停靠（Park）用的 SetWindowPos 标志：只挪位置，尺寸、Z 序和激活状态都不动。
    // SetWindowPos flags for parking: position only — size, Z-order and activation stay as
    // they are.
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpHideWindow = 0x0080;
    private const uint SwpNoCopyBits = 0x0100;

    // 停靠点落在虚拟桌面下边缘之外多远。留足余量，多屏错位或 DPI 缩放都不会把它算回屏幕里。
    // How far below the virtual desktop's bottom edge the parked window sits. Generous on
    // purpose so odd monitor layouts or DPI scaling cannot land it back on a display.
    private const int ParkOffset = 10000;

    // 停靠看门狗：显示配置变化（拔插显示器、改分辨率、RDP 重连）时系统会把完全在屏幕外的
    // 窗口拉回可见区域，被拉回来的是一个用户没打算打开的面板。闲着时低频复核一次即可。
    // Park watchdog: a display change (plugging a monitor, a resolution switch, an RDP
    // reconnect) makes Windows pull fully off-screen windows back into view, which would pop a
    // panel the user never asked for. A low-frequency recheck while parked covers that.
    private static readonly TimeSpan ParkWatchdogInterval = TimeSpan.FromSeconds(3);

    private TrayIconService? _trayIcon;
    private readonly AfMediaProcessHost _mediaWidgetHost;
    private bool _isHiddenToTray = true;
    private DispatcherQueueTimer? _trayRetryTimer;
    private bool _isParkedOffscreen;
    private IntPtr _foregroundBeforeShow;
    private IntPtr _windowHandle;
    private IntPtr _childBridgeHandle;
    private bool _mainWindowSubclassed;
    private bool _childBridgeSubclassed;
    private int _pinnedChildBridgeWidth;
    private int _pinnedChildBridgeHeight;
    private NativeMethods.SubclassProc? _mainWindowSubclassProc;
    private NativeMethods.SubclassProc? _childBridgeSubclassProc;
    private DispatcherQueue? _dispatcherQueue;
    private DispatcherQueueTimer? _deactivationMonitor;
    private readonly Services.PanelWindowAnimator? _panelAnimator;
    private DispatcherQueueTimer? _panelAnimationTimer;
    private DispatcherQueueTimer? _parkWatchdog;
    private bool _isSettingsPage;
    private RectInt32? _panelSessionBaseRect;
    private double _fadeFromRoute = 1;
    private double _fadeFromSettings;
    private double _fadeToRoute = 1;
    private double _fadeToSettings;
    private bool _waitingForForegroundAfterShow;
    private bool _hidePendingForDefaultOutputDropDown;
    private PanelVisibilityMotion _visibilityMotion;
    private bool _resizePendingDuringVisibilityMotion;
    private bool _routeResizeQueued;
    private DateTimeOffset _foregroundWaitDeadline;
    private DateTimeOffset _deactivationObservedAt;
    private DateTimeOffset _ignoreDeactivationUntil;
    private RectInt32? _mediaWidgetAnchor;
    private RectInt32? _panelAnchorBounds;
    private DisplayArea? _panelDisplayArea;
    private uint _panelDpi = 96;
    private XamlRoot? _observedXamlRoot;
    private double _rasterizationScale;
    private bool _dpiResizeQueued;
    private bool _memoryTrimQueued;
    private readonly DispatcherQueueTimer? _memoryMaintenanceTimer;

    private enum PanelVisibilityMotion
    {
        None,
        Opening,
        Closing,
    }

    public MainWindow()
    {
        InitializeComponent();
        _mediaWidgetHost = new AfMediaProcessHost(ToggleFromMediaWidget);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.SetBorderAndTitleBar(false, false);
        }

        _windowHandle = WindowNative.GetWindowHandle(this);
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _panelDpi = NativeMethods.GetDpiForWindow(_windowHandle);
        AppWindow.Resize(GetPanelSize(PopupHeight));
        RootSurface.Loaded += OnRootSurfaceLoaded;
        Closed += OnWindowClosed;
        _panelAnimator = new Services.PanelWindowAnimator(
            ApplyPanelFrame,
            Services.PanelTransition.MotionDuration);
        InitializePanelAnimationTimer();
        _backdropPolicyMonitor = new SoundView.Shared.BackdropPolicyMonitor();
        _backdropPolicyMonitor.Changed += OnBackdropPolicyChanged;
        ConfigureRoundedWindow(_windowHandle, RootSurface.ActualTheme);
        ApplyWindowBackdrop();
        RootSurface.ActualThemeChanged += (_, _) =>
        {
            ConfigureWindowBorderColor(_windowHandle, RootSurface.ActualTheme);
            ApplyWindowBackdrop();
        };
        RouteView.SettingsRequested += (_, _) => ShowSettings();
        RouteView.ContentSizeChanged += (_, _) => QueueRouteContentResize();
        RouteView.DefaultOutputDropDownClosed += OnDefaultOutputDropDownClosed;
        SettingsView.BackRequested += (_, _) => ShowRoute();
        SettingsView.MediaSettingsRequested += (_, _) => _mediaWidgetHost.OpenSettings();
        SettingsView.ContentSizeChanged += (_, _) => ResizeToSettingsContent();
        TryConfigureTray(_windowHandle);
        // WinUI 3 滚轮间歇性失效的兜底：在 Win32 层接管 XAML 岛输入子窗口的滚轮消息。
        // 岛窗口可能在构造时尚未创建，SwitchPanel 等后续路径会补挂。
        // Fallback for the intermittent WinUI 3 wheel drop: intercept wheel messages on
        // the XAML island's input child at the Win32 layer. The island may not exist yet
        // during construction; SwitchPanel and other later paths re-attach as needed.
        Services.PanelWheelInterceptor.Attach(_windowHandle, HandlePanelWheel);
        InitializeDeactivationMonitor();
        Activated += OnWindowActivated;
        LiveRouteState.MediaFeatureChanged += OnMediaFeatureChanged;
        LiveRouteState.WindowBackdropChanged += OnWindowBackdropChanged;
        SyncMediaWidget();

        // 空闲内存维护：应用常驻托盘（隐藏态）时定期执行 GC 压缩回收与工作集修剪。
        // Idle memory maintenance: the app lives hidden in the tray, so run compacting
        // GC and working-set trim periodically while hidden.
        _memoryMaintenanceTimer = _dispatcherQueue?.CreateTimer();
        if (_memoryMaintenanceTimer is not null)
        {
            _memoryMaintenanceTimer.Interval = TimeSpan.FromMinutes(10);
            _memoryMaintenanceTimer.Tick += (_, _) =>
            {
                if (_isHiddenToTray)
                {
                    Services.MemoryCaretaker.CollectAndTrim();
                }
            };
            _memoryMaintenanceTimer.Start();
        }

        if (!_isHiddenToTray)
        {
            StartDeactivationMonitor();
        }
    }

    public bool IsHiddenToTray => _isHiddenToTray;

    public bool IsTrayAvailable => _trayIcon is not null;

    public void StartInTray()
    {
        SetRoutePanelVisible(false);
        StopDeactivationMonitor();
        StopLiveBackdropTimer();
        StopHeaderContrastTimer();
        if (IsTrayAvailable || _dispatcherQueue is null || _trayRetryTimer is not null)
        {
            return;
        }

        // 登录时 Explorer 可能尚未准备好；后台重试托盘注册，不通过弹窗兜底。
        _trayRetryTimer ??= _dispatcherQueue.CreateTimer();
        _trayRetryTimer.Interval = TimeSpan.FromSeconds(3);
        _trayRetryTimer.Tick += (_, _) =>
        {
            if (_isWindowClosed)
            {
                _trayRetryTimer.Stop();
                return;
            }

            TryConfigureTray(_windowHandle);
            if (IsTrayAvailable)
            {
                _trayRetryTimer.Stop();
                Services.DiagnosticsLogService.Write("startup-tray-recovered");
            }
        };
        _trayRetryTimer.Start();
        Services.DiagnosticsLogService.Write("startup-tray-retrying");
    }

    public void ShowFromTray() => ShowPanel(null);

    private void ShowFromMediaWidget(RectInt32? widgetBounds) => ShowPanel(widgetBounds);

    private void ShowPanel(RectInt32? widgetBounds) =>
        _ = RunPanelTaskAsync(() => ShowPanelAsync(widgetBounds));

    private async Task ShowPanelAsync(RectInt32? widgetBounds)
    {
        if (_isWindowClosed) return;
        var operation = BeginPanelPreparation();
        RememberForegroundOwner();
        _mediaWidgetAnchor = widgetBounds;
        ResolvePanelDisplayTarget();
        SnapToRoutePanel();
        _isHiddenToTray = false;
        StopDeactivationMonitor();
        StopLiveBackdropTimer();
        StopHeaderContrastTimer();
        try
        {
            SetRoutePanelVisible(true);
            RouteView.Visibility = Visibility.Visible;
            RouteView.Opacity = 1d;
            RootSurface.UpdateLayout();
            var targetRect = CalculateRouteWindowRect();
            var animate = IsWindowMotionEnabled() && _panelAnimator is not null;
            var startRect = animate
                ? OffsetVertically(targetRect, Services.PanelDpiGeometry.ToPixels(PopupVisibilityOffset, _panelDpi))
                : targetRect;

            EnsureWindowPrimedOffscreen(targetRect.Width, targetRect.Height);

            if (ShouldUseSnapshotBackdrop())
            {
                await CaptureDesktopSnapshotAsync(targetRect, startRect);
            }
            if (!IsCurrentPanelOperation(operation)) return;

            RootSurface.UpdateLayout();
            targetRect = CalculateRouteWindowRect();
            startRect = animate
                ? OffsetVertically(targetRect, Services.PanelDpiGeometry.ToPixels(PopupVisibilityOffset, _panelDpi))
                : targetRect;
            EnsureWindowPrimedOffscreen(targetRect.Width, targetRect.Height);
            UpdateSnapshotViewport(startRect);
            SampleAndApplyHeaderBackdropContrastImmediate(targetRect);
            RootSurface.UpdateLayout();
            await YieldForCompositionCommitAsync();
            if (!IsCurrentPanelOperation(operation)) return;

            var now = DateTimeOffset.UtcNow;
            _waitingForForegroundAfterShow = true;
            _foregroundWaitDeadline = now + ForegroundActivationTimeout;
            _deactivationObservedAt = default;
            _ignoreDeactivationUntil = now.AddMilliseconds(250);
            BeginShowAnimation(targetRect, startRect, animate);
            EnsureHeaderContrastTimerStarted();
            EnsureLiveBackdropTimerState();
            _snapshotWindowHidden = false;
            if (!animate)
            {
                UpdateSnapshotViewportForCurrentWindow();
            }
            QueueDpiLayoutRefresh();
            Activate();
            NativeMethods.SetForegroundWindow(_windowHandle);
        }
        finally
        {
            CompletePanelPreparation(operation);
        }
    }

    /// <summary>
    /// 把面板可见性同步给路由刷新循环：隐藏时循环只跑自动跟随路由；
    /// 重新显示时立即触发一次完整刷新，行数据即时回到最新。
    /// Syncs panel visibility to the refresh loop: hidden runs routing only; showing
    /// triggers an immediate full refresh so rows are current right away.
    /// </summary>
    private void SetRoutePanelVisible(bool isVisible)
    {
        if (RouteView.DataContext is ViewModels.RoutePanelViewModel panel)
        {
            panel.SetPanelVisible(isVisible);
        }
    }

    private void ToggleFromMediaWidget(RectInt32? widgetBounds)
    {
        if (!_isHiddenToTray)
        {
            HideToTray();
            return;
        }

        ShowFromMediaWidget(widgetBounds);
    }

    public void HideToTray()
    {
        if (_isHiddenToTray || _hidePendingForDefaultOutputDropDown)
        {
            return;
        }

        // 所有隐藏路径（失焦收起/托盘点击/媒体条切换）统一在此复位瞬态状态：
        // 收起全部下拉与浮窗；当前页面保持不变，避免设置页关闭前闪回路由页。
        // Every hide path (focus collapse, tray toggle, media-widget toggle) funnels
        // here: collapse all dropdowns and flyouts while keeping the current page in
        // place, so the settings page can close directly without flashing the route page.
        if (RouteView.IsDefaultOutputDropDownOpen)
        {
            // ComboBox's Popup is a separate floating layer. Wait for its own close
            // transition before moving the main window, otherwise the popup can remain
            // visible above the panel for one or more frames.
            _hidePendingForDefaultOutputDropDown = true;
            RouteView.CloseTransientState();
            return;
        }

        RouteView.CloseTransientState();
        BeginHideToTray();
    }

    private void OnDefaultOutputDropDownClosed(object? sender, EventArgs e)
    {
        if (!_hidePendingForDefaultOutputDropDown)
        {
            return;
        }

        if (_dispatcherQueue is null || !_dispatcherQueue.TryEnqueue(
                DispatcherQueuePriority.Low,
                CompletePendingHideToTray))
        {
            CompletePendingHideToTray();
        }
    }

    private void CompletePendingHideToTray()
    {
        if (!_hidePendingForDefaultOutputDropDown)
        {
            return;
        }

        _hidePendingForDefaultOutputDropDown = false;
        if (!_isHiddenToTray)
        {
            BeginHideToTray();
        }
    }

    private void BeginHideToTray()
    {
        if (_isHiddenToTray)
        {
            return;
        }

        var wasCapturing = _snapshotWindowHidden;
        ++_panelOperationVersion;
        _panelOperationPending = false;
        CancelPendingSnapshotCapture();
        CancelPendingBlurUpdate();
        Services.DesktopSnapshotService.ReleaseSnapshot();
        DeletePendingSnapshotFiles();
        _snapshotWindowHidden = false;
        SettingsView.CloseOpenDropDowns();

        SetRoutePanelVisible(false);
        _isHiddenToTray = true;
        _waitingForForegroundAfterShow = false;
        _foregroundWaitDeadline = default;
        _deactivationObservedAt = default;
        StopDeactivationMonitor();
        StopLiveBackdropTimer();
        StopHeaderContrastTimer();
        ReleaseForegroundToPreviousOwner();
        SetWindowTopmost(false);
        PlaceBehindTaskbar();

        if (!wasCapturing && TryBeginHideAnimation())
        {
            return;
        }

        FinishHideToTray();
    }

    /// <summary>
    /// 面板从屏幕外先回到最终位置下方一小段，再向上滑入；窗口本身始终保留，
    /// 因此不会重新触发亚克力材质的纯色淡入。
    /// Starts the panel just below its final position and slides it upward. The window
    /// remains alive throughout, so the acrylic backdrop is not restarted.
    /// </summary>
    private void BeginShowAnimation(RectInt32 target, RectInt32 start, bool animate)
    {
        StopPanelAnimation(snapToTarget: false);
        _resizePendingDuringVisibilityMotion = false;
        _visibilityMotion = PanelVisibilityMotion.None;
        SetWindowTopmost(true);
        _fadeFromRoute = 1d;
        _fadeFromSettings = 0d;
        _fadeToRoute = 1d;
        _fadeToSettings = 0d;

        if (!animate)
        {
            UpdateSnapshotViewport(target);
            AppWindow.MoveAndResize(target);
            ShowParkedWindow();
            CompletePanelTransition();
            return;
        }

        _visibilityMotion = PanelVisibilityMotion.Opening;
        UpdateSnapshotViewport(start);
        AppWindow.MoveAndResize(start);
        ShowParkedWindow();
        RouteView.Visibility = Visibility.Visible;
        _panelAnimator!.Start(start, target, Services.PanelTransition.VisibilityMotionDuration);
        _panelAnimationTimer?.Start();
    }

    /// <summary>
    /// 收起时连续移动到窗口完全被任务栏遮住的位置，动画结束后才停靠到虚拟桌面外。
    /// Moves continuously until the window is fully occluded by the taskbar, then parks it
    /// outside the virtual desktop after the motion completes.
    /// </summary>
    private bool TryBeginHideAnimation()
    {
        if (!IsWindowMotionEnabled()
            || _panelAnimator is null
            || _windowHandle == nint.Zero
            || !NativeMethods.IsWindowVisible(_windowHandle)
            || !NativeMethods.GetWindowRect(_windowHandle, out var bounds))
        {
            return false;
        }

        var current = new RectInt32(
            bounds.Left,
            bounds.Top,
            bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top);
        var target = CalculateTaskbarDismissalTarget(current);

        _isHiddenToTray = true;
        _visibilityMotion = PanelVisibilityMotion.Closing;
        // 收起时文字与亚克力背板必须作为同一个窗口层运动。内容透明度淡出会让
        // 前景先消失，留下还在下移的背板；因此这里保持内容完全不透明。
        // Text and the acrylic backdrop must travel as one window layer while closing.
        // A separate content fade makes the foreground vanish first and leaves the
        // backdrop still moving, so content remains opaque here.
        // 关闭时沿用当前页面，不能把设置页先切成路由页。下次打开时入口仍会
        // 调用 SnapToRoutePanel()，所以默认打开页面的行为不变。
        // Keep the current page during closing instead of switching settings back to
        // the route page first. Show paths still call SnapToRoutePanel(), preserving
        // the default route page on the next open.
        var closingSettings = _isSettingsPage;
        _fadeFromRoute = closingSettings ? 0d : 1d;
        _fadeFromSettings = closingSettings ? 1d : 0d;
        _fadeToRoute = closingSettings ? 0d : 1d;
        _fadeToSettings = closingSettings ? 1d : 0d;
        RouteView.Visibility = closingSettings ? Visibility.Collapsed : Visibility.Visible;
        SettingsView.Visibility = closingSettings ? Visibility.Visible : Visibility.Collapsed;
        _panelAnimator.Start(
            current,
            target,
            Services.PanelTransition.CalculateVisibilityClosingDuration(current, target),
            Services.PanelTransition.EaseVisibilityClosing);
        _panelAnimationTimer?.Start();
        return true;
    }

    private RectInt32 CalculateTaskbarDismissalTarget(RectInt32 current)
    {
        var taskbar = NativeMethods.FindTaskbarForWindow(_windowHandle);
        if (taskbar != nint.Zero && NativeMethods.GetWindowRect(taskbar, out var bounds))
        {
            var taskbarBounds = new RectInt32(
                bounds.Left,
                bounds.Top,
                bounds.Right - bounds.Left,
                bounds.Bottom - bounds.Top);
            return ConstrainDismissalTargetToCurrentDisplay(
                CalculateTaskbarDismissalTarget(current, taskbarBounds));
        }

        // Taskbar geometry is unavailable during shell restart or RDP transitions.
        // Keep the old short motion as a conservative fallback; ParkOffscreen still
        // guarantees that the panel ends fully hidden.
        return ConstrainDismissalTargetToCurrentDisplay(
            OffsetVertically(current, Services.PanelDpiGeometry.ToPixels(PopupVisibilityOffset, _panelDpi)));
    }

    private RectInt32 ConstrainDismissalTargetToCurrentDisplay(RectInt32 target)
    {
        return NativeMethods.TryGetMonitorBounds(_windowHandle, out var monitorBounds)
            ? ConstrainRectToBounds(target, monitorBounds)
            : target;
    }

    internal static RectInt32 ConstrainRectToBounds(
        RectInt32 rect,
        RectInt32 bounds)
    {
        var maximumX = Math.Max(bounds.X, bounds.X + bounds.Width - rect.Width);
        var maximumY = Math.Max(bounds.Y, bounds.Y + bounds.Height - rect.Height);
        return new RectInt32(
            Math.Clamp(rect.X, bounds.X, maximumX),
            Math.Clamp(rect.Y, bounds.Y, maximumY),
            rect.Width,
            rect.Height);
    }

    internal static RectInt32 CalculateTaskbarDismissalTarget(
        RectInt32 current,
        RectInt32 taskbar)
    {
        var horizontalOverlap = current.X < taskbar.X + taskbar.Width
            && current.X + current.Width > taskbar.X;
        var verticalOverlap = current.Y < taskbar.Y + taskbar.Height
            && current.Y + current.Height > taskbar.Y;

        if (horizontalOverlap && current.Y + current.Height <= taskbar.Y)
        {
            // Horizontal taskbar below the panel: keep the window's bottom edge at
            // the taskbar's bottom edge. Putting the window's top at taskbar.Y would
            // send its remaining height into a monitor below this one during the
            // animation.
            return new RectInt32(
                current.X,
                taskbar.Y + taskbar.Height - current.Height,
                current.Width,
                current.Height);
        }

        if (horizontalOverlap && current.Y >= taskbar.Y + taskbar.Height)
        {
            // Horizontal taskbar above the panel: stop at its top edge. Moving to
            // taskbar.Y + taskbar.Height - current.Height would cross above the
            // current monitor and could expose the panel on a monitor above it.
            return new RectInt32(
                current.X,
                taskbar.Y,
                current.Width,
                current.Height);
        }

        if (verticalOverlap && current.X + current.Width <= taskbar.X)
        {
            // Vertical taskbar to the right of the panel.
            return new RectInt32(
                taskbar.X + taskbar.Width - current.Width,
                current.Y,
                current.Width,
                current.Height);
        }

        if (verticalOverlap && current.X >= taskbar.X + taskbar.Width)
        {
            // Vertical taskbar to the left of the panel.
            return new RectInt32(taskbar.X, current.Y, current.Width, current.Height);
        }

        // The popup can be anchored to AF Media instead of the taskbar. Preserve the
        // existing direction when the two rectangles have no adjacent edge.
        return OffsetVertically(current, PopupVisibilityOffset);
    }

    private void SetWindowTopmost(bool isTopmost)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = isTopmost;
        }
    }

    private void PlaceBehindTaskbar()
    {
        if (_windowHandle == nint.Zero)
        {
            return;
        }

        var taskbar = NativeMethods.FindTaskbarForWindow(_windowHandle);
        var insertAfter = taskbar == nint.Zero ? new IntPtr(1) : taskbar;
        NativeMethods.SetWindowPos(
            _windowHandle,
            insertAfter,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    private void FinishHideToTray()
    {
        SuspendDesktopSnapshotForTray();
        _resizePendingDuringVisibilityMotion = false;
        _visibilityMotion = PanelVisibilityMotion.None;
        CompletePanelTransition();
        ParkOffscreen();
        // The window is now fully outside the desktop. Prepare the route page while it
        // is hidden so the next reveal never presents the settings page's last frame.
        SnapToRoutePanel();
        QueueHiddenMemoryTrim();
    }

    private void EnsureWindowPrimedOffscreen(int width, int height)
    {
        if (_windowHandle == nint.Zero || width <= 0 || height <= 0)
        {
            return;
        }

        if (!NativeMethods.TryGetVirtualDesktopBounds(out var virtualDesktop))
        {
            return;
        }

        var parked = CalculateParkedPosition(virtualDesktop);
        if (NativeMethods.IsWindowVisible(_windowHandle) && !NativeMethods.IsOffAllDisplays(_windowHandle))
        {
            return;
        }

        var parkedOk = NativeMethods.SetWindowPos(
            _windowHandle,
            nint.Zero,
            parked.X,
            parked.Y,
            width,
            height,
            SwpNoZOrder | SwpNoActivate | SwpNoCopyBits);
        if (!parkedOk || !NativeMethods.IsOffAllDisplays(_windowHandle))
        {
            return;
        }

        _isParkedOffscreen = true;
        if (!NativeMethods.IsWindowVisible(_windowHandle))
        {
            AppWindow.Show();
            _ = NativeMethods.SetWindowPos(
                _windowHandle,
                nint.Zero,
                parked.X,
                parked.Y,
                width,
                height,
                SwpNoZOrder | SwpNoActivate | SwpNoCopyBits);
        }
    }

    /// <summary>
    /// 收起面板时把窗口挪到虚拟桌面之外，而不是 Hide()。AppWindow.Hide()/Show() 会让 DWM 把
    /// 亚克力背板重新淡入一次：第一帧先铺不透明的回退色，再在两三百毫秒里渐到真正的材质，
    /// 肉眼看就是“先进来一团纯色再变透明”。窗口一直保持显示，系统就没有这段重播；收起方向
    /// 本来就是瞬时的，不受影响。挪位置而不是改尺寸，窗口和 XAML 内容都不用重新布局。
    /// Parks the panel outside the virtual desktop instead of hiding it. Hide/Show makes DWM
    /// replay the acrylic fade-in, whose first frame is the opaque fallback colour — the flash
    /// the user sees. A window that is never hidden has no such transition to replay. Only the
    /// position changes, so neither the window nor the XAML content has to lay out again.
    /// </summary>
    private void ParkOffscreen()
    {
        if (_windowHandle == nint.Zero
            || !NativeMethods.TryGetVirtualDesktopBounds(out var virtualDesktop))
        {
            AppWindow.Hide();
            return;
        }

        var parked = CalculateParkedPosition(virtualDesktop);
        var parkedOk = NativeMethods.SetWindowPos(
            _windowHandle,
            nint.Zero,
            parked.X,
            parked.Y,
            0,
            0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate);

        // 兜底校验：万一停靠点仍然压在某块显示器上（比如虚拟桌面边界报告不准），
        // 宁可回到原来的 Hide() 也不要让用户看到一块挂在屏幕外的面板被拖回眼里。
        // Safety net: if the parked point still lands on a display (a lying virtual-desktop
        // rect, say), fall back to the original Hide() rather than leave the panel reachable.
        if (!parkedOk || !NativeMethods.IsOffAllDisplays(_windowHandle))
        {
            _isParkedOffscreen = false;
            StopParkWatchdog();
            AppWindow.Hide();
            return;
        }

        _isParkedOffscreen = true;
        StartParkWatchdog();
    }

    /// <summary>
    /// 面板重新回到屏幕里。窗口一直没被隐藏，所以正常路径下只需清掉停靠标记；只有停靠失败
    /// 退回到 Hide() 时才需要真的 Show()，那条路径也照旧会重播一次淡入。
    /// Brings the panel back on screen. The window was never hidden, so the normal path only
    /// clears the parked flag; a real Show() is needed just for the fallback that had to Hide().
    /// </summary>
    private void ShowParkedWindow()
    {
        StopParkWatchdog();

        if (_isParkedOffscreen)
        {
            _isParkedOffscreen = false;
            return;
        }

        AppWindow.Show();
    }

    private void StartParkWatchdog()
    {
        if (_parkWatchdog is null)
        {
            _parkWatchdog = _dispatcherQueue?.CreateTimer();
            if (_parkWatchdog is null)
            {
                return;
            }

            _parkWatchdog.Interval = ParkWatchdogInterval;
            _parkWatchdog.IsRepeating = true;
            _parkWatchdog.Tick += (_, _) => VerifyParkedOffscreen();
        }

        _parkWatchdog.Start();
    }

    private void StopParkWatchdog() => _parkWatchdog?.Stop();

    /// <summary>
    /// 复核面板确实还在屏幕外；被系统拉回屏幕上就再送出去一次，让“收起 = 看不见”一直成立。
    /// Rechecks that the panel really is still off screen and parks it again when the system has
    /// pulled it back, so "collapsed means invisible" keeps holding.
    /// </summary>
    private void VerifyParkedOffscreen()
    {
        if (!_isHiddenToTray || !_isParkedOffscreen)
        {
            StopParkWatchdog();
            return;
        }

        if (NativeMethods.IsOffAllDisplays(_windowHandle))
        {
            return;
        }

        ParkOffscreen();
        ReleaseForegroundToPreviousOwner();
    }

    /// <summary>
    /// 面板停到屏幕外之后它依然是前台窗口，键盘输入会被这个看不见的窗口吃掉，所以在收起
    /// 之后必须显式把前台还出去。还回抢走前台之前的那一个窗口最符合用户直觉（通常是刚才在
    /// 用的程序），拿不到就交回系统外壳。
    /// A parked window stays the foreground window, so keystrokes would disappear into an
    /// invisible panel. Handing the foreground back is therefore part of hiding. The window that
    /// held it before the panel came up is the natural recipient; the shell is the fallback.
    /// </summary>
    private void ReleaseForegroundToPreviousOwner()
    {
        if (NativeMethods.GetForegroundWindow() != _windowHandle)
        {
            // 前台已经在别的窗口手上（失焦收起这条路径本来就是这样），没什么要还的。
            // Something else already owns the foreground, which is the case on the
            // focus-collapse path; there is nothing to hand back.
            return;
        }

        if (TryActivate(_foregroundBeforeShow))
        {
            _foregroundBeforeShow = nint.Zero;
            return;
        }

        _ = TryActivate(NativeMethods.GetShellWindow());
        _foregroundBeforeShow = nint.Zero;
    }

    private void RememberForegroundOwner()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        _foregroundBeforeShow = foreground != nint.Zero && foreground != _windowHandle
            ? foreground
            : nint.Zero;
    }

    private bool TryActivate(IntPtr windowHandle)
    {
        return windowHandle != nint.Zero
            && windowHandle != _windowHandle
            && NativeMethods.IsWindow(windowHandle)
            && NativeMethods.SetForegroundWindow(windowHandle);
    }

    /// <summary>
    /// 停靠点：贴住虚拟桌面下边缘再往外挪一个 <see cref="ParkOffset"/>，横向落在最左侧。
    /// The parked point: one <see cref="ParkOffset"/> below the virtual desktop's bottom edge,
    /// sitting at its left side.
    /// </summary>
    internal static PointInt32 CalculateParkedPosition(RectInt32 virtualDesktop)
    {
        return new PointInt32(
            virtualDesktop.X,
            virtualDesktop.Y + virtualDesktop.Height + ParkOffset);
    }

    /// <summary>
    /// 隐藏到托盘后延迟执行内存修剪；面板重新显示时自动停止，可见期间零打扰。
    /// Defers memory trimming until after the panel hides to tray; it skips trimming
    /// automatically when the panel is shown again, leaving visible frames untouched.
    /// </summary>
    private void QueueHiddenMemoryTrim()
    {
        if (_memoryTrimQueued)
        {
            return;
        }

        _memoryTrimQueued = true;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(1500).ConfigureAwait(false);
                if (_isHiddenToTray)
                {
                    Services.MemoryCaretaker.CollectAndTrim();
                }
            }
            finally
            {
                _memoryTrimQueued = false;
            }
        });
    }

    public void ToggleFromTray()
    {
        if (_isHiddenToTray)
        {
            ShowFromTray();
        }
        else
        {
            HideToTray();
        }
    }

    public void ShowSettings()
    {
        Services.DiagnosticsLogService.Write("settings-opened");
        SwitchPanel(showSettings: true, animate: true);
    }

    public void ShowRoute()
    {
        Services.DiagnosticsLogService.Write("route-opened");
        SwitchPanel(showSettings: false, animate: true);
    }

    /// <summary>滚轮拦截器回调：滚动当前显示的页面。</summary>
    /// <summary>Wheel-interceptor callback: scrolls whichever page is visible.</summary>
    private void HandlePanelWheel(int delta)
    {
        var viewer = _isSettingsPage ? SettingsView.ScrollViewer : RouteView.ScrollViewer;
        if (viewer is null)
        {
            return;
        }

        var step = delta > 0 ? -60d : 60d;
        viewer.ChangeView(null, viewer.VerticalOffset + step, null);
    }

    /// <summary>
    /// 合并同一布局周期内的多次内容尺寸通知。
    /// 亮度/音量展开会先改变可见性，随后由布局系统发出 SizeChanged；只在布局稳定后
    /// 调整一次窗口，避免重复启动尺寸动画导致页面出现空白帧。
    /// </summary>
    private void QueueRouteContentResize()
    {
        if (_routeResizeQueued)
        {
            return;
        }

        _routeResizeQueued = true;
        if (_dispatcherQueue is null || !_dispatcherQueue.TryEnqueue(() =>
        {
            _routeResizeQueued = false;
            ResizeToRouteContent(animate: false);
        }))
        {
            _routeResizeQueued = false;
            ResizeToRouteContent(animate: false);
        }
    }

    /// <summary>
    /// 路由页与设置页互相切换：内容在同一 UI 帧内完成原子替换，窗口高度再平滑过渡到
    /// 目标页面需要的尺寸。两页共用一个窗口，先准备好目标页可以避免切换时出现空白或残留。
    /// Switches between the route page and the settings page: content is swapped atomically
    /// in one UI frame, then the window transitions smoothly to the target page's size. The
    /// pages share one window, so preparing the target before the resize avoids blank frames
    /// and stale content during the switch.
    /// </summary>
    private void SwitchPanel(bool showSettings, bool animate) =>
        _ = RunPanelTaskAsync(() => SwitchPanelAsync(showSettings, animate));

    private async Task SwitchPanelAsync(bool showSettings, bool animate)
    {
        if (_isWindowClosed) return;
        var operation = BeginPanelPreparation();
        try
        {
            if (showSettings)
            {
                SettingsView.PrepareForDisplay(GetPanelLogicalWidth());
            }
            else if (RouteView.Visibility != Visibility.Visible)
            {
                RouteView.Opacity = 0;
                RouteView.Visibility = Visibility.Visible;
                RouteView.UpdateLayout();
            }

            var targetHeight = showSettings ? GetSettingsPanelHeight() : GetRoutePanelHeight();
            var targetSize = new SizeInt32(GetPanelWidth(), targetHeight);
            var targetRect = CalculateWindowRect(targetSize);

            if (ShouldUseSnapshotBackdrop() && !_isHiddenToTray)
            {
                if (!HasSnapshotCovering(targetRect))
                {
                    await CaptureDesktopSnapshotAsync(targetRect);
                }
                else
                {
                    RequestHeaderBackdropContrastUpdate(targetRect);
                }
            }
            if (!IsCurrentPanelOperation(operation)) return;

            var currentRect = GetCurrentWindowRect();
            var shouldAnimate = animate
                && _panelAnimator is not null
                && !IsSameRect(currentRect, targetRect)
                && IsWindowMotionEnabled()
                && _visibilityMotion == PanelVisibilityMotion.None
                && !_snapshotWindowHidden
                && !_isHiddenToTray;
            if (shouldAnimate)
            {
                var pinnedWidth = Math.Max(currentRect.Width, targetRect.Width);
                var pinnedHeight = Math.Max(currentRect.Height, targetRect.Height);
                PinChildBridgeSize(pinnedWidth, pinnedHeight);
                if (targetRect.Height > currentRect.Height)
                {
                    RootSurface.UpdateLayout();
                    await YieldForCompositionCommitAsync();
                    if (!IsCurrentPanelOperation(operation)) return;
                }
            }

            Services.DiagnosticsLogService.Write(
                showSettings ? "settings-panel-rect" : "route-panel-rect",
                details: $"Base={FormatRect(_panelSessionBaseRect)};Target={FormatRect(targetRect)}");
            _isSettingsPage = showSettings;
            // The two pages share one Grid layer. Commit the content swap atomically before
            // resizing the window: fading the incoming page from zero after hiding the outgoing
            // page leaves a blank frame (and the fallback snapshot path makes that delay longer).
            // The window rectangle can still animate, but page content is always ready on the
            // first frame of the new page.
            if (showSettings)
            {
                RouteView.Opacity = 0;
                RouteView.Visibility = Visibility.Collapsed;
                SettingsView.Opacity = 1;
                SettingsView.Visibility = Visibility.Visible;
            }
            else
            {
                SettingsView.CloseOpenDropDowns();
                SettingsView.Opacity = 0;
                SettingsView.Visibility = Visibility.Collapsed;
                RouteView.Opacity = 1;
                RouteView.Visibility = Visibility.Visible;
            }

            SetRoutePanelVisible(!showSettings && !_isHiddenToTray);
            Services.PanelWheelInterceptor.Attach(_windowHandle, HandlePanelWheel);

            _fadeFromRoute = RouteView.Opacity;
            _fadeFromSettings = SettingsView.Opacity;
            _fadeToRoute = showSettings ? 0d : 1d;
            _fadeToSettings = showSettings ? 1d : 0d;

            RestoreWindowAfterSnapshotCapture(allowDuringPreparation: true);
            _resizePendingDuringVisibilityMotion = false;
            RootSurface.UpdateLayout();
            ResizeWindow(
                targetHeight,
                animate,
                showSettings
                    ? Services.PanelTransition.SettingsExpansionDuration
                    : null,
                showSettings
                    ? Services.PanelTransition.EaseElasticGrow
                    : Services.PanelTransition.Ease);
        }
        finally
        {
            CompletePanelPreparation(operation);
        }
    }

    /// <summary>
    /// 设置页高度按内容自适应（与路由页同策略）：显示器映射行等内容增减时窗口随之
    /// 变化，避免固定高度把底部内容裁掉、看起来像“无法滚动”。超出工作区时钳制，
    /// 由页内 ScrollViewer 负责滚动。
    /// The settings page height adapts to its content (same policy as the route page):
    /// the window follows the monitor-mapping rows instead of clipping them behind a
    /// fixed height that reads as "cannot scroll". Clamped to the work area; the page's
    /// own ScrollViewer takes over when the content still exceeds the screen.
    /// </summary>
    private int GetSettingsPanelHeight()
    {
        var desiredHeight = SettingsView.GetDesiredWindowHeight(GetPanelLogicalWidth());
        return GetPanelSize(desiredHeight).Height;
    }

    /// <summary>
    /// 无过渡地把面板复位成“路由页完整显示”。面板停在屏幕外时也提前执行该复位，
    /// 让下一次显示直接使用已经提交的路由页画面。
    /// Resets the panel to a fully shown route page with no transition. The reset also
    /// runs while the panel is parked off screen, so the next reveal uses a committed
    /// route-page frame instead of the previous settings-page frame.
    /// </summary>
    private void SnapToRoutePanel()
    {
        _isSettingsPage = false;
        _fadeFromRoute = 1d;
        _fadeFromSettings = 0d;
        _fadeToRoute = 1d;
        _fadeToSettings = 0d;
        // The caller will place the window at the correct route start position. Snapping
        // to an in-flight closing target first creates a visible intermediate jump when
        // the user reopens the panel before the close animation has fully settled.
        StopPanelAnimation(snapToTarget: false);
        CompletePanelTransition();
    }

    private void ResizeToRouteContent(bool animate = true)
    {
        // 设置页显示期间路由页的内容变化（比如后台刷新行高）不能反过来改写窗口高度。
        // While the settings page owns the panel, content changes on the route page (a
        // background refresh growing a row, say) must not drive the window height.
        if (_isSettingsPage || RouteView.Visibility != Visibility.Visible)
        {
            return;
        }
        if (_panelOperationPending)
        {
            _resizePendingDuringVisibilityMotion = true;
            return;
        }

        var targetHeight = GetRoutePanelHeight();
        if (_panelAnimator is { IsRunning: true })
        {
            var targetRect = CalculateWindowRect(new SizeInt32(GetPanelWidth(), targetHeight));
            if (IsSameRect(_panelAnimator.Target, targetRect))
            {
                return;
            }

            animate = true;
        }

        ResizeWindow(targetHeight, animate);
    }

    private void ResizeToSettingsContent(bool animate = false)
    {
        if (_panelOperationPending || !_isSettingsPage || SettingsView.Visibility != Visibility.Visible)
        {
            return;
        }

        var targetHeight = GetSettingsPanelHeight();
        if (_panelAnimator is { IsRunning: true } && SettingsView.PreviewPanelWidth is null)
        {
            var targetRect = CalculateWindowRect(new SizeInt32(GetPanelWidth(), targetHeight));
            if (IsSameRect(_panelAnimator.Target, targetRect))
            {
                return;
            }

            ResizeWindow(
                targetHeight,
                animate: true,
                Services.PanelTransition.SettingsExpansionDuration,
                Services.PanelTransition.EaseElasticGrow);
            return;
        }

        ResizeWindow(targetHeight, animate);
    }

    private int GetRoutePanelHeight()
    {
        var desiredHeight = RouteView.GetDesiredWindowHeight(GetPanelLogicalWidth());
        return GetPanelSize(desiredHeight).Height;
    }

    private int ConfiguredPanelWidth => SettingsView.PreviewPanelWidth ?? LiveRouteState.PanelWidth;

    // Keep XAML measurement in DIPs and convert only at the AppWindow boundary.
    private SizeInt32 GetPanelSize(int logicalHeight) =>
        Services.PanelDpiGeometry.CalculatePanelSize(
            new SizeInt32(ConfiguredPanelWidth, logicalHeight),
            PopupMinimumHeight,
            _panelDisplayArea?.WorkArea,
            _panelDpi,
            PopupMargin);

    private int GetPanelWidth() => GetPanelSize(PopupHeight).Width;

    private int GetPanelLogicalWidth() =>
        Math.Min(ConfiguredPanelWidth, (int)Math.Floor(GetPanelWidth() * 96d / (_panelDpi == 0 ? 96 : _panelDpi)));

    private RectInt32 CalculateRouteWindowRect() =>
        CalculateWindowRect(new SizeInt32(GetPanelWidth(), GetRoutePanelHeight()));

    private static RectInt32 OffsetVertically(RectInt32 rect, int offset) =>
        new(rect.X, rect.Y + offset, rect.Width, rect.Height);

    /// <summary>
    /// 把面板过渡到目标高度。面板贴在工作区右下角，高度变化时位置必须同步上移，否则
    /// 底边会跟着一起动；动画期间两者作为同一个矩形一起插值，视觉上只有上边缘在生长。
    /// Transitions the panel to the requested height. The panel is anchored to the bottom
    /// right of the work area, so the vertical position has to move together with the
    /// height; interpolating one rectangle keeps the bottom edge visually still and lets
    /// only the top edge grow.
    /// </summary>
    private void ResizeWindow(
        int height,
        bool animate,
        TimeSpan? duration = null,
        Func<double, double>? easing = null)
    {
        // Visibility motion owns the live window rectangle. A content refresh during
        // that motion must wait, otherwise it restarts the animator and causes a hitch.
        if (_visibilityMotion != PanelVisibilityMotion.None || _snapshotWindowHidden)
        {
            _resizePendingDuringVisibilityMotion = true;
            return;
        }

        // 停靠（离屏）期间绝不能移动窗口：后台的内容变化（路由行高刷新之类）会走到这里，
        // 一次 MoveAndResize 就能把停在外面的面板拽回屏幕上。
        // Never move the window while it is parked off screen: background content changes (a
        // route row growing, say) reach this method, and a single MoveAndResize would drag the
        // parked panel right back into view.
        if (_isHiddenToTray && _visibilityMotion == PanelVisibilityMotion.None)
        {
            StopPanelAnimation(snapToTarget: false);
            CompletePanelTransition();
            return;
        }

        var size = new SizeInt32(GetPanelWidth(), height);
        var targetRect = CalculateWindowRect(size);
        var currentRect = GetCurrentWindowRect();

        if (!animate
            || _panelAnimator is null
            || IsSameRect(currentRect, targetRect)
            || !IsWindowMotionEnabled())
        {
            StopPanelAnimation(snapToTarget: false);
            UnpinChildBridgeSize();
            if (_snapshotCaptureBounds is not null && !_snapshotWindowHidden && !_isParkedOffscreen)
            {
                UpdateSnapshotViewport(targetRect);
            }
            AppWindow.MoveAndResize(targetRect);
            CompletePanelTransition();
            return;
        }

        PinChildBridgeSize(
            Math.Max(currentRect.Width, targetRect.Width),
            Math.Max(currentRect.Height, targetRect.Height));
        _panelAnimator.Start(currentRect, targetRect, duration, easing);
        _panelAnimationTimer?.Start();
    }

    /// <summary>
    /// 取窗口当前真实矩形作为动画起点。用 GetWindowRect 而不是 AppWindow 的缓存值，
    /// 避免被上一次系统侧的位置修正（多屏缩放、任务栏变化）带偏。
    /// Reads the live window rectangle as the animation origin. GetWindowRect is preferred
    /// over the cached AppWindow values so an earlier system-side correction (per-monitor
    /// scaling, taskbar changes) cannot skew the start frame.
    /// </summary>
    private RectInt32 GetCurrentWindowRect()
    {
        if (NativeMethods.GetWindowRect(_windowHandle, out var bounds))
        {
            return new RectInt32(
                bounds.Left,
                bounds.Top,
                bounds.Right - bounds.Left,
                bounds.Bottom - bounds.Top);
        }

        return new RectInt32(
            AppWindow.Position.X,
            AppWindow.Position.Y,
            AppWindow.Size.Width,
            AppWindow.Size.Height);
    }

    private void InitializePanelAnimationTimer()
    {
        _panelAnimationTimer = _dispatcherQueue?.CreateTimer();
        if (_panelAnimationTimer is null)
        {
            return;
        }

        _panelAnimationTimer.Interval = PanelAnimationFrameInterval;
        _panelAnimationTimer.IsRepeating = true;
        _panelAnimationTimer.Tick += (_, _) =>
        {
            if (_panelAnimator?.Tick() == true)
            {
                return;
            }

            _panelAnimationTimer?.Stop();
            if (_visibilityMotion == PanelVisibilityMotion.Closing)
            {
                FinishHideToTray();
                return;
            }

            _visibilityMotion = PanelVisibilityMotion.None;
            CompletePanelTransition();
            if (_resizePendingDuringVisibilityMotion && !_isHiddenToTray)
            {
                _resizePendingDuringVisibilityMotion = false;
                RefreshPanelForCurrentDpi();
            }
        };
    }

    private void StopPanelAnimation(bool snapToTarget)
    {
        if (_panelAnimator is not null)
        {
            if (snapToTarget && _panelAnimator.IsRunning)
            {
                var target = _panelAnimator.Target;
                _panelAnimator.Cancel();
                UnpinChildBridgeSize();
                AppWindow.MoveAndResize(target);
            }
            else
            {
                _panelAnimator.Cancel();
                UnpinChildBridgeSize();
            }
        }

        _panelAnimationTimer?.Stop();
    }

    /// <summary>动画的每一帧：一个窗口矩形配一个已缓动的进度，尺寸与透明度同帧落地。</summary>
    private void ApplyPanelFrame(RectInt32 rect, double progress)
    {
        if (_snapshotCaptureBounds is not null && !_snapshotWindowHidden && !_isParkedOffscreen)
        {
            UpdateSnapshotViewport(rect);
        }

        RouteView.Opacity = Interpolate(_fadeFromRoute, _fadeToRoute, progress);
        SettingsView.Opacity = Interpolate(_fadeFromSettings, _fadeToSettings, progress);

        if (_visibilityMotion != PanelVisibilityMotion.None &&
            _windowHandle != nint.Zero)
        {
            var moved = NativeMethods.SetWindowPos(
                _windowHandle,
                nint.Zero,
                rect.X,
                rect.Y,
                0,
                0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpNoCopyBits);
            if (!moved)
            {
                AppWindow.MoveAndResize(rect);
            }
        }
        else if (_windowHandle != nint.Zero)
        {
            var moved = NativeMethods.SetWindowPos(
                _windowHandle,
                nint.Zero,
                rect.X,
                rect.Y,
                rect.Width,
                rect.Height,
                SwpNoZOrder | SwpNoActivate | SwpNoCopyBits);
            if (!moved)
            {
                AppWindow.MoveAndResize(rect);
            }
        }
        else
        {
            AppWindow.MoveAndResize(rect);
        }
    }

    /// <summary>把两页对齐到目标状态：该显示的显示、该折叠的折叠，不留半透明残留。</summary>
    private void CompletePanelTransition()
    {
        UnpinChildBridgeSize();
        RouteView.Opacity = _fadeToRoute;
        SettingsView.Opacity = _fadeToSettings;
        RouteView.Visibility = _fadeToRoute > 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = _fadeToSettings > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_isHiddenToTray && !_isParkedOffscreen)
        {
            EnsureLiveBackdropTimerState();
            RequestHeaderBackdropContrastUpdate();
        }
    }

    private static double Interpolate(double from, double to, double progress) =>
        from + ((to - from) * progress);

    private static bool IsSameRect(RectInt32 first, RectInt32 second) =>
        first.X == second.X
        && first.Y == second.Y
        && first.Width == second.Width
        && first.Height == second.Height;

    /// <summary>
    /// 用户在系统里关掉“显示动画效果”或自选辅助功能后不再播放过渡，直接落位。
    /// Honors the system "show animations" / reduced-motion preference by snapping
    /// straight to the target instead of playing the transition.
    /// </summary>
    private static bool IsWindowMotionEnabled()
    {
        return NativeMethods.IsClientAreaAnimationEnabled();
    }

    public void ExitApplication()
    {
        if (RouteView.DataContext is RoutePanelViewModel panel)
        {
            panel.Dispose();
        }

        LiveRouteState.MediaFeatureChanged -= OnMediaFeatureChanged;
        LiveRouteState.WindowBackdropChanged -= OnWindowBackdropChanged;
        Services.PanelWheelInterceptor.Detach();
        _mediaWidgetHost.Dispose();
        _trayIcon?.AllowWindowClose();
        _trayIcon?.Dispose();
        Close();
    }

    private void OnMediaFeatureChanged(object? sender, EventArgs e) => SyncMediaWidget();

    private void OnWindowBackdropChanged(object? sender, EventArgs e) => ApplyWindowBackdrop();

    private static Brush CreateBackdropTintBrush(
        ElementTheme theme,
        BackdropMaterialMode materialMode)
    {
        var color = materialMode == BackdropMaterialMode.FrostedGlass
            ? theme == ElementTheme.Light
                ? Windows.UI.Color.FromArgb(0x2C, 0xEF, 0xF7, 0xFF)
                : Windows.UI.Color.FromArgb(0x38, 0x1A, 0x26, 0x38)
            : theme == ElementTheme.Light
                ? Windows.UI.Color.FromArgb(0x48, 0xF9, 0xFB, 0xFF)
                : Windows.UI.Color.FromArgb(0x58, 0x12, 0x16, 0x22);
        return new Microsoft.UI.Xaml.Media.SolidColorBrush(color);
    }

    private void SyncMediaWidget()
    {
        if (LiveRouteState.IsMediaPlayerFeatureEnabled)
        {
            _mediaWidgetHost.Start();
        }
        else
        {
            _mediaWidgetHost.Stop();
        }
    }

    /// <summary>
    /// 面板矩形 = 该尺寸下的落点 + 该尺寸。位移和改尺寸合成一个矩形，动画才能把两者
    /// 当成同一个运动来插值。
    /// The panel rectangle is the anchor position for that size plus the size itself.
    /// Folding the move and the resize into one rectangle is what lets the animation treat
    /// them as a single motion.
    /// </summary>
    private RectInt32 CalculateWindowRect(SizeInt32 size)
    {
        if (_panelDisplayArea is not { } displayArea)
        {
            var position = CalculateWindowPosition(size);
            return new RectInt32(position.X, position.Y, size.Width, size.Height);
        }

        var workArea = displayArea.WorkArea;
        var maxSize = Services.PanelDpiGeometry.CalculatePanelSize(
            new SizeInt32(RouteConfiguration.MaximumPanelWidth, PopupHeight),
            PopupMinimumHeight,
            workArea,
            _panelDpi,
            PopupMargin);
        if (_panelSessionBaseRect is not { } baseRect)
        {
            var initialPosition = CalculateWindowPosition(size);
            baseRect = new RectInt32(initialPosition.X, initialPosition.Y, size.Width, size.Height);
            _panelSessionBaseRect = baseRect;
            SettingsView.SetPanelWidthSliderAlignment(
                ShouldAnchorLeftEdge(baseRect, workArea, maxSize.Width));
        }

        var margin = Services.PanelDpiGeometry.ToPixels(PopupMargin, _panelDpi);
        var anchorTopEdge = ShouldAnchorTopEdge(_panelAnchorBounds, baseRect, workArea, margin);
        return CalculateAnchoredPanelRect(baseRect, size, workArea, maxSize.Width, anchorTopEdge);
    }

    internal static bool ShouldAnchorLeftEdge(
        RectInt32 baseRect,
        RectInt32 workArea,
        int maxPanelWidthPixels) =>
        (baseRect.X + baseRect.Width) - maxPanelWidthPixels < workArea.X;

    internal static bool ShouldAnchorTopEdge(
        RectInt32? anchorBounds,
        RectInt32 baseRect,
        RectInt32 workArea,
        int margin) =>
        anchorBounds is { } bounds && bounds.Y - baseRect.Height - margin < workArea.Y;

    internal static RectInt32 CalculateAnchoredPanelRect(
        RectInt32 baseRect,
        SizeInt32 targetSize,
        RectInt32 workArea,
        int maxPanelWidthPixels,
        bool anchorTopEdge = false)
    {
        var anchorLeft = ShouldAnchorLeftEdge(baseRect, workArea, maxPanelWidthPixels);
        var desiredX = anchorLeft
            ? baseRect.X
            : (baseRect.X + baseRect.Width) - targetSize.Width;
        var maxX = Math.Max(workArea.X, workArea.X + workArea.Width - targetSize.Width);
        var x = Math.Clamp(desiredX, workArea.X, maxX);

        var desiredY = anchorTopEdge
            ? baseRect.Y
            : (baseRect.Y + baseRect.Height) - targetSize.Height;
        var maxY = Math.Max(workArea.Y, workArea.Y + workArea.Height - targetSize.Height);
        var y = Math.Clamp(desiredY, workArea.Y, maxY);

        return new RectInt32(x, y, targetSize.Width, targetSize.Height);
    }

    private PointInt32 CalculateWindowPosition(SizeInt32 size)
    {
        var displayArea = _panelDisplayArea;
        if (displayArea is null)
        {
            var current = GetCurrentWindowRect();
            return new PointInt32(current.X, current.Y);
        }

        var margin = Services.PanelDpiGeometry.ToPixels(PopupMargin, _panelDpi);
        var workArea = displayArea.WorkArea;
        return _panelAnchorBounds is { } anchorBounds
            ? CalculateMediaWidgetPopupPosition(anchorBounds, size, workArea, margin)
            : new PointInt32(
                workArea.X + Math.Max(0, workArea.Width - size.Width - margin),
                workArea.Y + Math.Max(0, workArea.Height - size.Height - margin));
    }

    private void ResolvePanelDisplayTarget()
    {
        _panelSessionBaseRect = null;
        _panelAnchorBounds = _mediaWidgetAnchor;
        if (_panelAnchorBounds is null && _trayIcon?.TryGetIconBounds(out var trayBounds) == true)
        {
            _panelAnchorBounds = trayBounds;
        }

        _panelDisplayArea = _panelAnchorBounds is { } bounds
            ? DisplayArea.GetFromPoint(
                new PointInt32(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2),
                DisplayAreaFallback.Nearest)
            : GetDisplayAreaAtCursor();
        _panelDisplayArea ??= DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        _panelDpi = GetTargetDisplayDpi();
        Services.DiagnosticsLogService.Write("panel-display-target", details:
            $"Dpi={_panelDpi};WorkArea={FormatRect(_panelDisplayArea?.WorkArea)};Anchor={FormatRect(_panelAnchorBounds)}");
    }

    private uint GetTargetDisplayDpi()
    {
        if (_panelDisplayArea is { } displayArea)
        {
            var monitor = Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(displayArea.DisplayId);
            // The live HWND is authoritative after a move, including custom Windows scales.
            // While parked or before a cross-monitor reveal, query the target monitor instead.
            if (!_isParkedOffscreen &&
                monitor == NativeMethods.MonitorFromWindow(_windowHandle, 2) &&
                NativeMethods.GetDpiForWindow(_windowHandle) is > 0 and var windowDpi)
            {
                return windowDpi;
            }

            // GetScaleFactorForMonitor returns legacy scale buckets (for example
            // 140% on a 150% display), not the exact DPI used by PMv2 windows.
            // Explorer's taskbar on this monitor provides the actual window DPI.
            var taskbar = NativeMethods.FindTaskbarForMonitor(monitor);
            if (taskbar != nint.Zero &&
                NativeMethods.GetDpiForWindow(taskbar) is > 0 and var taskbarDpi)
            {
                return taskbarDpi;
            }
        }

        // Explorer may be restarting or have no taskbar on this display. This is
        // only an initial estimate; every reveal reconciles after the HWND moves.
        var dpi = NativeMethods.GetDpiForWindow(_windowHandle);
        return dpi > 0 ? dpi : 96;
    }

    private static string FormatRect(RectInt32? rect) => rect is { } value
        ? $"({value.X},{value.Y},{value.Width}x{value.Height})"
        : "none";

    private void OnRootSurfaceLoaded(object sender, RoutedEventArgs args)
    {
        EnsureWindowSubclasses();
        if (!_isSettingsPage && SettingsView.Visibility != Visibility.Visible)
        {
            SettingsView.PrepareForDisplay(GetPanelLogicalWidth());
            SettingsView.Visibility = Visibility.Collapsed;
            SettingsView.Opacity = 0;
        }

        if (_observedXamlRoot is not null)
        {
            _observedXamlRoot.Changed -= OnXamlRootChanged;
        }

        _observedXamlRoot = RootSurface.XamlRoot;
        if (_observedXamlRoot is not null)
        {
            _rasterizationScale = _observedXamlRoot.RasterizationScale;
            _observedXamlRoot.Changed += OnXamlRootChanged;
            QueueDpiLayoutRefresh();
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (Math.Abs(sender.RasterizationScale - _rasterizationScale) < 0.001)
        {
            return;
        }

        _rasterizationScale = sender.RasterizationScale;
        QueueDpiLayoutRefresh();
    }

    private void QueueDpiLayoutRefresh()
    {
        if (_isHiddenToTray || _dpiResizeQueued)
        {
            return;
        }

        _dpiResizeQueued = true;
        if (_dispatcherQueue?.TryEnqueue(() =>
        {
            _dpiResizeQueued = false;
            RefreshPanelForCurrentDpi();
        }) != true)
        {
            _dpiResizeQueued = false;
        }
    }

    private void RefreshPanelForCurrentDpi()
    {
        if (_isHiddenToTray)
        {
            return;
        }

        if (_panelOperationPending
            || _visibilityMotion != PanelVisibilityMotion.None
            || _snapshotWindowHidden
            || _isParkedOffscreen)
        {
            _resizePendingDuringVisibilityMotion = true;
            return;
        }

        var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        if (displayArea is not null)
        {
            if (_panelDisplayArea?.DisplayId.Value != displayArea.DisplayId.Value)
            {
                _panelAnchorBounds = null;
                _panelSessionBaseRect = null;
            }

            _panelDisplayArea = displayArea;
        }

        var dpi = GetTargetDisplayDpi();
        if (_panelDpi != dpi)
        {
            _panelSessionBaseRect = null;
        }

        _panelDpi = dpi;
        ResizeWindow(_isSettingsPage ? GetSettingsPanelHeight() : GetRoutePanelHeight(), animate: false);
        Services.DiagnosticsLogService.Write("panel-dpi-layout", details:
            $"Dpi={_panelDpi};RasterizationScale={_observedXamlRoot?.RasterizationScale};Size={AppWindow.Size.Width}x{AppWindow.Size.Height}");
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        SettingsView.CommitPendingEdits();
        _isWindowClosed = true;
        _trayRetryTimer?.Stop();
        StopLiveBackdropTimer();
        StopHeaderContrastTimer();
        ++_panelOperationVersion;
        _backdropPolicyMonitor.Changed -= OnBackdropPolicyChanged;
        _backdropPolicyMonitor.Dispose();
        ClearDesktopSnapshotBackdrop();
        RootSurface.Loaded -= OnRootSurfaceLoaded;
        if (_observedXamlRoot is not null)
        {
            _observedXamlRoot.Changed -= OnXamlRootChanged;
            _observedXamlRoot = null;
        }
    }

    internal static PointInt32 CalculateMediaWidgetPopupPosition(
        RectInt32 widgetBounds,
        SizeInt32 popupSize,
        RectInt32 workArea,
        int margin)
    {
        var centeredX = widgetBounds.X + ((widgetBounds.Width - popupSize.Width) / 2);
        var maximumX = Math.Max(workArea.X, workArea.X + workArea.Width - popupSize.Width);
        var x = Math.Clamp(centeredX, workArea.X, maximumX);

        var aboveY = widgetBounds.Y - popupSize.Height - margin;
        var belowY = widgetBounds.Y + widgetBounds.Height + margin;
        var preferredY = aboveY >= workArea.Y ? aboveY : belowY;
        var maximumY = Math.Max(workArea.Y, workArea.Y + workArea.Height - popupSize.Height);
        var y = Math.Clamp(preferredY, workArea.Y, maximumY);
        return new PointInt32(x, y);
    }

    private static DisplayArea? GetDisplayAreaAtCursor()
    {
        return NativeMethods.GetCursorPos(out var cursorPosition)
            ? DisplayArea.GetFromPoint(
                new PointInt32(cursorPosition.X, cursorPosition.Y),
                DisplayAreaFallback.Primary)
            : null;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            _deactivationObservedAt = default;
            return;
        }

        SettingsView.CommitPendingEdits();

        if (!LiveRouteState.IsAutoCollapseEnabled || _isHiddenToTray || _panelOperationPending || _snapshotWindowHidden)
        {
            return;
        }

        // Deactivation can arrive before the Shell tray callback for the same
        // click. The timer performs the decision after the message queue has
        // had a chance to deliver the complete tray click.
        _deactivationObservedAt = DateTimeOffset.UtcNow;
        StartDeactivationMonitor();
    }

    private void InitializeDeactivationMonitor()
    {
        if (_dispatcherQueue is null)
        {
            return;
        }

        _deactivationMonitor = _dispatcherQueue.CreateTimer();
        _deactivationMonitor.Interval = DeactivationPollInterval;
        _deactivationMonitor.IsRepeating = true;
        _deactivationMonitor.Tick += (_, _) => CheckForExternalDeactivation();
    }

    private void StartDeactivationMonitor()
    {
        if (_deactivationMonitor is not null && !_deactivationMonitor.IsRunning)
        {
            _deactivationMonitor.Start();
        }
    }

    private void StopDeactivationMonitor()
    {
        _deactivationMonitor?.Stop();
    }

    private void CheckForExternalDeactivation()
    {
        if (_isHiddenToTray || !LiveRouteState.IsAutoCollapseEnabled || _panelOperationPending || _snapshotWindowHidden)
        {
            return;
        }

        var foregroundWindow = NativeMethods.GetForegroundWindow();
        var foregroundProcessId = foregroundWindow == IntPtr.Zero
            ? 0u
            : NativeMethods.GetWindowProcessId(foregroundWindow);
        var now = DateTimeOffset.UtcNow;

        if (_trayIcon?.IsClickProtectionActive == true)
        {
            return;
        }

        if (_deactivationObservedAt != default &&
            now < _deactivationObservedAt + DeactivationGracePeriod)
        {
            return;
        }

        // Tray activation can take longer than the initial show event. Do not
        // collapse until this window has actually become the foreground window,
        // but do not wait forever if Windows refuses the activation request.
        if (_waitingForForegroundAfterShow)
        {
            if (foregroundProcessId != (uint)Environment.ProcessId)
            {
                if (now < _foregroundWaitDeadline)
                {
                    return;
                }

                _waitingForForegroundAfterShow = false;
            }
            else
            {
                _waitingForForegroundAfterShow = false;
                _ignoreDeactivationUntil = now.AddMilliseconds(250);
                return;
            }
        }

        if (now < _ignoreDeactivationUntil)
        {
            return;
        }

        // 前台激活请求可能被系统拒绝（例如由 AF Media 唤起时，最近的输入事件在对方进程）。
        // 指针仍停留在路由窗口上说明用户正在使用页面，不能因前台等待超时而收起。
        // The foreground activation request can be denied (e.g. when opened from AF Media,
        // where the last input event belongs to that process). While the pointer stays on
        // the route window the user is actively using it, so the foreground wait timeout
        // must not collapse it.
        if (IsPointerInsideWindow())
        {
            return;
        }

        if (ShouldCollapseForDeactivation(
                foregroundProcessId,
                (uint)Environment.ProcessId,
                _trayIcon?.IsClickProtectionActive == true))
        {
            HideToTray();
        }
    }

    private bool IsPointerInsideWindow()
    {
        return _windowHandle != nint.Zero &&
            NativeMethods.GetCursorPos(out var cursorPosition) &&
            NativeMethods.GetWindowRect(_windowHandle, out var bounds) &&
            cursorPosition.X >= bounds.Left &&
            cursorPosition.X < bounds.Right &&
            cursorPosition.Y >= bounds.Top &&
            cursorPosition.Y < bounds.Bottom;
    }

    internal static bool ShouldCollapseForDeactivation(
        uint foregroundProcessId,
        uint currentProcessId)
    {
        return ShouldCollapseForDeactivation(
            foregroundProcessId,
            currentProcessId,
            trayClickInProgress: false);
    }

    internal static bool ShouldCollapseForDeactivation(
        uint foregroundProcessId,
        uint currentProcessId,
        bool trayClickInProgress)
    {
        return !trayClickInProgress &&
            (foregroundProcessId == 0 || foregroundProcessId != currentProcessId);
    }

    internal static bool ShouldShowForExternalToggle(bool isHiddenToTray)
    {
        return isHiddenToTray;
    }

    private void TryConfigureTray(IntPtr windowHandle)
    {
        var dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (dispatcherQueue is null)
        {
            return;
        }

        try
        {
            _trayIcon = new TrayIconService(windowHandle, dispatcherQueue);
            ConfigureAsTrayToolWindow(windowHandle);
            _trayIcon.OpenRequested += (_, _) => ShowFromTray();
            _trayIcon.ToggleRequested += (_, _) => ToggleFromTray();
            _trayIcon.HideToTrayRequested += (_, _) => HideToTray();
            _trayIcon.ExitRequested += (_, _) => ExitApplication();
        }
        catch
        {
            _trayIcon = null;
        }
    }

    private static void ConfigureAsTrayToolWindow(IntPtr windowHandle)
    {
        var extendedStyle = NativeMethods.GetWindowLongPtr(windowHandle, GwlExStyle).ToInt64();
        extendedStyle = (extendedStyle & ~WsExAppWindow) | WsExToolWindow;
        NativeMethods.SetWindowLongPtr(windowHandle, GwlExStyle, new IntPtr(extendedStyle));
    }

    private static void ConfigureRoundedWindow(IntPtr windowHandle, ElementTheme theme)
    {
        ConfigureFramelessWindow(windowHandle);

        var cornerPreference = DwmcpRound;
        NativeMethods.DwmSetWindowAttribute(
            windowHandle,
            DwmwaWindowCornerPreference,
            ref cornerPreference,
            sizeof(int));

        ConfigureWindowBorderColor(windowHandle, theme);
    }

    private static void ConfigureFramelessWindow(IntPtr windowHandle)
    {
        var style = NativeMethods.GetWindowLongPtr(windowHandle, GwlStyle).ToInt64();
        style = (style
            & ~(WsCaption
                | WsDlgFrame
                | WsBorder
                | WsThickFrame
                | WsSysMenu
                | WsMinimizeBox
                | WsMaximizeBox))
            | WsPopup
            | WsClipChildren;
        NativeMethods.SetWindowLongPtr(windowHandle, GwlStyle, new IntPtr(style));

        var classStyle = NativeMethods.GetClassLongPtr(windowHandle, GclpStyle).ToInt64();
        classStyle &= ~(CsVRedraw | CsHRedraw);
        NativeMethods.SetClassLongPtr(windowHandle, GclpStyle, new IntPtr(classStyle));
        NativeMethods.SetClassLongPtr(
            windowHandle,
            GclpHbrBackground,
            NativeMethods.GetStockObject(BlackBrush));

        // SetWindowLongPtr changes the style, but Windows does not recalculate the
        // non-client frame until SWP_FRAMECHANGED is sent.
        NativeMethods.SetWindowPos(
            windowHandle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove
                | SwpNoSize
                | SwpNoZOrder
                | SwpNoActivate
                | SwpFrameChanged);
    }

    private void EnsureWindowSubclasses()
    {
        if (_windowHandle == IntPtr.Zero)
        {
            return;
        }

        if (!_mainWindowSubclassed)
        {
            _mainWindowSubclassProc ??= OnMainWindowSubclassMessage;
            _mainWindowSubclassed = NativeMethods.SetWindowSubclass(
                _windowHandle,
                _mainWindowSubclassProc,
                1,
                0);
        }

        if (_childBridgeHandle == IntPtr.Zero || !NativeMethods.IsWindow(_childBridgeHandle))
        {
            _childBridgeHandle = NativeMethods.FindWindowEx(
                _windowHandle,
                IntPtr.Zero,
                "Microsoft.UI.Content.DesktopChildSiteBridge",
                null);
            _childBridgeSubclassed = false;
        }

        if (_childBridgeHandle != IntPtr.Zero && !_childBridgeSubclassed)
        {
            _childBridgeSubclassProc ??= OnChildBridgeSubclassMessage;
            _childBridgeSubclassed = NativeMethods.SetWindowSubclass(
                _childBridgeHandle,
                _childBridgeSubclassProc,
                1,
                0);
        }
    }

    private void PinChildBridgeSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        EnsureWindowSubclasses();
        _pinnedChildBridgeWidth = width;
        _pinnedChildBridgeHeight = height;
        if (_childBridgeHandle != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _childBridgeHandle,
                IntPtr.Zero,
                0,
                0,
                width,
                height,
                SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpNoCopyBits);
        }
    }

    private void UnpinChildBridgeSize()
    {
        if (_pinnedChildBridgeWidth == 0 && _pinnedChildBridgeHeight == 0)
        {
            return;
        }

        _pinnedChildBridgeWidth = 0;
        _pinnedChildBridgeHeight = 0;
        if (_childBridgeHandle != IntPtr.Zero
            && _windowHandle != IntPtr.Zero
            && NativeMethods.GetWindowRect(_windowHandle, out var bounds))
        {
            NativeMethods.SetWindowPos(
                _childBridgeHandle,
                IntPtr.Zero,
                0,
                0,
                Math.Max(0, bounds.Right - bounds.Left),
                Math.Max(0, bounds.Bottom - bounds.Top),
                SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpNoCopyBits);
        }
    }

    private async Task YieldForCompositionCommitAsync()
    {
        if (_dispatcherQueue is not null)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => tcs.TrySetResult()))
            {
                await tcs.Task;
            }
        }

        _ = NativeMethods.DwmFlush();
    }

    private nint OnMainWindowSubclassMessage(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        if (uMsg == WmEraseBkgnd)
        {
            return 1;
        }

        if (_pinnedChildBridgeWidth > 0
            && _pinnedChildBridgeHeight > 0
            && (uMsg == WmSize || uMsg == WmWindowPosChanged))
        {
            return 0;
        }

        return NativeMethods.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private nint OnChildBridgeSubclassMessage(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        var result = NativeMethods.DefSubclassProc(hWnd, uMsg, wParam, lParam);
        if (uMsg == WmWindowPosChanging
            && lParam != IntPtr.Zero
            && _pinnedChildBridgeWidth > 0
            && _pinnedChildBridgeHeight > 0)
        {
            var windowPos = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMethods.WINDOWPOS>(lParam);
            if ((windowPos.flags & SwpNoSize) == 0)
            {
                windowPos.cx = _pinnedChildBridgeWidth;
                windowPos.cy = Math.Max(windowPos.cy, _pinnedChildBridgeHeight);
                System.Runtime.InteropServices.Marshal.StructureToPtr(windowPos, lParam, fDeleteOld: false);
            }
        }

        return result;
    }

    private static void ConfigureWindowBorderColor(IntPtr windowHandle, ElementTheme theme)
    {
        // Keep the rounded DWM frame, but use a low-contrast non-client border. The
        // live DWM backdrop (or its screenshot fallback) remains free of a bright halo.
        var borderColor = theme == ElementTheme.Dark
            ? DwmDarkBorderColor
            : DwmLightBorderColor;
        NativeMethods.DwmSetWindowAttribute(
            windowHandle,
            DwmwaBorderColor,
            ref borderColor,
            sizeof(int));
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern uint GetDpiForWindow(IntPtr windowHandle);

        [System.Runtime.InteropServices.DllImport(
            "user32.dll",
            EntryPoint = "GetWindowLongPtrW",
            SetLastError = true)]
        internal static extern IntPtr GetWindowLongPtr(IntPtr windowHandle, int index);

        [System.Runtime.InteropServices.DllImport(
            "user32.dll",
            EntryPoint = "SetWindowLongPtrW",
            SetLastError = true)]
        internal static extern IntPtr SetWindowLongPtr(IntPtr windowHandle, int index, IntPtr newLong);

        [System.Runtime.InteropServices.DllImport(
            "user32.dll",
            EntryPoint = "GetClassLongPtrW",
            SetLastError = true)]
        internal static extern IntPtr GetClassLongPtr(IntPtr windowHandle, int index);

        [System.Runtime.InteropServices.DllImport(
            "user32.dll",
            EntryPoint = "SetClassLongPtrW",
            SetLastError = true)]
        internal static extern IntPtr SetClassLongPtr(IntPtr windowHandle, int index, IntPtr newLong);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        internal static extern IntPtr GetStockObject(int index);

        internal delegate nint SubclassProc(
            IntPtr hWnd,
            uint uMsg,
            IntPtr wParam,
            IntPtr lParam,
            nuint uIdSubclass,
            nuint dwRefData);

        [System.Runtime.InteropServices.DllImport("comctl32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool SetWindowSubclass(
            IntPtr hWnd,
            SubclassProc pfnSubclass,
            nuint uIdSubclass,
            nuint dwRefData);

        [System.Runtime.InteropServices.DllImport("comctl32.dll", SetLastError = true)]
        internal static extern nint DefSubclassProc(
            IntPtr hWnd,
            uint uMsg,
            IntPtr wParam,
            IntPtr lParam);

        [System.Runtime.InteropServices.DllImport(
            "user32.dll",
            EntryPoint = "FindWindowExW",
            CharSet = System.Runtime.InteropServices.CharSet.Unicode,
            SetLastError = true)]
        internal static extern IntPtr FindWindowEx(
            IntPtr parentHandle,
            IntPtr childAfter,
            string? className,
            string? windowTitle);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        internal delegate bool EnumWindowsProc(IntPtr windowHandle, IntPtr parameter);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        internal static extern IntPtr FindWindow(string? className, string? windowName);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        internal static extern int GetClassName(
            IntPtr windowHandle,
            StringBuilder className,
            int maxLength);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(IntPtr windowHandle);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool IsWindowVisible(IntPtr windowHandle);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(
            IntPtr windowHandle,
            out uint processId);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool GetWindowRect(IntPtr windowHandle, out RECT rect);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool SetWindowPos(
            IntPtr windowHandle,
            IntPtr insertAfter,
            int x,
            int y,
            int width,
            int height,
            uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromWindow(IntPtr windowHandle, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool GetMonitorInfo(
            IntPtr monitorHandle,
            ref MONITORINFO monitorInfo);

        internal static IntPtr FindTaskbarForWindow(IntPtr windowHandle)
        {
            var targetMonitor = MonitorFromWindow(windowHandle, MonitorDefaultToNearest);
            var matchingTaskbar = FindTaskbarForMonitor(targetMonitor);
            return matchingTaskbar == IntPtr.Zero ? FindWindow("Shell_TrayWnd", null) : matchingTaskbar;
        }

        // Exact monitor match: a primary-taskbar fallback would supply the wrong
        // DPI on another monitor when Explorer has no secondary taskbar there.
        internal static IntPtr FindTaskbarForMonitor(IntPtr targetMonitor)
        {
            if (targetMonitor == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            var matchingTaskbar = IntPtr.Zero;
            EnumWindows((candidate, _) =>
            {
                var className = new StringBuilder(64);
                if (GetClassName(candidate, className, className.Capacity) > 0 &&
                    className.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" &&
                    MonitorFromWindow(candidate, MonitorDefaultToNearest) == targetMonitor)
                {
                    matchingTaskbar = candidate;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            return matchingTaskbar;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern IntPtr GetShellWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool IsWindow(IntPtr windowHandle);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern int GetSystemMetrics(int index);

        private const int SmXVirtualScreen = 76;
        private const int SmYVirtualScreen = 77;
        private const int SmCxVirtualScreen = 78;
        private const int SmCyVirtualScreen = 79;

        // MonitorFromWindow：窗口与任何显示器都不相交时返回 NULL，正好用来确认停靠点真的在屏幕外。
        // MonitorFromWindow returns NULL when the window intersects no display, which is exactly
        // the check that the parked point really is off screen.
        private const uint MonitorDefaultToNull = 0x00000000;
        private const uint MonitorDefaultToNearest = 0x00000002;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct MONITORINFO
        {
            public int CbSize;
            public RECT Monitor;
            public RECT Work;
            public uint Flags;
        }

        internal static bool TryGetMonitorBounds(
            IntPtr windowHandle,
            out RectInt32 bounds)
        {
            var monitor = MonitorFromWindow(windowHandle, MonitorDefaultToNearest);
            var info = new MONITORINFO
            {
                CbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>()
            };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            {
                bounds = default;
                return false;
            }

            bounds = new RectInt32(
                info.Monitor.Left,
                info.Monitor.Top,
                info.Monitor.Right - info.Monitor.Left,
                info.Monitor.Bottom - info.Monitor.Top);
            return bounds.Width > 0 && bounds.Height > 0;
        }

        internal static uint GetWindowProcessId(IntPtr windowHandle)
        {
            GetWindowThreadProcessId(windowHandle, out var processId);
            return processId;
        }

        /// <summary>
        /// 窗口与任何显示器都不相交时为 true，也就是停靠点确实落在屏幕外。
        /// True when the window intersects no display at all, i.e. the parked point really is
        /// off screen.
        /// </summary>
        internal static bool IsOffAllDisplays(IntPtr windowHandle)
        {
            return MonitorFromWindow(windowHandle, MonitorDefaultToNull) == nint.Zero;
        }

        /// <summary>
        /// 整个虚拟桌面（所有显示器合起来）的物理像素矩形，用来算停靠点。
        /// The physical-pixel rectangle of the whole virtual desktop (every display combined),
        /// used to derive the parked position.
        /// </summary>
        internal static bool TryGetVirtualDesktopBounds(out RectInt32 bounds)
        {
            var x = GetSystemMetrics(SmXVirtualScreen);
            var y = GetSystemMetrics(SmYVirtualScreen);
            var width = GetSystemMetrics(SmCxVirtualScreen);
            var height = GetSystemMetrics(SmCyVirtualScreen);

            if (width <= 0 || height <= 0)
            {
                bounds = default;
                return false;
            }

            bounds = new RectInt32(x, y, width, height);
            return true;
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        internal static extern int DwmFlush();

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        internal static extern int DwmSetWindowAttribute(
            IntPtr windowHandle,
            int attribute,
            ref int value,
            int valueSize);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool GetCursorPos(out POINT point);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct POINT
        {
            public int X;
            public int Y;
        }

        private const uint SpiGetClientAreaAnimation = 0x1042;

        [System.Runtime.InteropServices.DllImport(
            "user32.dll",
            EntryPoint = "SystemParametersInfoW",
            SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(
            uint action,
            uint parameter,
            out int value,
            uint winIni);

        /// <summary>系统“显示动画效果”开关；关闭时面板过渡直接落位。</summary>
        internal static bool IsClientAreaAnimationEnabled()
        {
            return SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0)
                && enabled != 0;
        }
    }
}
