using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMedia.Adapters;
using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.BuiltIn.Playback;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Components.Plugins;
using AFMedia.Components.Wpf;
using AFMedia.Components.Wpf.BuiltIn.Artwork;
using AFMedia.Components.Wpf.BuiltIn.MediaSource;
using AFMedia.Components.Wpf.BuiltIn.MediaText;
using AFMedia.Components.Wpf.BuiltIn.Lyrics;
using AFMedia.Components.Wpf.BuiltIn.Metrics;
using AFMedia.Components.Wpf.BuiltIn.InputDevice;
using AFMedia.Components.Wpf.BuiltIn.OutputDevice;
using AFMedia.Components.Wpf.BuiltIn.PlaybackCommand;
using AFMedia.Components.Wpf.BuiltIn.Separator;
using AFMedia.Components.Wpf.BuiltIn.Spectrum;
using AFMedia.Components.Wpf.BuiltIn.Volume;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.Components.Wpf.Composition;
using AFMedia.LayoutEditor.Wpf.Preview;
using AFMedia.Layout.Widgets;
using AFMedia.Models;
using AFMedia.Services;
using AFMedia.Services.Lyrics;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Controls;

internal sealed class LayoutCommandEventArgs(
    MediaCommandKind command,
    FrameworkElement? placementTarget) : EventArgs
{
    internal MediaCommandKind Command { get; } = command;
    internal FrameworkElement? PlacementTarget { get; } = placementTarget;
}

internal sealed class LayoutMetricsEventArgs(bool openTaskManager) : EventArgs
{
    internal bool OpenTaskManager { get; } = openTaskManager;
}

/// <summary>
/// 组件将设备/音量滚轮连同自身锚点转发给窗口，以便弹窗定位不依赖旧静态控件。
/// Forwards device/volume wheel input with the originating anchor so popups do not depend on legacy static controls.
/// </summary>
internal sealed class LayoutWheelEventArgs(
    MediaCommandKind command,
    int delta,
    FrameworkElement placementTarget) : EventArgs
{
    internal MediaCommandKind Command { get; } = command;
    internal int Delta { get; } = delta;
    internal FrameworkElement PlacementTarget { get; } = placementTarget;
}

internal sealed class LayoutVolumeHoverEventArgs(
    bool isHovered,
    FrameworkElement placementTarget) : EventArgs
{
    internal bool IsHovered { get; } = isHovered;
    internal FrameworkElement PlacementTarget { get; } = placementTarget;
}

internal sealed class LayoutInputDeviceHoverEventArgs(
    bool isHovered,
    FrameworkElement placementTarget) : EventArgs
{
    internal bool IsHovered { get; } = isHovered;
    internal FrameworkElement PlacementTarget { get; } = placementTarget;
}

internal sealed class LayoutWirelessBatteryEventArgs(
    FrameworkElement? placementTarget) : EventArgs
{
    internal FrameworkElement? PlacementTarget { get; } = placementTarget;
}

internal sealed class LayoutWirelessBatteryHoverEventArgs(
    bool isHovered,
    FrameworkElement placementTarget) : EventArgs
{
    internal bool IsHovered { get; } = isHovered;
    internal FrameworkElement PlacementTarget { get; } = placementTarget;
}

internal sealed class LayoutWirelessBatteryContextMenuEventArgs(
    string widgetInstanceId,
    FrameworkElement? placementTarget) : EventArgs
{
    internal string WidgetInstanceId { get; } = widgetInstanceId;
    internal FrameworkElement? PlacementTarget { get; } = placementTarget;
}

/// <summary>
/// 设计模式下把真实组件的选择与拖放回传给设置编辑器；组件本身不修改布局档案。
/// In design mode, returns selection and drag gestures from real widgets; the surface never mutates layout profiles.
/// </summary>
/// <summary>
/// 根据不可变布局档案生成运行时与设置预览共用的 WPF 组件树；不读取注册表、不创建系统会话，业务动作通过事件交给窗口协调器。
/// Builds the shared runtime/settings-preview WPF tree from an immutable layout profile without registry or system-session access; actions return to the window coordinator through events.
/// </summary>
internal sealed partial class ComponentLayoutSurface : Grid, IDisposable
{
    private const int MaximumMediaTextLines = 2;
    private const double DefaultCommandGlyphSizeDip = 16;
    private const int DesignSelectionZIndex = 1000;
    private const int DesignResizeLayerZIndex = 1000;
    internal static readonly DependencyProperty IsInteractiveElementProperty =
        DependencyProperty.RegisterAttached(
            "IsInteractiveElement",
            typeof(bool),
            typeof(ComponentLayoutSurface),
            new FrameworkPropertyMetadata(false));
    private static readonly DependencyProperty TransitionKeyProperty =
        DependencyProperty.RegisterAttached(
            "TransitionKey",
            typeof(string),
            typeof(ComponentLayoutSurface),
            new FrameworkPropertyMetadata(null));
    private static readonly DependencyProperty IsTransitionBoundaryProperty =
        DependencyProperty.RegisterAttached(
            "IsTransitionBoundary",
            typeof(bool),
            typeof(ComponentLayoutSurface),
            new FrameworkPropertyMetadata(false));
    private static readonly DependencyProperty TransitionProgressProperty =
        DependencyProperty.RegisterAttached(
            "TransitionProgress",
            typeof(double),
            typeof(ComponentLayoutSurface),
            new FrameworkPropertyMetadata(0d));

    private readonly Dictionary<string, FrameworkElement> _widgetViews =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameworkElement> _designElements =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameworkElement> _designLayoutRoots =
        new(StringComparer.Ordinal);
    private readonly HashSet<FrameworkElement> _designWidgetElements = [];
    private readonly HashSet<FrameworkElement> _designSlotElements = [];
    private readonly Dictionary<(string ContainerId, LayoutSlotKind Kind), (Canvas Content, Canvas Root)>
        _designSlotCanvases = [];
    private readonly Dictionary<string, Panel> _designResizeHandleLayers =
        new(StringComparer.Ordinal);
    private readonly HashSet<DependencyObject> _designResizeHandles = [];
    private readonly Dictionary<string, FrameworkElement> _designWidgetHosts =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Brush? BorderBrush, Thickness BorderThickness)> _designBorderDefaults =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, ContainerVisual> _containerViews =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _applicationTriggeredByContainer =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _noMediaTriggeredContainerIds =
        new(StringComparer.Ordinal);
    private readonly ComponentSkinService _componentSkinService;
    private readonly IComponentSettingsMapper _componentSettingsMapper;
    private readonly Dictionary<string, ComponentMarqueeState> _componentMarqueeStates =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, ComponentMetricViewState> _componentMetricStates =
        new(StringComparer.Ordinal);
    private readonly LayoutCompositionService _compositionService;
    private LayoutCompositionViewModel? _composition;
    private IReadOnlyDictionary<string, ComponentViewModelBase> _componentViewModels =
        new Dictionary<string, ComponentViewModelBase>(StringComparer.Ordinal);
    private readonly float[] _spectrum = new float[AudioMonitorService.BandCount];
    private readonly DispatcherTimer _marqueeTimer;
    private readonly DispatcherTimer _lyricsTimer;
    private readonly DispatcherTimer _pointerStateTimer;
    private LayoutProfile? _profile;
    private MediaSnapshot _mediaSnapshot = MediaSnapshot.Disconnected;
    private readonly Dictionary<string, string> _wirelessBatterySelections;
    private WirelessDeviceBatterySnapshot _wirelessBatterySnapshot = WirelessDeviceBatterySnapshot.Empty;
    private WirelessBatteryPluginSettings _wirelessBatterySettings = WirelessBatteryPluginSettings.Default;
    private long _mediaSnapshotReceivedTick;
    private bool _advancePlaybackPosition = true;
    // 图标气泡用的音频侧状态：当前输出设备名 / 当前媒体应用音量（本地化文本）。
    // Audio-side state for icon bubbles: current output device name / localized media volume text.
    private string? _outputDeviceName;
    private string? _inputDeviceName;
    private string? _mediaVolumeTooltip;
    private string? _parsedLyricsText;
    private IReadOnlyList<LrcLine> _parsedLyricsLines = Array.Empty<LrcLine>();
    private string _metricsText = string.Empty;
    private bool _pointerNear;
    private bool _designMode;
    private bool _designPlacementArmed;
    private bool _designMoveInProgress;
    private FrameworkElement? _designMoveSource;
    private string? _designMoveInstanceId;
    private Point _designMoveStart;
    private Point _designMoveScreenStart;
    private double _designMoveScreenScaleX = 1;
    private double _designMoveScreenScaleY = 1;
    private string? _edgeCollapseId;
    private bool _useMenuThemeForContent;
    private string? _designSelectedInstanceId;
    private int _gapDip;
    private bool _disposed;

    internal ComponentLayoutSurface(
        IComponentSettingsMapper? settingsMapper = null,
        IComponentViewFactory? viewFactory = null)
        : this(settingsMapper, viewFactory, new Dictionary<string, string>(StringComparer.Ordinal))
    {
    }

    internal ComponentLayoutSurface(IComponentSettingsMapper? settingsMapper,
        IComponentViewFactory? viewFactory, Dictionary<string, string> wirelessBatterySelections)
    {
        _wirelessBatterySelections = wirelessBatterySelections;
        var resolvedSettingsMapper = settingsMapper ?? ComponentDefinitionAdapter.Default;
        _componentSettingsMapper = resolvedSettingsMapper;
        _compositionService = new LayoutCompositionService(new ComponentInteractionCallbacks(
            SourceRequested: _ => RaiseSourceRequested(),
            CommandRequested: (command, anchor) => RaiseCommandRequested((MediaCommandKind)command, anchor),
            OutputDeviceRequested: anchor => RaiseCommandRequested(MediaCommandKind.SelectOutputDevice, anchor),
            VolumeRequested: anchor => RaiseCommandRequested(MediaCommandKind.AdjustVolume, anchor),
            OutputDeviceWheelRequested: (delta, anchor) => RaiseWheelRequested(MediaCommandKind.SelectOutputDevice, delta, anchor),
            VolumeWheelRequested: (delta, anchor) => RaiseWheelRequested(MediaCommandKind.AdjustVolume, delta, anchor),
            VolumeHoverRequested: (isHovered, anchor) => RaiseVolumeHoverChanged(isHovered, anchor),
            MetricsRequested: RaiseMetricsRequested,
            InputDeviceRequested: anchor => RaiseCommandRequested(MediaCommandKind.SelectInputDevice, anchor),
            InputDeviceWheelRequested: (delta, anchor) => RaiseWheelRequested(MediaCommandKind.SelectInputDevice, delta, anchor),
            InputDeviceHoverRequested: (isHovered, anchor) => RaiseInputDeviceHoverChanged(isHovered, anchor),
            WirelessBatteryRequested: anchor => RaiseWirelessBatteryRequested(anchor),
            WirelessBatteryHoverRequested: (isHovered, anchor) => RaiseWirelessBatteryHoverChanged(isHovered, anchor),
            WirelessBatteryContextMenuRequested: (widgetInstanceId, anchor) => RaiseWirelessBatteryContextMenuRequested(widgetInstanceId, anchor)),
            resolvedSettingsMapper,
            viewFactory);
        _componentSkinService = new ComponentSkinService(resolvedSettingsMapper);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AF Media.Components.Wpf;component/ComponentTemplates.xaml", UriKind.RelativeOrAbsolute)
        });
        // 透明背景让整块条带都参与 WPF 命中测试；靠近距离可能落在组件空白区，不能只依赖子控件收到 MouseMove。
        // A transparent background keeps the whole strip hit-testable; proximity can fall in empty space and must not depend on child widgets.
        Background = Brushes.Transparent;
        _marqueeTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(260),
            DispatcherPriority.Render,
            OnMarqueeTimerTick,
            Dispatcher);
        _marqueeTimer.Stop();
        _lyricsTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(100),
            DispatcherPriority.Render,
            OnLyricsTimerTick,
            Dispatcher);
        _lyricsTimer.Stop();
        _pointerStateTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(40),
            DispatcherPriority.Input,
            OnPointerStateTimerTick,
            Dispatcher);
        _pointerStateTimer.Stop();
        MouseEnter += Surface_OnMouseEnter;
        MouseMove += Surface_OnMouseMove;
        MouseLeave += Surface_OnMouseLeave;
    }

    private void RaiseWheelRequested(MediaCommandKind command, int delta, object? anchor)
    {
        if (!_designMode && anchor is FrameworkElement placementTarget)
        {
            WheelRequested?.Invoke(this, new LayoutWheelEventArgs(command, delta, placementTarget));
        }
    }

    private void RaiseCommandRequested(MediaCommandKind command, object? anchor)
    {
        if (!_designMode)
        {
            CommandRequested?.Invoke(this, new LayoutCommandEventArgs(command, anchor as FrameworkElement));
        }
    }

    private void RaiseVolumeHoverChanged(bool isHovered, object? anchor)
    {
        if (!_designMode && anchor is FrameworkElement placementTarget)
        {
            VolumeHoverChanged?.Invoke(this, new LayoutVolumeHoverEventArgs(isHovered, placementTarget));
        }
    }

    private void RaiseInputDeviceHoverChanged(bool isHovered, object? anchor)
    {
        if (!_designMode && anchor is FrameworkElement placementTarget)
        {
            InputDeviceHoverChanged?.Invoke(this, new LayoutInputDeviceHoverEventArgs(isHovered, placementTarget));
        }
    }

    private void RaiseWirelessBatteryRequested(object? anchor)
    {
        if (!_designMode)
        {
            WirelessBatteryRequested?.Invoke(this, new LayoutWirelessBatteryEventArgs(anchor as FrameworkElement));
        }
    }

    private void RaiseWirelessBatteryHoverChanged(bool isHovered, object? anchor)
    {
        if (!_designMode && anchor is FrameworkElement placementTarget)
        {
            WirelessBatteryHoverChanged?.Invoke(this, new LayoutWirelessBatteryHoverEventArgs(isHovered, placementTarget));
        }
    }

    private void RaiseWirelessBatteryContextMenuRequested(string widgetInstanceId, object? anchor)
    {
        if (!_designMode)
        {
            WirelessBatteryContextMenuRequested?.Invoke(
                this,
                new LayoutWirelessBatteryContextMenuEventArgs(widgetInstanceId, anchor as FrameworkElement));
        }
    }

    private void RaiseSourceRequested()
    {
        if (!_designMode) SourceRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseMetricsRequested()
    {
        if (!_designMode) MetricsRequested?.Invoke(this, new LayoutMetricsEventArgs(true));
    }

    private void PrepareComponentViewModels(bool isVertical)
    {
        foreach (var viewModel in _componentViewModels.Values)
        {
            switch (viewModel)
            {
                case MediaTextViewModel text:
                    text.IsVertical = isVertical;
                    break;
                case MediaSourceViewModel source:
                    source.IsVertical = isVertical;
                    break;
                case SeparatorViewModel separator:
                    separator.IsVertical = !isVertical;
                    break;
            }
        }
    }

    internal event EventHandler<LayoutCommandEventArgs>? CommandRequested;
    internal event EventHandler<LayoutMetricsEventArgs>? MetricsRequested;
    internal event EventHandler<LayoutWheelEventArgs>? WheelRequested;
    internal event EventHandler<LayoutVolumeHoverEventArgs>? VolumeHoverChanged;
    internal event EventHandler<LayoutInputDeviceHoverEventArgs>? InputDeviceHoverChanged;
    internal event Action<WirelessBatteryViewModel>? WirelessBatterySelectionChanged;
    internal event EventHandler<LayoutWirelessBatteryEventArgs>? WirelessBatteryRequested;
    internal event EventHandler<LayoutWirelessBatteryHoverEventArgs>? WirelessBatteryHoverChanged;
    internal event EventHandler<LayoutWirelessBatteryContextMenuEventArgs>? WirelessBatteryContextMenuRequested;
    internal event EventHandler? SourceRequested;
    internal event EventHandler<LayoutDesignElementEventArgs>? DesignElementSelected;
    internal event EventHandler<LayoutDesignPreviewStateEventArgs>? DesignPreviewStateChanged;
    internal event EventHandler<LayoutDesignResizeEventArgs>? DesignResizeRequested;
    internal event EventHandler? DesignResizeCompleted;
    internal event EventHandler<LayoutDesignMoveEventArgs>? DesignMoveRequested;
    internal event EventHandler? DesignMoveCompleted;
    internal event EventHandler<LayoutDesignDeleteEventArgs>? DesignDeleteRequested;

    /// <summary>
    /// 悬停切换容器的离开/靠近状态变化（真实指针悬停或编辑器按钮切换都会触发），
    /// 供预览区顶部常驻切换条同步选中态。
    /// Raised when a hover-switch container's leave/near state changes (real pointer
    /// hover or the editor toggle), so the top toggle bar can sync its selection.
    /// </summary>
    internal event EventHandler<LayoutDesignPreviewStateEventArgs>? DesignHoverSwitchStateChanged;

    /// <summary>
    /// 设计模式下按住组件拖动越过阈值时触发；宿主据此启动 ExistingWidget 拖放。
    /// Raised when a widget drag passes the threshold in design mode; the host starts
    /// an ExistingWidget drag-drop from it.
    /// </summary>

    /// <summary>
    /// 读取第一个悬停切换容器的当前状态；没有悬停切换容器时返回 true（靠近）。
    /// Reads the current state of the first hover-switch container; defaults to true.
    /// </summary>
    internal bool TryGetHoverSwitchState()
    {
        var visual = _containerViews.Values.FirstOrDefault(item =>
            item.Model.ContainerKind == LayoutContainerKind.HoverSwitch);
        return visual?.PointerNear ?? true;
    }

    internal bool TryGetApplicationTriggered()
    {
        var visual = _containerViews.Values.FirstOrDefault(item =>
            item.Model.ContainerKind == LayoutContainerKind.HoverSwitch);
        return visual?.ApplicationTriggered ?? false;
    }

    /// <summary>
    /// 设置所有悬停切换容器的离开/靠近状态并通知订阅者。
    /// Applies the leave/near state to every hover-switch container and notifies subscribers.
    /// </summary>
    internal void SetHoverSwitchState(bool pointerNear)
    {
        foreach (var visual in _containerViews.Values)
        {
            if (visual.Model.ContainerKind != LayoutContainerKind.HoverSwitch)
            {
                continue;
            }

            UpdateContainerPointerState(visual, pointerNear);
            DesignHoverSwitchStateChanged?.Invoke(
                this,
                new LayoutDesignPreviewStateEventArgs(visual.Model.InstanceId, pointerNear));
        }
    }

    internal void SetApplicationTriggered(bool applicationTriggered)
    {
        foreach (var visual in _containerViews.Values)
        {
            SetApplicationTriggered(visual.Model.InstanceId, applicationTriggered);
        }
    }

    internal void SetApplicationTriggered(string containerId, bool applicationTriggered)
    {
        _applicationTriggeredByContainer[containerId] = applicationTriggered;
        if (!_containerViews.TryGetValue(containerId, out var visual) ||
            visual.Model.ContainerKind != LayoutContainerKind.HoverSwitch ||
            visual.ApplicationTriggered == applicationTriggered)
        {
            return;
        }

        visual.ApplicationTriggered = applicationTriggered;
        ApplyContainerState(visual, animate: true);
    }

    internal void SetNoMediaTriggered(string containerId, bool triggered)
    {
        if (triggered)
        {
            _noMediaTriggeredContainerIds.Add(containerId);
        }
        else
        {
            _noMediaTriggeredContainerIds.Remove(containerId);
        }

        if (_containerViews.TryGetValue(containerId, out var visual) &&
            visual.Model.ContainerKind == LayoutContainerKind.HoverSwitch)
        {
            visual.NoMediaTriggered = triggered;
            ApplyContainerState(visual, animate: true);
        }
    }

    internal void SetUseMenuThemeForContent(bool useMenuTheme) =>
        _useMenuThemeForContent = useMenuTheme;

    internal void SetDesignPlacementArmed(bool armed) =>
        _designPlacementArmed = armed;

    internal static bool GetIsInteractiveElement(DependencyObject element) =>
        (bool)element.GetValue(IsInteractiveElementProperty);

    private static void SetIsInteractiveElement(DependencyObject element, bool value) =>
        element.SetValue(IsInteractiveElementProperty, value);

    internal void Apply(LayoutProfile profile, bool pointerNear)
    {
        _profile = profile;
        _composition = _compositionService.Compose(profile);
        _componentViewModels = _composition.Components;
        PrepareComponentViewModels(profile.LayoutMode == PlayerLayoutMode.Vertical);
        _edgeCollapseId = null;
        _pointerNear = pointerNear;
        _gapDip = Math.Clamp(profile.Surface.GapDip, 0, 32);
        _widgetViews.Clear();
        ClearDesignLayers();
        _designElements.Clear();
        _designLayoutRoots.Clear();
        _designBorderDefaults.Clear();
        _designResizeHandleLayers.Clear();
        _designResizeHandles.Clear();
        _designWidgetHosts.Clear();
        _designWidgetElements.Clear();
        _containerViews.Clear();
        _componentMarqueeStates.Clear();
        _componentMetricStates.Clear();
        _marqueeTimer.Stop();
        _lyricsTimer.Stop();
        _pointerStateTimer.Stop();
        Children.Clear();

        var root = BuildAbsoluteLayout(profile);
        var bodyBounds = LayoutRuntimeService.CalculateBodyGridBounds(profile);
        if (bodyBounds is { } body)
        {
            var cell = Math.Max(LayoutGridSettings.Normalize(profile.Grid).CellSizeDip, 1);
            root.Width = body.Width * cell;
            root.Height = body.Height * cell;
        }
        root.HorizontalAlignment = HorizontalAlignment.Center;
        root.VerticalAlignment = VerticalAlignment.Center;
        // Expansion above 100% is represented by additional logical grid cells. For
        // shrink values below 100%, use one uniform factor for the whole composition.
        // A different X/Y factor would distort every child in the tree, including
        // glyphs, text, spectrum bars and button chrome.
        var surfaceScale = LayoutRuntimeService.ResolveSurfaceScale(profile);
        var uniformShrinkScale = Math.Min(1, Math.Min(surfaceScale.X, surfaceScale.Y));
        root.LayoutTransform = new ScaleTransform(
            uniformShrinkScale,
            uniformShrinkScale);
        // schema 4 外框尺寸由网格联合边界决定；Surface.WidthDip/HeightDip 已被迁移清空，不再作为事实来源。
        // Schema-4 frame size comes from the grid union; Surface DIP overrides were cleared by migration.
        Width = double.NaN;
        Height = double.NaN;
        ClipToBounds = false;
        Children.Add(root);
        RefreshAllData();
        if (_componentMarqueeStates.Count > 0)
        {
            _marqueeTimer.Start();
        }
        if (_advancePlaybackPosition &&
            _componentViewModels.Values.Any(viewModel => viewModel is LyricsViewModel))
        {
            _lyricsTimer.Start();
        }
    }

    /// <summary>
    /// 切换设置预览的设计模式；该模式只改变输入处理，不改变运行时布局和视觉。
    /// Enables editor input handling without changing the runtime layout or visuals.
    /// </summary>
    internal void SetDesignMode(bool enabled)
    {
        _designMode = enabled;
        if (enabled)
        {
            _pointerStateTimer.Stop();
        }
    }

    /// <summary>
    /// 设计模式下为元素挂右键删除；命中后把坐标回传编辑器，由编辑器弹出名称+删除菜单。
    /// In design mode, wires right-click delete; the hit is reported to the editor to pop the name-plus-delete menu.
    /// </summary>
    private void AttachDesignDeleteHandler(FrameworkElement view, string instanceId)
    {
        if (!_designMode)
        {
            return;
        }

        view.PreviewMouseRightButtonUp += (_, args) =>
        {
            if (_disposed)
            {
                return;
            }

            var source = args.OriginalSource as DependencyObject;
            if (!_designSlotElements.Contains(view) && IsInsideDesignSlotFrame(source) ||
                _designSlotElements.Contains(view) && IsInsideWidget(source))
            {
                return;
            }

            args.Handled = true;
            DesignDeleteRequested?.Invoke(
                this,
                new LayoutDesignDeleteEventArgs(instanceId, view, args.GetPosition(view)));
        };
    }

    /// <summary>
    /// 选中元素自身显示高亮和八点手柄；手柄位于元素内部，随画布变换一起移动。
    /// Shows selection and eight resize handles inside the selected element so they move with the canvas transform.
    /// </summary>
    internal void SetDesignSelection(string? instanceId)
    {
        _designSelectedInstanceId = instanceId;
        foreach (var root in _designLayoutRoots.Values)
        {
            Panel.SetZIndex(root, 0);
        }
        foreach (var pair in _designBorderDefaults.ToArray())
        {
            if (_designElements.TryGetValue(pair.Key, out var previous) && previous is Border previousBorder)
            {
                previousBorder.BorderBrush = pair.Value.BorderBrush;
                previousBorder.BorderThickness = pair.Value.BorderThickness;
            }
        }
        _designBorderDefaults.Clear();
        foreach (var handles in _designResizeHandleLayers.Values)
        {
            handles.Visibility = Visibility.Collapsed;
        }
        if (!_designMode || string.IsNullOrWhiteSpace(instanceId) ||
            !_designElements.TryGetValue(instanceId, out var view))
        {
            return;
        }

        // Containers are laid out edge-to-edge. Without a selected root layer,
        // the neighboring container is rendered above the selected container's
        // edge and intercepts its resize thumbs. Raise the complete root that
        // owns the selected element so all eight handles remain hit-testable.
        foreach (var root in _designLayoutRoots.Values.Distinct())
        {
            if (ReferenceEquals(root, view) || IsVisualDescendant(root, view))
            {
                Panel.SetZIndex(root, DesignSelectionZIndex);
                break;
            }
        }

        if (view is Border selectedBorder)
        {
            _designBorderDefaults[instanceId] =
                (selectedBorder.BorderBrush, selectedBorder.BorderThickness);
            selectedBorder.BorderBrush = Brushes.Gray;
            selectedBorder.BorderThickness = new Thickness(1);
        }
        if (_designResizeHandleLayers.TryGetValue(instanceId, out var selectedHandles))
        {
            selectedHandles.Visibility = Visibility.Visible;
            Panel.SetZIndex(selectedHandles, DesignResizeLayerZIndex);
        }
    }

    private static bool IsVisualDescendant(DependencyObject ancestor, DependencyObject descendant)
    {
        var current = descendant;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = current is Visual visual
                ? VisualTreeHelper.GetParent(visual)
                : null;
        }

        return false;
    }

    internal void ApplyEdge(LayoutProfile profile, LayoutCollapseContainer collapse)
    {
        _profile = profile;
        _composition = _compositionService.Compose(profile);
        _componentViewModels = _composition.Components;
        PrepareComponentViewModels(profile.LayoutMode == PlayerLayoutMode.Vertical);
        _edgeCollapseId = collapse.InstanceId;
        _pointerNear = true;
        _gapDip = Math.Clamp(profile.Surface.GapDip, 0, 32);
        _widgetViews.Clear();
        ClearDesignLayers();
        _designElements.Clear();
        _designLayoutRoots.Clear();
        _designBorderDefaults.Clear();
        _designResizeHandleLayers.Clear();
        _designResizeHandles.Clear();
        _designWidgetHosts.Clear();
        _designWidgetElements.Clear();
        _containerViews.Clear();
        _componentMarqueeStates.Clear();
        _componentMetricStates.Clear();
        _marqueeTimer.Stop();
        _pointerStateTimer.Stop();
        Children.Clear();

        var root = BuildSlot(collapse.ExpandedSlot, collapse.GridBounds, collapse.InstanceId, LayoutSlotKind.Expanded);
        root.HorizontalAlignment = HorizontalAlignment.Left;
        root.VerticalAlignment = VerticalAlignment.Top;
        if (!collapse.ExpandedSlot.Children.Any(child => child.Enabled))
        {
            EnsureContainerMinimum(root);
        }
        if (_designMode)
        {
            var frame = CreateDesignContainerFrame(root, LayoutContainerKind.AutoCollapse);
            EnsureContainerMinimum(frame);
            AttachDesignContainerHandlers(frame, collapse.InstanceId);
            AttachDesignResizeHandles(frame, collapse.InstanceId);
            // 编辑器中的折叠触发区没有展开内容时仍应可见，避免空容器无法选中。
            // Keep an editor-only footprint for an empty collapse container so it remains selectable.
            root.MinWidth = Math.Max(root.MinWidth, 1);
            root.MinHeight = Math.Max(root.MinHeight, 1);
            _designElements[collapse.InstanceId] = frame;
            _designLayoutRoots[collapse.InstanceId] = frame;
            AttachDesignDeleteHandler(frame, collapse.InstanceId);
            Children.Add(frame);
            RefreshAllData();
            if (_componentMarqueeStates.Count > 0)
            {
                _marqueeTimer.Start();
            }
            return;
        }

        _designElements[collapse.InstanceId] = root;
        Children.Add(root);
        RefreshAllData();
        if (_componentMarqueeStates.Count > 0)
        {
            _marqueeTimer.Start();
        }
    }

    /// <summary>
    /// 构建绝对网格根：容器按档案全局 GridBounds 转为 DIP 后绝对定位，左上角以占用联合矩形为局部原点。
    /// Builds the absolute-grid root: containers are positioned from profile-global GridBounds scaled to DIPs,
    /// using the occupied union's top-left corner as the local origin so leading empty space is not rendered.
    /// </summary>
    private FrameworkElement BuildAbsoluteLayout(LayoutProfile profile)
    {
        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var cell = Math.Max(grid.CellSizeDip, 1);
        var root = new Canvas();
        var origin = LayoutRuntimeService.CalculateBodyGridBounds(profile);
        if (origin is null)
        {
            return root;
        }

        var containers = _composition?.Containers
            .Select(x => x.Model)
            .OfType<LayoutContainerElement>() ?? profile.Containers;
        foreach (var container in containers)
        {
            if (!container.Enabled || container.GridBounds is not { } bounds)
            {
                continue;
            }

            var view = BuildContainer(container);
            if (_designMode)
            {
                _designLayoutRoots[container.InstanceId] = view;
            }
            Canvas.SetLeft(view, (bounds.X - origin.X) * cell);
            Canvas.SetTop(view, (bounds.Y - origin.Y) * cell);
            view.Width = bounds.Width * cell;
            view.Height = bounds.Height * cell;
            root.Children.Add(view);
        }

        return root;
    }

    internal void SetPointerNear(bool pointerNear)
    {
        _pointerNear = pointerNear;
        foreach (var visual in _containerViews.Values)
        {
            visual.PointerNear = pointerNear;
            if (visual.ViewModel is not null) visual.ViewModel.IsPointerNear = pointerNear;
            ApplyContainerState(visual, animate: true);
        }
        UpdatePointerStateTimer();
    }

    internal void RefreshPointerNearFromMouse()
    {
        if (_designMode || _disposed)
        {
            return;
        }

        foreach (var visual in _containerViews.Values)
        {
            if (visual.Model.ContainerKind != LayoutContainerKind.HoverSwitch)
            {
                continue;
            }

            UpdateContainerPointerState(visual, IsPointerNear(visual));
        }
        UpdatePointerStateTimer();
    }

    private void Surface_OnMouseEnter(object sender, MouseEventArgs e)
    {
        RefreshPointerNearFromMouse();
    }

    private void Surface_OnMouseMove(object sender, MouseEventArgs e)
    {
        RefreshPointerNearFromMouse();
    }

    /// <summary>
    /// 根据当前鼠标相对容器的 DIP 坐标判断“靠近”；使用膨胀矩形覆盖容器外的空白区域，并在视觉树重建后保持一致。
    /// Resolves proximity from the current pointer in DIP coordinates; the inflated rectangle covers empty space outside the container and stays consistent after tree rebuilds.
    /// </summary>
    private bool IsPointerNear(ContainerVisual visual)
    {
        if (visual.Host.ActualWidth <= 0 || visual.Host.ActualHeight <= 0)
        {
            return false;
        }

        var proximity = Math.Clamp(visual.Model.ProximityDip, 0, 256);
        var point = Mouse.GetPosition(visual.Host);
        return point.X >= -proximity &&
            point.Y >= -proximity &&
            point.X <= visual.Host.ActualWidth + proximity &&
            point.Y <= visual.Host.ActualHeight + proximity;
    }

    private void Surface_OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_designMode || _disposed)
        {
            return;
        }

        // MouseLeave 可能发生在 ProximityDip 内；计时器继续读取实际坐标，直到指针真正离开靠近范围。
        // MouseLeave can occur inside ProximityDip; the timer keeps reading real coordinates until the pointer actually clears it.
        RefreshPointerNearFromMouse();
    }

    private void OnPointerStateTimerTick(object? sender, EventArgs e)
    {
        RefreshPointerNearFromMouse();
    }

    private void UpdatePointerStateTimer()
    {
        if (_designMode || _disposed ||
            !_containerViews.Values.Any(visual =>
                visual.Model.ContainerKind == LayoutContainerKind.HoverSwitch &&
                visual.PointerNear))
        {
            _pointerStateTimer.Stop();
            return;
        }

        if (!_pointerStateTimer.IsEnabled)
        {
            _pointerStateTimer.Start();
        }
    }

    // 编辑器保留播放按钮的示例状态，只冻结时间；实际播放器默认继续推进歌词。
    internal void SetMediaSnapshot(MediaSnapshot snapshot, bool advancePlaybackPosition = true)
    {
        _mediaSnapshot = snapshot;
        _advancePlaybackPosition = advancePlaybackPosition;
        if (!advancePlaybackPosition)
        {
            _lyricsTimer.Stop();
        }
        _mediaSnapshotReceivedTick = Environment.TickCount64;
        UpdateParsedLyrics(snapshot.Lyrics?.Lrc);
        RefreshMediaViews();
    }

    /// <summary>
    /// 推送音频侧状态（输出设备名、媒体音量提示文本），用于组件图标悬停/聚焦气泡。
    /// Pushes audio-side state (output device name, media volume tooltip text) used by
    /// component icon hover/focus bubbles.
    /// </summary>
    internal void SetAudioState(string? outputDeviceName, string? mediaVolumeTooltip, string? inputDeviceName = null)
    {
        _outputDeviceName = outputDeviceName;
        _inputDeviceName = inputDeviceName;
        _mediaVolumeTooltip = mediaVolumeTooltip;
        RefreshMediaViews();
    }

    internal void SetMetricsText(string text)
    {
        _metricsText = text;
        foreach (var state in _componentMetricStates.Values.Where(state => state.Settings is MetricsSettings))
        {
            state.ViewModel.Text = text;
        }
    }

    internal void SetMetricsSnapshot(SystemMetricsSnapshot snapshot)
    {
        var now = Environment.TickCount64;
        foreach (var state in _componentMetricStates.Values)
        {
            var interval = Math.Clamp(state.Settings.RefreshIntervalMilliseconds, 250, 30_000);
            if (state.LastUpdateTick != 0 && now - state.LastUpdateTick < interval)
            {
                continue;
            }

            state.LastUpdateTick = now;
            var cycle = state.Settings.EffectiveCycleMetrics;
            state.CycleIndex = Math.Clamp(state.CycleIndex, 0, cycle.Count - 1);
            state.ViewModel.Text = MetricTextFormatter.Format(
                snapshot,
                (AFMedia.Layout.Models.MetricKind)cycle[state.CycleIndex]);
            state.CycleIndex = (state.CycleIndex + 1) % cycle.Count;
        }
    }

    internal void SetSpectrum(IReadOnlyList<float> values)
    {
        var count = Math.Min(values.Count, _spectrum.Length);
        for (var index = 0; index < _spectrum.Length; index++)
        {
            _spectrum[index] = index < count
                ? Math.Clamp(values[index], 0, 1)
                : 0;
        }

        foreach (var viewModel in _componentViewModels.Values.OfType<SpectrumViewModel>())
        {
            viewModel.SetValues(_spectrum);
        }

    }

    internal void SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot snapshot)
    {
        _wirelessBatterySnapshot = snapshot;
        RefreshWirelessBatteryViews();
    }

    internal void SetWirelessBatterySettings(WirelessBatteryPluginSettings settings)
    {
        _wirelessBatterySettings = (settings ?? WirelessBatteryPluginSettings.Default).Normalize();
        RefreshWirelessBatteryViews();
    }

    private FrameworkElement BuildContainer(LayoutContainerElement container)
    {
        var bounds = container.GridBounds ?? new LayoutGridRect(0, 0, 1, 1);
        if (container.ContainerKind == LayoutContainerKind.Static)
        {
            var staticSlot = BuildSlot(container.PrimarySlot, bounds, container.InstanceId);
            if (_designMode)
            {
                var frame = CreateDesignContainerFrame(staticSlot, container.ContainerKind);
                ApplyGeometry(frame, container.Geometry);
                if (!container.PrimarySlot.Children.Any(child => child.Enabled))
                {
                    EnsureContainerMinimum(frame);
                }
                AttachDesignContainerHandlers(frame, container.InstanceId);
                AttachDesignResizeHandles(frame, container.InstanceId);
                _designElements[container.InstanceId] = frame;
                AttachDesignDeleteHandler(frame, container.InstanceId);
                return frame;
            }
            ApplyGeometry(staticSlot, container.Geometry);
            if (!container.PrimarySlot.Children.Any(child => child.Enabled))
            {
                EnsureContainerMinimum(staticSlot);
            }
            staticSlot.SetValue(TransitionKeyProperty, $"container:{container.InstanceId}");
            staticSlot.SetValue(IsTransitionBoundaryProperty, true);
            _designElements[container.InstanceId] = staticSlot;
            return staticSlot;
        }

        // Keep the switching host invisible in the editor; only the active content owns a frame.
        var containerViewModel = _composition?.Containers.FirstOrDefault(x => x.InstanceId == container.InstanceId);
        var visual = new ContainerVisual(container, bounds, containerViewModel);
        visual.Host.SetValue(TransitionKeyProperty, $"container:{container.InstanceId}");
        visual.Host.SetValue(IsTransitionBoundaryProperty, true);
        visual.PointerNear = _pointerNear;
        visual.ApplicationTriggered = _applicationTriggeredByContainer.GetValueOrDefault(
            container.InstanceId);
        visual.NoMediaTriggered = _noMediaTriggeredContainerIds.Contains(container.InstanceId);
        if (visual.ViewModel is not null) visual.ViewModel.IsPointerNear = _pointerNear;
        _containerViews[container.InstanceId] = visual;
        visual.Host.Background = Brushes.Transparent;
        var nearSlot = container.SecondarySlot;
        var triggeredSlot = container.TriggeredSlot ?? LayoutSlot.Empty("triggered");
        visual.Slots[0].Children.Add(BuildSlot(
            container.PrimarySlot, bounds, container.InstanceId, LayoutSlotKind.Primary, showIndependentFrame: true));
        visual.Slots[1].Children.Add(BuildSlot(
            nearSlot,
            bounds,
            container.InstanceId,
            LayoutSlotKind.Secondary,
            showIndependentFrame: true));
        visual.Slots[2].Children.Add(BuildSlot(
            triggeredSlot,
            bounds,
            container.InstanceId,
            LayoutSlotKind.Triggered,
            showIndependentFrame: true));
        for (var index = 0; index < visual.Slots.Count; index++)
        {
            Panel.SetZIndex(visual.Slots[index], index);
        }
        ApplyContainerState(visual, animate: false);
        ApplyGeometry(visual.Host, container.Geometry);
        if (!container.EnumerateContentSlots().Any(slot =>
                slot.Children.Any(child => child.Enabled)))
        {
            EnsureContainerMinimum(visual.Host);
        }
        if (_designMode)
        {
            return visual.Host;
        }
        _designElements[container.InstanceId] = visual.Host;
        return visual.Host;
    }

    internal void RefreshDesignGeometry(LayoutProfile profile)
    {
        if (!_designMode || _disposed)
        {
            return;
        }

        // Keep the live design surface's geometry source in sync when a move or
        // resize is committed without rebuilding the visual tree.
        _profile = profile;

        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var cell = Math.Max(grid.CellSizeDip, 1);
        var origin = LayoutRuntimeService.CalculateBodyGridBounds(profile);
        if (_edgeCollapseId is { } collapseId &&
            profile.CollapseContainers.FirstOrDefault(item => item.InstanceId == collapseId) is { } collapse)
        {
            Width = collapse.GridBounds.Width * cell;
            Height = collapse.GridBounds.Height * cell;
            if (_designElements.TryGetValue(collapse.InstanceId, out var view))
            {
                view.Width = Width;
                view.Height = Height;
            }
            if (_designLayoutRoots.TryGetValue(collapse.InstanceId, out var root))
            {
                root.Width = Width;
                root.Height = Height;
            }
            RefreshSlotGeometry(
                collapse.ExpandedSlot,
                collapse.GridBounds,
                cell,
                collapse.InstanceId,
                LayoutSlotKind.Expanded);
            return;
        }

        if (origin is { } inlineBounds)
        {
            Width = Math.Max(1, inlineBounds.Width * cell);
            Height = Math.Max(1, inlineBounds.Height * cell);
            if (Children.Count > 0 && Children[0] is Canvas root)
            {
                root.Width = Width;
                root.Height = Height;
            }
        }

        foreach (var container in profile.Containers.Where(item => item.Enabled && item.GridBounds is not null))
        {
            if (_designElements.TryGetValue(container.InstanceId, out var view))
            {
                view.Width = container.GridBounds!.Width * cell;
                view.Height = container.GridBounds!.Height * cell;
            }
            if (_designLayoutRoots.TryGetValue(container.InstanceId, out var root))
            {
                root.Width = container.GridBounds!.Width * cell;
                root.Height = container.GridBounds!.Height * cell;
                if (origin is { } bodyOrigin)
                {
                    Canvas.SetLeft(root, (container.GridBounds!.X - bodyOrigin.X) * cell);
                    Canvas.SetTop(root, (container.GridBounds!.Y - bodyOrigin.Y) * cell);
                }
            }

            RefreshSlotGeometry(container.PrimarySlot, container.GridBounds!, cell, container.InstanceId, LayoutSlotKind.Primary);
            RefreshSlotGeometry(container.SecondarySlot, container.GridBounds!, cell, container.InstanceId, LayoutSlotKind.Secondary);
            RefreshSlotGeometry(
                container.TriggeredSlot ?? LayoutSlot.Empty("triggered"),
                container.GridBounds!,
                cell,
                container.InstanceId,
                LayoutSlotKind.Triggered);
        }
    }

    private void RefreshSlotGeometry(
        LayoutSlot slot,
        LayoutGridRect ownerBounds,
        int cell,
        string containerId,
        LayoutSlotKind slotKind)
    {
        if (_designSlotCanvases.TryGetValue((containerId, slotKind), out var canvases))
        {
            var contentBounds = slot.ResolveBounds(ownerBounds);
            canvases.Content.Width = contentBounds.Width * cell;
            canvases.Content.Height = contentBounds.Height * cell;
            canvases.Root.Width = ownerBounds.Width * cell;
            canvases.Root.Height = ownerBounds.Height * cell;
        }
        if (LayoutSlotGeometry.IsIndependent(slotKind) &&
            _designElements.TryGetValue(LayoutSlotGeometry.GetSelectionId(containerId, slotKind), out var slotView))
        {
            var slotBounds = slot.ResolveBounds(ownerBounds);
            slotView.Width = slotBounds.Width * cell;
            slotView.Height = slotBounds.Height * cell;
            Canvas.SetLeft(slotView, slotBounds.X * cell);
            Canvas.SetTop(slotView, slotBounds.Y * cell);
        }

        foreach (var widget in slot.Children.OfType<LayoutWidgetElement>())
        {
            if (widget.GridBounds is not { } bounds ||
                !_designElements.TryGetValue(widget.InstanceId, out var view))
            {
                continue;
            }

            view.Width = bounds.Width * cell;
            view.Height = bounds.Height * cell;
            Canvas.SetLeft(view, bounds.X * cell);
            Canvas.SetTop(view, bounds.Y * cell);
            if (_designWidgetHosts.TryGetValue(widget.InstanceId, out var host))
            {
                host.Width = bounds.Width * cell;
                host.Height = bounds.Height * cell;
            }
        }
    }

    private Border CreateDesignContainerFrame(
        FrameworkElement content,
        LayoutContainerKind containerKind)
    {
        var frame = new Border
        {
            Child = content,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        SetDynamicResource(
            frame,
            Border.BorderBrushProperty,
            containerKind == LayoutContainerKind.HoverSwitch
                ? "LayoutEditorAccentBrush"
                : "MenuBorderBrush");
        frame.Background = new SolidColorBrush(Color.FromArgb(8, 86, 156, 255));
        return frame;
    }

    private Button CreateDesignStateButton(string text)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 72,
            MinHeight = 24,
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(1, 0, 1, 0),
            FontSize = 10.5,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Style = GetResource<Style>("LayoutEditorButtonStyle")
        };
        SetDynamicResource(button, Control.ForegroundProperty, "MenuPrimaryTextBrush");
        SetDynamicResource(button, Control.BorderBrushProperty, "MenuBorderBrush");
        return button;
    }

    private void ApplyDesignStateButton(Button button, bool selected)
    {
        if (selected)
        {
            SetDynamicResource(button, Control.BackgroundProperty, "MenuSelectionBrush");
            SetDynamicResource(button, Control.BorderBrushProperty, "LayoutEditorAccentBrush");
        }
        else
        {
            button.Background = Brushes.Transparent;
            SetDynamicResource(button, Control.BorderBrushProperty, "MenuBorderBrush");
        }
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void EnsureContainerMinimum(FrameworkElement view)
    {
        // The editor already provides a selectable grid frame. Runtime placeholder
        // dimensions must not visually override a smaller authored grid rectangle.
        view.MinWidth = Math.Max(view.MinWidth, _designMode ? CellSize : LayoutRuntimeService.EmptyContainerMinWidthDip);
        view.MinHeight = Math.Max(view.MinHeight, _designMode ? CellSize : LayoutRuntimeService.EmptyContainerMinHeightDip);
    }

    private void UpdateContainerPointerState(ContainerVisual visual, bool pointerNear)
    {
        if (visual.PointerNear == pointerNear)
        {
            return;
        }

        visual.PointerNear = pointerNear;
        if (visual.ViewModel is not null) visual.ViewModel.IsPointerNear = pointerNear;
        ApplyContainerState(visual, animate: true);
        UpdatePointerStateTimer();
        if (_designMode && visual.Model.ContainerKind == LayoutContainerKind.HoverSwitch)
        {
            DesignPreviewStateChanged?.Invoke(
                this,
                new LayoutDesignPreviewStateEventArgs(visual.Model.InstanceId, pointerNear));
            DesignHoverSwitchStateChanged?.Invoke(
                this,
                new LayoutDesignPreviewStateEventArgs(visual.Model.InstanceId, pointerNear));
        }
    }

    private void AttachDesignContainerHandlers(FrameworkElement view, string instanceId)
    {
        AttachDesignMoveHandlers(view, instanceId, isContainer: true);
    }

    private bool IsInsideWidget(DependencyObject? source)
    {
        while (source is not null)
        {
            if (_designWidgetElements.Contains(source))
            {
                return true;
            }
            source = source is Visual visual ? VisualTreeHelper.GetParent(visual) : null;
        }

        return false;
    }

    private bool IsInsideDesignSlotFrame(DependencyObject? source)
    {
        while (source is not null)
        {
            if (_designSlotElements.Contains(source))
            {
                return true;
            }
            source = source is Visual visual ? VisualTreeHelper.GetParent(visual) : null;
        }

        return false;
    }

    /// <summary>
    /// 槽位组件按容器局部网格绝对定位；不再使用 StackPanel 自动排列。
    /// Positions slot widgets absolutely on the container-local grid instead of auto-arranging with a StackPanel.
    /// </summary>
    private FrameworkElement BuildSlot(
        LayoutSlot slot,
        LayoutGridRect ownerBounds,
        string? containerId = null,
        LayoutSlotKind slotKind = LayoutSlotKind.Primary,
        bool showIndependentFrame = false)
    {
        var slotBounds = slot.ResolveBounds(ownerBounds);
        var content = new Canvas
        {
            Width = slotBounds.Width * CellSize,
            Height = slotBounds.Height * CellSize,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        foreach (var child in slot.Children)
        {
            if (!child.Enabled || child is not LayoutWidgetElement widget ||
                widget.GridBounds is not { } widgetBounds)
            {
                continue;
            }

            var view = BuildWidgetAt(widget, widgetBounds);
            Canvas.SetLeft(view, widgetBounds.X * CellSize);
            Canvas.SetTop(view, widgetBounds.Y * CellSize);
            content.Children.Add(view);
        }

        FrameworkElement slotFrame = content;
        if (_designMode && containerId is not null && showIndependentFrame)
        {
            var targetId = slotKind == LayoutSlotKind.Primary
                ? containerId
                : LayoutSlotGeometry.GetSelectionId(containerId, slotKind);
            var frame = CreateDesignContainerFrame(content, LayoutContainerKind.HoverSwitch);
            frame.Width = content.Width;
            frame.Height = content.Height;
            frame.Tag = targetId;
            frame.ToolTip = Loc.Get(slotKind switch
            {
                LayoutSlotKind.Primary => "Settings.Layout.EditorLeaveContent",
                LayoutSlotKind.Secondary => "Settings.Layout.EditorNearContent",
                _ => "Settings.Layout.EditorTriggeredContent"
            });
            _designSlotElements.Add(frame);
            _designElements[targetId] = frame;
            AttachDesignContainerHandlers(frame, targetId);
            AttachDesignResizeHandles(frame, targetId);
            AttachDesignDeleteHandler(frame, targetId);
            slotFrame = frame;
        }

        var root = new Canvas
        {
            Width = ownerBounds.Width * CellSize,
            Height = ownerBounds.Height * CellSize,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        Canvas.SetLeft(slotFrame, slotBounds.X * CellSize);
        Canvas.SetTop(slotFrame, slotBounds.Y * CellSize);
        root.Children.Add(slotFrame);
        if (_designMode && containerId is not null)
        {
            _designSlotCanvases[(containerId, slotKind)] = (content, root);
        }
        return root;
    }

    /// <summary>
    /// 组件外框由局部网格矩形决定；内部视觉保持原尺寸并居中，要求等比的图标内容由各自 Stretch 策略保持比例。
    /// The widget frame is its local grid rectangle; the inner visual keeps its intrinsic size centered,
    /// and aspect-requiring visuals keep their ratio via their own Stretch policy.
    /// </summary>
    private FrameworkElement BuildWidgetAt(LayoutWidgetElement widget, LayoutGridRect bounds)
    {
        var view = BuildWidget(widget);
        if (_componentViewModels.TryGetValue(widget.InstanceId, out var viewModel) &&
            viewModel is ArtworkViewModel artwork)
        {
            // Full-frame mode reaches the widget edge; otherwise the artwork keeps the
            // same outer component frame and receives half a logical grid cell of blank
            // space on every side through the inner inset frame.
            artwork.ContentInsetDip = artwork.Settings.FullFrame ? 0 : CellSize / 2d;
        }

        var host = new Grid
        {
            Width = Math.Max(0, bounds.Width * CellSize),
            Height = Math.Max(0, bounds.Height * CellSize),
            ClipToBounds = true
        };
        view.HorizontalAlignment = HorizontalAlignment.Center;
        view.VerticalAlignment = VerticalAlignment.Center;
        if (view is ContentControl)
        {
            view.HorizontalAlignment = HorizontalAlignment.Stretch;
            view.VerticalAlignment = VerticalAlignment.Stretch;
        }
        if (view is Button commandButton)
        {
            // 命令组件的网格外框就是实际交互范围；按钮填满宿主，图标由 Viewbox 保持等比缩放。
            // The command widget's grid frame is its interaction range; fill the host and scale the glyph uniformly.
            commandButton.Width = double.NaN;
            commandButton.Height = double.NaN;
            commandButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            commandButton.VerticalAlignment = VerticalAlignment.Stretch;
            commandButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            commandButton.VerticalContentAlignment = VerticalAlignment.Stretch;
            commandButton.Padding = new Thickness(0);
        }
        host.Children.Add(view);
        // 设计模式：为组件叠加可见边框与浅色底，使边界在画布上可辨，尤其无背景的指标组件。
        // In design mode, add a visible frame and translucent fill so widget bounds are recognizable, especially metrics.
        if (_designMode)
        {
            var content = new Grid();
            content.Children.Add(host);
            var frame = new Border
            {
                Width = host.Width,
                Height = host.Height,
                CornerRadius = new CornerRadius(4),
                Child = content,
                ClipToBounds = true
            };
            frame.SetResourceReference(Border.BorderBrushProperty, "MenuBorderBrush");
            frame.BorderThickness = new Thickness(0.5);
            frame.Background = Brushes.Transparent;
            _designElements[widget.InstanceId] = frame;
            _designWidgetHosts[widget.InstanceId] = host;
            AttachDesignResizeHandles(frame, widget.InstanceId);
            AttachDesignWidgetHandlers(frame, widget.InstanceId);
            AttachDesignDeleteHandler(frame, widget.InstanceId);
            return frame;
        }

        _designElements[widget.InstanceId] = host;
        AttachDesignWidgetHandlers(host, widget.InstanceId);
        AttachDesignDeleteHandler(host, widget.InstanceId);
        return host;
    }

    private void AttachDesignWidgetHandlers(FrameworkElement view, string instanceId)
    {
        if (!_designMode)
        {
            return;
        }

        _designWidgetElements.Add(view);
        AttachDesignMoveHandlers(view, instanceId, isContainer: false);
    }

    internal static (double X, double Y) GetDesignScreenScale(Visual visual)
    {
        if (PresentationSource.FromVisual(visual) is not { RootVisual: { } root, CompositionTarget: { } target })
        {
            return (1, 1);
        }

        // PointToScreen rounds to an integer screen pixel. Preserve fractional
        // scale from the Viewbox and per-monitor DPI when converting drag deltas.
        var transform = visual.TransformToAncestor(root);
        var device = target.TransformToDevice;
        var origin = transform.Transform(new Point(0, 0));
        var unitX = device.Transform(transform.Transform(new Point(1, 0)) - origin);
        var unitY = device.Transform(transform.Transform(new Point(0, 1)) - origin);
        return (Math.Max(0.01, Math.Abs(unitX.X)), Math.Max(0.01, Math.Abs(unitY.Y)));
    }

    private void AttachDesignMoveHandlers(FrameworkElement view, string instanceId, bool isContainer)
    {
        view.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (_designPlacementArmed || IsInsideDesignResizeHandle(args.OriginalSource as DependencyObject))
            {
                return;
            }

            if (isContainer && IsInsideWidget(args.OriginalSource as DependencyObject))
            {
                return;
            }

            if (isContainer && !_designSlotElements.Contains(view) &&
                IsInsideDesignSlotFrame(args.OriginalSource as DependencyObject))
            {
                return;
            }

            _designMoveSource = view;
            _designMoveInstanceId = instanceId;
            _designMoveStart = args.GetPosition(view);
            _designMoveScreenStart = view.PointToScreen(_designMoveStart);
            (_designMoveScreenScaleX, _designMoveScreenScaleY) = GetDesignScreenScale(view);
            _designMoveInProgress = false;
            view.CaptureMouse();
            Mouse.OverrideCursor = Cursors.SizeAll;
            DesignElementSelected?.Invoke(
                this,
                new LayoutDesignElementEventArgs(instanceId, view, isContainer));
            args.Handled = true;
        };

        view.PreviewMouseMove += (_, args) =>
        {
            if (_designMoveSource != view || args.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            var screenPosition = view.PointToScreen(args.GetPosition(view));
            var delta = new Vector(
                (screenPosition.X - _designMoveScreenStart.X) / _designMoveScreenScaleX,
                (screenPosition.Y - _designMoveScreenStart.Y) / _designMoveScreenScaleY);
            if (!_designMoveInProgress &&
                Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            if (!_designMoveInProgress)
            {
                _designMoveInProgress = true;
                Mouse.OverrideCursor = Cursors.SizeAll;
            }

            DesignMoveRequested?.Invoke(
                this,
                new LayoutDesignMoveEventArgs(instanceId, isContainer, delta.X, delta.Y));
            args.Handled = true;
        };

        view.PreviewMouseLeftButtonUp += (_, args) =>
        {
            if (_designMoveSource != view)
            {
                return;
            }

            view.ReleaseMouseCapture();
            if (_designMoveInProgress)
            {
                DesignMoveCompleted?.Invoke(this, EventArgs.Empty);
            }

            Mouse.OverrideCursor = null;
            _designMoveSource = null;
            _designMoveInstanceId = null;
            _designMoveInProgress = false;
            _designMoveStart = default;
            args.Handled = true;
        };
    }

    private void AttachDesignResizeHandles(Border frame, string instanceId)
    {
        if (!_designMode || _designResizeHandleLayers.ContainsKey(instanceId) ||
            frame.Child is not FrameworkElement content)
        {
            return;
        }

        var overlay = new Grid
        {
            Margin = new Thickness(-frame.BorderThickness.Left, -frame.BorderThickness.Top,
                -frame.BorderThickness.Right, -frame.BorderThickness.Bottom)
        };
        frame.Child = overlay;
        overlay.Children.Add(content);

        var handles = new Grid
        {
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = true
        };
        var handleTemplateRoot = new FrameworkElementFactory(typeof(Border));
        handleTemplateRoot.SetValue(
            Border.BackgroundProperty,
            new TemplateBindingExtension(Control.BackgroundProperty));
        var handleTemplate = new ControlTemplate(typeof(Thumb))
        {
            VisualTree = handleTemplateRoot
        };
        Panel.SetZIndex(handles, DesignResizeLayerZIndex);
        overlay.Children.Add(handles);
        frame.LayoutUpdated += (_, _) =>
        {
            var border = frame.BorderThickness;
            var margin = new Thickness(-border.Left, -border.Top, -border.Right, -border.Bottom);
            if (overlay.Margin != margin)
            {
                overlay.Margin = margin;
            }

            var bounds = new Rect(0, 0, handles.ActualWidth, handles.ActualHeight);
            var radiusX = frame.CornerRadius.TopLeft;
            var radiusY = frame.CornerRadius.TopLeft;
            if (handles.Clip is not RectangleGeometry clip || clip.Rect != bounds ||
                clip.RadiusX != radiusX || clip.RadiusY != radiusY)
            {
                handles.Clip = new RectangleGeometry(bounds, radiusX, radiusY);
            }
        };
        AddHandle(handles, Cursors.SizeWE, LayoutDesignResizeHandle.Left, HorizontalAlignment.Left, VerticalAlignment.Center);
        AddHandle(handles, Cursors.SizeNWSE, LayoutDesignResizeHandle.TopLeft, HorizontalAlignment.Left, VerticalAlignment.Top);
        AddHandle(handles, Cursors.SizeNS, LayoutDesignResizeHandle.Top, HorizontalAlignment.Center, VerticalAlignment.Top);
        AddHandle(handles, Cursors.SizeNESW, LayoutDesignResizeHandle.TopRight, HorizontalAlignment.Right, VerticalAlignment.Top);
        AddHandle(handles, Cursors.SizeWE, LayoutDesignResizeHandle.Right, HorizontalAlignment.Right, VerticalAlignment.Center);
        AddHandle(handles, Cursors.SizeNWSE, LayoutDesignResizeHandle.BottomRight, HorizontalAlignment.Right, VerticalAlignment.Bottom);
        AddHandle(handles, Cursors.SizeNS, LayoutDesignResizeHandle.Bottom, HorizontalAlignment.Center, VerticalAlignment.Bottom);
        AddHandle(handles, Cursors.SizeNESW, LayoutDesignResizeHandle.BottomLeft, HorizontalAlignment.Left, VerticalAlignment.Bottom);
        _designResizeHandleLayers[instanceId] = handles;

        void AddHandle(
            Panel host,
            Cursor cursor,
            LayoutDesignResizeHandle handle,
            HorizontalAlignment horizontalAlignment,
            VerticalAlignment verticalAlignment)
        {
            Point screenStart = default;
            double screenScaleX = 1;
            double screenScaleY = 1;
            var thumb = new Thumb
            {
                Width = 4.0,
                Height = 4.0,
                Cursor = cursor,
                HorizontalAlignment = horizontalAlignment,
                VerticalAlignment = verticalAlignment,
                Margin = new Thickness(0),
                Background = Brushes.DimGray,
                BorderBrush = Brushes.DimGray,
                BorderThickness = new Thickness(0),
                Opacity = 1,
                Focusable = false,
                IsTabStop = false,
                Template = handleTemplate
            };
            thumb.DragStarted += (_, _) =>
            {
                screenStart = thumb.PointToScreen(Mouse.GetPosition(thumb));
                (screenScaleX, screenScaleY) = GetDesignScreenScale(frame);
            };
            thumb.DragDelta += (_, args) =>
            {
                var screenPosition = thumb.PointToScreen(Mouse.GetPosition(thumb));
                var horizontalDelta = (screenPosition.X - screenStart.X) / screenScaleX;
                var verticalDelta = (screenPosition.Y - screenStart.Y) / screenScaleY;
                if (_designMode && !_disposed)
                {
                    DesignResizeRequested?.Invoke(
                        this,
                        BuildResizeEvent(
                            instanceId,
                            handle,
                            horizontalDelta,
                            verticalDelta));
                }
            };
            thumb.DragCompleted += (_, _) => DesignResizeCompleted?.Invoke(this, EventArgs.Empty);
            _designResizeHandles.Add(thumb);
            host.Children.Add(thumb);
        }

        static LayoutDesignResizeEventArgs BuildResizeEvent(
            string instanceId,
            LayoutDesignResizeHandle handle,
            double cumulativeHorizontalDelta,
            double cumulativeVerticalDelta)
        {
            var horizontal = handle is LayoutDesignResizeHandle.Left or
                LayoutDesignResizeHandle.TopLeft or LayoutDesignResizeHandle.BottomLeft
                ? cumulativeHorizontalDelta
                : handle is LayoutDesignResizeHandle.Right or
                    LayoutDesignResizeHandle.TopRight or LayoutDesignResizeHandle.BottomRight
                    ? cumulativeHorizontalDelta
                    : 0;
            var vertical = handle is LayoutDesignResizeHandle.Top or
                LayoutDesignResizeHandle.TopLeft or LayoutDesignResizeHandle.TopRight
                ? cumulativeVerticalDelta
                : handle is LayoutDesignResizeHandle.Bottom or
                    LayoutDesignResizeHandle.BottomLeft or LayoutDesignResizeHandle.BottomRight
                    ? cumulativeVerticalDelta
                    : 0;
            return new LayoutDesignResizeEventArgs(instanceId, handle, horizontal, vertical);
        }
    }

    private bool IsInsideDesignResizeHandle(DependencyObject? source)
    {
        while (source is not null)
        {
            if (_designResizeHandles.Contains(source))
            {
                return true;
            }

            source = source is Visual visual ? VisualTreeHelper.GetParent(visual) : null;
        }

        return false;
    }

    private int CellSize
    {
        get
        {
            var grid = _profile is null
                ? LayoutGridSettings.Default
                : LayoutGridSettings.Normalize(_profile.Grid);
            return Math.Max(grid.CellSizeDip, 1);
        }
    }

    private FrameworkElement BuildWidget(LayoutWidgetElement widget)
    {
        FrameworkElement view;
        if (_componentViewModels.TryGetValue(widget.InstanceId, out var viewModel))
        {
            view = new ContentControl
            {
                Content = viewModel,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent
            };
            SetIsInteractiveElement(view, IsInteractive(viewModel));
            if (viewModel is WirelessBatteryViewModel { IsAutomatic: true })
            {
                view.PreviewMouseWheel += AutomaticBattery_OnPreviewMouseWheel;
            }
            if (viewModel is MediaTextViewModel { Settings.EnableMarquee: true, Settings.MaxLines: <= 1 } mediaText)
            {
                _componentMarqueeStates[widget.InstanceId] = new(mediaText, string.Empty, 0);
            }
            if (viewModel is MetricsViewModel metrics)
            {
                _componentMetricStates[widget.InstanceId] = new(metrics, metrics.Settings);
            }
        }
        else
        {
            view = BuildUnknown(widget);
        }

        ApplyGeometry(view, widget.Geometry);
        AssignTransitionKeys(view, widget, viewModel);
        _widgetViews[widget.InstanceId] = view;
        _designElements[widget.InstanceId] = view;
        return view;
    }

    private static bool IsInteractive(ComponentViewModelBase viewModel) => viewModel switch
    {
        ArtworkViewModel artwork => artwork.Settings.OpenSourceOnClick,
        MetricsViewModel metrics => metrics.Settings.OpenTaskManagerOnClick,
        WirelessBatteryViewModel => true,
        MediaSourceViewModel or PlaybackCommandViewModel or OutputDeviceViewModel or InputDeviceViewModel or VolumeViewModel => true,
        _ => false
    };

    private static string GetTransitionKey(LayoutWidgetElement widget, ComponentViewModelBase? viewModel)
    {
        return viewModel switch
        {
            MediaTextViewModel text => text.Settings.TextKind switch
            {
                MediaTextContentKind.Title => "media-text:title",
                MediaTextContentKind.Artist => "media-text:artist",
                MediaTextContentKind.TitleAndArtist => "media-text:combined",
                _ => "media-text"
            },
            PlaybackCommandViewModel command => $"{widget.TypeId}:{command.Settings.Command}",
            MetricsViewModel metrics => $"{widget.TypeId}:{metrics.Settings.Metric}",
            _ => widget.TypeId
        };
    }

    private static void AssignTransitionKeys(
        FrameworkElement view,
        LayoutWidgetElement widget,
        ComponentViewModelBase? viewModel)
    {
        if (viewModel is MediaTextViewModel { Settings.TextKind: MediaTextContentKind.TitleAndArtist } &&
            view is StackPanel { Tag: ValueTuple<TextBlock, TextBlock> combined })
        {
            combined.Item1.SetValue(TransitionKeyProperty, "media-text:title");
            combined.Item2.SetValue(TransitionKeyProperty, "media-text:artist");
            return;
        }

        view.SetValue(TransitionKeyProperty, GetTransitionKey(widget, viewModel));
    }

    private static FrameworkElement BuildUnknown(LayoutWidgetElement widget)
    {
        return new Border
        {
            Width = 24,
            Height = 24,
            Opacity = 0.4,
            Child = new TextBlock
            {
                Text = "?",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            },
            ToolTip = Loc.Get("Settings.Layout.UnknownWidget", widget.TypeId)
        };
    }

    private void RefreshAllData()
    {
        RefreshMediaViews();
        SetMetricsText(_metricsText);
        SetSpectrum(_spectrum);
        RefreshWirelessBatteryViews();
    }

    private void AutomaticBattery_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_designMode || _disposed || e.Delta == 0 ||
            sender is not ContentControl { Content: WirelessBatteryViewModel { IsEnabled: true } battery })
        {
            return;
        }

        e.Handled = true;
        var devices = _wirelessBatterySettings.GetCardDevices(_wirelessBatterySnapshot.Devices, false, null);
        if (devices.Count < 2) return;

        var index = 0;
        while (index < devices.Count && !string.Equals(devices[index].Key, battery.DeviceKey, StringComparison.OrdinalIgnoreCase))
        {
            index++;
        }
        if (index == devices.Count) return;

        var steps = WheelInput.GetStepCount(e.Delta);
        var next = WheelInput.MoveCircular(index, e.Delta > 0 ? -steps : steps, devices.Count);
        _wirelessBatterySelections[battery.InstanceId] = devices[next].Key;
        RefreshWirelessBatteryViews();
        WirelessBatterySelectionChanged?.Invoke(battery);
    }

    private WirelessDeviceBatteryInfo? ResolveAutomaticBattery(WirelessBatteryViewModel battery,
        IReadOnlyList<WirelessDeviceBatteryInfo> visible)
    {
        // Keep a manual choice through polling, reordering and sleep. A removed or hidden
        // device releases the choice and restores the normal awake-first policy.
        if (_wirelessBatterySelections.TryGetValue(battery.InstanceId, out var key))
        {
            var selected = visible.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));
            if (selected is not null) return selected;
            if (_wirelessBatterySnapshot != WirelessDeviceBatterySnapshot.Empty)
            {
                _wirelessBatterySelections.Remove(battery.InstanceId);
            }
        }
        return MatchWirelessDevice(battery.Settings, visible);
    }

    private void RefreshWirelessBatteryViews()
    {
        var devices = _wirelessBatterySnapshot.Devices;
        IReadOnlyList<WirelessDeviceBatteryInfo>? visible = null;
        foreach (var battery in _componentViewModels.Values.OfType<WirelessBatteryViewModel>())
        {
            battery.ColorByBatteryLevel = _wirelessBatterySettings.ColorByBatteryLevel;
            battery.ShowChargingIndicator = _wirelessBatterySettings.ShowChargingIndicator;
            var matched = battery.IsAutomatic
                ? ResolveAutomaticBattery(battery, visible ??= _wirelessBatterySettings.GetCardDevices(devices, false, null))
                : MatchWirelessDevice(battery.Settings, devices);
            battery.UpdateDeviceIcon(matched?.Kind);
            if (matched is null)
            {
                battery.DeviceKey = null;
                battery.DeviceName = null;
                battery.BatteryPercent = null;
                battery.LowBatteryThreshold = _wirelessBatterySettings.DefaultLowThreshold;
                battery.IsCharging = false;
                battery.IsConnected = false;
                battery.IsAsleep = false;
                battery.DisplayText = "--%";
                continue;
            }

            battery.DeviceKey = matched.Key;
            battery.DeviceName = _wirelessBatterySettings.ResolveDisplayName(matched);
            battery.BatteryPercent = matched.Percent;
            battery.LowBatteryThreshold = _wirelessBatterySettings.ResolveLowThreshold(matched.Key);
            battery.IsCharging = matched.Charging;
            battery.IsConnected = matched.Connected;
            battery.IsAsleep = matched.Asleep;
            battery.DisplayText = matched.Percent is { } percent
                ? $"{percent}%"
                : !string.IsNullOrWhiteSpace(matched.Level)
                    ? matched.Level!
                    : "--%";
        }
    }

    internal static WirelessDeviceBatteryInfo? MatchWirelessDevice(
        WirelessBatterySettings settings,
        IReadOnlyList<WirelessDeviceBatteryInfo> devices)
    {
        if (devices.Count == 0)
        {
            return null;
        }

        if (settings.MatchMode == WirelessBatteryMatchMode.SpecificDevice)
        {
            if (!string.IsNullOrWhiteSpace(settings.TargetDeviceKey))
            {
                // A different unit of the same model must not replace a disconnected binding.
                return devices.FirstOrDefault(d =>
                    string.Equals(d.Key, settings.TargetDeviceKey, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(settings.TargetDeviceName))
            {
                return devices.FirstOrDefault(d =>
                    string.Equals(d.Name, settings.TargetDeviceName, StringComparison.OrdinalIgnoreCase));
            }

            return null;
        }

        var candidates = settings.DeviceCategory == WirelessDeviceCategory.Any
            ? devices
            : devices.Where(d => d.ResolveCategory() == settings.DeviceCategory).ToArray();
        if (candidates.Count == 0)
        {
            return null;
        }

        return candidates
            .OrderByDescending(d => d.Connected && !d.Asleep)
            .ThenByDescending(d => d.Connected)
            .ThenByDescending(d => d.Percent.HasValue)
            .FirstOrDefault();
    }
    private void RefreshMediaViews()
    {
        foreach (var viewModel in _componentViewModels.Values)
        {
            switch (viewModel)
            {
                case ArtworkViewModel artwork:
                    artwork.Artwork = _mediaSnapshot.Artwork.AsImageSource();
                    break;
                case MediaTextViewModel text:
                {
                    var title = GetDisplayText(_mediaSnapshot.Title, "Main.Placeholder.Title");
                    var artist = GetDisplayText(_mediaSnapshot.Artist, "Main.Placeholder.Subtitle");
                    text.Title = IsVertical && !text.IsCombined ? FormatVerticalText(title) : title;
                    text.Artist = IsVertical && !text.IsCombined ? FormatVerticalText(artist) : artist;
                    if (_componentMarqueeStates.TryGetValue(text.InstanceId, out var marquee))
                    {
                        marquee.Content = text.Text;
                        marquee.Offset = 0;
                        text.MarqueeText = text.Text;
                    }
                    break;
                }
                case MediaSourceViewModel source:
                {
                    var value = GetDisplayText(_mediaSnapshot.SourceName, "Main.TitleIdle");
                    source.SourceName = IsVertical ? FormatVerticalText(value) : value;
                    source.IsEnabled = _mediaSnapshot.IsConnected;
                    break;
                }
                case LyricsViewModel lyrics:
                    RefreshLyricsView(lyrics);
                    break;
                case PlaybackCommandViewModel command:
                    command.IsPlaying = _mediaSnapshot.IsPlaying;
                    command.IsEnabled = command.Settings.Command switch
                    {
                        PlaybackCommandKind.Previous => _mediaSnapshot.IsConnected && _mediaSnapshot.CanSkipPrevious,
                        PlaybackCommandKind.PlayPause => _mediaSnapshot.IsConnected && _mediaSnapshot.CanPlayPause,
                        PlaybackCommandKind.Next => _mediaSnapshot.IsConnected && _mediaSnapshot.CanSkipNext,
                        PlaybackCommandKind.SelectSource or PlaybackCommandKind.AdjustVolume => _mediaSnapshot.IsConnected,
                        _ => true
                    };
                    command.ToolTip = command.Settings.Command == PlaybackCommandKind.PlayPause
                        ? GetCommandTooltip(MediaCommandKind.PlayPause, _mediaSnapshot.IsPlaying)
                        : GetCommandTooltip((MediaCommandKind)command.Settings.Command);
                    break;
                case OutputDeviceViewModel output:
                    output.IsEnabled = true;
                    output.DeviceName = _outputDeviceName;
                    break;
                case InputDeviceViewModel input:
                    input.IsEnabled = true;
                    input.DeviceName = _inputDeviceName;
                    break;
                case VolumeViewModel volume:
                    volume.IsAvailable = _mediaSnapshot.IsConnected;
                    volume.ToolTipText = _mediaSnapshot.IsConnected ? _mediaVolumeTooltip : null;
                    break;
            }
        }

    }

    private void ApplyContainerState(ContainerVisual visual, bool animate)
    {
        var container = visual.Model;
        var activeSlot = container.ContainerKind == LayoutContainerKind.HoverSwitch
            ? visual.PointerNear
                ? 1
                : visual.ApplicationTriggered || visual.NoMediaTriggered
                    ? 2
                    : 0
            : 0;
        if (visual.ActiveSlot == activeSlot)
        {
            return;
        }

        var previousSlot = visual.ActiveSlot;
        visual.ActiveSlot = activeSlot;
        if (visual.ViewModel is not null) visual.ViewModel.ActiveSlotIndex = activeSlot;
        if (!animate || previousSlot < 0 ||
            !container.Animation.Enabled || container.Animation.DurationMilliseconds <= 0)
        {
            CommitContainerState(visual);
            return;
        }

        if (previousSlot == 2 || activeSlot == 2)
        {
            CommitContainerState(visual);
            return;
        }

        AnimateContainerState(visual, previousSlot, activeSlot);
    }

    private void CommitContainerState(ContainerVisual visual)
    {
        var container = visual.Model;
        visual.TransitionVersion++;
        if (visual.ViewModel is not null) visual.ViewModel.TransitionVersion = visual.TransitionVersion;
        visual.Host.BeginAnimation(TransitionProgressProperty, null);
        visual.Host.SetValue(TransitionProgressProperty, 0d);
        // 编辑器顶部的“离开/靠近/触发”按钮代表正在编辑的单个槽位。
        // 设计预览与运行时都只显示当前状态对应的槽位，避免两个独立槽位叠在一起。
        var visibleSlots = _designMode
            ? new HashSet<int> { visual.ActiveSlot }
            : container.ContainerKind == LayoutContainerKind.HoverSwitch
                ? NoMediaPresentationService.ResolveVisibleSlotIndexes(
                    visual.PointerNear,
                    visual.ApplicationTriggered,
                    visual.NoMediaTriggered).ToHashSet()
                : new HashSet<int> { 0 };
        for (var index = 0; index < visual.Slots.Count; index++)
        {
            var slot = visual.Slots[index];
            var active = visibleSlots.Contains(index);
            slot.BeginAnimation(UIElement.OpacityProperty, null);
            slot.Opacity = 1;
            slot.IsHitTestVisible = active;
            slot.Visibility = active
                ? Visibility.Visible
                : visual.Model.ContainerKind == LayoutContainerKind.HoverSwitch
                    ? Visibility.Hidden
                    : Visibility.Collapsed;
            foreach (var element in EnumerateTransitionElements(slot))
            {
                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.Opacity = 1;
                element.ClearValue(UIElement.RenderTransformProperty);
                element.ClearValue(UIElement.RenderTransformOriginProperty);
            }
        }
    }

    private void AnimateContainerState(
        ContainerVisual visual,
        int previousSlot,
        int activeSlot)
    {
        var version = ++visual.TransitionVersion;
        if (visual.ViewModel is not null) visual.ViewModel.TransitionVersion = version;
        var durationMilliseconds = Math.Clamp(
            visual.Model.Animation.DurationMilliseconds,
            1,
            2_000);
        var delayMilliseconds = Math.Clamp(
            visual.Model.Animation.DelayMilliseconds,
            0,
            2_000);
        var easing = ResolveEasing(visual.Model.Animation.Easing);
        var outgoingSlot = visual.Slots[previousSlot];
        var incomingSlot = visual.Slots[activeSlot];
        var allElements = EnumerateTransitionElements(outgoingSlot)
            .Concat(EnumerateTransitionElements(incomingSlot))
            .Distinct()
            .ToArray();
        var presentations = allElements.ToDictionary(
            element => element,
            element => CaptureElementPresentation(element, visual.Host));

        outgoingSlot.Visibility = Visibility.Visible;
        incomingSlot.Visibility = Visibility.Visible;
        outgoingSlot.IsHitTestVisible = false;
        incomingSlot.IsHitTestVisible = true;
        outgoingSlot.BeginAnimation(UIElement.OpacityProperty, null);
        incomingSlot.BeginAnimation(UIElement.OpacityProperty, null);
        outgoingSlot.Opacity = 1;
        incomingSlot.Opacity = 1;

        var outgoingByKey = EnumerateTransitionElements(outgoingSlot)
            .GroupBy(GetTransitionKey)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var incomingByKey = EnumerateTransitionElements(incomingSlot)
            .GroupBy(GetTransitionKey)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var matchedOutgoing = new HashSet<FrameworkElement>();
        var matchedIncoming = new HashSet<FrameworkElement>();

        foreach (var key in outgoingByKey.Keys.Intersect(incomingByKey.Keys, StringComparer.Ordinal))
        {
            var outgoing = outgoingByKey[key];
            var incoming = incomingByKey[key];
            var count = Math.Min(outgoing.Length, incoming.Length);
            for (var index = 0; index < count; index++)
            {
                var oldElement = outgoing[index];
                var newElement = incoming[index];
                matchedOutgoing.Add(oldElement);
                matchedIncoming.Add(newElement);
                oldElement.BeginAnimation(UIElement.OpacityProperty, null);
                oldElement.Opacity = 0;
                newElement.BeginAnimation(UIElement.OpacityProperty, null);
                newElement.Opacity = 1;

                var delta = presentations[oldElement].VisualPosition -
                    presentations[newElement].BasePosition;
                var transform = new TranslateTransform(delta.X, delta.Y);
                newElement.RenderTransform = transform;
                AnimateTo(
                    transform,
                    TranslateTransform.XProperty,
                    0,
                    durationMilliseconds,
                    delayMilliseconds,
                    easing);
                AnimateTo(
                    transform,
                    TranslateTransform.YProperty,
                    0,
                    durationMilliseconds,
                    delayMilliseconds,
                    easing);
            }
        }

        var outgoingElements = EnumerateTransitionElements(outgoingSlot).ToArray();
        var incomingElements = EnumerateTransitionElements(incomingSlot).ToArray();
        foreach (var element in outgoingElements.Where(element => !matchedOutgoing.Contains(element)))
        {
            element.Opacity = presentations[element].Opacity;
            AnimateOpacity(element, 0, durationMilliseconds, delayMilliseconds, easing);
        }
        foreach (var element in incomingElements.Where(element => !matchedIncoming.Contains(element)))
        {
            element.Opacity = presentations[element].WasVisible
                ? presentations[element].Opacity
                : 0;
            AnimateOpacity(element, 1, durationMilliseconds, delayMilliseconds, easing);
            var currentOffset = presentations[element].VisualPosition -
                presentations[element].BasePosition;
            if (Math.Abs(currentOffset.X) > 0.01 || Math.Abs(currentOffset.Y) > 0.01)
            {
                var transform = new TranslateTransform(currentOffset.X, currentOffset.Y);
                element.RenderTransform = transform;
                AnimateTo(transform, TranslateTransform.XProperty, 0, durationMilliseconds, delayMilliseconds, easing);
                AnimateTo(transform, TranslateTransform.YProperty, 0, durationMilliseconds, delayMilliseconds, easing);
            }
        }

        if (outgoingElements.Length == 0 && incomingElements.Length == 0)
        {
            outgoingSlot.Opacity = 1;
            incomingSlot.Opacity = 0;
            AnimateOpacity(outgoingSlot, 0, durationMilliseconds, delayMilliseconds, easing);
            AnimateOpacity(incomingSlot, 1, durationMilliseconds, delayMilliseconds, easing);
        }

        var completion = new DoubleAnimation
        {
            From = 1,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
            BeginTime = TimeSpan.FromMilliseconds(delayMilliseconds),
            FillBehavior = FillBehavior.Stop
        };
        completion.Completed += (_, _) =>
        {
            if (!_disposed && visual.TransitionVersion == version)
            {
                CommitContainerState(visual);
            }
        };
        visual.Host.BeginAnimation(
            TransitionProgressProperty,
            completion,
            HandoffBehavior.SnapshotAndReplace);
    }

    private static ElementPresentation CaptureElementPresentation(
        FrameworkElement element,
        UIElement relativeTo)
    {
        var wasVisible = element.IsVisible;
        var opacity = element.Opacity;
        var visualPosition = element.TranslatePoint(new Point(), relativeTo);
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = opacity;
        element.ClearValue(UIElement.RenderTransformProperty);
        element.ClearValue(UIElement.RenderTransformOriginProperty);
        var basePosition = element.TranslatePoint(new Point(), relativeTo);
        return new ElementPresentation(visualPosition, basePosition, opacity, wasVisible);
    }

    private static IEnumerable<FrameworkElement> EnumerateTransitionElements(DependencyObject root)
    {
        if (root is FrameworkElement element &&
            element.GetValue(TransitionKeyProperty) is string)
        {
            yield return element;
            if ((bool)element.GetValue(IsTransitionBoundaryProperty))
            {
                yield break;
            }
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            foreach (var child in EnumerateTransitionElements(VisualTreeHelper.GetChild(root, index)))
            {
                yield return child;
            }
        }
    }

    private static string GetTransitionKey(FrameworkElement element) =>
        (string)element.GetValue(TransitionKeyProperty);

    private static IEasingFunction? ResolveEasing(LayoutEasingKind easing) => easing switch
    {
        LayoutEasingKind.Linear => null,
        LayoutEasingKind.EaseInOut => new CubicEase { EasingMode = EasingMode.EaseInOut },
        _ => new CubicEase { EasingMode = EasingMode.EaseOut }
    };

    private static void AnimateOpacity(
        UIElement element,
        double target,
        int durationMilliseconds,
        int delayMilliseconds,
        IEasingFunction? easing)
    {
        var current = element.Opacity;
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = current;
        element.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation
            {
                From = current,
                To = target,
                Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
                BeginTime = TimeSpan.FromMilliseconds(delayMilliseconds),
                EasingFunction = easing
            },
            HandoffBehavior.SnapshotAndReplace);
    }

    private static void AnimateTo(
        Animatable target,
        DependencyProperty property,
        double value,
        int durationMilliseconds,
        int delayMilliseconds,
        IEasingFunction? easing)
    {
        target.BeginAnimation(
            property,
            new DoubleAnimation
            {
                To = value,
                Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
                BeginTime = TimeSpan.FromMilliseconds(delayMilliseconds),
                EasingFunction = easing
            },
            HandoffBehavior.SnapshotAndReplace);
    }

    private bool IsVertical => _profile?.LayoutMode == PlayerLayoutMode.Vertical;

    private Orientation ResolveOrientation(LayoutFlowOrientation orientation)
    {
        return orientation switch
        {
            LayoutFlowOrientation.Vertical => Orientation.Vertical,
            LayoutFlowOrientation.Horizontal => Orientation.Horizontal,
            _ => IsVertical ? Orientation.Vertical : Orientation.Horizontal
        };
    }

    private static HorizontalAlignment ResolveHorizontalAlignment(LayoutContentAlignment alignment) =>
        alignment switch
        {
            LayoutContentAlignment.Start => HorizontalAlignment.Left,
            LayoutContentAlignment.End => HorizontalAlignment.Right,
            LayoutContentAlignment.Stretch => HorizontalAlignment.Stretch,
            _ => HorizontalAlignment.Center
        };

    private static VerticalAlignment ResolveVerticalAlignment(LayoutContentAlignment alignment) =>
        alignment switch
        {
            LayoutContentAlignment.Start => VerticalAlignment.Top,
            LayoutContentAlignment.End => VerticalAlignment.Bottom,
            LayoutContentAlignment.Stretch => VerticalAlignment.Stretch,
            _ => VerticalAlignment.Center
        };

    private static void ApplyGeometry(FrameworkElement view, LayoutGeometry geometry)
    {
        // schema 4 中组件/容器外框由网格矩形决定；DIP 尺寸覆盖已被迁移清空，不得再次成为事实来源。
        // Schema-4 frames are owned by grid rectangles; DIP size overrides were cleared by migration.
        if (geometry.MinWidthDip.HasValue)
        {
            view.MinWidth = geometry.MinWidthDip.Value;
        }
        if (geometry.MaxWidthDip.HasValue)
        {
            view.MaxWidth = geometry.MaxWidthDip.Value;
        }
        if (geometry.MinHeightDip.HasValue)
        {
            view.MinHeight = geometry.MinHeightDip.Value;
        }
        if (geometry.MaxHeightDip.HasValue)
        {
            view.MaxHeight = geometry.MaxHeightDip.Value;
        }
        var margin = geometry.Margin ?? LayoutThickness.Zero;
        var existingMargin = view.Margin;
        view.Margin = new Thickness(
            existingMargin.Left + margin.Left,
            existingMargin.Top + margin.Top,
            existingMargin.Right + margin.Right,
            existingMargin.Bottom + margin.Bottom);
    }

    private static string GetDisplayText(string value, string fallbackKey)
    {
        return string.IsNullOrWhiteSpace(value)
            ? Loc.Get(fallbackKey)
            : value;
    }

    private void OnMarqueeTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || IsVertical)
        {
            return;
        }

        foreach (var state in _componentMarqueeStates.Values)
        {
            var content = state.Content;
            if (content.Length <= 18)
            {
                state.ViewModel.MarqueeText = content;
                continue;
            }

            var text = content + "   ";
            var offset = state.Offset % text.Length;
            state.ViewModel.MarqueeText = text[offset..] + text[..offset];
            state.Offset++;
        }
    }

    private void OnLyricsTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || !_advancePlaybackPosition ||
            !_mediaSnapshot.IsPlaying || _parsedLyricsLines.Count == 0)
        {
            return;
        }

        foreach (var lyrics in _componentViewModels.Values.OfType<LyricsViewModel>())
        {
            RefreshLyricsView(lyrics);
        }
    }

    private void UpdateParsedLyrics(string? lrc)
    {
        if (string.Equals(_parsedLyricsText, lrc, StringComparison.Ordinal))
        {
            return;
        }

        _parsedLyricsText = lrc;
        _parsedLyricsLines = LrcParser.Parse(lrc);
    }

    private void RefreshLyricsView(LyricsViewModel viewModel)
    {
        if (_parsedLyricsLines.Count == 0)
        {
            viewModel.SetContent(
                string.Empty,
                GetDisplayText(_mediaSnapshot.Title, "Main.Placeholder.Title"),
                GetDisplayText(_mediaSnapshot.Artist, "Main.Placeholder.Subtitle"),
                lyricsAvailable: false);
            viewModel.SetPlaybackProgress(0, 8, _mediaSnapshot.IsPlaying, scrollEnabled: false);
            return;
        }

        var positionSeconds = Math.Max(0, _mediaSnapshot.Position);
        if (_advancePlaybackPosition && _mediaSnapshot.IsPlaying && _mediaSnapshotReceivedTick > 0)
        {
            positionSeconds += Math.Max(0, Environment.TickCount64 - _mediaSnapshotReceivedTick) / 1000d;
        }
        positionSeconds += Math.Clamp(viewModel.Settings.OffsetMilliseconds, -60_000, 60_000) / 1000d;

        var index = LrcParser.FindIndex(
            _parsedLyricsLines,
            TimeSpan.FromSeconds(Math.Max(0, positionSeconds)));
        var previous = index > 0 ? _parsedLyricsLines[index - 1].Text : string.Empty;
        var current = index >= 0 ? _parsedLyricsLines[index].Text : string.Empty;
        var nextIndex = Math.Clamp(index + 1, 0, _parsedLyricsLines.Count);
        var next = nextIndex < _parsedLyricsLines.Count
            ? _parsedLyricsLines[nextIndex].Text
            : string.Empty;

        viewModel.SetContent(previous, current, next, lyricsAvailable: true);
        var lineStart = index >= 0 ? _parsedLyricsLines[index].Time.TotalSeconds : positionSeconds;
        // LRC 末句没有结束时间，使用八秒备用时段；后续仍以真实播放位置定位。
        var lineDuration = nextIndex < _parsedLyricsLines.Count && index >= 0
            ? _parsedLyricsLines[nextIndex].Time.TotalSeconds - lineStart
            : 8;
        viewModel.SetPlaybackProgress(
            positionSeconds - lineStart, lineDuration, _mediaSnapshot.IsPlaying,
            scrollEnabled: _advancePlaybackPosition && index >= 0);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _marqueeTimer.Stop();
        _marqueeTimer.Tick -= OnMarqueeTimerTick;
        _lyricsTimer.Stop();
        _lyricsTimer.Tick -= OnLyricsTimerTick;
        _pointerStateTimer.Stop();
        _pointerStateTimer.Tick -= OnPointerStateTimerTick;
        CommandRequested = null;
        MetricsRequested = null;
        WheelRequested = null;
        SourceRequested = null;
        DesignElementSelected = null;
        DesignPreviewStateChanged = null;
        DesignResizeRequested = null;
        DesignResizeCompleted = null;
        DesignMoveRequested = null;
        DesignMoveCompleted = null;
        MouseEnter -= Surface_OnMouseEnter;
        MouseMove -= Surface_OnMouseMove;
        MouseLeave -= Surface_OnMouseLeave;
        ClearDesignLayers();
        _designElements.Clear();
        _designLayoutRoots.Clear();
        _designBorderDefaults.Clear();
        _designWidgetHosts.Clear();
        _designWidgetElements.Clear();
        _designMoveSource?.ReleaseMouseCapture();
        _designMoveSource = null;
        _designMoveInstanceId = null;
        _designMoveInProgress = false;
        _widgetViews.Clear();
        _containerViews.Clear();
        _componentMarqueeStates.Clear();
        _componentMetricStates.Clear();
        _applicationTriggeredByContainer.Clear();
    }

    private void ClearDesignLayers()
    {
        _designResizeHandleLayers.Clear();
        _designResizeHandles.Clear();
        _designSlotElements.Clear();
        _designSlotCanvases.Clear();
    }

    private static string FormatVerticalText(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var starts = StringInfo.ParseCombiningCharacters(value);
        return string.Join(
            Environment.NewLine,
            starts.Select((start, index) =>
            {
                var end = index + 1 < starts.Length
                    ? starts[index + 1]
                    : value.Length;
                return value[start..end];
            }));
    }

    private static string GetCommandTooltip(MediaCommandKind command, bool isPlaying = false) => command switch
    {
        MediaCommandKind.Previous => Loc.Get("Main.Control.Previous"),
        MediaCommandKind.PlayPause => isPlaying
            ? Loc.Get("Main.Control.Pause")
            : Loc.Get("Main.Control.Play"),
        MediaCommandKind.Next => Loc.Get("Main.Control.Next"),
        MediaCommandKind.SelectSource => Loc.Get("Main.Menu.ShowSource"),
        MediaCommandKind.AdjustVolume => Loc.Get("Main.Volume.Current"),
        MediaCommandKind.SelectOutputDevice => Loc.Get("Main.Device.Output"),
        MediaCommandKind.SelectInputDevice => Loc.Get("Main.Device.Input"),
        _ => string.Empty
    };

    private static T? GetResource<T>(string key)
        where T : class
    {
        return Application.Current?.TryFindResource(key) as T;
    }

    private static Brush GetBrush(string key)
    {
        return GetResource<Brush>(key) ?? Brushes.Transparent;
    }

    private Brush GetContentBrush(string taskbarResourceKey)
    {
        return TryFindResource(ResolveContentResourceKey(taskbarResourceKey)) as Brush ??
            Brushes.Transparent;
    }

    private string ResolveContentResourceKey(string taskbarResourceKey)
    {
        if (!_useMenuThemeForContent)
        {
            return taskbarResourceKey;
        }

        return taskbarResourceKey switch
        {
            "TaskbarPrimaryTextBrush" or "TaskbarHighlightTextBrush" => "MenuPrimaryTextBrush",
            "TaskbarSecondaryTextBrush" => "MenuSecondaryTextBrush",
            "TaskbarDisabledTextBrush" => "MenuDisabledBrush",
            "TaskbarPressedBrush" => "MenuPressedBrush",
            "TaskbarDividerBrush" => "MenuSeparatorBrush",
            "TaskbarSurfaceBrush" or "TaskbarHoverBrush" or "TaskbarReadabilityBrush" => "MenuHoverBrush",
            _ => taskbarResourceKey
        };
    }

    private static void SetDynamicResource(
        FrameworkElement element,
        DependencyProperty property,
        string resourceKey) =>
        element.SetResourceReference(property, resourceKey);

    private sealed class ContainerVisual
    {
        internal ContainerVisual(
            LayoutContainerElement model,
            LayoutGridRect bounds,
            ContainerHostViewModel? viewModel)
        {
            Model = model;
            ViewModel = viewModel;
            // 外框尺寸由调用方按网格矩形设置（BuildAbsoluteLayout 统一赋 Width/Height）。
            for (var index = 0; index < 3; index++)
            {
                var slot = new Grid();
                Slots.Add(slot);
                Host.Children.Add(slot);
            }
        }

        internal LayoutContainerElement Model { get; }
        internal ContainerHostViewModel? ViewModel { get; }
        internal Grid Host { get; } = new();
        internal List<Grid> Slots { get; } = [];
        internal bool PointerNear { get; set; }
        internal bool ApplicationTriggered { get; set; }
        internal bool NoMediaTriggered { get; set; }
        internal int ActiveSlot { get; set; } = -1;
        internal int TransitionVersion { get; set; }
    }

    private sealed record ElementPresentation(
        Point VisualPosition,
        Point BasePosition,
        double Opacity,
        bool WasVisible);

    private sealed class ComponentMarqueeState(MediaTextViewModel viewModel, string content, int offset)
    {
        internal MediaTextViewModel ViewModel { get; } = viewModel;
        internal string Content { get; set; } = content;
        internal int Offset { get; set; } = offset;
    }

    private sealed class ComponentMetricViewState(
        MetricsViewModel viewModel,
        IMetricComponentSettings settings)
    {
        internal MetricsViewModel ViewModel { get; } = viewModel;
        internal IMetricComponentSettings Settings { get; } = settings;
        internal long LastUpdateTick { get; set; }
        internal int CycleIndex { get; set; }
    }

}
