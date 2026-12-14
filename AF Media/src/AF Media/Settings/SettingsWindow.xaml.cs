using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Models;
using AFMedia.Services;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Wpf;
using AFMedia.Layout.Widgets;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using SoundView.Shared;
// System.Windows.Localization（枚举）与本地化帮助类同名，用别名消歧。
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;

/// <summary>
/// 负责设置窗口生命周期和共享协调状态；具体页面行为由领域 partial 模块处理。
/// Owns settings-window lifecycle and shared coordination state while focused partial modules handle page behavior.
/// </summary>
public partial class SettingsWindow : FluentWindow
{
    private readonly SettingsCoordinator _coordinator;
    private readonly SettingsWindowViewModel _viewModel;
    private readonly IComponentRegistry _componentRegistry;
    private readonly IComponentSettingsMapper _componentSettingsMapper;
    private readonly IComponentViewFactory _componentViewFactory;
    private readonly DispatcherTimer _fontSaveTimer;
    private readonly MonitorCatalogService _monitorCatalog;
    private readonly SystemThemeService? _systemThemeService;
    private readonly PluginCatalogService _pluginCatalogService;
    private readonly WirelessBatteryPluginService _wirelessBatteryPluginService;
    private readonly bool _ownsWirelessBatteryPluginService;
    private HwndSource? _windowSource;
    private bool _backdropRefreshQueued;
    private ApplicationTheme? _appliedWpfUiTheme;
    private bool _isInitialized;
    private bool _isSyncing = true;

    internal SettingsWindow(
        SettingsCoordinator coordinator,
        SettingsWindowViewModel viewModel,
        IComponentRegistry componentRegistry,
        IComponentSettingsMapper componentSettingsMapper,
        IComponentViewFactory? componentViewFactory = null,
        MonitorCatalogService? monitorCatalog = null,
        PluginCatalogService? pluginCatalog = null,
        WirelessBatteryPluginService? wirelessBatteryPlugin = null)
    {
        _coordinator = coordinator;
        _monitorCatalog = monitorCatalog ?? MonitorCatalogService.Shared;
        _pluginCatalogService = pluginCatalog ?? PluginCatalogService.Shared;
        _ownsWirelessBatteryPluginService = wirelessBatteryPlugin is null;
        _wirelessBatteryPluginService = wirelessBatteryPlugin ?? new WirelessBatteryPluginService(_pluginCatalogService);
        _viewModel = viewModel;
        _componentRegistry = componentRegistry;
        _componentSettingsMapper = componentSettingsMapper;
        _componentViewFactory = componentViewFactory ?? new DefaultComponentViewFactory();
        _layoutEditorCommands = new LayoutEditorCommandProcessor(new CoreLayoutConstraintAdapter(_componentSettingsMapper));
        DataContext = _viewModel;
        _systemThemeService = (Application.Current as App)?.ThemeService;
        _fontSaveTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(240),
            DispatcherPriority.Background,
            FontWeightSaveTimer_OnTick,
            Dispatcher);
        _fontSaveTimer.Stop();
        InitializeComponent();
        _viewModel.PropertyChanged += ViewModel_OnPropertyChanged;
        InitializeLayoutEditor();
        _searchResults = BuildSearchResults(IsWirelessBatteryPluginEnabled());
        _isInitialized = true;
        _coordinator.Changed += Coordinator_OnChanged;
        _monitorCatalog.Changed += MonitorCatalog_OnChanged;
        _pluginCatalogService.CatalogChanged += PluginCatalog_OnCatalogChanged;
        _wirelessBatteryPluginService.SnapshotChanged += WirelessBatteryPlugin_OnSnapshotChanged;
        _wirelessBatteryPluginService.SettingsChanged += WirelessBatteryPlugin_OnSettingsChanged;
        _wirelessBatteryPluginService.EnsureStarted();
        if (_systemThemeService is not null)
        {
            _systemThemeService.ThemeApplied += SystemThemeService_OnThemeApplied;
        }
        Closed += SettingsWindow_OnClosed;
        SourceInitialized += SettingsWindow_OnSourceInitialized;
        DpiChanged += SettingsWindow_OnDpiChanged;
        StateChanged += SettingsWindow_OnStateChanged;
        IsVisibleChanged += SettingsWindow_OnIsVisibleChanged;
        LocationChanged += SettingsWindow_OnLocationChanged;
        SizeChanged += SettingsWindow_OnSizeChanged;
        ApplyWpfUiTheme();
        SyncFromSettings();
        _ = _monitorCatalog.RefreshAsync();
    }

    private void ViewModel_OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsWindowViewModel.IsNavigationPaneExpanded))
        {
            NavigationPaneIcon.Symbol = _viewModel.IsNavigationPaneExpanded
                ? SymbolRegular.PanelLeftContract20
                : SymbolRegular.PanelLeftExpand20;
        }
    }

    private void SystemThemeService_OnThemeApplied(object? sender, EventArgs e)
    {
        ApplyWpfUiTheme();
        QueueBackdropRefresh();
    }

    private void ApplyWpfUiTheme()
    {
        if (_systemThemeService is null)
        {
            return;
        }

        var dictionary = Resources.MergedDictionaries
            .OfType<ThemesDictionary>()
            .FirstOrDefault();
        if (dictionary is null)
        {
            return;
        }

        var targetTheme = _systemThemeService.IsHighContrast
            ? ApplicationTheme.HighContrast
            : _systemThemeService.MenuUsesLightTheme
                ? ApplicationTheme.Light
                : ApplicationTheme.Dark;
        if (_appliedWpfUiTheme == targetTheme)
        {
            return;
        }

        var left = Left;
        var top = Top;
        var preservePosition = IsLoaded &&
            WindowState == WindowState.Normal &&
            double.IsFinite(left) &&
            double.IsFinite(top);
        dictionary.Theme = targetTheme;
        _appliedWpfUiTheme = targetTheme;
        if (preservePosition)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                Left = left;
                Top = top;
            });
        }
    }

    /// <summary>
    /// 启用实时亚克力背板；不支持或关闭时恢复主题实色。
    /// Applies the live acrylic backdrop and restores the theme surface when disabled or unsupported.
    /// </summary>
    private void ApplyMenuBackdrop()
    {
        var theme = _coordinator.Current.Theme;
        var highContrast = _systemThemeService?.IsHighContrast == true;
        var policy = _systemThemeService?.BackdropPolicy ?? SystemBackdropPolicy.Capture();
        var enabled = MenuBackdropService.ShouldEnable(theme, highContrast, policy);

        // Switch the WPF surface before changing the DWM attribute so the first
        // rendered frame already has the correct translucent brush.
        RootSurfaceGrid.Background = ResolveBackdropSurfaceBrush(enabled);

        var applied = MenuBackdropService.Apply(
            this,
            enabled,
            _systemThemeService?.MenuUsesLightTheme ?? false,
            policy);

        if (!applied)
        {
            RootSurfaceGrid.Background = (Brush)FindResource("MenuBackgroundBrush");
        }

        var statusKey = MenuBackdropService.GetStatusResourceKey(
            theme, highContrast, policy, apiAccepted: applied);
        MenuBackdropStatusText.Text = statusKey is null ? string.Empty : Loc.Get(statusKey);
        MenuBackdropStatusText.Visibility = statusKey is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// 背板启用后始终保持窗口表面透明，让底层亚克力在聚焦和失焦时都能透出。
    /// 背板服务使用不会随焦点切换材质的传统亚克力路径。
    /// Keep the WPF surface transparent whenever the backdrop is enabled so acrylic remains
    /// visible while the window gains or loses focus. The backdrop service uses the
    /// focus-stable legacy acrylic path.
    /// </summary>
    private Brush ResolveBackdropSurfaceBrush(bool backdropEnabled)
    {
        if (!backdropEnabled)
        {
            return (Brush)FindResource("MenuBackgroundBrush");
        }

        return Brushes.Transparent;
    }

    internal void RefreshBackdrop() => QueueBackdropRefresh();

    private void SettingsWindow_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            QueueBackdropRefresh();
        }
    }

    private void SettingsWindow_OnLocationChanged(object? sender, EventArgs e) =>
        QueueBackdropRefresh();

    private void SettingsWindow_OnSizeChanged(object sender, SizeChangedEventArgs e) =>
        QueueBackdropRefresh();

    private void QueueBackdropRefresh()
    {
        if (!IsLoaded || !IsVisible || _backdropRefreshQueued)
        {
            return;
        }

        _backdropRefreshQueued = true;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Render,
            new Action(() =>
            {
                _backdropRefreshQueued = false;
                if (IsLoaded && IsVisible)
                {
                    ApplyMenuBackdrop();
                }
            }));
    }

}
