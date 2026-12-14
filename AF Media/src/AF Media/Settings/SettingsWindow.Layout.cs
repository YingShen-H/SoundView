using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMedia.Controls;
using AFMedia.Components.BuiltIn;
using AFMedia.Components.Wpf;
using AFMedia.Components.Abstractions;
using WirelessBatteryMatchMode = AFMedia.Components.Plugins.WirelessBatteryMatchMode;
using WirelessBatteryDisplayMode = AFMedia.Components.Plugins.WirelessBatteryDisplayMode;
using WirelessBatteryIconStyle = AFMedia.Components.Plugins.WirelessBatteryIconStyle;
using WirelessDeviceCategory = AFMedia.Components.Plugins.WirelessDeviceCategory;
using ArtworkPlaceholderIconStyle = AFMedia.Components.BuiltIn.Media.ArtworkPlaceholderIconStyle;
using ComponentKind = AFMedia.Components.Abstractions.ComponentKind;
using ComponentRegistry = AFMedia.Components.Abstractions.IComponentRegistry;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Editing;
using AFMedia.Layout.Serialization;
using AFMedia.Layout.Widgets;
using AFMedia.Layout.Runtime;
using AFMedia.LayoutEditor.Wpf.Input;
using AFMedia.LayoutEditor.Wpf.Controls;
using AFMedia.LayoutEditor.Wpf.Preview;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.LayoutEditor.Wpf.Views;
using AFMedia.Models;
using AFMedia.Services;
using Loc = AFMedia.Services.Localization;
using MetricDisplaySettings = AFMedia.Components.BuiltIn.System.MetricDisplaySettings;

namespace AFMedia.Settings;

/// <summary>
/// 负责当前方向布局的可视化拼贴、主要属性、撤销以及命名预览配置。
/// Owns visual composition, primary properties, undo, and named preview configurations.
/// </summary>
public partial class SettingsWindow
{
    private const int LayoutEditorPaddingCells = 0;
    // Set to true to restore component-skin controls while developing them.
    private static readonly bool EnableComponentSkinEditor = false;
    // Set to true after container alignment is connected to the grid layout engine.
    private static readonly bool EnableContainerAlignmentEditor = false;
    // 预览构图顶部预留的悬停浮层区（逻辑像素）：离开/靠近切换按钮浮在容器上方
    // 约 30px 处，该区保证浮层完整显示且不压预览框顶部边框。
    // Reserved overlay zone (logical px) at the top of the preview composition: the
    // leave/near toggle floats ~30px above the container, so the zone keeps the
    // buttons fully visible without touching the preview frame border.
    private const double PreviewOverlayZoneHeight = 32;
    private const double PreviewEdgeAddStripTotalWidth = 34;
    private const string NewWidgetDragFormat = LayoutEditorDragFormats.NewWidget;
    private const string NewContainerDragFormat = LayoutEditorDragFormats.NewContainer;
    private const string ExistingWidgetDragFormat = LayoutEditorDragFormats.ExistingWidget;
    private const string ExistingWidgetGrabOffsetFormat = "AFMedia.Layout.ExistingWidgetGrabOffset";
    private static readonly int[] FontWeightMeasurementSamples = [300, 400, 500, 600, 700, 800, 900];
    private List<(Border Badge, double RequiredWidth)>? _activeSliderBadgeRows;
    private const string ExistingContainerDragFormat = LayoutEditorDragFormats.ExistingContainer;
    private static readonly float[] DesignPreviewSpectrumValues =
    [
        0.00f, 0.01f, 0.04f, 0.10f, 0.22f,
        0.34f, 0.14f, 0.05f, 0.12f, 0.30f,
        0.46f, 0.20f, 0.07f, 0.16f, 0.26f,
        0.11f, 0.04f, 0.02f, 0.00f, 0.00f
    ];

    private readonly LayoutEditorCommandProcessor _layoutEditorCommands;
    private LayoutProfileKey _layoutEditorProfileKey = LayoutProfileKey.Horizontal;
    private LayoutEditorSelection? _layoutEditorSelection;
    private LayoutEditorSession? _layoutEditorSession;
    private LayoutEditorViewModel? _layoutEditorViewModel;
    private LayoutEditorControl? _layoutEditorHostControl;
    private bool _layoutEditorSyncing;
    private bool _layoutPreviewPointerNear;
    private bool _layoutPreviewApplicationTriggered;
    private bool _layoutPreviewConfigurationSyncing;
    private IReadOnlyList<LayoutPreviewConfiguration> _layoutPreviewConfigurations = [];
    private string? _selectedLayoutPreviewConfigurationName;
    // 每个配置项里的删除按钮：收起状态下隐藏，仅在展开下拉时可见。
    // The delete button inside each configuration item: hidden while the combo is
    // closed and visible only while the dropdown is open.
    private readonly List<Button> _layoutPreviewConfigurationDeleteButtons = [];
    private Popup? _layoutPreviewConfigurationDeletePopup;
    private Popup? _layoutResetProfilePopup;
    private LayoutPreviewConfiguration? _pendingLayoutPreviewConfigurationDelete;
    private bool _layoutPropertySyncing;
    private bool _isApplyingEditorDocumentChange;
    private LayoutDocument? _lastEditorSyncedDocument;
    private bool _focusLastApplicationTriggerRow;
    // 编辑器重建会让 WPF TreeView 短暂丢失并重新生成选中项，可能把选中丢给第一个节点；
    // 在重建窗口内忽略树选中事件，并在稳定后恢复预期选中，避免“改设置后选中跳回常驻容器”。
    // Editor rebuilds transiently regenerate TreeView selection and can drop it on the first
    // node; ignore tree selection events inside the rebuild window and reassert the intended
    // selection once settled so a settings edit never lands on the static container.
    private bool _layoutTreeSelectionSyncing;
    // 预览区顶部常驻切换条：离开/靠近两个按钮，状态与悬停切换容器双向联动。
    // Resident top toggle bar of the preview: leave/near buttons two-way bound with
    // the hover-switch containers.
    private System.Windows.Controls.Button? _previewLeaveButton;
    private System.Windows.Controls.Button? _previewNearButton;
    private System.Windows.Controls.Button? _previewTriggeredButton;
    private System.Windows.Controls.Button? _previewAddLeadingContainerButton;
    private System.Windows.Controls.Button? _previewAddTrailingContainerButton;
    private Grid? _layoutPreviewComposition;
    private Canvas? _layoutPreviewCompositionHost;
    private LayoutEditorCanvas? _layoutPreviewCanvasHost;
    private ComponentLayoutSurface? _layoutInlinePreviewSurface;
    private readonly Dictionary<string, ComponentLayoutSurface> _layoutCollapsePreviewSurfaces =
        new(StringComparer.Ordinal);
    // 预览构图的宽高比（含顶部浮层区）；行高按“视口宽度 ÷ 比例”反推，使预览横向铺满。
    // Aspect of the preview composition (overlay zone included); the row height derives
    // from viewportWidth / aspect so the preview fills the stage horizontally.
    private double _previewCompositionAspect = 4;
    private bool _hasSkinPreview;
    private string? _skinPreviewInstanceId;
    private ComponentSkinAssignment? _skinPreviewAssignment;
    private LayoutProfileKey _skinPreviewProfileKey;
    private Point _layoutDragStart;
    // The editor canvas uses the same component surface as runtime, with
    // design mode enabled so it renders real widgets without executing them.
    private readonly List<ComponentLayoutSurface> _layoutPreviewSurfaces = [];
    private readonly List<ComponentLayoutSurface> _layoutPaletteSurfaces = [];
    private Popup? _layoutDragPreviewPopup;
    private Border? _layoutPreviewDropOverlay;
    private Adorner? _layoutPreviewDropAdorner;
    private FrameworkElement? _layoutPreviewDropAdornerTarget;
    private ContextMenu? _layoutPreviewDeleteMenu;
    // 细网格放置状态机：调色板点击容器工具后 armed，画布上单击创建 1 x 1、拖动创建矩形，释放提交。
    // Fine-grid placement state machine: arming a container tool lets the canvas commit a 1x1 click or a dragged rectangle.
    private readonly LayoutEditorInteractionState _layoutInteraction = new();
    private LayoutEditorPointerController _layoutPointerController = null!;
    private WidgetSettings? _layoutWidgetSettings;
    private LayoutPlacementTool? _layoutPlacementTool
    {
        get => _layoutInteraction.PlacementTool;
        set => _layoutInteraction.PlacementTool = value;
    }

    private bool _layoutDrawing
    {
        get => _layoutInteraction.IsDrawing;
        set => _layoutInteraction.IsDrawing = value;
    }

    private bool _layoutDragMoved
    {
        get => _layoutInteraction.DragMoved;
        set => _layoutInteraction.DragMoved = value;
    }

    private Point _layoutDrawStartDip
    {
        get => _layoutInteraction.DrawStart;
        set => _layoutInteraction.DrawStart = value;
    }

    private LayoutGridRect? _layoutDrawCandidate
    {
        get => _layoutInteraction.DrawCandidate;
        set => _layoutInteraction.DrawCandidate = value;
    }
    private readonly LayoutEditorOverlay _layoutOverlay = new();
    private Canvas? _layoutEditorCanvas;
    private FrameworkElement? _layoutEditorViewport;
    private readonly TransformGroup _layoutCanvasTransform = new();
    private readonly ScaleTransform _layoutPreviewCanvasScale = new();
    private bool _layoutPanning
    {
        get => _layoutInteraction.IsPanning;
        set => _layoutInteraction.IsPanning = value;
    }

    private Point _layoutPanStart
    {
        get => _layoutInteraction.PanStart;
        set => _layoutInteraction.PanStart = value;
    }

    private Point _layoutPanOrigin
    {
        get => _layoutInteraction.PanOrigin;
        set => _layoutInteraction.PanOrigin = value;
    }
    private readonly LayoutViewportState _layoutViewportState = new();
    private readonly LayoutEditorInputRouter _layoutInputRouter = new();
    private bool _layoutEditorResizeInProgress;
    private readonly Dictionary<(string InstanceId, LayoutDesignResizeHandle Handle), (int X, int Y)> _layoutResizeAppliedCells = [];
    private LayoutProfile? _layoutResizeOriginProfile;
    private LayoutProfile? _layoutResizePreviewProfile;
    private bool _layoutEditorMoveInProgress;
    private (int X, int Y)? _layoutMoveAppliedCells;
    private LayoutProfile? _layoutMoveOriginProfile;
    private LayoutProfile? _layoutMovePreviewProfile;

    private void InitializeLayoutEditor()
    {
        _layoutPointerController = new(_layoutInteraction);
        LayoutVisualEditorHost.AllowDrop = true;
        LayoutVisualEditorHost.DragEnter += LayoutPreviewDropHost_OnDragEnter;
        LayoutVisualEditorHost.DragOver += LayoutVisualEditorHost_OnDragOver;
        LayoutVisualEditorHost.DragLeave += LayoutPreviewDropHost_OnDragLeave;
        LayoutVisualEditorHost.Drop += LayoutVisualEditorHost_OnDrop;
        _layoutInputRouter.MouseLeftButtonDown += LayoutEditorCanvas_OnMouseLeftButtonDown;
        _layoutInputRouter.MouseMove += LayoutEditorCanvas_OnMouseMove;
        _layoutInputRouter.MouseLeftButtonUp += LayoutEditorCanvas_OnMouseLeftButtonUp;
        _layoutInputRouter.MouseLeave += LayoutEditorCanvas_OnMouseLeave;
        _layoutInputRouter.PreviewKeyDown += LayoutEditorCanvas_OnPreviewKeyDown;
        LayoutPaletteView.PreviewFactory = item => CreatePalettePreview(item.Token);
        var rawConfigurationState = LayoutPreviewConfigurationService.LoadState();
        var configurationState = LayoutPreviewConfigurationService.WithBuiltInDefault(rawConfigurationState);
        _layoutPreviewConfigurations = configurationState.Configurations;
        _selectedLayoutPreviewConfigurationName =
            LayoutPreviewConfigurationService.ResolveInitialActiveName(
                configurationState,
                _coordinator.Current.Layout);
        if (rawConfigurationState.ActiveConfigurationName is null &&
            _selectedLayoutPreviewConfigurationName is not null &&
            System.IO.File.Exists(LayoutPreviewConfigurationService.ConfigurationFilePath))
        {
            try
            {
                LayoutPreviewConfigurationService.Save(
                    LayoutPreviewConfigurationService.ExcludeBuiltInDefault(_layoutPreviewConfigurations),
                    _selectedLayoutPreviewConfigurationName);
            }
            catch (Exception exception)
            {
                DiagnosticsLogService.Write("migrate-active-layout-preview-configuration", exception);
            }
        }
        // 滚轮下拉的开合事件在代码里订阅：WPF XAML 编译器对这两个事件属性的解析
        // 在本项目会报 MC3072，代码订阅等价且稳定。
        // The drop open/close events are wired in code: the XAML compiler rejects the
        // attributes with MC3072 in this project, and code subscription is equivalent.
        LayoutPreviewConfigurationComboBox.DropDownOpened += LayoutPreviewConfigurationComboBox_OnDropDownOpened;
        LayoutPreviewConfigurationComboBox.DropDownClosed += LayoutPreviewConfigurationComboBox_OnDropDownClosed;
        // 行高反推挂在真实宿主视口上：视口宽度已知且与行高解耦，
        // 预览按“等比例放大到横向铺满”自适应。
        // The row-height derivation hooks the real host viewport: its width is known and
        // decoupled from the row height, so the preview scales proportionally to fill
        // the stage horizontally.
        LayoutVisualEditorHost.SizeChanged += LayoutEditorHost_OnSizeChanged;
        PopulateLayoutEditorOptions();
        _layoutEditorProfileKey = ResolveCurrentLayoutProfile();
        RefreshLayoutEditor();
        // WPF can rebuild the ComboBox template after the constructor has populated
        // its items and reset the selection box to the disabled placeholder. Reapply
        // the persisted selection once the window is loaded.
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(ReassertLayoutPreviewConfigurationSelection));
    }

    private void LayoutEditorHost_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdatePreviewRowHeight(e.NewSize.Width);
    }

    /// <summary>
    /// 预览行高 = 视口宽度 ÷ 构图宽高比 + 舞台上下装饰（约 14px）；等比例放大后预览横向铺满舞台。
    /// Preview row height = viewport width / composition aspect + stage chrome (~14px);
    /// the proportionally scaled preview then fills the stage horizontally.
    /// </summary>
    private void UpdatePreviewRowHeight(double stageWidth)
    {
        if (_previewCompositionAspect <= 0 || LayoutPreviewRow is null || stageWidth <= 0)
        {
            return;
        }

        var pageHeight = LayoutEditorPage is { ActualHeight: > 0 }
            ? LayoutEditorPage.ActualHeight
            : SettingsPageScrollViewer is { ActualHeight: > 0 }
                ? SettingsPageScrollViewer.ActualHeight - 20
                : 620;
        var maxPreviewHeight = pageHeight > 0
            ? Math.Clamp(pageHeight * 0.45, 220, 560)
            : 340;
        var effectiveWidth = Math.Max(160, stageWidth - 16);
        var desired = Math.Clamp(
            (effectiveWidth / _previewCompositionAspect) + PreviewOverlayZoneHeight + 16,
            136,
            maxPreviewHeight);
        if (Math.Abs(LayoutPreviewRow.Height.Value - desired) > 1)
        {
            LayoutPreviewRow.Height = new GridLength(desired);
        }
    }

    private void SyncLayoutEditor()
    {
        if (!_isInitialized)
        {
            return;
        }

        var currentKey = ResolveCurrentLayoutProfile();
        if (currentKey != _layoutEditorProfileKey)
        {
            ClearSkinPreview();
            _layoutEditorProfileKey = currentKey;
            _layoutEditorSelection = null;
            _layoutPreviewPointerNear = false;
            _layoutPreviewApplicationTriggered = false;
            _layoutEditorViewModel?.SelectProfile(currentKey);
        }

        PopulateLayoutEditorOptions();
        RefreshLayoutEditor();
    }

    private void PopulateLayoutEditorOptions()
    {
        _layoutEditorSyncing = true;
        try
        {
            PopulateLayoutPreviewConfigurationOptions();
            if (LayoutEditorContextText is not null)
            {
                var window = _coordinator.Current.Window;
                var host = Loc.Get(window.HostMode == WindowHostMode.Taskbar
                    ? "Settings.Layout.DockToTaskbar"
                    : "Settings.Layout.Floating");
                var orientation = Loc.Get(_layoutEditorProfileKey == LayoutProfileKey.Vertical
                    ? "Settings.Common.Vertical"
                    : "Settings.Common.Horizontal");
                LayoutEditorContextText.Text = Loc.Get(
                    "Settings.Layout.EditorCurrentContextFormat",
                    host,
                    orientation);
            }
        }
        finally
        {
            _layoutEditorSyncing = false;
        }
    }

    private void PopulateComponentPalette()
    {
        if (LayoutComponentCategories is null)
        {
            return;
        }

        foreach (var surface in _layoutPaletteSurfaces)
        {
            surface.Dispose();
        }
        _layoutPaletteSurfaces.Clear();
        var selectedCategory = LayoutComponentCategories.SelectedItem is TabItem { Tag: ComponentCategory category }
            ? category
            : ComponentCategory.Media;
        LayoutComponentCategories.Items.Clear();
        foreach (var group in EnumeratePaletteEntries().GroupBy(entry => entry.Category))
        {
            var panel = new WrapPanel();
            foreach (var entry in group)
            {
                var preview = CreatePalettePreview(entry.Token);
                var button = new Button
                {
                    Width = 90,
                    Height = 68,
                    Content = new StackPanel
                    {
                        IsHitTestVisible = false,
                        Children =
                        {
                            new Viewbox
                            {
                                Width = 72,
                                Height = 36,
                                Stretch = Stretch.Uniform,
                                Child = preview
                            },
                            new TextBlock
                            {
                                Text = entry.Label,
                                FontSize = 10,
                                TextAlignment = TextAlignment.Center,
                                TextTrimming = TextTrimming.CharacterEllipsis,
                                Margin = new Thickness(2, 2, 2, 0)
                            }
                        }
                    },
                    Tag = entry.Token,
                    Margin = new Thickness(0, 0, 5, 5),
                    Padding = new Thickness(3),
                    Cursor = Cursors.Hand,
                    Style = TryFindResource("SettingsActionButtonStyle") as Style,
                    ToolTip = entry.Description
                };
                button.PreviewMouseLeftButtonDown += LayoutDragSource_OnPreviewMouseLeftButtonDown;
                button.Click += LayoutPaletteButton_OnClick;
                panel.Children.Add(button);
            }

            LayoutComponentCategories.Items.Add(new TabItem
            {
                Header = Loc.Get(GetComponentCategoryResourceKey(group.Key)),
                Tag = group.Key,
                Content = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    Content = panel
                }
            });
        }

        LayoutComponentCategories.SelectedItem = LayoutComponentCategories.Items
            .OfType<TabItem>()
            .FirstOrDefault(item => item.Tag is ComponentCategory category && category == selectedCategory)
            ?? LayoutComponentCategories.Items.OfType<TabItem>().FirstOrDefault();
    }

    private FrameworkElement CreatePalettePreview(string paletteToken)
    {
        if (TryParseContainerToken(paletteToken, out var containerKind))
        {
            return CreateLayoutHelperSchematicPreview(containerKind);
        }

        var parts = paletteToken.Split('|', 2);
        var typeId = parts[0];
        var option = 0;
        var hasOption = parts.Length == 2 &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out option);
        // The placement token keeps the schema-5 command form for compatibility,
        // but the visual preview must use the dedicated runtime component types.
        // 放置 token 继续保留 schema-5 命令形式以兼容旧逻辑，视觉预览则必须使用专用组件类型。
        if (hasOption && typeId == ComponentTypeIds.PlaybackCommand)
        {
            typeId = option switch
            {
                (int)MediaCommandKind.SelectOutputDevice => ComponentTypeIds.OutputDevice,
                (int)MediaCommandKind.SelectInputDevice => ComponentTypeIds.InputDevice,
                (int)MediaCommandKind.AdjustVolume => ComponentTypeIds.Volume,
                _ => typeId
            };
        }

        var settings = CreateDefaultWidgetSettings(typeId);
        if (string.Equals(typeId, ComponentTypeIds.Separator, StringComparison.Ordinal))
        {
            settings = new SeparatorWidgetSettings(2, 22);
        }
        if (hasOption)
        {
            settings = typeId switch
            {
                ComponentTypeIds.PlaybackCommand when Enum.IsDefined(typeof(MediaCommandKind), option) =>
                    new CommandWidgetSettings(
                        (MediaCommandKind)option,
                        CommandWidgetSettings.DefaultButtonSizeDip),
                ComponentTypeIds.OutputDevice =>
                    new CommandWidgetSettings(
                        MediaCommandKind.SelectOutputDevice,
                        CommandWidgetSettings.DefaultButtonSizeDip),
                ComponentTypeIds.InputDevice =>
                    new CommandWidgetSettings(
                        MediaCommandKind.SelectInputDevice,
                        CommandWidgetSettings.DefaultButtonSizeDip),
                ComponentTypeIds.Volume =>
                    new CommandWidgetSettings(
                        MediaCommandKind.AdjustVolume,
                        CommandWidgetSettings.DefaultButtonSizeDip),
                ComponentTypeIds.MediaText when Enum.IsDefined(typeof(MediaTextKind), option) =>
                    new MediaTextWidgetSettings((MediaTextKind)option, false, 14, 1),
                ComponentTypeIds.Lyrics when Enum.IsDefined(typeof(LyricsDisplayMode), option) =>
                    new LyricsWidgetSettings(
                        (LyricsDisplayMode)option,
                        LyricsTransitionKind.Fade,
                        14,
                        0),
                ComponentTypeIds.WirelessBattery when Enum.IsDefined(typeof(WirelessDeviceCategory), option) =>
                    new WirelessBatteryWidgetSettings(
                        WirelessBatteryMatchMode.ByCategory,
                        (WirelessDeviceCategory)option,
                        null,
                        null,
                        WirelessBatteryDisplayMode.IconAndPercent,
                        MetricDisplaySettings.DefaultFontSizeDip,
                        MetricDisplaySettings.DefaultFontWeight),
                _ => settings
            };
        }

        // Use the same measurement service as placement. A shared 28x8 rectangle made
        // buttons, text and meters look unrelated to the main preview.
        // 使用放置时相同的测量服务；统一 28x8 矩形会让按钮、文本和频谱与主预览失真。
        var sourceProfile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        var sourceGrid = LayoutGridSettings.Normalize(sourceProfile.Grid);
        var widget = new LayoutWidgetElement(
            "palette-widget",
            true,
            LayoutGeometry.Auto,
            typeId,
            settings,
            null,
            null,
            null,
            null);
        var required = WidgetMeasurementService.MeasureRequiredCells(
            sourceProfile with { Grid = sourceGrid },
            widget,
            _componentSettingsMapper);
        var isSeparatorPreview = string.Equals(typeId, ComponentTypeIds.Separator, StringComparison.Ordinal);
        var previewWidth = isSeparatorPreview
            ? Math.Max(5, required.Width + 2)
            : Math.Max(8, required.Width + 4);
        if ((previewWidth - required.Width) % 2 != 0)
        {
            previewWidth++;
        }

        var previewHeight = isSeparatorPreview
            ? Math.Max(5, required.Height + 2)
            : Math.Max(6, required.Height + 2);
        if ((previewHeight - required.Height) % 2 != 0)
        {
            previewHeight++;
        }

        var widgetX = Math.Max(0, (previewWidth - required.Width) / 2);
        var widgetY = Math.Max(0, (previewHeight - required.Height) / 2);
        widget = widget with
        {
            GridBounds = new LayoutGridRect(
                widgetX,
                widgetY,
                required.Width,
                required.Height)
        };
        var previewGrid = sourceGrid with
        {
            Columns = Math.Max(sourceGrid.Columns, previewWidth),
            Rows = Math.Max(sourceGrid.Rows, previewHeight)
        };
        var container = new LayoutContainerElement(
            "palette-container",
            true,
            LayoutGeometry.Auto,
            LayoutContainerKind.Static,
            LayoutFlowOrientation.Automatic,
            LayoutContentAlignment.Center,
            LayoutContentAlignment.Center,
            LayoutTriggerMode.Always,
            0,
            LayoutAnimationSettings.Default,
            new LayoutSlot("palette-primary", [widget]),
            LayoutSlot.Empty("palette-secondary"),
            new LayoutGridRect(0, 0, previewWidth, previewHeight));
        var profile = new LayoutProfile(
            sourceProfile.Key,
            sourceProfile.LayoutMode,
            sourceProfile.Surface,
            previewGrid,
            [container],
            []);
        var surface = new ComponentLayoutSurface(_componentSettingsMapper, _componentViewFactory);
        // The palette is a visual catalog. Editor selection frames belong only to
        // the main canvas and otherwise look like broken nested cards here.
        surface.SetDesignMode(false);
        surface.SetDesignPlacementArmed(_layoutPlacementTool is not null);
        surface.SetUseMenuThemeForContent(true);
        surface.SetMediaSnapshot(CreateLayoutPreviewSnapshot(), advancePlaybackPosition: false);
        surface.SetSpectrum(DesignPreviewSpectrumValues);
        surface.SetWirelessBatterySnapshot(CreateLayoutPreviewBatterySnapshot());
        if (typeId == ComponentTypeIds.Metrics)
        {
            // 性能指标组件的预览数据：占位显示 GPU --。
            // Preview data for the metrics widget: show a GPU -- placeholder.
            surface.SetMetricsText("GPU --");
        }

        surface.Apply(profile, pointerNear: true);
        // 同容器卡：显式尺寸让 Viewbox 能测量渲染（Canvas 内容期望尺寸为 0）。
        // Same as container cards: explicit size lets the Viewbox measure and render
        // (the Canvas content reports a zero desired size).
        surface.Width = (profile.Containers[0].GridBounds?.Width ?? 1) * previewGrid.CellSizeDip;
        surface.Height = (profile.Containers[0].GridBounds?.Height ?? 1) * previewGrid.CellSizeDip;
        surface.IsHitTestVisible = false;
        _layoutPaletteSurfaces.Add(surface);
        return surface;
    }

    private FrameworkElement CreateLayoutHelperSchematicPreview(LayoutContainerKind kind)
    {
        var shell = new Border
        {
            Width = 120,
            Height = 56,
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true
        };
        shell.SetResourceReference(Border.BackgroundProperty, "MenuBackgroundBrush");
        shell.SetResourceReference(Border.BorderBrushProperty, "LayoutEditorAccentBrush");

        shell.Child = kind switch
        {
            LayoutContainerKind.Static => CreateStaticContainerSchematic(),
            LayoutContainerKind.HoverSwitch => CreateHoverContainerSchematic(),
            _ => CreateCollapseContainerSchematic()
        };
        return shell;
    }

    private FrameworkElement CreateStaticContainerSchematic() =>
        CreateSchematicLabel(Loc.Get("Settings.Layout.ContainerStatic"));

    private FrameworkElement CreateHoverContainerSchematic()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        var normal = CreateSchematicStateLabel(Loc.Get("Settings.Layout.EditorContainerStaticShort"));
        var hover = CreateSchematicStateLabel(Loc.Get("Settings.Layout.EditorContainerHoverShort"));
        Grid.SetRow(hover, 1);
        grid.Children.Add(normal);
        grid.Children.Add(hover);
        return grid;
    }

    private FrameworkElement CreateCollapseContainerSchematic()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var expanded = new Border
        {
            Margin = new Thickness(6, 0, 6, 0),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3)
        };
        expanded.SetResourceReference(Border.BorderBrushProperty, "MenuSeparatorBrush");
        expanded.SetResourceReference(Border.BackgroundProperty, "MenuHoverBrush");
        expanded.Child = CreateSchematicLabel(Loc.Get("Settings.Layout.EditorContainerEdgeShort"));
        grid.Children.Add(expanded);
        var trigger = CreateSchematicStateLabel("↓");
        Grid.SetRow(trigger, 1);
        grid.Children.Add(trigger);
        return grid;
    }

    private TextBlock CreateSchematicLabel(string text) => new()
    {
        Text = text,
        FontSize = 10,
        FontWeight = FontWeights.SemiBold,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private Border CreateSchematicStateLabel(string text)
    {
        var border = new Border
        {
            Margin = new Thickness(2),
            Padding = new Thickness(3, 1, 3, 1),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3)
        };
        border.SetResourceReference(Border.BorderBrushProperty, "MenuSeparatorBrush");
        border.SetResourceReference(Border.BackgroundProperty, "MenuHoverBrush");
        border.Child = CreateSchematicLabel(text);
        return border;
    }

    /// <summary>
    /// 容器预览：用已验证可渲染的 Static 容器承载代表性组件（标题文本；悬停容器额外
    /// 带播放按钮示意靠近态内容），等比缩放到卡片。容器类型差异由卡片标签与内容区分；
    /// HoverSwitch 的双层渲染在缩略尺寸下不可靠，故预览统一走 Static 渲染路径。
    /// Container preview: a Static container (the rendering path verified to work at
    /// thumbnail size) carries representative widgets — title text, plus a play button
    /// for the hover-switch card to suggest near-state content — scaled proportionally.
    /// Container types stay distinguishable via the card label and content.
    /// </summary>
    private ComponentLayoutSurface CreateContainerPalettePreview(LayoutContainerKind kind)
    {
        var hover = kind == LayoutContainerKind.HoverSwitch;
        var titleWidget = new LayoutWidgetElement(
            "palette-title",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.MediaText,
            new MediaTextWidgetSettings(MediaTextKind.Title, false, 14, 1),
            null,
            null,
            null,
            new LayoutGridRect(2, 1, 28, 8));
        var children = new List<LayoutElement> { titleWidget };
        if (hover)
        {
            children.Add(new LayoutWidgetElement(
                "palette-near",
                true,
                LayoutGeometry.Auto,
                ComponentTypeIds.PlaybackCommand,
                new CommandWidgetSettings(
                    MediaCommandKind.PlayPause,
                    CommandWidgetSettings.DefaultButtonSizeDip),
                null,
                null,
                null,
                new LayoutGridRect(24, 1, 6, 8)));
        }

        var container = new LayoutContainerElement(
            "palette-container",
            true,
            LayoutGeometry.Auto,
            LayoutContainerKind.Static,
            LayoutFlowOrientation.Automatic,
            LayoutContentAlignment.Center,
            LayoutContentAlignment.Center,
            LayoutTriggerMode.Always,
            0,
            new LayoutAnimationSettings(false, 0, 0, LayoutEasingKind.Linear),
            new LayoutSlot("content", children),
            LayoutSlot.Empty("unused"),
            new LayoutGridRect(0, 0, 32, 10));
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default with { GapDip = 2, WidthDip = null, HeightDip = null },
            LayoutGridSettings.Default,
            [container],
            []);
        var surface = new ComponentLayoutSurface(_componentSettingsMapper, _componentViewFactory);
        // Keep palette cards free of editor-only selection frames.
        surface.SetDesignMode(false);
        surface.SetUseMenuThemeForContent(true);
        surface.SetMediaSnapshot(CreateLayoutPreviewSnapshot(), advancePlaybackPosition: false);
        surface.Apply(profile, pointerNear: true);
        // Apply 后 surface 尺寸为 NaN，而其内容 root 是 Canvas（期望尺寸恒 0），
        // Viewbox 测得 0 就不渲染——必须按网格联合边界给出显式尺寸。
        // After Apply the surface size is NaN while its content root is a Canvas
        // (desired size always 0); the Viewbox measures zero and renders nothing, so an
        // explicit grid-union size is required.
        surface.Width = (profile.Containers[0].GridBounds?.Width ?? 1) * LayoutGridSettings.Default.CellSizeDip;
        surface.Height = (profile.Containers[0].GridBounds?.Height ?? 1) * LayoutGridSettings.Default.CellSizeDip;
        surface.IsHitTestVisible = false;
        _layoutPaletteSurfaces.Add(surface);
        return surface;
    }

    private ComponentLayoutSurface CreateCollapsePalettePreview()
    {
        // 锚点容器内放标题组件、展开槽放媒体文本，让自动折叠卡片展示“收起锚点+展开内容”的形态。
        // The anchor carries a title widget and the expanded slot a media text, so the
        // auto-collapse card shows its collapsed anchor plus expanded content shape.
        var anchorTitle = new LayoutWidgetElement(
            "palette-anchor-title",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.MediaText,
            new MediaTextWidgetSettings(MediaTextKind.Title, false, 14, 1),
            null,
            null,
            null,
            new LayoutGridRect(0, 0, 12, 4));
        var anchor = new LayoutContainerElement(
            "palette-anchor",
            true,
            LayoutGeometry.Auto,
            LayoutContainerKind.Static,
            LayoutFlowOrientation.Automatic,
            LayoutContentAlignment.Center,
            LayoutContentAlignment.Center,
            LayoutTriggerMode.Always,
            0,
            new LayoutAnimationSettings(false, 0, 0, LayoutEasingKind.Linear),
            new LayoutSlot("content", [anchorTitle]),
            LayoutSlot.Empty("unused"),
            new LayoutGridRect(2, 4, 14, 4));
        var expandedText = new LayoutWidgetElement(
            "palette-expanded-title",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.MediaText,
            new MediaTextWidgetSettings(MediaTextKind.TitleAndArtist, false, 14, 1),
            null,
            null,
            null,
            new LayoutGridRect(0, 0, 14, 6));
        var collapse = new LayoutCollapseContainer(
            "palette-collapse",
            true,
            new LayoutGridRect(2, 1, 14, 3),
            new LayoutAttachment(anchor.InstanceId, LayoutEdge.Top),
            6,
            72,
            LayoutAnimationSettings.Default,
            new LayoutSlot("expanded", [expandedText]));
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default with { GapDip = 2, WidthDip = null, HeightDip = null },
            LayoutGridSettings.Default,
            [anchor],
            [collapse]);
        var surface = new ComponentLayoutSurface(_componentSettingsMapper, _componentViewFactory);
        // Keep palette cards free of editor-only selection frames.
        surface.SetDesignMode(false);
        surface.SetUseMenuThemeForContent(true);
        surface.SetMediaSnapshot(CreateLayoutPreviewSnapshot(), advancePlaybackPosition: false);
        surface.ApplyEdge(profile, collapse);
        surface.IsHitTestVisible = false;
        _layoutPaletteSurfaces.Add(surface);
        return surface;
    }

    private IEnumerable<PaletteEntry> EnumeratePaletteEntries()
    {
        // 容器作为组件放入分类选择，提供预览图片。
        // Containers join the component palette with a live preview.
        yield return new PaletteEntry(
            "container:static",
            Loc.Get("Settings.Layout.EditorContainerStaticShort"),
            Loc.Get("Settings.Layout.EditorAddStaticContainer"),
            ComponentCategory.Layout);
        yield return new PaletteEntry(
            "container:hover",
            Loc.Get("Settings.Layout.EditorContainerHoverShort"),
            Loc.Get("Settings.Layout.EditorAddHoverContainer"),
            ComponentCategory.Layout);
        yield return new PaletteEntry(
            "container:edge",
            Loc.Get("Settings.Layout.EditorContainerEdgeShort"),
            Loc.Get("Settings.Layout.EditorAddEdgeContainer"),
            ComponentCategory.Layout);

        foreach (var definition in _componentRegistry.Items.Where(item =>
                     item.Kind == ComponentKind.Functional &&
                     item.Metadata.TypeId != ComponentTypeIds.Metrics))
        {
            var metadata = definition.Metadata;
            if (!IsComponentAvailable(metadata.TypeId))
            {
                continue;
            }
            if (metadata.TypeId == ComponentTypeIds.PlaybackCommand)
            {
                foreach (var command in Enum.GetValues<MediaCommandKind>())
                {
                    yield return new PaletteEntry(
                        $"{metadata.TypeId}|{(int)command}",
                        Loc.Get(GetCommandOptionKey(command)),
                        Loc.Get(metadata.DescriptionResourceKey),
                        command is MediaCommandKind.AdjustVolume or MediaCommandKind.SelectOutputDevice or MediaCommandKind.SelectInputDevice
                            ? ComponentCategory.Audio
                            : ToLegacyComponentCategory(metadata.Category));
                }

                continue;
            }

            if (metadata.TypeId == ComponentTypeIds.MediaText)
            {
                foreach (var kind in new[]
                {
                    MediaTextKind.Title,
                    MediaTextKind.Artist,
                    MediaTextKind.TitleAndArtist
                })
                {
                    yield return new PaletteEntry(
                        $"{metadata.TypeId}|{(int)kind}",
                        GetMediaTextOptionLabel(kind),
                        Loc.Get(metadata.DescriptionResourceKey),
                        ToLegacyComponentCategory(metadata.Category));
                }

                continue;
            }

            if (metadata.TypeId == ComponentTypeIds.Lyrics)
            {
                foreach (var mode in Enum.GetValues<LyricsDisplayMode>())
                {
                    yield return new PaletteEntry(
                        $"{metadata.TypeId}|{(int)mode}",
                        GetLyricsDisplayOptionLabel(mode),
                        Loc.Get(metadata.DescriptionResourceKey),
                        ToLegacyComponentCategory(metadata.Category));
                }

                continue;
            }

            if (metadata.TypeId == ComponentTypeIds.WirelessBattery)
            {
                foreach (var category in Enum.GetValues<WirelessDeviceCategory>())
                {
                    yield return new PaletteEntry(
                        $"{metadata.TypeId}|{(int)category}",
                        Loc.Get(GetWirelessDeviceCategoryKey(category)),
                        Loc.Get(metadata.DescriptionResourceKey),
                        ToLegacyComponentCategory(metadata.Category));
                }

                continue;
            }

            yield return new PaletteEntry(
                metadata.TypeId,
                Loc.Get(metadata.NameResourceKey),
                Loc.Get(metadata.DescriptionResourceKey),
                ToLegacyComponentCategory(metadata.Category));
        }
    }

    private void RefreshLayoutEditor()
    {
        if (_layoutEditorSyncing || !_isInitialized || LayoutVisualEditorHost is null)
        {
            return;
        }

        _layoutTreeSelectionSyncing = true;
        var preserveViewport = _layoutEditorCanvas is not null;
        var preservedTranslate = _layoutViewportState.Translate;
        var preservedScale = _layoutViewportState.Scale;
        var document = _coordinator.Current.Layout;
        if (_layoutEditorViewModel is null ||
            (!_isApplyingEditorDocumentChange &&
             !ReferenceEquals(document, _lastEditorSyncedDocument) &&
             _layoutEditorViewModel.Session.Document != document))
        {
            var preservedCategoryIndex = _layoutEditorViewModel?.SelectedCategoryIndex ?? 0;
            var preservedArmedToken = _layoutEditorViewModel?.ArmedPaletteToken;
            _layoutEditorViewModel?.Dispose();
            _layoutEditorViewModel = CreateLayoutEditorViewModel(document);
            _layoutEditorViewModel.SelectedCategoryIndex = preservedCategoryIndex;
            _layoutEditorViewModel.ArmedPaletteToken = preservedArmedToken;
        }
        else if (_layoutEditorViewModel.ProfileKey != _layoutEditorProfileKey)
        {
            _layoutEditorViewModel.SelectProfile(_layoutEditorProfileKey);
        }
        _lastEditorSyncedDocument = document;
        _layoutEditorSession = _layoutEditorViewModel.Session;
        LayoutEditorPage.DataContext = _layoutEditorViewModel;
        var profile = ApplySkinPreview(
            document.Get(_layoutEditorProfileKey));
        var selectedId = _layoutEditorSelection?.InstanceId;
        _layoutEditorSelection = string.IsNullOrWhiteSpace(selectedId)
            ? null
            : ResolveSelection(profile, selectedId);
        DisposeLayoutPreviewSurfaces();
        // 画布重建后旧的幽灵/画布引用随之失效。
        _layoutOverlay.Reset();
        _layoutEditorCanvas = null;
        _layoutViewportState.ResetCentered();
        _layoutEditorHostControl ??= new LayoutEditorControl();
        _layoutEditorHostControl.RunWithPreviewContentPreserved(() =>
        {
            _layoutEditorViewModel.SelectNode(_layoutEditorSelection?.InstanceId);
            _layoutEditorHostControl.DataContext = _layoutEditorViewModel;
            _layoutEditorHostControl.Session = _layoutEditorSession;
        });
        _layoutEditorHostControl.PreviewFactory = previewProfile =>
            BuildVisualEditor(ApplySkinPreview(previewProfile));
        LayoutVisualEditorHost.Child = _layoutEditorHostControl;
        if (preserveViewport)
        {
            UpdateLayoutCanvasTranslate(preservedTranslate, preservedScale);
            _layoutViewportState.MarkCentered();
        }
        foreach (var surface in _layoutPreviewSurfaces)
        {
            surface.SetDesignSelection(_layoutEditorSelection?.InstanceId);
        }
        RefreshSlotOptions();
        RefreshSelectionText();
        RefreshLayoutProperties();
        PopulateLayoutPreviewConfigurationOptions();
        UpdateLayoutEditorButtons();
        LayoutEditorMessageText.Text = string.Empty;
        // TreeViewItem 容器要等下一次布局才会生成，期间的焦点/选中事件都不可信；
        // 等布局稳定后解除抑制，并确认选中仍然是本次操作预期的元素。
        // TreeViewItem containers generate on the next layout pass, so focus/selection
        // events until then are unreliable; lift the suppression after layout settles
        // and confirm the selection still matches the element the user acted on.
        var expectedSelectionId = _layoutEditorSelection?.InstanceId;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                _layoutTreeSelectionSyncing = false;
                ReassertLayoutSelection(expectedSelectionId);
            }));
    }

    private void ReassertLayoutSelection(string? expectedInstanceId)
    {
        if (_layoutEditorViewModel is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(expectedInstanceId))
        {
            // 预期为空时清除树重建期间可能漏进来的瞬态选中，保持“未选择”状态确定。
            // When nothing should be selected, clear any transient selection that leaked
            // through tree regeneration so the empty state stays deterministic.
            if (_layoutEditorViewModel.SelectedInstanceId is not null)
            {
                _layoutEditorSelection = null;
                SelectLayoutViewModelNode(null);
                RefreshSelectionText();
                RefreshLayoutProperties();
                UpdateLayoutEditorButtons();
            }

            return;
        }

        if (string.Equals(_layoutEditorViewModel.SelectedInstanceId, expectedInstanceId, StringComparison.Ordinal) &&
            _layoutEditorSelection is not null)
        {
            return;
        }

        var profile = ApplySkinPreview(_coordinator.Current.Layout.Get(_layoutEditorProfileKey));
        if (ResolveSelection(profile, expectedInstanceId) is not { } selection)
        {
            return;
        }

        _layoutEditorSelection = selection;
        SelectLayoutViewModelNode(selection.InstanceId);
        foreach (var surface in _layoutPreviewSurfaces)
        {
            surface.SetDesignSelection(selection.InstanceId);
        }

        RefreshSelectionText();
        RefreshLayoutProperties();
        UpdateLayoutEditorButtons();
    }

    private void SelectLayoutViewModelNode(string? instanceId)
    {
        if (_layoutEditorViewModel is not { } viewModel)
        {
            return;
        }

        if (_layoutEditorHostControl is { } editorHost)
        {
            editorHost.RunWithPreviewContentPreserved(() => viewModel.SelectNode(instanceId));
        }
        else
        {
            viewModel.SelectNode(instanceId);
        }
    }

    private void PopulateLayoutObjectTree(LayoutProfile profile)
    {
        if (LayoutObjectTree is null)
        {
            return;
        }

        _layoutEditorSyncing = true;
        try
        {
            LayoutObjectTree.Items.Clear();
            foreach (var container in profile.Containers)
            {
                LayoutObjectTree.Items.Add(BuildInlineTreeItem(container, null, LayoutSlotKind.Primary));
            }

            foreach (var collapse in profile.CollapseContainers)
            {
                LayoutObjectTree.Items.Add(BuildCollapseTreeItem(collapse));
            }

            if (!string.IsNullOrWhiteSpace(_layoutEditorSelection?.InstanceId) &&
                FindTreeItem(LayoutObjectTree.Items, _layoutEditorSelection.InstanceId) is { } selected)
            {
                selected.IsSelected = true;
                selected.BringIntoView();
            }
        }
        finally
        {
            _layoutEditorSyncing = false;
        }
    }

    private TreeViewItem BuildInlineTreeItem(
        LayoutContainerElement container,
        string? parentId,
        LayoutSlotKind parentSlot)
    {
        var selection = new LayoutEditorSelection(
            container.InstanceId,
            LayoutEditorNodeKind.InlineContainer,
            parentId,
            parentSlot,
            container);
        var label = Loc.Get(container.ContainerKind == LayoutContainerKind.HoverSwitch
            ? "Settings.Layout.ContainerHoverSwitch"
            : "Settings.Layout.ContainerStatic");
        var item = CreateLayoutTreeItem("\uE8B7", label, container.InstanceId, selection, container.Enabled);
        item.Items.Add(BuildSlotTreeItem(
            container.PrimarySlot,
            container.InstanceId,
            LayoutSlotKind.Primary,
            container.ContainerKind == LayoutContainerKind.HoverSwitch
                ? "Settings.Layout.EditorLeaveContent"
                : "Settings.Layout.EditorContent"));
        if (container.ContainerKind == LayoutContainerKind.HoverSwitch)
        {
            item.Items.Add(BuildSlotTreeItem(
                container.SecondarySlot,
                container.InstanceId,
                LayoutSlotKind.Secondary,
                "Settings.Layout.EditorNearContent"));
            item.Items.Add(BuildSlotTreeItem(
                container.TriggeredSlot ?? LayoutSlot.Empty("triggered"),
                container.InstanceId,
                LayoutSlotKind.Triggered,
                "Settings.Layout.EditorTriggeredContent"));
        }
        return item;
    }

    private TreeViewItem BuildCollapseTreeItem(LayoutCollapseContainer collapse)
    {
        var selection = new LayoutEditorSelection(
            collapse.InstanceId,
            LayoutEditorNodeKind.EdgeContainer,
            null,
            LayoutSlotKind.Expanded,
            collapse);
        var item = CreateLayoutTreeItem(
            "\uE7F1",
            $"{Loc.Get("Settings.Layout.ContainerAutoCollapse")} · {GetEdgeName(collapse.Attachment.AttachmentSide)}",
            collapse.InstanceId,
            selection,
            collapse.Enabled);
        item.Items.Add(BuildSlotTreeItem(
            collapse.ExpandedSlot,
            collapse.InstanceId,
            LayoutSlotKind.Expanded,
            "Settings.Layout.EditorExpandedContent"));
        return item;
    }

    private TreeViewItem BuildSlotTreeItem(
        LayoutSlot slot,
        string parentId,
        LayoutSlotKind slotKind,
        string resourceKey)
    {
        var isIndependent = LayoutSlotGeometry.IsIndependent(slotKind);
        var instanceId = isIndependent
            ? LayoutSlotGeometry.GetSelectionId(parentId, slotKind)
            : slot.SlotId;
        var slotSelection = isIndependent
            ? new LayoutEditorSelection(
                instanceId,
                LayoutEditorNodeKind.Slot,
                parentId,
                slotKind,
                slot)
            : null;
        var item = new TreeViewItem
        {
            Header = CreateTreeHeader("\uE8A0", Loc.Get(resourceKey), slot.SlotId, enabled: true, isSlot: true),
            IsExpanded = true,
            Tag = slotSelection,
            ToolTip = instanceId,
            ContextMenu = slotSelection is null ? null : BuildLayoutContextMenu(slotSelection, Loc.Get(resourceKey))
        };
        foreach (var child in slot.Children)
        {
            if (child is LayoutWidgetElement widget)
            {
                var selection = new LayoutEditorSelection(
                    widget.InstanceId,
                    LayoutEditorNodeKind.Widget,
                    parentId,
                    slotKind,
                    widget);
                item.Items.Add(CreateLayoutTreeItem(
                    "\uE7C3",
                    GetWidgetTitle(widget),
                    widget.InstanceId,
                    selection,
                    widget.Enabled));
            }
            else if (child is LayoutContainerElement nested)
            {
                item.Items.Add(BuildInlineTreeItem(nested, parentId, slotKind));
            }
        }

        if (item.Items.Count == 0)
        {
            item.Items.Add(new TreeViewItem
            {
                Header = CreateTreeHeader(
                    "\uE73A",
                    Loc.Get("Settings.Layout.EditorEmptySlot"),
                    slot.SlotId,
                    enabled: false,
                    isSlot: true),
                IsHitTestVisible = false
            });
        }
        return item;
    }

    private TreeViewItem CreateLayoutTreeItem(
        string icon,
        string label,
        string instanceId,
        LayoutEditorSelection selection,
        bool enabled)
    {
        return new TreeViewItem
        {
            Header = CreateTreeHeader(icon, label, instanceId, enabled, isSlot: false),
            Tag = selection,
            IsExpanded = true,
            ToolTip = instanceId,
            ContextMenu = BuildLayoutContextMenu(selection, label)
        };
    }

    /// <summary>
    /// 右键小菜单：显示组件/容器名称，并提供删除动作；组件树与画布预览共用。
    /// Right-click mini menu showing the element name plus a delete action; shared by the tree and the live preview.
    /// </summary>
    private ContextMenu BuildLayoutContextMenu(LayoutEditorSelection selection, string label)
    {
        var menu = new ContextMenu();
        var title = new MenuItem
        {
            Header = label,
            IsEnabled = false,
            FontWeight = FontWeights.SemiBold
        };
        menu.Items.Add(title);
        var delete = new MenuItem
        {
            Header = Loc.Get("Settings.Layout.EditorRemove")
        };
        delete.Click += (_, _) => DeleteLayoutSelection(selection);
        menu.Items.Add(delete);
        return menu;
    }

    private void DeleteLayoutSelection(LayoutEditorSelection selection)
    {
        TryApplyProfile(profile =>
        {
            var updatedProfile = selection.Model is LayoutContainerElement { ContainerKind: LayoutContainerKind.HoverSwitch } &&
                selection.SlotKind == LayoutSlotKind.Primary
                ? LayoutPropertyEditService.TryClearPrimaryContent(profile, selection.InstanceId, out var updated)
                    ? updated : null
                : LayoutGridConstraintService.TryRemove(profile, selection.InstanceId).Updated;
            if (updatedProfile is not null &&
                _layoutEditorSelection?.InstanceId == selection.InstanceId)
            {
                _layoutEditorSelection = null;
            }

            return updatedProfile;
        });
    }

    private FrameworkElement CreateTreeHeader(
        string icon,
        string label,
        string toolTip,
        bool enabled,
        bool isSlot)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Opacity = enabled ? 1 : 0.5,
            ToolTip = toolTip
        };
        var iconText = new TextBlock
        {
            Width = 20,
            Text = icon,
            FontFamily = TryFindResource("AppIconFontFamily") as FontFamily,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetDynamicResource(
            iconText,
            TextBlock.ForegroundProperty,
            isSlot ? "MenuSecondaryTextBrush" : "MenuPrimaryTextBrush");
        panel.Children.Add(iconText);
        var labelText = new TextBlock
        {
            Text = label,
            FontSize = isSlot ? 11 : 12,
            FontWeight = isSlot ? FontWeights.Normal : FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetDynamicResource(
            labelText,
            TextBlock.ForegroundProperty,
            isSlot ? "MenuSecondaryTextBrush" : "MenuPrimaryTextBrush");
        panel.Children.Add(labelText);
        return panel;
    }

    private static TreeViewItem? FindTreeItem(ItemCollection items, string instanceId)
    {
        foreach (var item in items.OfType<TreeViewItem>())
        {
            if (item.Tag is LayoutEditorSelection selection && selection.InstanceId == instanceId)
            {
                return item;
            }
            if (FindTreeItem(item.Items, instanceId) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }

    private void LayoutObjectTree_OnSelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        if (_layoutTreeSelectionSyncing ||
            _layoutEditorSyncing ||
            e.NewValue is not TreeViewItem { Tag: LayoutEditorSelection selection })
        {
            return;
        }

        SelectLayoutNode(selection);
    }

    private void LayoutTreeView_OnItemSelected(
        object? sender,
        LayoutTreeItemViewModel item)
    {
        if (_layoutTreeSelectionSyncing)
        {
            return;
        }

        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        if (ResolveSelection(profile, item.InstanceId) is not { } selection)
        {
            return;
        }
        if (selection.Model is LayoutContainerElement { ContainerKind: LayoutContainerKind.HoverSwitch } owner)
        {
            selection = CreatePreviewSlotSelection(owner, LayoutSlotKind.Primary);
        }

        if (_hasSkinPreview &&
            !string.Equals(_skinPreviewInstanceId, selection.InstanceId, StringComparison.Ordinal))
        {
            ClearSkinPreview();
        }

        _layoutEditorSelection = selection;
        if (selection.Model is LayoutContainerElement { ContainerKind: LayoutContainerKind.HoverSwitch } ||
            selection.ParentContainerId is { } parentId &&
            LayoutElementQueryService.FindContainer(profile, parentId) is { ContainerKind: LayoutContainerKind.HoverSwitch })
        {
            _layoutTreeSelectionSyncing = true;
            try
            {
                UpdateHoverSwitchSurfaces(
                    pointerNear: selection.SlotKind == LayoutSlotKind.Secondary,
                    applicationTriggered: selection.SlotKind == LayoutSlotKind.Triggered);
                // Restore the exact entry without handling programmatic selection as a new click.
                _layoutEditorSelection = selection;
                SelectLayoutViewModelNode(selection.InstanceId);
            }
            finally
            {
                _layoutTreeSelectionSyncing = false;
            }
        }
        else
        {
            SelectLayoutViewModelNode(selection.InstanceId);
        }
        foreach (var surface in _layoutPreviewSurfaces.ToArray())
        {
            surface.SetDesignSelection(selection.InstanceId);
        }
        RefreshSelectionText();
        RefreshLayoutProperties();
        UpdateLayoutEditorButtons();
    }

    private void LayoutTreeView_OnItemRemoveRequested(
        object? sender,
        LayoutTreeRemoveRequestedEventArgs e)
    {
        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        if (ResolveSelection(profile, e.Item.InstanceId) is not { } selection)
        {
            return;
        }

        if (selection.Model is LayoutContainerElement { ContainerKind: LayoutContainerKind.HoverSwitch } owner &&
            selection.Kind != LayoutEditorNodeKind.Slot)
        {
            selection = CreatePreviewSlotSelection(owner, LayoutSlotKind.Primary);
        }

        var label = ResolveLayoutSelectionLabel(selection.Model);
        var menu = BuildLayoutContextMenu(selection, label);
        menu.PlacementTarget = e.Source;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        _layoutPreviewDeleteMenu = menu;
    }

    private void LayoutPaletteView_OnItemInvoked(
        object? sender,
        ComponentPaletteItemViewModel item)
    {
        var paletteToken = item.Token;
        if (!string.IsNullOrWhiteSpace(_layoutEditorViewModel?.ArmedPaletteToken) &&
            string.Equals(_layoutEditorViewModel.ArmedPaletteToken, paletteToken, StringComparison.Ordinal))
        {
            ClearLayoutPlacementTool();
            LayoutEditorMessageText.Text = string.Empty;
            return;
        }

        if (TryParseContainerToken(paletteToken, out var kind))
        {
            if (kind == LayoutContainerKind.AutoCollapse)
            {
                AddCollapseContainerFromPalette();
                return;
            }

            ArmContainerPlacementTool(kind);
            return;
        }

        ArmWidgetPlacementTool(paletteToken);
    }

    private void LayoutPaletteView_OnItemDragRequested(
        object? sender,
        ComponentPaletteDragEventArgs e)
    {
        var paletteToken = e.Item.Token;
        if (TryParseContainerToken(paletteToken, out var kind))
        {
            BeginVisualDrag(
                e.Source,
                new DataObject(
                    NewContainerDragFormat,
                    kind == LayoutContainerKind.HoverSwitch ? "hover" : "static"),
                DragDropEffects.Copy);
            return;
        }

        BeginVisualDrag(
            e.Source,
            new DataObject(NewWidgetDragFormat, paletteToken),
            DragDropEffects.Copy);
    }

    private FrameworkElement BuildVisualEditor(LayoutProfile profile)
    {
        // LayoutEditorControl re-renders this factory after every committed edit.
        // Dispose the previous surface first so its hidden resize layers and event
        // handlers cannot survive the rebuild and compete with the new preview.
        // 布局提交后 LayoutEditorControl 会重新调用此工厂；先释放旧表面，避免旧的
        // 缩放层和事件处理器残留，与新的预览抢占命中区域。
        DisposeLayoutPreviewSurfaces();

        // 预览使用与主窗口相同的组件树，再用 Viewbox 适配可用区域；容器按全局 GridBounds 绝对定位。
        // Reuse the runtime component tree and fit it with a Viewbox; containers are placed by global GridBounds.
        var (preview, scale) = PrepareLayoutEditorPreview(profile, ResolvePreviewApplicationTriggered());
        var composition = new Grid
        {
            ClipToBounds = true
        };
        _layoutPreviewComposition = composition;
        composition.Background = Brushes.Transparent;

        // GetPosition(GridSurface) inverts the canvas and Viewbox transforms.
        // Keep all children and placement hints in the same unscaled grid DIPs.
        var canvasHost = new LayoutEditorCanvas { RenderTransform = _layoutPreviewCanvasScale };
        _layoutPreviewCanvasHost = canvasHost;
        var canvas = canvasHost.GridSurface;
        _layoutInputRouter.Attach(canvasHost);
        canvas.RenderTransform = _layoutCanvasTransform;
        _layoutEditorCanvas = canvas;

        var compositionHost = new Canvas { ClipToBounds = true };
        _layoutPreviewCompositionHost = compositionHost;
        compositionHost.Children.Add(canvasHost);

        // 视口固定显示：无滚轮缩放与左键平移。行高由宿主视口（LayoutVisualEditorHost）
        // 的 SizeChanged 反推——挂在缩放后的画布上会形成“行高⇄缩放”循环，停在局部解。
        // The viewport is fixed (no zoom/pan). Row height derives from the host viewport's
        // SizeChanged; hooking the scaled canvas instead creates a height/zoom loop that
        // stalls at a local solution.
        var viewport = canvasHost;
        _layoutEditorViewport = viewport;

        // 顶部常驻切换条：居中放置在浮层预留区，离开/靠近状态与悬停切换容器双向联动。
        // Resident top toggle bar, centered in the reserved overlay zone; the leave/near
        // state stays two-way bound with the hover-switch containers.
        var toggleBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 4)
        };
        _previewLeaveButton = CreatePreviewToggleButton(Loc.Get("Settings.Layout.EditorLeaveContent"));
        _previewNearButton = CreatePreviewToggleButton(Loc.Get("Settings.Layout.EditorNearContent"));
        _previewTriggeredButton = CreatePreviewToggleButton(Loc.Get("Settings.Layout.EditorTriggeredContent"));
        _previewLeaveButton.Click += (_, _) => UpdateHoverSwitchSurfaces(pointerNear: false, applicationTriggered: false);
        _previewNearButton.Click += (_, _) => UpdateHoverSwitchSurfaces(pointerNear: true, applicationTriggered: false);
        _previewTriggeredButton.Click += (_, _) => UpdateHoverSwitchSurfaces(pointerNear: false, applicationTriggered: true);
        toggleBar.Children.Add(_previewLeaveButton);
        toggleBar.Children.Add(_previewNearButton);
        toggleBar.Children.Add(_previewTriggeredButton);
        RefreshPreviewToggleButtons();

        _layoutInlinePreviewSurface = CreatePreviewSurface(preview);
        canvas.Children.Add(_layoutInlinePreviewSurface);

        foreach (var collapse in preview.CollapseContainers.Where(item => item.Enabled))
        {
            if (!LayoutGridConstraintService.ResolveAttachment(collapse, preview).Valid)
            {
                continue;
            }

            var surface = CreatePreviewSurface(preview, collapse);
            _layoutCollapsePreviewSurfaces[collapse.InstanceId] = surface;
            canvas.Children.Add(surface);
        }

        ApplyLayoutPreviewGeometry(preview, scale);

        // 释放高亮只属于设计模式，避免拖动时用户失去当前槽位的空间反馈；运行时窗口不会创建此层。
        // The drop highlight exists only in design mode so users keep spatial feedback while dragging; runtime never creates it.
        var dropOverlayText = new TextBlock
        {
            Text = Loc.Get("Settings.Layout.EditorDropHere"),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetDynamicResource(dropOverlayText, TextBlock.ForegroundProperty, "MenuPrimaryTextBrush");
        var dropOverlay = new Border
        {
            Visibility = Visibility.Collapsed,
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(5),
            IsHitTestVisible = false,
            Child = dropOverlayText
        };
        SetDynamicResource(dropOverlay, Border.BackgroundProperty, "LayoutEditorDropBrush");
        SetDynamicResource(dropOverlay, Border.BorderBrushProperty, "LayoutEditorAccentBrush");
        _layoutPreviewDropOverlay = dropOverlay;
        var centerContent = new Grid();
        // 构图第二行：偏移画布 + 拖放高亮同层；第一行（32px）仅保留给悬停切换浮层。
        // Composition row 1: the offset canvas plus the drop highlight; row 0 (32px) is
        // reserved for the hover toggle overlay.
        centerContent.Children.Add(compositionHost);
        centerContent.Children.Add(dropOverlay);
        var center = new Border
        {
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Background = Brushes.Transparent,
            ClipToBounds = true,
            Child = centerContent,
            ToolTip = Loc.Get("Settings.Layout.EditorDropHere")
        };
        composition.Children.Add(center);

        var previewRoot = new Grid();
        previewRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(PreviewOverlayZoneHeight) });
        previewRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(toggleBar, 0);
        previewRoot.Children.Add(toggleBar);
        _previewAddLeadingContainerButton = CreatePreviewEdgeAddContainerButton(
            Loc.Get("Settings.Layout.EditorAddLeadingContainer"),
            new Thickness(0, 0, 3, 0));
        _previewAddTrailingContainerButton = CreatePreviewEdgeAddContainerButton(
            Loc.Get("Settings.Layout.EditorAddTrailingContainer"),
            new Thickness(3, 0, 0, 0));
        _previewAddLeadingContainerButton.Click += (_, _) => AddEdgeStaticContainer(leading: true);
        _previewAddTrailingContainerButton.Click += (_, _) => AddEdgeStaticContainer(leading: false);

        var previewStageGrid = new Grid();
        previewStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        previewStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        previewStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_previewAddLeadingContainerButton, 0);
        Grid.SetColumn(composition, 1);
        Grid.SetColumn(_previewAddTrailingContainerButton, 2);
        previewStageGrid.Children.Add(_previewAddLeadingContainerButton);
        previewStageGrid.Children.Add(composition);
        previewStageGrid.Children.Add(_previewAddTrailingContainerButton);
        ApplyLayoutPreviewGeometry(preview, scale);

        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.Both,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = previewStageGrid
        };
        Grid.SetRow(viewbox, 1);
        previewRoot.Children.Add(viewbox);

        var previewHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(0),
            Child = previewRoot
        };
        SetDynamicResource(previewHost, Border.BackgroundProperty, "MenuBackgroundBrush");
        RefreshPreviewToggleButtons();
        // 构建完成后立即按当前视口宽度反推行高，不依赖 SizeChanged 首次触发。
        // Derive the row height right after building so it does not depend on the first
        // SizeChanged firing.
        if (LayoutVisualEditorHost is not null && LayoutVisualEditorHost.ActualWidth > 0)
        {
            UpdatePreviewRowHeight(LayoutVisualEditorHost.ActualWidth);
        }

        return previewHost;
    }

    private ComponentLayoutSurface CreatePreviewSurface(LayoutProfile profile, LayoutCollapseContainer? collapse = null)
    {
        var surface = new ComponentLayoutSurface(_componentSettingsMapper, _componentViewFactory);
        surface.SetDesignMode(true);
        surface.SetDesignPlacementArmed(_layoutPlacementTool is not null);
        surface.SetUseMenuThemeForContent(true);
        surface.DesignElementSelected += LayoutPreviewSurface_OnElementSelected;
        surface.DesignPreviewStateChanged += LayoutPreviewSurface_OnPreviewStateChanged;
        surface.DesignResizeRequested += LayoutPreviewSurface_OnResizeRequested;
        surface.DesignResizeCompleted += LayoutPreviewSurface_OnResizeCompleted;
        surface.DesignMoveRequested += LayoutPreviewSurface_OnMoveRequested;
        surface.DesignMoveCompleted += LayoutPreviewSurface_OnMoveCompleted;
        surface.DesignDeleteRequested += LayoutPreviewSurface_OnDeleteRequested;
        surface.DesignHoverSwitchStateChanged += LayoutPreviewSurface_OnHoverSwitchStateChanged;
        surface.SetMediaSnapshot(CreateLayoutPreviewSnapshot(), advancePlaybackPosition: false);
        surface.SetSpectrum(DesignPreviewSpectrumValues);
        surface.SetWirelessBatterySnapshot(CreateLayoutPreviewBatterySnapshot());
        // 主预览中的性能指标组件没有真实指标数据，给出 "GPU --" 占位文本避免显示空白。
        // The metrics widget in the main preview has no real metrics data; show a
        // "GPU --" placeholder instead of a blank box.
        surface.SetMetricsText("GPU --");
        if (collapse is null)
        {
            surface.Apply(profile, pointerNear: ResolvePreviewPointerNear());
            surface.SetApplicationTriggered(ResolvePreviewApplicationTriggered());
        }
        else
        {
            surface.ApplyEdge(profile, collapse);
        }
        surface.RefreshDesignGeometry(profile);
        // PreviewFactory may be invoked directly by LayoutEditorControl when the
        // session document changes, without going through RefreshLayoutEditor.
        // Restore the selected element here so resize handles remain available after
        // a committed drag.
        // 文档变更时 LayoutEditorControl 可能直接调用 PreviewFactory，不会经过
        // RefreshLayoutEditor；这里必须恢复选中项，确保提交拖动后手柄仍然存在。
        surface.SetDesignSelection(_layoutEditorSelection?.InstanceId);

        _layoutPreviewSurfaces.Add(surface);
        return surface;
    }

    /// <summary>
    /// 悬停切换容器状态变化（真实悬停或按钮切换）时同步顶部切换按钮的选中态。
    /// Syncs the top toggle buttons whenever a hover-switch container's state changes.
    /// </summary>
    private void LayoutPreviewSurface_OnHoverSwitchStateChanged(
        object? sender,
        LayoutDesignPreviewStateEventArgs e)
    {
        RefreshPreviewToggleButtons();
    }

    /// <summary>
    /// 把顶部切换条的状态应用到所有预览面（全部悬停切换容器同步切换）。
    /// Applies the top toggle state to every preview surface (all hover-switch
    /// containers switch together).
    /// </summary>
    private void UpdateHoverSwitchSurfaces(bool pointerNear, bool applicationTriggered)
    {
        _layoutPreviewPointerNear = pointerNear;
        _layoutPreviewApplicationTriggered = applicationTriggered;

        // 状态应用会触发选择变化并重建预览（清空 _layoutPreviewSurfaces），
        // 必须对快照枚举，否则“集合已修改”崩溃会关闭设置窗口。
        // Applying the state can trigger a selection change that rebuilds the preview
        // and clears _layoutPreviewSurfaces; iterate a snapshot or the enumeration
        // throws "collection modified" and the recovery path closes the window.
        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        var hover = profile.Containers.FirstOrDefault(container =>
            container.ContainerKind == LayoutContainerKind.HoverSwitch);
        if (hover is not null)
        {
            var slotKind = ResolvePreviewSelectionSlot(pointerNear, applicationTriggered);
            var previewSelection = CreatePreviewSlotSelection(hover, slotKind);

            _layoutEditorSelection = previewSelection;
            SelectLayoutViewModelNode(
                ResolvePreviewEditorSelectionId(previewSelection, hover.InstanceId));
            foreach (var surface in _layoutPreviewSurfaces.ToArray())
            {
                surface.SetDesignSelection(previewSelection.InstanceId);
            }
            RefreshSlotOptions();
            RefreshSelectionText();
            RefreshLayoutProperties();
        }

        if (_layoutEditorHostControl is not null)
        {
            _layoutEditorHostControl.PreviewFactory = previewProfile =>
                BuildVisualEditor(ApplySkinPreview(previewProfile));
        }

        // PreviewFactory rebuilds the surfaces with the transient trigger lane
        // geometry first; apply the state to that fresh tree so the old tree
        // never renders near and triggered content on top of one another.
        foreach (var surface in _layoutPreviewSurfaces.ToArray())
        {
            ApplyPreviewState(surface, pointerNear, applicationTriggered);
        }

        RefreshPreviewToggleButtons();
    }

    /// <summary>
    /// Applies one explicit preview state to a surface. The two calls are kept
    /// together so the near and triggered slots cannot drift apart when the
    /// editor switches between the top preview buttons.
    /// </summary>
    internal static void ApplyPreviewState(
        ComponentLayoutSurface surface,
        bool pointerNear,
        bool applicationTriggered)
    {
        // Keep app-trigger and pointer state independent; near takes display priority.
        surface.SetApplicationTriggered(applicationTriggered);
        surface.SetHoverSwitchState(pointerNear);
    }

    /// <summary>
    /// 按第一个预览面的悬停切换容器状态刷新按钮选中态。
    /// Refreshes the toggle buttons from the first preview surface's hover-switch state.
    /// </summary>
    private void RefreshPreviewToggleButtons()
    {
        if (_previewLeaveButton is null || _previewNearButton is null || _previewTriggeredButton is null ||
            _layoutPreviewSurfaces.Count == 0)
        {
            return;
        }

        var pointerNear = _layoutPreviewSurfaces[0].TryGetHoverSwitchState();
        var applicationTriggered = _layoutPreviewSurfaces[0].TryGetApplicationTriggered();
        ApplyPreviewToggleButton(_previewLeaveButton, selected: !pointerNear && !applicationTriggered);
        ApplyPreviewToggleButton(_previewNearButton, selected: pointerNear);
        ApplyPreviewToggleButton(_previewTriggeredButton, selected: applicationTriggered && !pointerNear);
    }

    private void ApplyPreviewToggleButton(System.Windows.Controls.Button button, bool selected)
    {
        button.BorderBrush = selected
            ? TryFindResource("LayoutEditorAccentBrush") as System.Windows.Media.Brush
            : TryFindResource("MenuBorderBrush") as System.Windows.Media.Brush;
        button.Background = selected
            ? TryFindResource("LayoutEditorDropBrush") as System.Windows.Media.Brush
            : TryFindResource("MenuHoverBrush") as System.Windows.Media.Brush;
    }

    private System.Windows.Controls.Button CreatePreviewToggleButton(string text)
    {
        return new System.Windows.Controls.Button
        {
            Content = text,
            MinWidth = 96,
            MinHeight = 26,
            Padding = new Thickness(14, 3, 14, 3),
            Margin = new Thickness(3, 0, 3, 0),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(1),
            Style = TryFindResource("LayoutEditorPreviewSegmentButtonStyle") as Style,
            Background = TryFindResource("MenuHoverBrush") as System.Windows.Media.Brush,
            BorderBrush = TryFindResource("MenuBorderBrush") as System.Windows.Media.Brush,
            Foreground = TryFindResource("MenuPrimaryTextBrush") as System.Windows.Media.Brush
        };
    }

    private System.Windows.Controls.Button CreatePreviewEdgeAddContainerButton(string toolTip, Thickness margin)
    {
        var button = new System.Windows.Controls.Button
        {
            Margin = margin,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = toolTip,
            Style = TryFindResource("LayoutEditorPreviewEdgeAddButtonStyle") as Style
        };
        var plusIcon = new System.Windows.Shapes.Path
        {
            Width = 8,
            Height = 8,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M 7,1 L 7,13 M 1,7 L 13,7")
        };
        plusIcon.SetBinding(
            System.Windows.Shapes.Shape.StrokeProperty,
            new System.Windows.Data.Binding(nameof(System.Windows.Controls.Control.Foreground))
            {
                Source = button
            });
        button.Content = plusIcon;
        return button;
    }

    private void AddEdgeStaticContainer(bool leading)
    {
        var applied = TryApplyLayoutGeometryEdit(profile =>
        {
            var result = LayoutPlacementService.TryAddEdgeContainer(
                profile,
                LayoutContainerKind.Static,
                leading,
                _componentSettingsMapper);
            if (!result.Success || result.Updated is null)
            {
                return null;
            }

            var existingIds = profile.Containers
                .Select(item => item.InstanceId)
                .ToHashSet(StringComparer.Ordinal);
            if (result.Updated.Containers.FirstOrDefault(item => !existingIds.Contains(item.InstanceId)) is { } added)
            {
                _layoutEditorSelection = ResolveSelection(result.Updated, added.InstanceId);
            }

            return result.Updated;
        });

        if (!applied)
        {
            LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorAddFailed");
        }
    }

    private void LayoutPreviewSurface_OnPreviewStateChanged(
        object? sender,
        LayoutDesignPreviewStateEventArgs e)
    {
        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        if (LayoutElementQueryService.FindContainer(profile, e.ContainerId) is not
            { ContainerKind: LayoutContainerKind.HoverSwitch } hoverContainer)
        {
            return;
        }

        var applicationTriggered = sender is ComponentLayoutSurface stateSurface &&
            stateSurface.TryGetApplicationTriggered();
        _layoutPreviewPointerNear = e.PointerNear;
        _layoutPreviewApplicationTriggered = applicationTriggered;
        var slotKind = ResolvePreviewSelectionSlot(e.PointerNear, applicationTriggered);
        var selection = CreatePreviewSlotSelection(hoverContainer, slotKind);

        _layoutEditorSelection = selection;
        foreach (var surface in _layoutPreviewSurfaces.ToArray())
        {
            surface.SetDesignSelection(selection.InstanceId);
            if (!ReferenceEquals(surface, sender))
            {
                ApplyPreviewState(surface, e.PointerNear, applicationTriggered);
            }
        }
        SelectLayoutViewModelNode(
            ResolvePreviewEditorSelectionId(selection, e.ContainerId));
        RefreshSlotOptions();
        RefreshSelectionText();
        RefreshLayoutProperties();
        UpdateLayoutEditorButtons();
    }

    /// <summary>
    /// 八点 Thumb 的累计 DIP 增量换算为整数格，拖过边界时停在最后一个合法网格。
    /// Converts cumulative drag deltas into grid cells and stops at the last legal size.
    /// </summary>
    private void LayoutPreviewSurface_OnResizeRequested(
        object? sender,
        LayoutDesignResizeEventArgs e)
    {
        var profile = _layoutResizeOriginProfile ?? GetLayoutEditorGridProfile();
        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var cell = Math.Max(grid.CellSizeDip, 1);
        var targetX = (int)Math.Round(e.HorizontalDeltaDip / cell, MidpointRounding.AwayFromZero);
        var targetY = (int)Math.Round(e.VerticalDeltaDip / cell, MidpointRounding.AwayFromZero);
        if (!_layoutEditorResizeInProgress)
        {
            _layoutEditorResizeInProgress = true;
            _layoutResizeOriginProfile = profile;
            _layoutResizePreviewProfile = profile;
            _layoutResizeAppliedCells.Clear();
        }

        var key = (e.InstanceId, e.Handle);
        if (_layoutResizeAppliedCells.TryGetValue(key, out var applied) &&
            applied == (targetX, targetY))
        {
            return;
        }

        var left = e.Handle is LayoutDesignResizeHandle.Left or
            LayoutDesignResizeHandle.TopLeft or LayoutDesignResizeHandle.BottomLeft ? targetX : 0;
        var right = e.Handle is LayoutDesignResizeHandle.Right or
            LayoutDesignResizeHandle.TopRight or LayoutDesignResizeHandle.BottomRight ? targetX : 0;
        var top = e.Handle is LayoutDesignResizeHandle.Top or
            LayoutDesignResizeHandle.TopLeft or LayoutDesignResizeHandle.TopRight ? targetY : 0;
        var bottom = e.Handle is LayoutDesignResizeHandle.Bottom or
            LayoutDesignResizeHandle.BottomLeft or LayoutDesignResizeHandle.BottomRight ? targetY : 0;
        var candidate = LayoutGridConstraintService.TryResizeToBoundary(
            profile,
            e.InstanceId,
            left,
            top,
            right,
            bottom,
            _componentSettingsMapper,
            expandWidgetOwner: true,
            // 编辑器只推动相邻容器，不压缩已经排好的子组件；触碰子组件边界时由
            // 约束服务拒绝继续缩小。
            // The visual editor may reflow adjacent containers, but never compresses
            // authored child geometry; the constraint service stops at child bounds.
            fitChildrenToBounds: false,
            reflowAdjacentContainers: true);
        if (!candidate.Success || candidate.Updated is not { } updatedProfile)
        {
            return;
        }

        _layoutResizeAppliedCells[key] = (targetX, targetY);
        _layoutResizePreviewProfile = updatedProfile;
        RefreshLayoutInteractionPreview(updatedProfile);
    }

    private static bool IsTrailingLayoutContainer(LayoutContainerElement container) =>
        string.Equals(
            container.InstanceId,
            NoMediaPresentationService.TrailingContainerId,
            StringComparison.Ordinal);

    private void LayoutPreviewSurface_OnMoveRequested(
        object? sender,
        LayoutDesignMoveEventArgs e)
    {
        var profile = _layoutMoveOriginProfile ?? GetLayoutEditorGridProfile();
        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var cell = Math.Max(grid.CellSizeDip, 1);
        var target = (
            X: (int)Math.Round(e.HorizontalDeltaDip / cell, MidpointRounding.AwayFromZero),
            Y: (int)Math.Round(e.VerticalDeltaDip / cell, MidpointRounding.AwayFromZero));
        if (!_layoutEditorMoveInProgress)
        {
            _layoutEditorMoveInProgress = true;
            _layoutMoveOriginProfile = profile;
            _layoutMovePreviewProfile = profile;
            _layoutMoveAppliedCells = null;
        }

        if (_layoutMoveAppliedCells == target)
        {
            return;
        }

        var candidate = LayoutGridConstraintService.TryMove(
            profile,
            e.InstanceId,
            target.X,
            target.Y,
            _componentSettingsMapper,
            expandWidgetOwner: true);
        if (!candidate.Success || candidate.Updated is not { } updatedProfile)
        {
            return;
        }

        _layoutMoveAppliedCells = target;
        _layoutMovePreviewProfile = updatedProfile;
        RefreshLayoutInteractionPreview(updatedProfile);
    }

    private void LayoutPreviewSurface_OnMoveCompleted(object? sender, EventArgs e)
    {
        _layoutMoveAppliedCells = null;
        var origin = _layoutMoveOriginProfile;
        var preview = _layoutMovePreviewProfile;
        _layoutMoveOriginProfile = null;
        _layoutMovePreviewProfile = null;
        if (origin is not null && preview is not null && preview != origin)
        {
            try
            {
                TryApplyProfilePreservingPreview(preview);
            }
            finally
            {
                _layoutEditorMoveInProgress = false;
            }
        }
        else
        {
            _layoutEditorMoveInProgress = false;
            RefreshLayoutEditor();
        }
    }

    private void PopulateLayoutPreviewConfigurationOptions()
    {
        if (LayoutPreviewConfigurationComboBox is null)
        {
            return;
        }

        var previousSyncing = _layoutPreviewConfigurationSyncing;
        _layoutPreviewConfigurationSyncing = true;
        try
        {
            if (_selectedLayoutPreviewConfigurationName is not null &&
                !_layoutPreviewConfigurations.Any(configuration => string.Equals(
                    configuration.Name,
                    _selectedLayoutPreviewConfigurationName,
                    StringComparison.OrdinalIgnoreCase)))
            {
                _selectedLayoutPreviewConfigurationName = null;
            }
            _layoutPreviewConfigurationDeleteButtons.Clear();
            LayoutPreviewConfigurationComboBox.Items.Clear();
            LayoutPreviewConfigurationComboBox.Items.Add(new ComboBoxItem
            {
                Content = Loc.Get(_layoutPreviewConfigurations.Count == 0
                    ? "Settings.Layout.EditorNoSavedConfigurations"
                    : "Settings.Layout.EditorConfiguration"),
                IsEnabled = false
            });
            foreach (var configuration in _layoutPreviewConfigurations)
            {
                LayoutPreviewConfigurationComboBox.Items.Add(CreateLayoutPreviewConfigurationItem(configuration));
            }

            var selectedIndex = _layoutPreviewConfigurations
                .Select((configuration, index) => (configuration, index))
                .Where(pair => string.Equals(
                    pair.configuration.Name,
                    _selectedLayoutPreviewConfigurationName,
                    StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.index)
                .DefaultIfEmpty(-1)
                .First();
            LayoutPreviewConfigurationComboBox.SelectedIndex = selectedIndex < 0
                ? 0
                : selectedIndex + 1;
            LayoutPreviewConfigurationComboBox.ToolTip = selectedIndex >= 0 &&
                LayoutPreviewConfigurationComboBox.Items[selectedIndex + 1] is ComboBoxItem { ToolTip: string itemToolTip }
                    ? itemToolTip
                    : Loc.Get("Settings.Layout.EditorConfiguration");
        }
        finally
        {
            _layoutPreviewConfigurationSyncing = previousSyncing;
        }
    }

    private void ReassertLayoutPreviewConfigurationSelection()
    {
        if (LayoutPreviewConfigurationComboBox is null ||
            string.IsNullOrWhiteSpace(_selectedLayoutPreviewConfigurationName))
        {
            return;
        }

        var selectedIndex = _layoutPreviewConfigurations
            .Select((configuration, index) => (configuration, index))
            .Where(pair => string.Equals(
                pair.configuration.Name,
                _selectedLayoutPreviewConfigurationName,
                StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.index + 1)
            .DefaultIfEmpty(0)
            .First();
        if (selectedIndex <= 0 || LayoutPreviewConfigurationComboBox.SelectedIndex == selectedIndex)
        {
            return;
        }

        _layoutEditorSyncing = true;
        try
        {
            LayoutPreviewConfigurationComboBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            _layoutEditorSyncing = false;
        }
    }

    private ComboBoxItem CreateLayoutPreviewConfigurationItem(LayoutPreviewConfiguration configuration)
    {
        // 删除按钮默认折叠：选择框收起时只显示配置名称，展开下拉后才出现。
        // The delete button starts collapsed: the closed combo shows only the name and
        // the button appears once the dropdown opens.
        var isBuiltInDefault = LayoutPreviewConfigurationService.IsBuiltInDefault(configuration);
        var isActive = string.Equals(
            configuration.Name,
            _selectedLayoutPreviewConfigurationName,
            StringComparison.OrdinalIgnoreCase);
        var isModified = isActive &&
            !LayoutPreviewConfigurationService.AreLayoutsEquivalent(
                configuration.Layout,
                _coordinator.Current.Layout);
        var baseName = isBuiltInDefault
            ? Loc.Get("Settings.Layout.EditorDefaultConfiguration")
            : configuration.Name;
        var displayName = isModified
            ? $"{baseName}{Loc.Get("Settings.Layout.EditorConfigurationModifiedSuffix")}"
            : baseName;

        var row = new Grid { Width = 168, Height = 30 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = displayName,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!isBuiltInDefault)
        {
            var deleteButton = new Button
            {
                Content = "X",
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Margin = new Thickness(4, 0, 0, 0),
                Tag = configuration,
                Visibility = LayoutPreviewConfigurationComboBox?.IsDropDownOpen == true
                    ? Visibility.Visible
                    : Visibility.Collapsed,
                ToolTip = Loc.Get("Settings.Layout.EditorDeleteConfiguration"),
                Style = TryFindResource("LayoutConfigurationDeleteButtonStyle") as Style
            };
            deleteButton.Click += LayoutPreviewConfigurationDeleteButton_OnClick;
            _layoutPreviewConfigurationDeleteButtons.Add(deleteButton);
            row.Children.Add(deleteButton);
            Grid.SetColumn(deleteButton, 1);
        }

        return new ComboBoxItem
        {
            Content = row,
            Tag = configuration,
            ToolTip = displayName,
            Padding = new Thickness(6, 3, 6, 3)
        };
    }

    private void LayoutPreviewConfigurationDeleteButton_OnClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: LayoutPreviewConfiguration configuration })
        {
            return;
        }

        if (LayoutPreviewConfigurationService.IsBuiltInDefault(configuration))
        {
            return;
        }

        _pendingLayoutPreviewConfigurationDelete = configuration;
        LayoutPreviewConfigurationComboBox.IsDropDownOpen = false;
        ShowLayoutPreviewConfigurationDeletePopup();
    }

    private void LayoutPreviewConfigurationComboBox_OnDropDownOpened(object? sender, EventArgs e) =>
        SetLayoutPreviewDeleteButtonsVisibility(Visibility.Visible);

    private void LayoutPreviewConfigurationComboBox_OnDropDownClosed(object? sender, EventArgs e) =>
        SetLayoutPreviewDeleteButtonsVisibility(Visibility.Collapsed);

    private void SetLayoutPreviewDeleteButtonsVisibility(Visibility visibility)
    {
        foreach (var deleteButton in _layoutPreviewConfigurationDeleteButtons)
        {
            deleteButton.Visibility = visibility;
        }
    }

    private void ShowLayoutPreviewConfigurationDeletePopup()
    {
        if (_pendingLayoutPreviewConfigurationDelete is not { } configuration)
        {
            return;
        }

        var prompt = new TextBlock
        {
            Text = Loc.Get("Settings.Layout.EditorDeleteConfigurationPrompt", configuration.Name),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
            MaxWidth = 270
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancelButton = new Button
        {
            Content = Loc.Get("Settings.Layout.EditorDeleteConfigurationCancel"),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        var confirmButton = new Button
        {
            Content = Loc.Get("Settings.Layout.EditorDeleteConfigurationConfirm"),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        cancelButton.Click += (_, _) => CloseLayoutPreviewConfigurationDeletePopup();
        confirmButton.Click += (_, _) => ConfirmLayoutPreviewConfigurationDelete();
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(confirmButton);

        var content = new StackPanel();
        content.Children.Add(prompt);
        content.Children.Add(buttons);
        var frame = new Border
        {
            Width = 300,
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = content,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 12,
                ShadowDepth = 2,
                Opacity = 0.22
            }
        };
        SetDynamicResource(frame, Border.BackgroundProperty, "MenuBackgroundBrush");
        SetDynamicResource(frame, Border.BorderBrushProperty, "MenuBorderBrush");

        if (_layoutPreviewConfigurationDeletePopup is not null)
        {
            _layoutPreviewConfigurationDeletePopup.IsOpen = false;
        }
        _layoutPreviewConfigurationDeletePopup = new Popup
        {
            PlacementTarget = LayoutPreviewConfigurationComboBox,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = frame
        };
        _layoutPreviewConfigurationDeletePopup.Closed += (_, _) =>
        {
            _pendingLayoutPreviewConfigurationDelete = null;
        };
        _layoutPreviewConfigurationDeletePopup.IsOpen = true;
    }

    private void CloseLayoutPreviewConfigurationDeletePopup()
    {
        if (_layoutPreviewConfigurationDeletePopup is not null)
        {
            _layoutPreviewConfigurationDeletePopup.IsOpen = false;
        }

        _pendingLayoutPreviewConfigurationDelete = null;
    }

    private void ConfirmLayoutPreviewConfigurationDelete()
    {
        if (_pendingLayoutPreviewConfigurationDelete is not { } configuration)
        {
            return;
        }

        if (LayoutPreviewConfigurationService.IsBuiltInDefault(configuration))
        {
            CloseLayoutPreviewConfigurationDeletePopup();
            return;
        }

        var remaining = LayoutPreviewConfigurationService
            .ExcludeBuiltInDefault(_layoutPreviewConfigurations)
            .Where(item => !string.Equals(item.Name, configuration.Name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var deletingActive = string.Equals(
            _selectedLayoutPreviewConfigurationName,
            configuration.Name,
            StringComparison.OrdinalIgnoreCase);
        try
        {
            LayoutPreviewConfigurationService.Save(
                remaining,
                deletingActive
                    ? string.Empty
                    : _selectedLayoutPreviewConfigurationName ?? string.Empty);
            _layoutPreviewConfigurations = LayoutPreviewConfigurationService.MergeWithDefault(remaining);
            if (deletingActive)
            {
                _selectedLayoutPreviewConfigurationName = null;
            }

            CloseLayoutPreviewConfigurationDeletePopup();
            PopulateLayoutEditorOptions();
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("delete-layout-preview-configuration", exception);
            MessageBox.Show(
                Loc.Get("Settings.Layout.EditorDeleteConfigurationFailed", exception.Message),
                Loc.Get("Settings.Layout.EditorConfiguration"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void LayoutPreviewConfigurationComboBox_OnSelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_layoutEditorSyncing || _layoutPreviewConfigurationSyncing ||
            LayoutPreviewConfigurationComboBox.SelectedItem is not ComboBoxItem
            {
                Tag: LayoutPreviewConfiguration configuration
            })
        {
            return;
        }

        _layoutPreviewConfigurationSyncing = true;
        var applied = false;
        try
        {
            _coordinator.UpdateLayout(LayoutDocumentNormalizer.Normalize(configuration.Layout));
            applied = true;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("load-layout-preview-configuration", exception);
            MessageBox.Show(
                Loc.Get("Settings.Layout.EditorConfigurationLoadFailed", exception.Message),
                Loc.Get("Settings.Layout.EditorConfiguration"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _layoutPreviewConfigurationSyncing = false;
        }

        if (applied)
        {
            _selectedLayoutPreviewConfigurationName = configuration.Name;
            try
            {
                LayoutPreviewConfigurationService.Save(
                    LayoutPreviewConfigurationService.ExcludeBuiltInDefault(_layoutPreviewConfigurations),
                    configuration.Name);
            }
            catch (Exception exception)
            {
                DiagnosticsLogService.Write("save-active-layout-preview-configuration", exception);
                MessageBox.Show(
                    Loc.Get("Settings.Layout.EditorConfigurationSaveFailed", exception.Message),
                    Loc.Get("Settings.Layout.EditorConfiguration"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        PopulateLayoutEditorOptions();
        RefreshLayoutEditor();
    }

    private void LayoutSaveConfigurationButton_OnClick(object sender, RoutedEventArgs e)
    {
        var initialName = LayoutPreviewConfigurationService.IsDefaultConfigurationName(_selectedLayoutPreviewConfigurationName)
            ? string.Empty
            : _selectedLayoutPreviewConfigurationName;
        var name = ShowLayoutPreviewConfigurationNameDialog(initialName);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        name = name.Trim();
        if (IsReservedDefaultConfigurationName(name))
        {
            return;
        }

        var configurations = LayoutPreviewConfigurationService
            .ExcludeBuiltInDefault(_layoutPreviewConfigurations)
            .ToList();
        var existingIndex = configurations.FindIndex(configuration =>
            string.Equals(configuration.Name, name, StringComparison.OrdinalIgnoreCase));
        var saved = new LayoutPreviewConfiguration(
            name,
            DateTimeOffset.Now,
            LayoutDocumentNormalizer.Normalize(_coordinator.Current.Layout));
        if (existingIndex >= 0)
        {
            configurations[existingIndex] = saved;
        }
        else
        {
            configurations.Add(saved);
        }

        try
        {
            LayoutPreviewConfigurationService.Save(configurations, name);
            _layoutPreviewConfigurations = LayoutPreviewConfigurationService.MergeWithDefault(configurations);
            _selectedLayoutPreviewConfigurationName = name;
            PopulateLayoutEditorOptions();
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("save-layout-preview-configuration", exception);
            MessageBox.Show(
                Loc.Get("Settings.Layout.EditorConfigurationSaveFailed", exception.Message),
                Loc.Get("Settings.Layout.EditorSaveConfiguration"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ClearActiveLayoutPreviewConfiguration()
    {
        LayoutPreviewConfigurationService.Save(
            LayoutPreviewConfigurationService.ExcludeBuiltInDefault(_layoutPreviewConfigurations),
            LayoutPreviewConfigurationService.DefaultConfigurationName);
        _selectedLayoutPreviewConfigurationName = LayoutPreviewConfigurationService.DefaultConfigurationName;
        PopulateLayoutEditorOptions();
    }

    private void ReloadLayoutPreviewConfigurations(LayoutPreviewConfigurationState? state = null)
    {
        var resolvedState = LayoutPreviewConfigurationService.WithBuiltInDefault(
            state ?? LayoutPreviewConfigurationService.LoadState());
        _layoutPreviewConfigurations = resolvedState.Configurations;
        _selectedLayoutPreviewConfigurationName =
            LayoutPreviewConfigurationService.ResolveInitialActiveName(
                resolvedState,
                _coordinator.Current.Layout);
        PopulateLayoutEditorOptions();
    }

    private static bool IsReservedDefaultConfigurationName(string? name) =>
        LayoutPreviewConfigurationService.IsDefaultConfigurationName(name) ||
        (!string.IsNullOrWhiteSpace(name) &&
         string.Equals(
             name.Trim(),
             Loc.Get("Settings.Layout.EditorDefaultConfiguration"),
             StringComparison.OrdinalIgnoreCase));

    private string? ShowLayoutPreviewConfigurationNameDialog(string? initialName)
    {
        var dialog = new Window
        {
            Owner = this,
            Title = Loc.Get("Settings.Layout.EditorConfigurationName"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            Width = 400,
            MinWidth = 360,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Foreground = Foreground,
            FontFamily = FontFamily,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
            ShowActivated = true
        };

        var frame = new Border
        {
            Padding = new Thickness(18),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 3,
                Opacity = 0.28
            }
        };
        SetDynamicResource(frame, Border.BackgroundProperty, "MenuBackgroundBrush");
        SetDynamicResource(frame, Border.BorderBrushProperty, "MenuBorderBrush");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleBar = new Grid
        {
            Margin = new Thickness(0, 0, 0, 16),
            Cursor = System.Windows.Input.Cursors.SizeAll
        };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = Loc.Get("Settings.Layout.EditorConfigurationName"),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetDynamicResource(title, TextBlock.ForegroundProperty, "MenuPrimaryTextBrush");
        var close = new Button
        {
            Content = "×",
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            Margin = new Thickness(8, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        close.Click += (_, _) => dialog.DialogResult = false;
        titleBar.Children.Add(title);
        titleBar.Children.Add(close);
        Grid.SetColumn(close, 1);
        titleBar.MouseLeftButtonDown += (_, args) =>
        {
            if (args.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            {
                dialog.DragMove();
            }
        };

        var label = new TextBlock
        {
            Text = Loc.Get("Settings.Layout.EditorConfigurationNamePrompt"),
            Margin = new Thickness(0, 0, 0, 8),
            FontWeight = FontWeights.SemiBold
        };
        SetDynamicResource(label, TextBlock.ForegroundProperty, "MenuPrimaryTextBrush");

        var input = new TextBox
        {
            MaxLength = 64,
            Text = initialName ?? string.Empty,
            Padding = new Thickness(10, 7, 10, 7),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Margin = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        SetDynamicResource(input, TextBox.ForegroundProperty, "MenuPrimaryTextBrush");
        SetDynamicResource(input, TextBox.CaretBrushProperty, "MenuPrimaryTextBrush");
        var inputFrame = new Border
        {
            MinHeight = 36,
            Margin = new Thickness(0, 0, 0, 18),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Child = input
        };
        SetDynamicResource(inputFrame, Border.BackgroundProperty, "MenuBackdropSurfaceBrush");
        SetDynamicResource(inputFrame, Border.BorderBrushProperty, "SliderFillBrush");

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancel = new Button
        {
            Content = Loc.Get("Settings.Common.Cancel"),
            MinWidth = 84,
            Margin = new Thickness(0, 0, 8, 0),
            Style = TryFindResource("SettingsActionButtonStyle") as Style,
            IsCancel = true
        };
        var save = new Button
        {
            Content = Loc.Get("Settings.Common.Save"),
            MinWidth = 84,
            Style = TryFindResource("SettingsActionButtonStyle") as Style,
            IsDefault = true
        };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                return;
            }

            if (IsReservedDefaultConfigurationName(input.Text))
            {
                MessageBox.Show(
                    dialog,
                    Loc.Get(
                        "Settings.Layout.EditorDefaultConfigurationReserved",
                        Loc.Get("Settings.Layout.EditorDefaultConfiguration")),
                    Loc.Get("Settings.Layout.EditorSaveConfiguration"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                input.Focus();
                input.SelectAll();
                return;
            }

            dialog.DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        root.Children.Add(titleBar);
        root.Children.Add(label);
        root.Children.Add(inputFrame);
        root.Children.Add(buttons);
        Grid.SetRow(label, 1);
        Grid.SetRow(inputFrame, 2);
        Grid.SetRow(buttons, 3);
        frame.Child = root;
        dialog.Content = frame;
        dialog.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private void LayoutPreviewSurface_OnResizeCompleted(object? sender, EventArgs e)
    {
        _layoutResizeAppliedCells.Clear();
        var origin = _layoutResizeOriginProfile;
        var preview = _layoutResizePreviewProfile;
        _layoutResizeOriginProfile = null;
        _layoutResizePreviewProfile = null;
        if (origin is not null && preview is not null && preview != origin)
        {
            try
            {
                TryApplyProfilePreservingPreview(preview);
            }
            finally
            {
                _layoutEditorResizeInProgress = false;
            }
        }
        else
        {
            _layoutEditorResizeInProgress = false;
            RefreshLayoutEditor();
        }
    }

    private bool TryApplyProfilePreservingPreview(LayoutProfile profile)
    {
        var applied = TryApplyProfileCore(_ => profile, refreshEditor: false);

        if (applied)
        {
            RefreshLayoutInteractionPreview(profile);
            if (_layoutEditorSelection is { } selection &&
                ResolveSelection(profile, selection.InstanceId) is { } updatedSelection)
            {
                _layoutEditorSelection = updatedSelection;
            }

            RefreshSlotOptions();
            RefreshSelectionText();
            RefreshLayoutProperties();
            UpdateLayoutEditorButtons();
        }

        return applied;
    }

    private void RefreshLayoutInteractionPreview(LayoutProfile profile)
    {
        if (_layoutPreviewCanvasHost is null)
        {
            return;
        }

        var (preview, scale) = PrepareLayoutEditorPreview(profile, ResolvePreviewApplicationTriggered());
        foreach (var surface in _layoutPreviewSurfaces.ToArray())
        {
            surface.RefreshDesignGeometry(preview);
        }

        ApplyLayoutPreviewGeometry(preview, scale);
        if (LayoutVisualEditorHost.ActualWidth > 0)
        {
            UpdatePreviewRowHeight(LayoutVisualEditorHost.ActualWidth);
        }
    }

    internal static (LayoutProfile Profile, double Scale) PrepareLayoutEditorPreview(
        LayoutProfile profile,
        bool applicationTriggered = false)
    {
        var expanded = LayoutRuntimeService.ExpandProfileForSurface(profile);
        var preview = ArrangeLayoutEditorInteractionPreview(expanded, applicationTriggered);
        var (x, y) = LayoutRuntimeService.ResolveSurfaceScale(preview);
        // Apply the runtime's uniform shrink at the canvas so every preview
        // surface and placement hint receives the same transform.
        return (preview with
        {
            Surface = preview.Surface with { LengthScalePercent = 100, ThicknessScalePercent = 100 }
        }, Math.Min(1, Math.Min(x, y)));
    }

    internal static LayoutProfile ResolveLayoutEditorGridProfile(LayoutProfile profile) =>
        profile.Surface.LengthScalePercent > 100 || profile.Surface.ThicknessScalePercent > 100
            ? LayoutRuntimeService.ExpandProfileForSurface(profile)
            : profile;

    private LayoutProfile GetLayoutEditorGridProfile() =>
        ResolveLayoutEditorGridProfile(_coordinator.Current.Layout.Get(_layoutEditorProfileKey));

    private bool TryApplyLayoutGeometryEdit(Func<LayoutProfile, LayoutProfile?> edit) =>
        TryApplyProfile(profile => edit(ResolveLayoutEditorGridProfile(profile)));

    private void ApplyLayoutPreviewGeometry(LayoutProfile preview, double scale)
    {
        if (_layoutPreviewComposition is not { } composition ||
            _layoutPreviewCompositionHost is not { } compositionHost ||
            _layoutPreviewCanvasHost is not { } canvasHost)
        {
            return;
        }

        var grid = LayoutGridSettings.Normalize(preview.Grid);
        var cell = grid.CellSizeDip;
        var body = LayoutRuntimeService.CalculateBodyGridBounds(preview) ?? LayoutGridRect.Unit(0, 0);
        var visible = LayoutCompositionGeometryService.CalculateCompositionGridBounds(preview) ?? body;
        canvasHost.Configure(
            (grid.Columns + LayoutEditorPaddingCells * 2) * cell,
            (grid.Rows + LayoutEditorPaddingCells * 2) * cell,
            Brushes.Transparent,
            _layoutCanvasTransform);
        _layoutPreviewCanvasScale.ScaleX = scale;
        _layoutPreviewCanvasScale.ScaleY = scale;

        composition.Width = Math.Max(160, visible.Width * cell * scale);
        composition.Height = Math.Max(64, visible.Height * cell * scale);
        compositionHost.Width = composition.Width;
        compositionHost.Height = composition.Height;
        // Crop once at the host. Children use absolute grid coordinates.
        Canvas.SetLeft(canvasHost, -(visible.X + LayoutEditorPaddingCells) * cell * scale);
        Canvas.SetTop(canvasHost, -(visible.Y + LayoutEditorPaddingCells) * cell * scale);
        _previewCompositionAspect = (composition.Width + PreviewEdgeAddStripTotalWidth) / composition.Height;

        var stripTop = Math.Max(0, (body.Y - visible.Y) * cell * scale);
        var stripHeight = Math.Max(24, body.Height * cell * scale);
        if (_previewAddLeadingContainerButton is not null)
        {
            _previewAddLeadingContainerButton.Height = stripHeight;
            _previewAddLeadingContainerButton.Margin = new Thickness(0, stripTop, 3, 0);
        }

        if (_previewAddTrailingContainerButton is not null)
        {
            _previewAddTrailingContainerButton.Height = stripHeight;
            _previewAddTrailingContainerButton.Margin = new Thickness(3, stripTop, 0, 0);
        }

        if (_layoutInlinePreviewSurface is { } inline)
        {
            PositionSurface(inline, body);
        }

        foreach (var collapse in preview.CollapseContainers)
        {
            if (_layoutCollapsePreviewSurfaces.TryGetValue(collapse.InstanceId, out var surface))
            {
                PositionSurface(surface, collapse.GridBounds);
            }
        }

        void PositionSurface(FrameworkElement surface, LayoutGridRect bounds)
        {
            Canvas.SetLeft(surface, (bounds.X + LayoutEditorPaddingCells) * cell);
            Canvas.SetTop(surface, (bounds.Y + LayoutEditorPaddingCells) * cell);
            surface.Width = bounds.Width * cell;
            surface.Height = bounds.Height * cell;
        }
    }

    /// <summary>
    /// 实时预览右键：在命中位置弹出名称+删除小菜单。
    /// Right-click on the live preview pops the name-plus-delete menu at the hit position.
    /// </summary>
    private void LayoutPreviewSurface_OnDeleteRequested(
        object? sender,
        LayoutDesignDeleteEventArgs e)
    {
        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        if (ResolveSelection(profile, e.InstanceId) is not { } selection)
        {
            return;
        }

        var label = ResolveLayoutSelectionLabel(selection.Model);
        var menu = BuildLayoutContextMenu(selection, label);
        menu.PlacementTarget = e.Source;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        _layoutPreviewDeleteMenu = menu;
    }

    private bool ResolvePreviewPointerNear()
    {
        return _layoutPreviewPointerNear;
    }

    private bool ResolvePreviewApplicationTriggered()
    {
        return _layoutPreviewApplicationTriggered;
    }

    internal static LayoutProfile ArrangeLayoutEditorInteractionPreview(
        LayoutProfile profile,
        bool applicationTriggered)
    {
        var triggeredContainerIds = applicationTriggered
            ? profile.Containers
                .Where(container => container.ContainerKind == LayoutContainerKind.HoverSwitch)
                .Select(container => container.InstanceId)
                .ToHashSet(StringComparer.Ordinal)
            : null;
        return LayoutTriggeredContentGeometryService.Arrange(
            profile,
            triggeredContainerIds,
            reserveRuntimeLane: false);
    }

    internal static LayoutSlotKind ResolvePreviewSelectionSlot(
        bool pointerNear,
        bool applicationTriggered) =>
        pointerNear
            ? LayoutSlotKind.Secondary
            : applicationTriggered
                ? LayoutSlotKind.Triggered
                : LayoutSlotKind.Primary;

    internal static LayoutEditorSelection CreatePreviewSlotSelection(
        LayoutContainerElement container,
        LayoutSlotKind slotKind) =>
        slotKind == LayoutSlotKind.Primary
            ? new(container.InstanceId, LayoutEditorNodeKind.InlineContainer, null, slotKind, container)
            : new(
            LayoutSlotGeometry.GetSelectionId(container.InstanceId, slotKind),
            LayoutEditorNodeKind.Slot,
            container.InstanceId,
            slotKind,
            container.GetSlot(slotKind));

    internal static LayoutSlotKind ResolveContainerSelectionSlot(
        LayoutContainerKind containerKind,
        LayoutSlotKind previousSlotKind) =>
        containerKind == LayoutContainerKind.HoverSwitch &&
        previousSlotKind is LayoutSlotKind.Secondary or LayoutSlotKind.Triggered
            ? previousSlotKind
            : LayoutSlotKind.Primary;

    internal static string ResolvePreviewEditorSelectionId(
        LayoutEditorSelection selection,
        string containerId) =>
        selection.Kind == LayoutEditorNodeKind.Slot
            ? selection.InstanceId
            : containerId;

    internal static string GetPreviewSlotTitle(
        LayoutSlotKind slotKind,
        Func<string, string> localize)
    {
        var title = localize(GetSlotResourceKey(slotKind));
        return slotKind == LayoutSlotKind.Triggered
            ? $"{title} - {localize("Settings.Layout.PropertyApplicationTriggers")}"
            : title;
    }

    private static MediaSnapshot CreateLayoutPreviewSnapshot() => new(
        true,
        true,
        true,
        true,
        true,
        Loc.Get("Settings.Layout.EditorPreviewTitle"),
        Loc.Get("Settings.Layout.EditorPreviewArtist"),
        "design-preview",
        Loc.Get("Settings.Layout.EditorPreviewSource"),
        null,
        new LyricsResult(
            "Preview",
            $"[00:00.00]{Loc.Get("Settings.Layout.EditorPreviewLyricsPrevious")}\n" +
            $"[00:08.00]{Loc.Get("Settings.Layout.EditorPreviewLyricsCurrent")}\n" +
            $"[00:16.00]{Loc.Get("Settings.Layout.EditorPreviewLyricsNext")}",
            null),
        9);

    private static WirelessDeviceBatterySnapshot CreateLayoutPreviewBatterySnapshot() => new(
        0,
        [
            new WirelessDeviceBatteryInfo(
                "preview-mouse",
                "Wireless Mouse",
                "2.4GHz",
                "mouse",
                82,
                "High",
                null,
                Charging: true,
                Full: false,
                Asleep: false,
                Connected: true),
            new WirelessDeviceBatteryInfo(
                "preview-headset",
                "Wireless Headset",
                "2.4GHz",
                "headset",
                76,
                "High",
                null,
                Charging: false,
                Full: false,
                Asleep: false,
                Connected: true),
            new WirelessDeviceBatteryInfo(
                "preview-earbuds",
                "Wireless Earbuds",
                "Bluetooth",
                "earbuds",
                90,
                "High",
                "L 90% / R 85%",
                Charging: false,
                Full: false,
                Asleep: false,
                Connected: true,
                Buds: new WirelessBudsBatteryInfo(90, 85, false, false, 60, false)),
            new WirelessDeviceBatteryInfo(
                "preview-keyboard",
                "Wireless Keyboard",
                "Bluetooth",
                "keyboard",
                68,
                "High",
                null,
                Charging: false,
                Full: false,
                Asleep: false,
                Connected: true),
            new WirelessDeviceBatteryInfo(
                "preview-gamepad",
                "Wireless Gamepad",
                "Bluetooth",
                "gamepad",
                54,
                "Medium",
                null,
                Charging: false,
                Full: false,
                Asleep: false,
                Connected: true),
            new WirelessDeviceBatteryInfo(
                "preview-speaker",
                "Wireless Speaker",
                "Bluetooth",
                "speaker",
                64,
                "High",
                null,
                Charging: false,
                Full: false,
                Asleep: false,
                Connected: true),
            new WirelessDeviceBatteryInfo(
                "preview-microphone",
                "Wireless Mic",
                "2.4GHz",
                "microphone",
                71,
                "High",
                null,
                Charging: false,
                Full: false,
                Asleep: false,
                Connected: true),
            new WirelessDeviceBatteryInfo(
                "preview-phone",
                "Wireless Phone",
                "Bluetooth",
                "phone",
                88,
                "High",
                null,
                Charging: false,
                Full: false,
                Asleep: false,
                Connected: true)
        ],
        IsPluginInstalled: true,
        IsPluginEnabled: true,
        IsRunning: true);

    private bool IsComponentAvailable(string typeId) =>
        !string.Equals(typeId, ComponentTypeIds.WirelessBattery, StringComparison.Ordinal) ||
        _pluginCatalogService.IsCapabilityActive("widget:" + ComponentTypeIds.WirelessBattery);

    private void LayoutPreviewSurface_OnElementSelected(object? sender, LayoutDesignElementEventArgs e)
    {
        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        _layoutEditorSelection = ResolveSelection(profile, e.InstanceId);
        var pointerNear = ResolvePreviewPointerNear();
        var applicationTriggered = ResolvePreviewApplicationTriggered();
        foreach (var surface in _layoutPreviewSurfaces.ToArray())
        {
            surface.SetDesignSelection(e.InstanceId);
            ApplyPreviewState(surface, pointerNear, applicationTriggered);
        }
        RefreshSlotOptions();
        RefreshSelectionText();
        RefreshLayoutProperties();
        UpdateLayoutEditorButtons();
    }

    private void ShowLayoutDropTarget(FrameworkElement target)
    {
        if (ReferenceEquals(_layoutPreviewDropAdornerTarget, target) &&
            _layoutPreviewDropAdorner is not null)
        {
            return;
        }

        HideLayoutDropTarget();
        if (AdornerLayer.GetAdornerLayer(target) is not { } layer)
        {
            if (_layoutPreviewDropOverlay is not null)
            {
                _layoutPreviewDropOverlay.Visibility = Visibility.Visible;
            }
            return;
        }

        var adorner = new LayoutDropTargetAdorner(target)
        {
            IsHitTestVisible = false
        };
        layer.Add(adorner);
        _layoutPreviewDropAdorner = adorner;
        _layoutPreviewDropAdornerTarget = target;
    }

    private void HideLayoutDropTarget()
    {
        if (_layoutPreviewDropAdorner is not null)
        {
            AdornerLayer.GetAdornerLayer(_layoutPreviewDropAdorner.AdornedElement)
                ?.Remove(_layoutPreviewDropAdorner);
        }
        _layoutPreviewDropAdorner = null;
        _layoutPreviewDropAdornerTarget = null;
    }

    private void DisposeLayoutPreviewSurfaces()
    {
        HideLayoutDropTarget();
        if (_layoutPreviewDropOverlay is not null)
        {
            _layoutPreviewDropOverlay.Visibility = Visibility.Collapsed;
            _layoutPreviewDropOverlay = null;
        }
        ReleasePreviewOverlayButton(ref _previewLeaveButton);
        ReleasePreviewOverlayButton(ref _previewNearButton);
        ReleasePreviewOverlayButton(ref _previewTriggeredButton);
        ReleasePreviewOverlayButton(ref _previewAddLeadingContainerButton);
        ReleasePreviewOverlayButton(ref _previewAddTrailingContainerButton);
        foreach (var surface in _layoutPreviewSurfaces)
        {
            surface.Dispose();
        }
        _layoutPreviewSurfaces.Clear();
        _layoutPreviewComposition = null;
        _layoutPreviewCompositionHost = null;
        _layoutPreviewCanvasHost = null;
        _layoutInlinePreviewSurface = null;
        _layoutCollapsePreviewSurfaces.Clear();
    }

    private static void ReleasePreviewOverlayButton(ref System.Windows.Controls.Button? button)
    {
        if (button is null)
        {
            return;
        }

        if (button.ToolTip is ToolTip toolTip)
        {
            toolTip.IsOpen = false;
        }

        button.ToolTip = null;
        if (button.IsMouseCaptured)
        {
            button.ReleaseMouseCapture();
        }

        button = null;
    }

    private void DisposeLayoutEditorSurfaces()
    {
        LayoutPaletteView.ClearPreviews();
        _layoutPreviewDeleteMenu = null;
        CloseLayoutResetProfilePopup();
        CloseLayoutPreviewConfigurationDeletePopup();
        DisposeLayoutPreviewSurfaces();
        _layoutEditorViewModel?.Dispose();
        _layoutEditorViewModel = null;
        _layoutEditorSession = null;
        _lastEditorSyncedDocument = null;
        foreach (var surface in _layoutPaletteSurfaces)
        {
            surface.Dispose();
        }
        _layoutPaletteSurfaces.Clear();
    }

    // ---------- 细网格放置（GRID-08） ----------

    /// <summary>
    /// 选择容器工具后进入 PaletteArmed；随后在画布上单击创建 1 x 1、拖动创建矩形，释放时提交。
    /// Arming a container tool enters PaletteArmed; a canvas click then creates 1x1 or a drag creates a rectangle, committed on release.
    /// </summary>
    private void ArmContainerPlacementTool(LayoutContainerKind kind)
    {
        _layoutPlacementTool = LayoutPlacementTool.Container(kind);
        if (_layoutEditorViewModel is not null)
        {
            _layoutEditorViewModel.ArmedPaletteToken = kind == LayoutContainerKind.HoverSwitch
                ? "container:hover"
                : "container:static";
        }
        _layoutInteraction.EndDrawing();
        SetLayoutPlacementArmed(true);
        _layoutEditorCanvas?.Focus();
        LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorPlaceContainerHint");
    }

    private void ArmWidgetPlacementTool(string paletteToken)
    {
        var parts = paletteToken.Split('|', 2);
        var typeId = parts[0];
        var settings = CreateDefaultWidgetSettings(typeId);
        if (parts.Length == 2 &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var option))
        {
            settings = typeId switch
            {
                ComponentTypeIds.PlaybackCommand when Enum.IsDefined(typeof(MediaCommandKind), option) =>
                    new CommandWidgetSettings(
                        (MediaCommandKind)option,
                        CommandWidgetSettings.DefaultButtonSizeDip),
                ComponentTypeIds.MediaText when Enum.IsDefined(typeof(MediaTextKind), option) =>
                    new MediaTextWidgetSettings(
                        (MediaTextKind)option,
                        true,
                        option == (int)MediaTextKind.Artist ? 11 : 14,
                        1),
                ComponentTypeIds.Lyrics when Enum.IsDefined(typeof(LyricsDisplayMode), option) =>
                    new LyricsWidgetSettings(
                        (LyricsDisplayMode)option,
                        LyricsTransitionKind.Fade,
                        14,
                        0),
                ComponentTypeIds.WirelessBattery when Enum.IsDefined(typeof(WirelessDeviceCategory), option) =>
                    new WirelessBatteryWidgetSettings(
                        WirelessBatteryMatchMode.ByCategory,
                        (WirelessDeviceCategory)option,
                        null,
                        null,
                        WirelessBatteryDisplayMode.IconAndPercent,
                        MetricDisplaySettings.DefaultFontSizeDip,
                        MetricDisplaySettings.DefaultFontWeight),
                _ => settings
            };
        }

        _layoutPlacementTool = LayoutPlacementTool.Widget(typeId, string.Empty, LayoutSlotKind.Primary);
        _layoutWidgetSettings = settings;
        if (_layoutEditorViewModel is not null)
        {
            _layoutEditorViewModel.ArmedPaletteToken = paletteToken;
        }
        _layoutInteraction.EndDrawing();
        SetLayoutPlacementArmed(true);
        _layoutEditorCanvas?.Focus();
        LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorPlaceWidgetHint");
    }

    private void LayoutEditorCanvas_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not LayoutEditorCanvas canvasHost)
        {
            return;
        }

        _layoutPointerController.HandleMouseLeftButtonDown(
            canvasHost,
            _layoutPlacementTool,
            UpdateLayoutDrawGhost);
        e.Handled = true;
    }

    private void LayoutEditorCanvas_OnMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not LayoutEditorCanvas canvasHost)
        {
            return;
        }

        _layoutPointerController.HandleMouseMove(
            canvasHost,
            _layoutPlacementTool,
            UpdateLayoutDrawGhost,
            UpdateLayoutHoverCell);
        e.Handled = true;
    }

    private void LayoutEditorCanvas_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not LayoutEditorCanvas canvasHost)
        {
            return;
        }

        _layoutPointerController.HandleMouseLeftButtonUp(
            canvasHost,
            _layoutPlacementTool,
            ClearLayoutSelection,
            CommitLayoutPlacement,
            HideLayoutDrawGhost,
            ClearLayoutPlacementTool);

        e.Handled = true;
    }

    private void CommitLayoutPlacement(Canvas canvas, Point point, LayoutPlacementTool tool, bool dragging)
    {
        UpdateLayoutDrawGhost(canvas, point, dragging);
        if (tool.IsContainer)
        {
            CommitContainerPlacement(canvas, point);
        }
        else if (tool.WidgetTypeId is { } typeId)
        {
            CommitWidgetPlacement(canvas, dragging ? _layoutDrawStartDip : point, typeId);
        }
    }

    private void CommitContainerPlacement(Canvas canvas, Point point)
    {
        var candidate = _layoutDrawCandidate;
        var (startX, startY) = LayoutCanvasToCell(_layoutDrawStartDip);
        var (currentX, currentY) = LayoutCanvasToCell(point);
        candidate ??= LayoutGridRect.FromDrag(startX, startY, currentX, currentY);
        var profile = GetLayoutEditorGridProfile();
        var result = LayoutPlacementService.TryCreateContainer(profile, _layoutPlacementTool!, candidate, _componentSettingsMapper);
        HideLayoutDrawGhost(canvas);
        if (!result.Success || result.Updated is null)
        {
            LayoutEditorMessageText.Text = DescribeLayoutFailure(result.Failure);
            return;
        }

        TryApplyLayoutGeometryEdit(current =>
        {
            var currentResult = LayoutPlacementService.TryCreateContainer(current, _layoutPlacementTool!, candidate, _componentSettingsMapper);
            if (!currentResult.Success || currentResult.Updated is null)
            {
                return null;
            }

            var existingIds = current.Containers.Select(item => item.InstanceId).ToHashSet(StringComparer.Ordinal);
            if (currentResult.Updated.Containers.FirstOrDefault(item => !existingIds.Contains(item.InstanceId)) is { } added)
            {
                _layoutEditorSelection = ResolveSelection(currentResult.Updated, added.InstanceId);
            }

            return currentResult.Updated;
        });
    }

    private void CommitWidgetPlacement(Canvas canvas, Point point, string typeId)
    {
        var profile = GetLayoutEditorGridProfile();
        var (cellX, cellY) = LayoutCanvasToCell(point);
        var candidate = _layoutDrawCandidate;
        var owner = ResolveWidgetPlacementOwner(profile, cellX, cellY);
        HideLayoutDrawGhost(canvas);
        if (owner is null)
        {
            LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorPlaceWidgetNeedsContainer");
            return;
        }

        if (candidate is not { } rect)
        {
            LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorAddFailed");
            return;
        }

        var local = new LayoutGridRect(
            rect.X - owner.Value.Bounds.X,
            rect.Y - owner.Value.Bounds.Y,
            rect.Width,
            rect.Height);
        var widget = new LayoutWidgetElement(
            $"widget-{Guid.NewGuid():N}",
            true,
            LayoutGeometry.Auto,
            typeId,
            _layoutWidgetSettings ?? CreateDefaultWidgetSettings(typeId),
            null,
            null,
            null,
            local);
        _layoutEditorSelection = new LayoutEditorSelection(
            widget.InstanceId,
            LayoutEditorNodeKind.Widget,
            owner.Value.ContainerId,
            owner.Value.SlotKind,
            widget);
        if (!TryApplyLayoutGeometryEdit(current =>
                LayoutGridConstraintService.TryAddWidget(
                    current,
                    owner.Value.ContainerId,
                    owner.Value.SlotKind,
                    widget,
                    _componentSettingsMapper).Updated))
        {
            LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorAddFailed");
        }
    }

    internal static (string ContainerId, LayoutGridRect Bounds, LayoutSlotKind SlotKind)?
        ResolvePaletteDropOwner(
            LayoutProfile profile,
            int cellX,
            int cellY,
            Func<LayoutContainerElement, LayoutSlotKind>? visibleSlotResolver = null)
    {
        foreach (var container in profile.Containers.Where(item =>
                     item.Enabled && item.GridBounds is not null))
        {
            var ownerBounds = container.GridBounds!;
            var slotKind = container.ContainerKind == LayoutContainerKind.HoverSwitch
                ? visibleSlotResolver?.Invoke(container) ?? LayoutSlotKind.Primary
                : LayoutSlotKind.Primary;
            var slotBounds = container.GetSlot(slotKind).ResolveBounds(ownerBounds);
            var absoluteBounds = new LayoutGridRect(
                ownerBounds.X + slotBounds.X,
                ownerBounds.Y + slotBounds.Y,
                slotBounds.Width,
                slotBounds.Height);
            if (cellX >= absoluteBounds.X && cellX < absoluteBounds.Right &&
                cellY >= absoluteBounds.Y && cellY < absoluteBounds.Bottom)
            {
                return (container.InstanceId, absoluteBounds, slotKind);
            }
        }

        foreach (var collapse in profile.CollapseContainers.Where(item => item.Enabled))
        {
            var bounds = collapse.GridBounds;
            if (cellX >= bounds.X && cellX < bounds.Right &&
                cellY >= bounds.Y && cellY < bounds.Bottom)
            {
                return (collapse.InstanceId, bounds, LayoutSlotKind.Expanded);
            }
        }

        return null;
    }

    private (string ContainerId, LayoutGridRect Bounds, LayoutSlotKind SlotKind)?
        ResolveWidgetPlacementOwner(LayoutProfile profile, int cellX, int cellY) =>
        ResolvePaletteDropOwner(profile, cellX, cellY, ResolveVisibleSlot);

    private void LayoutEditorCanvas_OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is LayoutEditorCanvas canvasHost)
        {
            _layoutPointerController.HandleMouseLeave(
                canvasHost,
                HideLayoutDrawGhost,
                HideLayoutHoverCell);
        }
    }

    private void LayoutEditorCanvas_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape &&
            sender is LayoutEditorCanvas canvasHost &&
            _layoutPointerController.HandlePreviewKeyDown(
                canvasHost,
                _layoutPlacementTool,
                ClearLayoutPlacementTool,
                HideLayoutDrawGhost,
                () => LayoutEditorMessageText.Text = string.Empty))
        {
            e.Handled = true;
        }
    }

    private void ClearLayoutPlacementTool()
    {
        _layoutInteraction.ClearPlacement();
        _layoutWidgetSettings = null;
        if (_layoutEditorViewModel is not null)
        {
            _layoutEditorViewModel.ArmedPaletteToken = null;
        }
        SetLayoutPlacementArmed(false);
    }

    private void SetLayoutPlacementArmed(bool armed)
    {
        foreach (var surface in _layoutPreviewSurfaces)
        {
            surface.SetDesignPlacementArmed(armed);
        }
    }

    private void ClearLayoutSelection()
    {
        if (_layoutEditorSelection is null)
        {
            return;
        }

        _layoutEditorSelection = null;
        RefreshLayoutEditor();
    }

    private void UpdateLayoutCanvasTranslate(Point translate, double scale)
    {
        _layoutViewportState.Set(translate, scale);
        _layoutCanvasTransform.Children.Clear();
        _layoutCanvasTransform.Children.Add(new TranslateTransform(translate.X, translate.Y));
        _layoutCanvasTransform.Children.Add(new ScaleTransform(scale, scale));
    }

    /// <summary>
    /// 构图已按主体裁剪并把画布静态对位，恒等变换就是元素与方框的最佳匹配；
    /// 此方法仅在首次布局或放弃保留视口时复位到该状态，滚轮缩放与平移仍可用。
    /// The composition is body-clipped with the canvas statically aligned, so the identity
    /// transform already best-fits the elements to the box; this only resets to that state
    /// on first layout, while wheel zoom and panning remain available.
    /// </summary>
    private void CenterLayoutCanvasOnBody(int cell)
    {
        _ = cell;
        if (_layoutViewportState.IsCentered)
        {
            return;
        }

        UpdateLayoutCanvasTranslate(new Point(0, 0), 1);
        _layoutViewportState.MarkCentered();
    }

    private int LayoutEditorCellSize => LayoutGridSettings.Normalize(
        _coordinator.Current.Layout.Get(_layoutEditorProfileKey).Grid).CellSizeDip;

    private (int X, int Y) LayoutCanvasToCell(Point point) =>
        LayoutPointerMapper.ToCell(point, LayoutEditorCellSize, LayoutEditorPaddingCells);

    private void UpdateLayoutDrawGhost(Canvas canvas, Point point, bool dragging)
    {
        if (_layoutPlacementTool is not { } tool)
        {
            return;
        }

        var profile = GetLayoutEditorGridProfile();
        var (startX, startY) = LayoutCanvasToCell(_layoutDrawStartDip);
        var (currentX, currentY) = LayoutCanvasToCell(point);
        var preview = LayoutPlacementPreviewService.Calculate(
            profile,
            tool,
            dragging ? startX : currentX,
            dragging ? startY : currentY,
            currentX,
            currentY,
            _layoutWidgetSettings,
            ResolveVisibleSlot,
            _componentSettingsMapper);
        var rect = preview.Bounds;
        _layoutDrawCandidate = preview.IsValid ? rect : null;

        _layoutOverlay.ShowGhost(canvas, rect, LayoutEditorCellSize, LayoutEditorPaddingCells, preview.IsValid);
    }

    private void UpdateLayoutHoverCell(Canvas canvas, Point point)
    {
        if (_layoutPlacementTool is not null || _layoutPanning || _layoutDrawing)
        {
            HideLayoutHoverCell();
            return;
        }

        var (x, y) = LayoutCanvasToCell(point);
        if (x < 0 || y < 0)
        {
            HideLayoutHoverCell();
            return;
        }

        _layoutOverlay.ShowHoverCell(canvas, x, y, LayoutEditorCellSize, LayoutEditorPaddingCells);
    }

    private void HideLayoutHoverCell()
    {
        _layoutOverlay.HideHoverCell();
    }

    private void HideLayoutDrawGhost(Canvas? canvas)
    {
        _layoutOverlay.HideGhost();
        _layoutDrawCandidate = null;
    }

    private static string DescribeLayoutFailure(LayoutGridFailure failure) => failure switch
    {
        LayoutGridFailure.OutOfGrid => Loc.Get("Settings.Layout.EditorPlaceOutOfGrid"),
        LayoutGridFailure.Overlap => Loc.Get("Settings.Layout.EditorPlaceOverlap"),
        LayoutGridFailure.DisconnectedContainerGraph => Loc.Get("Settings.Layout.EditorPlaceDisconnected"),
        LayoutGridFailure.LastNonCollapseContainer => Loc.Get("Settings.Layout.EditorPlaceLastContainer"),
        _ => Loc.Get("Settings.Layout.EditorPlaceRejected")
    };

    private DragDropEffects ResolveCenterDropEffect(IDataObject data)
    {
        if (data.GetData(NewContainerDragFormat) is string token)
        {
            return token is "static" or "hover" ? DragDropEffects.Copy : DragDropEffects.None;
        }

        if (data.GetData(ExistingContainerDragFormat) is string sourceId)
        {
            var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
            return profile.Containers.Any(container => container.InstanceId == sourceId)
            ? DragDropEffects.Move
            : DragDropEffects.None;
        }

        return DragDropEffects.None;
    }

    private FrameworkElement BuildInlineContainerCard(
        LayoutProfile profile,
        LayoutContainerElement container)
    {
        var isSelected = _layoutEditorSelection?.InstanceId == container.InstanceId;
        var activeSlot = ResolveVisibleSlot(container);
        var target = new LayoutDropTarget(container.InstanceId, activeSlot);
        var content = BuildSlotContent(container, activeSlot, target);
        var titleKey = container.ContainerKind == LayoutContainerKind.HoverSwitch
            ? "Settings.Layout.ContainerHoverSwitch"
            : "Settings.Layout.ContainerStatic";
        var title = container.ContainerKind == LayoutContainerKind.HoverSwitch
            ? $"{Loc.Get(titleKey)} · {GetSlotName(activeSlot)}"
            : Loc.Get(titleKey);
        return CreateContainerCard(
            title,
            container.InstanceId,
            new LayoutEditorSelection(
                container.InstanceId,
                LayoutEditorNodeKind.InlineContainer,
                null,
                activeSlot,
                container),
            content,
            isSelected,
            profile.LayoutMode == PlayerLayoutMode.Vertical ? 126 : 150);
    }

    private Border CreateContainerCard(
        string title,
        string instanceId,
        LayoutEditorSelection selection,
        FrameworkElement content,
        bool selected,
        double minWidth)
    {
        var panel = new StackPanel();
        var header = new TextBlock
        {
            Text = title,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Cursor = Cursors.SizeAll,
            Tag = selection
        };
        header.PreviewMouseLeftButtonDown += LayoutDragSource_OnPreviewMouseLeftButtonDown;
        panel.Children.Add(header);
        panel.Children.Add(content);
        var card = new Border
        {
            MinWidth = minWidth,
            MinHeight = 52,
            Margin = new Thickness(3),
            Padding = new Thickness(6),
            BorderThickness = new Thickness(selected ? 2 : 1),
            CornerRadius = new CornerRadius(5),
            Cursor = Cursors.Hand,
            Tag = selection,
            ToolTip = instanceId,
            Child = panel
        };
        SetDynamicResource(card, Border.BackgroundProperty, "MenuBackgroundBrush");
        SetDynamicResource(
            card,
            Border.BorderBrushProperty,
            selected ? "LayoutEditorAccentBrush" : "MenuBorderBrush");
        card.MouseLeftButtonUp += LayoutVisualNode_OnMouseLeftButtonUp;
        card.AllowDrop = true;
        card.DragOver += LayoutContainerCard_OnDragOver;
        card.Drop += LayoutContainerCard_OnDrop;
        return card;
    }

    private FrameworkElement BuildSlotContent(
        LayoutContainerElement container,
        LayoutSlotKind slotKind,
        LayoutDropTarget target)
    {
        var slot = container.GetSlot(slotKind);
        return BuildSlotContent(slot, target);
    }

    private FrameworkElement BuildSlotContent(LayoutSlot slot, LayoutDropTarget target)
    {
        var panel = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 5, 0, 0)
        };
        foreach (var child in slot.Children)
        {
            if (child is LayoutWidgetElement widget)
            {
                panel.Children.Add(CreateWidgetTile(widget, target));
            }
            else if (child is LayoutContainerElement nested)
            {
                foreach (var nestedWidget in nested.PrimarySlot.Children.OfType<LayoutWidgetElement>())
                {
                    panel.Children.Add(CreateWidgetTile(nestedWidget, target));
                }
            }
        }

        if (panel.Children.Count == 0)
        {
            panel.Children.Add(CreateEmptyHint("Settings.Layout.EditorDropHere"));
        }

        var dropHost = new Border
        {
            MinHeight = 30,
            Padding = new Thickness(3),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            AllowDrop = true,
            Tag = target,
            Child = panel
        };
        SetDynamicResource(dropHost, Border.BorderBrushProperty, "MenuSeparatorBrush");
        dropHost.DragOver += LayoutDropTarget_OnDragOver;
        dropHost.Drop += LayoutDropTarget_OnDrop;
        return dropHost;
    }

    private FrameworkElement CreateWidgetTile(LayoutWidgetElement widget, LayoutDropTarget target)
    {
        var selected = _layoutEditorSelection?.InstanceId == widget.InstanceId;
        var tile = new Button
        {
            Content = GetWidgetTitle(widget),
            Tag = new LayoutEditorSelection(
                widget.InstanceId,
                LayoutEditorNodeKind.Widget,
                target.ContainerId,
                target.SlotKind,
                widget),
            Margin = new Thickness(2),
            Padding = new Thickness(7, 3, 7, 3),
            MinWidth = 44,
            MinHeight = 26,
            Opacity = widget.Enabled ? 1 : 0.45,
            BorderThickness = new Thickness(selected ? 2 : 1),
            Cursor = Cursors.Hand,
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        SetDynamicResource(
            tile,
            Button.BorderBrushProperty,
            selected ? "LayoutEditorAccentBrush" : "MenuBorderBrush");
        tile.PreviewMouseLeftButtonDown += LayoutDragSource_OnPreviewMouseLeftButtonDown;
        tile.Click += LayoutWidgetTile_OnClick;
        return tile;
    }

    private TextBlock CreateEmptyHint(string resourceKey)
    {
        var hint = new TextBlock
        {
            Text = Loc.Get(resourceKey),
            Margin = new Thickness(6),
            FontSize = 10.5,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        SetDynamicResource(hint, TextBlock.ForegroundProperty, "MenuSecondaryTextBrush");
        return hint;
    }

    private void AddInlineContainer(LayoutContainerKind kind)
    {
        TryApplyProfile(profile => LayoutPlacementService.TryAddContainer(profile, kind).Updated);
    }

    private void LayoutPaletteButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string paletteToken })
        {
            return;
        }

        if (TryParseContainerToken(paletteToken, out var kind))
        {
            if (kind == LayoutContainerKind.AutoCollapse)
            {
                AddCollapseContainerFromPalette();
                return;
            }

            // 容器条目进入画布绘制模式，由用户单击/拖动确定网格位置。
            ArmContainerPlacementTool(kind);
            return;
        }

        // 组件条目进入选中工具模式：用户随后在目标容器内点击/拖动放置。
        ArmWidgetPlacementTool(paletteToken);
    }

    private void LayoutEditorOutsidePreview_OnPreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (_layoutPlacementTool is null)
        {
            return;
        }

        ClearLayoutPlacementTool();
        HideLayoutDrawGhost(_layoutEditorCanvas);
        LayoutEditorMessageText.Text = string.Empty;
    }

    private void LayoutDragSource_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _layoutDragStart = e.GetPosition(this);
    }

    private void LayoutPaletteButton_OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Button { Tag: string paletteToken } button || !ShouldBeginDrag(e))
        {
            return;
        }

        // 拖动调色板条目直接放置默认大小：容器用容器格式，组件用组件格式。点击（单击）则由 OnClick 进入画布绘制模式。
        // Dragging a palette entry places it at default size; a plain click arms the canvas placement tool instead.
        if (TryParseContainerToken(paletteToken, out var kind))
        {
            BeginVisualDrag(
                button,
                new DataObject(
                    NewContainerDragFormat,
                    kind == LayoutContainerKind.HoverSwitch ? "hover" : "static"),
                DragDropEffects.Copy);
            return;
        }

        BeginVisualDrag(
            button,
            new DataObject(NewWidgetDragFormat, paletteToken),
            DragDropEffects.Copy);
    }

    private static bool TryParseContainerToken(string token, out LayoutContainerKind kind)
    {
        if (token.StartsWith("container:", StringComparison.Ordinal))
        {
            kind = token.EndsWith("edge", StringComparison.Ordinal)
                ? LayoutContainerKind.AutoCollapse
                : token.EndsWith("hover", StringComparison.Ordinal)
                    ? LayoutContainerKind.HoverSwitch
                    : LayoutContainerKind.Static;
            return true;
        }

        kind = default;
        return false;
    }

    private void AddCollapseContainerFromPalette()
    {
        if (!TryApplyProfile(profile =>
        {
            var updated = LayoutPlacementService.TryAddCollapse(
                profile,
                LayoutEdge.Top,
                GetUnavailableTaskbarEdge()).Updated;
            if (updated is not null)
            {
                var existingIds = profile.CollapseContainers.Select(item => item.InstanceId).ToHashSet(StringComparer.Ordinal);
                if (updated.CollapseContainers.FirstOrDefault(item => !existingIds.Contains(item.InstanceId)) is { } added)
                {
                    _layoutEditorSelection = ResolveSelection(updated, added.InstanceId);
                }
            }

            return updated;
        }))
        {
            LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorAddFailed");
            return;
        }

        RefreshLayoutEditor();
        LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorAddEdgeContainer");
    }

    private void LayoutWidgetTile_OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Button { Tag: LayoutEditorSelection selection } button || !ShouldBeginDrag(e))
        {
            return;
        }

        BeginVisualDrag(
            button,
            new DataObject(ExistingWidgetDragFormat, selection.InstanceId),
            DragDropEffects.Move);
    }

    private void LayoutContainerCard_OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not TextBlock { Tag: LayoutEditorSelection selection } header ||
            selection.Kind == LayoutEditorNodeKind.Widget ||
            !ShouldBeginDrag(e))
        {
            return;
        }

        BeginVisualDrag(
            header,
            new DataObject(ExistingContainerDragFormat, selection.InstanceId),
            DragDropEffects.Move);
    }

    private void LayoutContainerCard_OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(ExistingContainerDragFormat)
            ? DragDropEffects.Move
            : DragDropEffects.None;
        if (e.Effects != DragDropEffects.None)
        {
            e.Handled = true;
        }
    }

    private void LayoutContainerCard_OnDrop(object sender, DragEventArgs e)
    {
        if (sender is Border { Tag: LayoutEditorSelection target } &&
            e.Data.GetData(ExistingContainerDragFormat) is string sourceId)
        {
            TryApplyProfile(profile => LayoutOrderingService.TryReorderTopLevel(
                profile,
                sourceId,
                target.InstanceId,
                out var updated) ? updated : null);
            e.Handled = true;
        }
    }

    private bool ShouldBeginDrag(MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            return false;
        }

        var current = e.GetPosition(this);
        return Math.Abs(current.X - _layoutDragStart.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(current.Y - _layoutDragStart.Y) >= SystemParameters.MinimumVerticalDragDistance;
    }

    /// <summary>
    /// 使用源控件的 VisualBrush 作为拖影，让用户看到实际组件外观而不是文本占位框。
    /// Uses the source control as a VisualBrush drag ghost so users see the real component instead of a text placeholder.
    /// </summary>
    private void BeginVisualDrag(UIElement source, DataObject data, DragDropEffects effects)
    {
        if (_layoutDragPreviewPopup is not null)
        {
            return;
        }

        var width = Math.Clamp(source.RenderSize.Width, 32, 180);
        var height = Math.Clamp(source.RenderSize.Height, 24, 96);
        var dragImage = CaptureDragVisual(source);
        var ghost = new Border
        {
            Width = width,
            Height = height,
            Padding = new Thickness(2),
            Background = Brushes.Transparent,
            Child = dragImage is null
                ? new Border
                {
                    Background = new VisualBrush(source)
                    {
                        Stretch = Stretch.Uniform,
                        Opacity = 0.9
                    }
                }
                : new Image
                {
                    Source = dragImage,
                    Stretch = Stretch.Uniform,
                    SnapsToDevicePixels = true
                },
            BorderThickness = new Thickness(1),
            Opacity = 0.9,
            IsHitTestVisible = false
        };
        SetDynamicResource(ghost, Border.BorderBrushProperty, "LayoutEditorAccentBrush");
        var popup = new Popup
        {
            AllowsTransparency = true,
            IsHitTestVisible = false,
            PlacementTarget = this,
            Placement = PlacementMode.Relative,
            Child = ghost
        };
        _layoutDragPreviewPopup = popup;
        popup.IsOpen = true;
        var previousOverrideCursor = Mouse.OverrideCursor;

        void GiveFeedback(object? sender, GiveFeedbackEventArgs args)
        {
            var point = Mouse.GetPosition(this);
            popup.HorizontalOffset = point.X + 12;
            popup.VerticalOffset = point.Y + 12;
            // Keep WPF's effect cursor so Copy and None remain visible during palette drags.
            args.UseDefaultCursors = true;
            Mouse.OverrideCursor = null;
            args.Handled = true;
        }

        source.GiveFeedback += GiveFeedback;
        try
        {
            DragDrop.DoDragDrop(source, data, effects);
        }
        finally
        {
            source.GiveFeedback -= GiveFeedback;
            Mouse.OverrideCursor = previousOverrideCursor;
            popup.IsOpen = false;
            popup.Child = null;
            _layoutDragPreviewPopup = null;
            HideLayoutDropTarget();
            if (_layoutPreviewDropOverlay is not null)
            {
                _layoutPreviewDropOverlay.Visibility = Visibility.Collapsed;
            }
        }
    }

    internal static BitmapSource? CaptureDragVisual(UIElement source)
    {
        var size = source.RenderSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return null;
        }

        var dpi = VisualTreeHelper.GetDpi(source);
        var bitmap = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(size.Width * dpi.DpiScaleX)),
            Math.Max(1, (int)Math.Ceiling(size.Height * dpi.DpiScaleY)),
            dpi.PixelsPerInchX,
            dpi.PixelsPerInchY,
            PixelFormats.Pbgra32);
        bitmap.Render(source);
        bitmap.Freeze();
        return bitmap;
    }

    private void LayoutDropTarget_OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(NewWidgetDragFormat)
            ? DragDropEffects.Copy
            : e.Data.GetDataPresent(ExistingWidgetDragFormat)
                ? DragDropEffects.Move
                : DragDropEffects.None;
        e.Handled = true;
    }

    private void LayoutDropTarget_OnDrop(object sender, DragEventArgs e)
    {
        if (sender is not Border { Tag: LayoutDropTarget target })
        {
            return;
        }

        ApplyDrop(e, target);
        e.Handled = true;
    }

    private void LayoutVisualEditorHost_OnDragOver(object sender, DragEventArgs e)
    {
        HideLayoutDropTarget();
        var containerEffect = ResolveCenterDropEffect(e.Data);
        var paletteEffect = DragDropEffects.None;
        if (e.Data.GetData(NewWidgetDragFormat) is string paletteToken &&
            TryResolvePaletteDropTarget(e) is { } paletteTarget &&
            CanAddPaletteWidget(paletteToken, paletteTarget))
        {
            paletteEffect = DragDropEffects.Copy;
        }
        var widgetEffect = e.Data.GetData(ExistingWidgetDragFormat) is string widgetId &&
            TryResolveWidgetDrop(e, widgetId, out _, out _)
                ? DragDropEffects.Move
                : DragDropEffects.None;
        e.Effects = containerEffect != DragDropEffects.None
            ? containerEffect
            : paletteEffect != DragDropEffects.None
                ? paletteEffect
                : widgetEffect;
        if (containerEffect != DragDropEffects.None && _layoutPreviewDropOverlay is not null)
        {
            _layoutPreviewDropOverlay.Visibility = Visibility.Visible;
        }
        else if (_layoutPreviewDropOverlay is not null)
        {
            _layoutPreviewDropOverlay.Visibility = Visibility.Collapsed;
        }
        e.Handled = true;
    }

    private void LayoutPreviewDropHost_OnDragEnter(object sender, DragEventArgs e)
    {
        if (ResolveCenterDropEffect(e.Data) != DragDropEffects.None)
        {
            if (_layoutPreviewDropOverlay is not null)
            {
                _layoutPreviewDropOverlay.Visibility = Visibility.Visible;
            }
        }
    }

    private void LayoutPreviewDropHost_OnDragLeave(object sender, DragEventArgs e)
    {
        HideLayoutDropTarget();
        if (_layoutPreviewDropOverlay is not null)
        {
            _layoutPreviewDropOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void LayoutVisualEditorHost_OnDrop(object sender, DragEventArgs e)
    {
        HideLayoutDropTarget();
        if (_layoutPreviewDropOverlay is not null)
        {
            _layoutPreviewDropOverlay.Visibility = Visibility.Collapsed;
        }
        if (e.Data.GetData(NewWidgetDragFormat) is string paletteToken)
        {
            if (TryResolvePaletteDropTarget(e) is { } paletteTarget)
            {
                AddWidgetToTarget(paletteToken, paletteTarget);
            }
            else
            {
                LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorAddFailed");
            }
        }
        else if (e.Data.GetData(NewContainerDragFormat) is string containerToken)
        {
            if (containerToken == "static")
            {
                AddInlineContainer(LayoutContainerKind.Static);
            }
            else if (containerToken == "hover")
            {
                AddInlineContainer(LayoutContainerKind.HoverSwitch);
            }
        }
        else if (e.Data.GetData(ExistingContainerDragFormat) is string sourceId &&
            ResolveAddTarget() is { } target)
        {
            TryApplyProfile(profile => LayoutOrderingService.TryReorderTopLevel(
                profile,
                sourceId,
                target.ContainerId,
                out var updated) ? updated : null);
        }
        else if (e.Data.GetData(ExistingWidgetDragFormat) is string widgetId &&
            TryResolveWidgetDrop(e, widgetId, out var widgetTarget, out var widgetBounds))
        {
            var currentProfile = GetLayoutEditorGridProfile();
            if (IsWidgetAtDropTarget(currentProfile, widgetId, widgetTarget, widgetBounds))
            {
                e.Handled = true;
                return;
            }

            var changed = TryApplyLayoutGeometryEdit(profile => LayoutOrderingService.TryRelocateWidget(
                profile,
                widgetId,
                widgetTarget.ContainerId,
                widgetTarget.SlotKind,
                widgetBounds,
                out var updated,
                _componentSettingsMapper) ? updated : null);
            if (!changed)
            {
                LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorAddFailed");
            }
        }
        e.Handled = true;
    }

    private LayoutDropTarget? TryResolvePaletteDropTarget(DragEventArgs e)
    {
        if (_layoutEditorCanvas is null)
        {
            return null;
        }

        Point pointer;
        try
        {
            pointer = e.GetPosition(_layoutEditorCanvas);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        var profile = GetLayoutEditorGridProfile();
        var (cellX, cellY) = LayoutCanvasToCell(pointer);
        var owner = ResolvePaletteDropOwner(profile, cellX, cellY, ResolveVisibleSlot);
        return owner is { } value
            ? new LayoutDropTarget(value.ContainerId, value.SlotKind)
            : null;
    }

    private bool TryResolveWidgetDrop(
        DragEventArgs e,
        string instanceId,
        out LayoutDropTarget target,
        out LayoutGridRect bounds)
    {
        target = default!;
        bounds = default!;
        if (_layoutEditorCanvas is null)
        {
            return false;
        }

        var profile = GetLayoutEditorGridProfile();
        if (LayoutGridConstraintService.FindAny(profile, instanceId) is not LayoutWidgetElement widget ||
            widget.GridBounds is not { } widgetBounds)
        {
            return false;
        }

        Point pointer;
        try
        {
            pointer = e.GetPosition(_layoutEditorCanvas);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        var (pointerX, pointerY) = LayoutCanvasToCell(pointer);
        var owner = ResolveWidgetPlacementOwner(profile, pointerX, pointerY);
        if (owner is null)
        {
            return false;
        }

        var grid = LayoutGridSettings.Normalize(profile.Grid);
        var grabOffset = e.Data.GetData(ExistingWidgetGrabOffsetFormat) is Point offset
            ? offset
            : new Point(widgetBounds.Width * grid.CellSizeDip / 2d,
                widgetBounds.Height * grid.CellSizeDip / 2d);
        var cell = Math.Max(grid.CellSizeDip, 1);
        var grabX = Math.Clamp((int)Math.Floor(grabOffset.X / cell), 0, Math.Max(widgetBounds.Width - 1, 0));
        var grabY = Math.Clamp((int)Math.Floor(grabOffset.Y / cell), 0, Math.Max(widgetBounds.Height - 1, 0));
        var local = new LayoutGridRect(
            pointerX - grabX - owner.Value.Bounds.X,
            pointerY - grabY - owner.Value.Bounds.Y,
            widgetBounds.Width,
            widgetBounds.Height);
        if (!LayoutGridConstraintService.CanPlaceWidget(
                profile,
                owner.Value.ContainerId,
                owner.Value.SlotKind,
                local,
                instanceId))
        {
            return false;
        }

        target = new LayoutDropTarget(owner.Value.ContainerId, owner.Value.SlotKind);
        bounds = local;
        return true;
    }

    private bool CanAddPaletteWidget(string paletteToken, LayoutDropTarget target)
    {
        var profile = GetLayoutEditorGridProfile();
        var widget = CreatePaletteWidget(paletteToken);
        return LayoutGridConstraintService.TryAddWidget(
            profile,
            target.ContainerId,
            target.SlotKind,
            widget,
            _componentSettingsMapper).Success;
    }

    private bool IsWidgetAtDropTarget(
        LayoutProfile profile,
        string instanceId,
        LayoutDropTarget target,
        LayoutGridRect bounds)
    {
        var selection = ResolveSelection(profile, instanceId);
        return selection?.Model is LayoutWidgetElement { GridBounds: { } currentBounds } &&
            string.Equals(selection.ParentContainerId, target.ContainerId, StringComparison.Ordinal) &&
            selection.SlotKind == target.SlotKind &&
            currentBounds == bounds;
    }

    private void ApplyDrop(DragEventArgs e, LayoutDropTarget target)
    {
        if (e.Data.GetData(NewWidgetDragFormat) is string paletteToken)
        {
            AddWidgetToTarget(paletteToken, target);
            return;
        }

        if (e.Data.GetData(ExistingWidgetDragFormat) is string instanceId &&
            !TryApplyProfile(profile => LayoutOrderingService.TryRelocateWidget(
                profile,
                instanceId,
                target.ContainerId,
                target.SlotKind,
                out var updated,
                _componentSettingsMapper) ? updated : null))
        {
            LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorAddFailed");
        }
    }

    private void AddWidgetToTarget(string paletteToken, LayoutDropTarget target)
    {
        var widget = CreatePaletteWidget(paletteToken);
        _layoutEditorSelection = new LayoutEditorSelection(
            widget.InstanceId,
            LayoutEditorNodeKind.Widget,
            target.ContainerId,
            target.SlotKind,
            widget);
        if (!TryApplyLayoutGeometryEdit(profile => LayoutGridConstraintService.TryAddWidget(
                profile,
                target.ContainerId,
                target.SlotKind,
                widget,
                _componentSettingsMapper).Updated))
        {
            LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorAddFailed");
        }
    }

    private LayoutWidgetElement CreatePaletteWidget(string paletteToken)
    {
        var parts = paletteToken.Split('|', 2);
        var typeId = parts[0];
        var settings = CreateDefaultWidgetSettings(typeId);
        if (parts.Length == 2 &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var option))
        {
            settings = typeId switch
            {
                ComponentTypeIds.PlaybackCommand when Enum.IsDefined(typeof(MediaCommandKind), option) =>
                    new CommandWidgetSettings(
                        (MediaCommandKind)option,
                        CommandWidgetSettings.DefaultButtonSizeDip),
                ComponentTypeIds.MediaText when Enum.IsDefined(typeof(MediaTextKind), option) =>
                    new MediaTextWidgetSettings(
                        (MediaTextKind)option,
                        true,
                        option == (int)MediaTextKind.Artist ? 11 : 14,
                        1),
                ComponentTypeIds.Lyrics when Enum.IsDefined(typeof(LyricsDisplayMode), option) =>
                    new LyricsWidgetSettings(
                        (LyricsDisplayMode)option,
                        LyricsTransitionKind.Fade,
                        14,
                        0),
                ComponentTypeIds.WirelessBattery when Enum.IsDefined(typeof(WirelessDeviceCategory), option) =>
                    new WirelessBatteryWidgetSettings(
                        WirelessBatteryMatchMode.ByCategory,
                        (WirelessDeviceCategory)option,
                        null,
                        null,
                        WirelessBatteryDisplayMode.IconAndPercent,
                        MetricDisplaySettings.DefaultFontSizeDip,
                        MetricDisplaySettings.DefaultFontWeight),
                _ => settings
            };
        }

        return new LayoutWidgetElement(
            $"widget-{Guid.NewGuid():N}",
            true,
            LayoutGeometry.Auto,
            typeId,
            settings);
    }

    private void LayoutVisualNode_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: LayoutEditorSelection selection })
        {
            SelectLayoutNode(selection);
            e.Handled = true;
        }
    }

    private void LayoutWidgetTile_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LayoutEditorSelection selection })
        {
            SelectLayoutNode(selection);
            e.Handled = true;
        }
    }

    private void SelectLayoutNode(LayoutEditorSelection selection)
    {
        if (_hasSkinPreview &&
            !string.Equals(_skinPreviewInstanceId, selection.InstanceId, StringComparison.Ordinal))
        {
            ClearSkinPreview();
        }
        _layoutEditorSelection = selection;
        SelectLayoutViewModelNode(selection.InstanceId);
        RefreshLayoutEditor();
    }

    private void LayoutSlotComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 属性面板不再提供“离开时/展开内容”槽位切换按钮；该交互由画布上的悬停标签替代。
    }

    private void RefreshSlotOptions()
    {
        // 槽位切换按钮已从属性面板移除；此方法保留为空，避免改动 RefreshLayoutEditor 的调用点。
    }

    private void LayoutRemoveButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_layoutEditorSelection is null)
        {
            return;
        }

        DeleteLayoutSelection(_layoutEditorSelection);
    }

    private void LayoutToggleButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_layoutEditorSelection is not { } selection)
        {
            return;
        }

        var enabled = selection.Model switch
        {
            LayoutElement element => element.Enabled,
            LayoutCollapseContainer edge => edge.Enabled,
            _ => true
        };
        TryApplyProfile(profile => LayoutGridConstraintService.TrySetEnabled(
            profile,
            selection.InstanceId,
            !enabled).Updated);
    }

    private void LayoutResetProfileButton_OnClick(object sender, RoutedEventArgs e)
    {
        var current = _coordinator.Current;
        var profile = current.Layout.Get(_layoutEditorProfileKey);
        var defaults = LayoutDefaultTemplates.LoadDocument()
            .Get(_layoutEditorProfileKey);
        if (profile == defaults)
        {
            return;
        }

        ShowLayoutResetProfilePopup();
    }

    private void ShowLayoutResetProfilePopup()
    {
        var prompt = new TextBlock
        {
            Text = Loc.Get("Settings.Layout.EditorResetProfilePrompt"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
            MaxWidth = 280
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancelButton = new Button
        {
            Content = Loc.Get("Settings.Layout.EditorResetProfileCancel"),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        var confirmButton = new Button
        {
            Content = Loc.Get("Settings.Layout.EditorResetProfileConfirm"),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        cancelButton.Click += (_, _) => CloseLayoutResetProfilePopup();
        confirmButton.Click += (_, _) => ConfirmLayoutResetProfile();
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(confirmButton);

        var content = new StackPanel();
        content.Children.Add(prompt);
        content.Children.Add(buttons);
        var frame = new Border
        {
            Width = 310,
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = content,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 12,
                ShadowDepth = 2,
                Opacity = 0.22
            }
        };
        SetDynamicResource(frame, Border.BackgroundProperty, "MenuBackgroundBrush");
        SetDynamicResource(frame, Border.BorderBrushProperty, "MenuBorderBrush");

        CloseLayoutResetProfilePopup();
        _layoutResetProfilePopup = new Popup
        {
            PlacementTarget = LayoutResetProfileButton,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = frame
        };
        _layoutResetProfilePopup.IsOpen = true;
    }

    private void CloseLayoutResetProfilePopup()
    {
        if (_layoutResetProfilePopup is not null)
        {
            _layoutResetProfilePopup.IsOpen = false;
            _layoutResetProfilePopup = null;
        }
    }

    private void ConfirmLayoutResetProfile()
    {
        CloseLayoutResetProfilePopup();
        var current = _coordinator.Current;
        var profile = current.Layout.Get(_layoutEditorProfileKey);
        var defaults = LayoutDefaultTemplates.LoadDocument()
            .Get(_layoutEditorProfileKey);
        if (profile == defaults)
        {
            return;
        }

        TryApplyProfile(_ =>
        {
            _layoutEditorSelection = null;
            return defaults;
        });
    }

    private void LayoutUndoButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_layoutEditorViewModel?.CanUndo != true)
        {
            return;
        }

        if (_layoutEditorHostControl is { } editorHost)
        {
            editorHost.RunWithPreviewContentPreserved(() => _layoutEditorViewModel.UndoCommand.Execute(null));
        }
        else
        {
            _layoutEditorViewModel.UndoCommand.Execute(null);
        }

        PopulateLayoutEditorOptions();
        RefreshLayoutEditor();
    }

    private void LayoutRedoButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_layoutEditorViewModel?.CanRedo != true)
        {
            return;
        }

        if (_layoutEditorHostControl is { } editorHost)
        {
            editorHost.RunWithPreviewContentPreserved(() => _layoutEditorViewModel.RedoCommand.Execute(null));
        }
        else
        {
            _layoutEditorViewModel.RedoCommand.Execute(null);
        }

        PopulateLayoutEditorOptions();
        RefreshLayoutEditor();
    }

    private void LayoutEditorPage_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _layoutPlacementTool is not null)
        {
            ClearLayoutPlacementTool();
            if (_layoutEditorCanvas is not null)
            {
                HideLayoutDrawGhost(_layoutEditorCanvas);
            }
            LayoutEditorMessageText.Text = string.Empty;
            e.Handled = true;
            return;
        }

        if (IsTextInputFocused(Keyboard.FocusedElement))
        {
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z)
        {
            if (_layoutEditorViewModel?.CanUndo == true)
            {
                LayoutUndoButton_OnClick(this, new RoutedEventArgs());
            }
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y)
        {
            if (_layoutEditorViewModel?.CanRedo == true)
            {
                LayoutRedoButton_OnClick(this, new RoutedEventArgs());
            }
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.None &&
            e.Key == Key.Delete &&
            _layoutEditorSelection is { } deleteSelection)
        {
            DeleteLayoutSelection(deleteSelection);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.None &&
            e.Key is Key.Left or Key.Right or Key.Up or Key.Down &&
            _layoutEditorSelection is { } moveSelection)
        {
            var (deltaX, deltaY) = e.Key switch
            {
                Key.Left => (-1, 0),
                Key.Right => (1, 0),
                Key.Up => (0, -1),
                _ => (0, 1)
            };
            TryApplyLayoutGeometryEdit(profile =>
                LayoutGridConstraintService.TryMove(
                    profile,
                    moveSelection.InstanceId,
                    deltaX,
                    deltaY,
                    _componentSettingsMapper,
                    expandWidgetOwner: true).Updated);
            e.Handled = true;
        }
    }

    private static bool IsTextInputFocused(IInputElement? element)
    {
        for (var current = element as DependencyObject;
             current is not null;
             current = current is Visual ? VisualTreeHelper.GetParent(current) : null)
        {
            if (current is TextBoxBase or PasswordBox ||
                current is ComboBox { IsDropDownOpen: true })
            {
                return true;
            }
        }
        return false;
    }

    private bool TryApplyProfile(Func<LayoutProfile, LayoutProfile?> edit) =>
        TryApplyProfileCore(edit, refreshEditor: true);

    private bool TryApplyProfileCore(Func<LayoutProfile, LayoutProfile?> edit, bool refreshEditor)
    {
        var current = _coordinator.Current.Layout;
        var profile = current.Get(_layoutEditorProfileKey);
        var updated = edit(profile);
        if (updated is null || updated == profile)
        {
            return false;
        }

        if (_layoutEditorViewModel is null ||
            _layoutEditorViewModel.ProfileKey != _layoutEditorProfileKey ||
            (!ReferenceEquals(current, _lastEditorSyncedDocument) &&
             _layoutEditorViewModel.Session.Document != current))
        {
            var preservedCategoryIndex = _layoutEditorViewModel?.SelectedCategoryIndex ?? 0;
            var preservedArmedToken = _layoutEditorViewModel?.ArmedPaletteToken;
            _layoutEditorViewModel?.Dispose();
            _layoutEditorViewModel = CreateLayoutEditorViewModel(current);
            _layoutEditorViewModel.SelectedCategoryIndex = preservedCategoryIndex;
            _layoutEditorViewModel.ArmedPaletteToken = preservedArmedToken;
            _lastEditorSyncedDocument = current;
            _layoutEditorSession = _layoutEditorViewModel.Session;
            // Normalization can replace the persisted document after a commit.
            // Rebind the preview too; otherwise a state switch renders the old session.
            SelectLayoutViewModelNode(_layoutEditorSelection?.InstanceId);
            LayoutEditorPage.DataContext = _layoutEditorViewModel;
            if (_layoutEditorHostControl is { } editorHost)
            {
                editorHost.RunWithPreviewContentPreserved(() =>
                {
                    editorHost.DataContext = _layoutEditorViewModel;
                    editorHost.Session = _layoutEditorSession;
                });
            }
        }

        var applied = false;
        if (_layoutEditorHostControl is { } hostControl)
        {
            hostControl.RunWithPreviewContentPreserved(() =>
            {
                applied = _layoutEditorViewModel.TryApply(document =>
                    LayoutDocumentNormalizer.Normalize(document.WithProfile(updated)));
            });
        }
        else
        {
            applied = _layoutEditorViewModel.TryApply(document =>
                LayoutDocumentNormalizer.Normalize(document.WithProfile(updated)));
        }

        if (!applied)
        {
            return false;
        }

        if (refreshEditor)
        {
            PopulateLayoutEditorOptions();
            RefreshLayoutEditor();
        }

        return true;
    }

    private LayoutEditorViewModel CreateLayoutEditorViewModel(LayoutDocument document)
    {
        var viewModel = new LayoutEditorViewModel(
            document,
            registry: _componentRegistry,
            localize: Loc.Get,
            profileKey: _layoutEditorProfileKey,
            settingsMapper: _componentSettingsMapper,
            isComponentAvailable: IsComponentAvailable);
        viewModel.DocumentChanged += LayoutEditorViewModel_OnDocumentChanged;
        return viewModel;
    }

    private void LayoutEditorViewModel_OnDocumentChanged(
        object? sender,
        LayoutDocumentChangedEventArgs e)
    {
        if (_coordinator.Current.Layout != e.Current)
        {
            _isApplyingEditorDocumentChange = true;
            try
            {
                TryUpdate(() => _coordinator.UpdateLayout(e.Current));
                _lastEditorSyncedDocument = _coordinator.Current.Layout;
            }
            finally
            {
                _isApplyingEditorDocumentChange = false;
            }
        }
    }

    private void RefreshSelectionText()
    {
        LayoutEditorSelectionText.Text = _layoutEditorSelection?.Model switch
        {
            LayoutWidgetElement widget => GetWidgetTitle(widget),
            LayoutSlot => GetPreviewSlotTitle(_layoutEditorSelection.SlotKind, key => Loc.Get(key)),
            LayoutContainerElement { ContainerKind: LayoutContainerKind.HoverSwitch } =>
                Loc.Get("Settings.Layout.EditorLeaveContent"),
            LayoutContainerElement => Loc.Get("Settings.Layout.ContainerStatic"),
            LayoutCollapseContainer edge => $"{Loc.Get("Settings.Layout.ContainerAutoCollapse")} · {GetEdgeName(edge.Attachment.AttachmentSide)}",
            _ => Loc.Get("Settings.Layout.EditorNoSelection")
        };
    }

    private string ResolveLayoutSelectionLabel(object model) => model switch
    {
        LayoutWidgetElement widget => GetWidgetTitle(widget),
        LayoutSlot slot => slot.SlotId switch
        {
            "secondary" => Loc.Get("Settings.Layout.EditorNearContent"),
            "triggered" => Loc.Get("Settings.Layout.EditorTriggeredContent"),
            "expanded" => Loc.Get("Settings.Layout.EditorExpandedContent"),
            _ => Loc.Get("Settings.Layout.EditorLeaveContent")
        },
        LayoutContainerElement { ContainerKind: LayoutContainerKind.HoverSwitch } =>
            Loc.Get("Settings.Layout.EditorLeaveContent"),
        LayoutContainerElement => Loc.Get("Settings.Layout.ContainerStatic"),
        LayoutCollapseContainer edge => $"{Loc.Get("Settings.Layout.ContainerAutoCollapse")} · {GetEdgeName(edge.Attachment.AttachmentSide)}",
        _ => Loc.Get("Settings.Layout.EditorNoSelection")
    };

    private void RefreshLayoutProperties()
    {
        if (LayoutPropertyHost is null)
        {
            return;
        }

        _layoutPropertySyncing = true;
        _activeSliderBadgeRows = [];
        try
        {
            var panel = new StackPanel();
            switch (_layoutEditorSelection?.Model)
            {
                case LayoutWidgetElement widget:
                    AddWidgetProperties(panel, widget);
                    break;
                case LayoutContainerElement container:
                    AddInlineContainerProperties(panel, container);
                    break;
                case LayoutSlot slot:
                    AddSlotProperties(panel, slot);
                    break;
                case LayoutCollapseContainer edge:
                    AddEdgeContainerProperties(panel, edge);
                    break;
                default:
                    panel.Children.Add(CreateEmptyHint("Settings.Layout.EditorNoSelection"));
                    break;
            }

            if (_activeSliderBadgeRows.Count > 0)
            {
                var uniformWidth = _activeSliderBadgeRows.Max(entry => entry.RequiredWidth);
                foreach (var entry in _activeSliderBadgeRows)
                {
                    entry.Badge.Width = uniformWidth;
                }
            }

            LayoutPropertyHost.Child = panel;
        }
        finally
        {
            _activeSliderBadgeRows = null;
            _layoutPropertySyncing = false;
        }
    }

    private void AddWidgetProperties(StackPanel panel, LayoutWidgetElement widget)
    {
        var resetButton = new Button
        {
            Content = Loc.Get("Settings.Layout.PropertyResetDefault"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 8),
            Style = TryFindResource("SettingsActionButtonStyle") as Style,
            ToolTip = Loc.Get("Settings.Layout.PropertyResetDefaultHint")
        };
        resetButton.Click += (_, _) => ResetWidgetProperties(widget);
        panel.Children.Add(resetButton);
        if (EnableComponentSkinEditor)
        {
            AddSkinRow(panel, widget);
        }

        switch (widget.Settings)
        {
            case ArtworkWidgetSettings artwork:
                AddEnumRow(
                    panel,
                    "Settings.Layout.PropertyArtworkNoMediaIconStyle",
                    artwork.NoMediaIconStyle,
                    new Dictionary<ArtworkPlaceholderIconStyle, string>
                    {
                        [ArtworkPlaceholderIconStyle.StarTrail] = "Settings.Layout.PropertyArtworkIconStarTrail",
                        [ArtworkPlaceholderIconStyle.MusicNote] = "Settings.Layout.PropertyArtworkIconMusicNote"
                    },
                    value => UpdateWidget(widget, current => ((ArtworkWidgetSettings)current) with { NoMediaIconStyle = value }));
                AddCheckRow(panel, "Settings.Layout.PropertyArtworkOpenSource", artwork.OpenSourceOnClick,
                    value => UpdateWidget(widget, current => ((ArtworkWidgetSettings)current) with { OpenSourceOnClick = value }));
                AddSliderRow(panel, "Settings.Layout.PropertyArtworkRadius", artwork.CornerRadiusDip, 0, 32,
                    value => UpdateWidget(widget, current => ((ArtworkWidgetSettings)current) with { CornerRadiusDip = value }),
                    FormatDip);
                AddCheckRow(panel, "Settings.Layout.PropertyArtworkFullFrame", artwork.FullFrame,
                    value => UpdateWidget(widget, current => ((ArtworkWidgetSettings)current with { FullFrame = value })),
                    "Settings.Layout.PropertyArtworkFullFrameHint");
                break;
            case MediaTextWidgetSettings text:
                if (widget.TypeId == ComponentTypeIds.MediaText)
                {
                    AddEnumRow(panel, "Settings.Layout.PropertyTextKind", text.TextKind,
                        new Dictionary<MediaTextKind, string>
                        {
                            [MediaTextKind.Title] = "Settings.Layout.PropertyTextTitle",
                            [MediaTextKind.Artist] = "Settings.Layout.PropertyTextArtist",
                            [MediaTextKind.Source] = "Settings.Layout.PropertyTextSource",
                            [MediaTextKind.TitleAndArtist] = "Settings.Layout.PropertyTextTitleAndArtist"
                        },
                        value => UpdateWidget(widget, current => ((MediaTextWidgetSettings)current) with { TextKind = value }));
                }
                AddSliderRow(panel, "Settings.Layout.PropertyFontSize", text.FontSizeDip, 6, 72,
                    value => UpdateWidget(widget, current => ((MediaTextWidgetSettings)current) with { FontSizeDip = value }),
                    FormatDip);
                var advancedText = new StackPanel();
                if (text.TextKind != MediaTextKind.TitleAndArtist)
                {
                    advancedText.Children.Add(CreateEmptyHint("Settings.Layout.PropertyMaxLinesHint"));
                    AddSliderRow(advancedText, "Settings.Layout.PropertyMaxLines", text.MaxLines, 1, 2,
                        value => UpdateWidget(widget, current => ((MediaTextWidgetSettings)current) with { MaxLines = value }),
                        FormatLineCount);
                    AddCheckRow(advancedText, "Settings.Layout.PropertyMarquee", text.EnableMarquee,
                        value => UpdateWidget(widget, current => ((MediaTextWidgetSettings)current) with { EnableMarquee = value }));
                }
                if (advancedText.Children.Count > 0)
                {
                    panel.Children.Add(new Expander
                    {
                        Header = Loc.Get("Settings.Layout.EditorAdvancedText"),
                        Margin = new Thickness(0, 8, 0, 0),
                        IsExpanded = false,
                        Style = TryFindResource("LayoutEditorExpanderStyle") as Style,
                        Content = advancedText
                    });
                }
                break;
            case LyricsWidgetSettings lyrics:
                AddCheckRow(
                    panel,
                    "Settings.Layout.PropertyLyricsArcScroll",
                    lyrics.EnableArcScroll,
                    value => UpdateWidget(widget, current =>
                        ((LyricsWidgetSettings)current) with { EnableArcScroll = value }));
                AddEnumRow(
                    panel,
                    "Settings.Layout.PropertyLyricsDisplayMode",
                    lyrics.DisplayMode,
                    new Dictionary<LyricsDisplayMode, string>
                    {
                        [LyricsDisplayMode.CurrentLine] = "Settings.Layout.PropertyLyricsCurrentLine",
                        [LyricsDisplayMode.CurrentAndNext] = "Settings.Layout.PropertyLyricsCurrentAndNext",
                        [LyricsDisplayMode.FloatingThreeLine] = "Settings.Layout.PropertyLyricsFloatingThreeLine"
                    },
                    value => UpdateWidget(widget, current =>
                        ((LyricsWidgetSettings)current) with { DisplayMode = value }));
                AddEnumRow(
                    panel,
                    "Settings.Layout.PropertyLyricsTransition",
                    lyrics.Transition,
                    new Dictionary<LyricsTransitionKind, string>
                    {
                        [LyricsTransitionKind.Fade] = "Settings.Layout.PropertyLyricsFade",
                        [LyricsTransitionKind.SlideUp] = "Settings.Layout.PropertyLyricsSlideUp"
                    },
                    value => UpdateWidget(widget, current =>
                        ((LyricsWidgetSettings)current) with { Transition = value }));
                AddSliderRow(
                    panel,
                    "Settings.Layout.PropertyFontSize",
                    lyrics.FontSizeDip,
                    6,
                    72,
                    value => UpdateWidget(widget, current =>
                        ((LyricsWidgetSettings)current) with { FontSizeDip = value }),
                    FormatDip);
                AddSliderRow(
                    panel,
                    "Settings.Layout.PropertyLyricsOffset",
                    lyrics.OffsetMilliseconds,
                    -10_000,
                    10_000,
                    value => UpdateWidget(widget, current =>
                        ((LyricsWidgetSettings)current) with { OffsetMilliseconds = value }),
                    value => Loc.Get("Settings.Layout.UnitMilliseconds", value));
                break;
            case CommandWidgetSettings command:
                AddEnumRow(panel, "Settings.Layout.PropertyCommand", command.Command,
                    Enum.GetValues<MediaCommandKind>().ToDictionary(value => value, GetCommandOptionKey),
                    value => UpdateWidget(widget, current => ((CommandWidgetSettings)current) with { Command = value }));
                AddSliderRow(panel, "Settings.Layout.PropertyButtonSize", command.ButtonSizeDip, 20, 96,
                    value => UpdateWidget(widget, current => ((CommandWidgetSettings)current) with { ButtonSizeDip = value }),
                    FormatDip);
                break;
            case MetricsWidgetSettings metrics:
                AddEnumRow(panel, "Settings.Layout.PropertyMetric", metrics.Metric,
                    Enum.GetValues<MetricKind>().ToDictionary(value => value, GetMetricOptionKey),
                     value => UpdateWidget(widget, current => ((MetricsWidgetSettings)current) with
                     {
                         Metric = value,
                         CycleMetrics = [value]
                     }));
                AddSliderRow(panel, "Settings.Layout.PropertyFontSize", metrics.FontSizeDip,
                    MetricDisplaySettings.MinFontSizeDip, MetricDisplaySettings.MaxFontSizeDip,
                    value => UpdateWidget(widget, current => ((MetricsWidgetSettings)current) with { FontSizeDip = value }),
                    FormatDip);
                AddSliderRow(panel, "Settings.Layout.PropertyFontWeight", metrics.FontWeight,
                    MetricDisplaySettings.MinFontWeight, MetricDisplaySettings.MaxFontWeight,
                    value => UpdateWidget(widget, current => ((MetricsWidgetSettings)current) with { FontWeight = value }),
                    FormatFontWeight,
                    FontWeightMeasurementSamples);
                AddSliderRow(panel, "Settings.Layout.PropertyRefresh", metrics.RefreshIntervalMilliseconds, 250, 30_000,
                    value => UpdateWidget(widget, current => ((MetricsWidgetSettings)current) with { RefreshIntervalMilliseconds = value }),
                    value => Loc.Get("Settings.Layout.UnitMilliseconds", value));
                AddCheckRow(panel, "Settings.Layout.PropertyOpenTaskManager", metrics.OpenTaskManagerOnClick,
                    value => UpdateWidget(widget, current => ((MetricsWidgetSettings)current) with { OpenTaskManagerOnClick = value }));
                break;
            case DedicatedMetricWidgetSettings metric:
                AddSliderRow(panel, "Settings.Layout.PropertyFontSize", metric.FontSizeDip,
                    MetricDisplaySettings.MinFontSizeDip, MetricDisplaySettings.MaxFontSizeDip,
                    value => UpdateWidget(widget, current => ((DedicatedMetricWidgetSettings)current) with { FontSizeDip = value }),
                    FormatDip);
                AddSliderRow(panel, "Settings.Layout.PropertyFontWeight", metric.FontWeight,
                    MetricDisplaySettings.MinFontWeight, MetricDisplaySettings.MaxFontWeight,
                    value => UpdateWidget(widget, current => ((DedicatedMetricWidgetSettings)current) with { FontWeight = value }),
                    FormatFontWeight,
                    FontWeightMeasurementSamples);
                AddSliderRow(panel, "Settings.Layout.PropertyRefresh", metric.RefreshIntervalMilliseconds, 250, 30_000,
                    value => UpdateWidget(widget, current => ((DedicatedMetricWidgetSettings)current) with { RefreshIntervalMilliseconds = value }),
                    value => Loc.Get("Settings.Layout.UnitMilliseconds", value));
                AddCheckRow(panel, "Settings.Layout.PropertyOpenTaskManager", metric.OpenTaskManagerOnClick,
                    value => UpdateWidget(widget, current => ((DedicatedMetricWidgetSettings)current) with { OpenTaskManagerOnClick = value }));
                break;
            case SpectrumWidgetSettings spectrum:
                AddSliderRow(panel, "Settings.Layout.PropertyBandCount", spectrum.BandCount, 1, AudioMonitorService.BandCount,
                    value => UpdateWidget(widget, current => ((SpectrumWidgetSettings)current) with { BandCount = value }),
                    FormatBandCount);
                AddSliderRow(panel, "Settings.Layout.PropertyRefreshRate", spectrum.RefreshRateHz, 5, 30,
                    value => UpdateWidget(widget, current => ((SpectrumWidgetSettings)current) with { RefreshRateHz = value }),
                    value => Loc.Get("Settings.Layout.UnitHertz", value));
                AddSliderRow(panel, "Settings.Layout.PropertySensitivity", spectrum.SensitivityPercent, 1, 400,
                    value => UpdateWidget(widget, current => ((SpectrumWidgetSettings)current) with { SensitivityPercent = value }),
                    value => Loc.Get("Settings.Layout.UnitPercent", value));
                break;
            case SeparatorWidgetSettings separator:
                AddSliderRow(panel, "Settings.Layout.PropertyThickness", separator.ThicknessDip, 1, 8,
                    value => UpdateWidget(widget, current => ((SeparatorWidgetSettings)current) with { ThicknessDip = value }),
                    FormatDip);
                AddSliderRow(panel, "Settings.Layout.PropertyLength", separator.LengthDip, 4, 256,
                    value => UpdateWidget(widget, current => ((SeparatorWidgetSettings)current) with { LengthDip = value }),
                    FormatDip);
                break;
            case WirelessBatteryWidgetSettings battery:
                AddEnumRow(panel, "Settings.Layout.PropertyBatteryMatchMode", battery.MatchMode,
                    new Dictionary<WirelessBatteryMatchMode, string>
                    {
                        [WirelessBatteryMatchMode.ByCategory] = "Settings.Layout.PropertyBatteryMatchByCategory",
                        [WirelessBatteryMatchMode.SpecificDevice] = "Settings.Layout.PropertyBatteryMatchSpecificDevice"
                    },
                    value => UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { MatchMode = value }));
                if (battery.MatchMode == WirelessBatteryMatchMode.ByCategory)
                {
                    AddEnumRow(panel, "Settings.Layout.PropertyBatteryCategory", battery.DeviceCategory,
                        Enum.GetValues<WirelessDeviceCategory>().ToDictionary(c => c, GetWirelessDeviceCategoryKey),
                        value => UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { DeviceCategory = value }));
                }
                else
                {
                    AddWirelessDeviceSelectorRow(panel, widget, battery);
                }
                AddEnumRow(panel, "Settings.Layout.PropertyBatteryDisplayMode", battery.DisplayMode,
                    new Dictionary<WirelessBatteryDisplayMode, string>
                    {
                        [WirelessBatteryDisplayMode.IconAndPercent] = "Settings.Layout.PropertyBatteryDisplayIconAndPercent",
                        [WirelessBatteryDisplayMode.IconOnly] = "Settings.Layout.PropertyBatteryDisplayIconOnly",
                        [WirelessBatteryDisplayMode.PercentOnly] = "Settings.Layout.PropertyBatteryDisplayPercentOnly"
                    },
                    value => UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { DisplayMode = value }));
                if (battery.DisplayMode != WirelessBatteryDisplayMode.PercentOnly)
                {
                    AddEnumRow(panel, "Settings.Layout.PropertyBatteryStyle", battery.IconStyle,
                        Enum.GetValues<WirelessBatteryIconStyle>().ToDictionary(style => style,
                            style => $"Settings.Layout.PropertyBatteryStyle{style}"),
                        value => UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { IconStyle = value }));
                }
                AddSliderRow(panel, "Settings.Layout.PropertyFontSize", battery.FontSizeDip,
                    MetricDisplaySettings.MinFontSizeDip, MetricDisplaySettings.MaxFontSizeDip,
                    value => UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { FontSizeDip = value }),
                    FormatDip);
                AddSliderRow(panel, "Settings.Layout.PropertyFontWeight", battery.FontWeight,
                    MetricDisplaySettings.MinFontWeight, MetricDisplaySettings.MaxFontWeight,
                    value => UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with { FontWeight = value }),
                    FormatFontWeight,
                    FontWeightMeasurementSamples);
                break;
        }
    }

    private void AddWirelessDeviceSelectorRow(
        Panel panel,
        LayoutWidgetElement widget,
        WirelessBatteryWidgetSettings battery)
    {
        var row = CreatePropertyRow("Settings.Layout.PropertyBatteryDevice");
        var host = new Grid();
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var combo = new ComboBox { MinWidth = 0 };
        var devices = _wirelessBatteryPluginService.GetKnownDevices().ToList();
        if (!string.IsNullOrWhiteSpace(battery.TargetDeviceKey) &&
            devices.All(d => !string.Equals(d.Key, battery.TargetDeviceKey, StringComparison.OrdinalIgnoreCase)))
        {
            devices.Add(new KnownWirelessDeviceItem(
                battery.TargetDeviceKey!,
                string.IsNullOrWhiteSpace(battery.TargetDeviceName) ? battery.TargetDeviceKey! : battery.TargetDeviceName!,
                string.Empty,
                "other",
                IsCurrentlyPresent: false));
        }

        var selectedIndex = -1;
        if (devices.Count == 0)
        {
            combo.Items.Add(new ComboBoxItem
            {
                Content = Loc.Get("Settings.Layout.PropertyBatteryNoDetectedDevices"),
                IsEnabled = false
            });
            selectedIndex = 0;
        }
        else
        {
            foreach (var device in devices)
            {
                var label = device.IsCurrentlyPresent
                    ? (string.IsNullOrWhiteSpace(device.Via) ? device.Name : $"{device.Name} ({device.Via})")
                    : $"{device.Name} ({Loc.Get("Main.Plugin.WirelessBatteryOffline")})";
                var item = new ComboBoxItem
                {
                    Content = label,
                    Tag = device
                };
                if (!string.IsNullOrWhiteSpace(battery.TargetDeviceKey) &&
                    string.Equals(device.Key, battery.TargetDeviceKey, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = combo.Items.Count;
                }
                combo.Items.Add(item);
            }

            if (selectedIndex < 0)
            {
                // A real selection must commit even when there is only one device.
                combo.Items.Insert(0, new ComboBoxItem
                {
                    Content = Loc.Get("Settings.Layout.PropertyBatterySelectDevice"),
                    IsEnabled = false
                });
                selectedIndex = 0;
            }
        }

        combo.SelectedIndex = selectedIndex;
        combo.SelectionChanged += (_, _) =>
        {
            if (!_layoutPropertySyncing && combo.SelectedItem is ComboBoxItem { Tag: KnownWirelessDeviceItem selected })
            {
                UpdateWidget(widget, current => ((WirelessBatteryWidgetSettings)current) with
                {
                    TargetDeviceKey = selected.Key,
                    TargetDeviceName = selected.Name
                });
            }
        };
        Grid.SetColumn(combo, 0);
        combo.HorizontalAlignment = HorizontalAlignment.Stretch;
        host.Children.Add(combo);

        var refreshButton = new Button
        {
            Content = "\uE72C",
            Width = 28,
            Height = 28,
            Margin = new Thickness(4, 0, 0, 0),
            Padding = new Thickness(0),
            ToolTip = Loc.Get("Main.Plugin.MenuRescan"),
            FontFamily = TryFindResource("AppIconFontFamily") as FontFamily,
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        refreshButton.Click += async (_, _) => await _wirelessBatteryPluginService.RequestRefreshAsync(rescan: true);
        Grid.SetColumn(refreshButton, 1);
        host.Children.Add(refreshButton);

        Grid.SetColumn(host, 1);
        row.Children.Add(host);
        panel.Children.Add(row);
    }

    private static string GetWirelessDeviceCategoryKey(WirelessDeviceCategory category) => category switch
    {
        WirelessDeviceCategory.Mouse => "Settings.Layout.PropertyBatteryCategoryMouse",
        WirelessDeviceCategory.Headset => "Settings.Layout.PropertyBatteryCategoryHeadset",
        WirelessDeviceCategory.Earbuds => "Settings.Layout.PropertyBatteryCategoryEarbuds",
        WirelessDeviceCategory.Keyboard => "Settings.Layout.PropertyBatteryCategoryKeyboard",
        WirelessDeviceCategory.Gamepad => "Settings.Layout.PropertyBatteryCategoryGamepad",
        WirelessDeviceCategory.Speaker => "Settings.Layout.PropertyBatteryCategorySpeaker",
        WirelessDeviceCategory.Microphone => "Settings.Layout.PropertyBatteryCategoryMicrophone",
        WirelessDeviceCategory.Phone => "Settings.Layout.PropertyBatteryCategoryPhone",
        _ => "Settings.Layout.PropertyBatteryCategoryAny"
    };

    private void AddInlineContainerProperties(StackPanel panel, LayoutContainerElement container)
    {
        var resetButton = new Button
        {
            Content = Loc.Get("Settings.Layout.PropertyResetContainerDefault"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 8),
            Style = TryFindResource("SettingsActionButtonStyle") as Style,
            ToolTip = Loc.Get("Settings.Layout.PropertyResetContainerDefaultHint")
        };
        resetButton.Click += (_, _) => ResetInlineContainerProperties(container);
        panel.Children.Add(resetButton);

        if (EnableContainerAlignmentEditor)
        {
            AddEnumRow(
                panel,
                "Settings.Layout.PropertyAlignment",
                container.ContentAlignment,
                new Dictionary<LayoutContentAlignment, string>
                {
                    [LayoutContentAlignment.Center] = "Settings.Layout.PropertyAlignmentCenter",
                    [LayoutContentAlignment.Start] = "Settings.Layout.PropertyAlignmentStart",
                    [LayoutContentAlignment.End] = "Settings.Layout.PropertyAlignmentEnd",
                    [LayoutContentAlignment.Stretch] = "Settings.Layout.PropertyAlignmentStretch"
                },
                value => UpdateInlineContainer(
                    container,
                    current => current with { ContentAlignment = value }));
        }

        if (container.ContainerKind != LayoutContainerKind.HoverSwitch)
        {
            panel.Children.Add(CreateEmptyHint("Settings.Layout.EditorStaticFollowsProfile"));
            return;
        }

        if (EnableContainerAlignmentEditor)
        {
            AddEnumRow(
                panel,
                "Settings.Layout.PropertyNearAlignment",
                container.SecondaryContentAlignment,
                new Dictionary<LayoutContentAlignment, string>
                {
                    [LayoutContentAlignment.Center] = "Settings.Layout.PropertyAlignmentCenter",
                    [LayoutContentAlignment.Start] = "Settings.Layout.PropertyAlignmentStart",
                    [LayoutContentAlignment.End] = "Settings.Layout.PropertyAlignmentEnd",
                    [LayoutContentAlignment.Stretch] = "Settings.Layout.PropertyAlignmentStretch"
                },
                value => UpdateInlineContainer(
                    container,
                    current => current with { SecondaryContentAlignment = value }));
        }

        var advanced = new StackPanel();
        AddCheckRow(advanced, "Settings.Layout.PropertyAnimation", container.Animation.Enabled,
            value => UpdateInlineContainer(
                container,
                current => current with { Animation = current.Animation with { Enabled = value } }));
        AddSliderRow(advanced, "Settings.Layout.PropertyDuration", container.Animation.DurationMilliseconds, 0, 2_000,
            value => UpdateInlineContainer(
                container,
                current => current with { Animation = current.Animation with { DurationMilliseconds = value } }),
            value => Loc.Get("Settings.Layout.UnitMilliseconds", value));
        AddSliderRow(advanced, "Settings.Layout.PropertyDelay", container.Animation.DelayMilliseconds, 0, 2_000,
            value => UpdateInlineContainer(
                container,
                current => current with { Animation = current.Animation with { DelayMilliseconds = value } }),
            value => Loc.Get("Settings.Layout.UnitMilliseconds", value));
        AddSliderRow(advanced, "Settings.Layout.PropertyProximity", container.ProximityDip, 0, 256,
            value => UpdateInlineContainer(
                container,
                current => current with { ProximityDip = value }),
            value => Loc.Get("Settings.Layout.UnitDip", value));
        AddEnumRow(
            advanced,
            "Settings.Layout.PropertyEasing",
            container.Animation.Easing,
            new Dictionary<LayoutEasingKind, string>
            {
                [LayoutEasingKind.Linear] = "Settings.Layout.PropertyEasingLinear",
                [LayoutEasingKind.EaseOut] = "Settings.Layout.PropertyEasingEaseOut",
                [LayoutEasingKind.EaseInOut] = "Settings.Layout.PropertyEasingEaseInOut"
            },
            value => UpdateInlineContainer(
                container,
                current => current with { Animation = current.Animation with { Easing = value } }));
        panel.Children.Add(new Expander
        {
            Header = Loc.Get("Settings.Layout.EditorAdvancedBehavior"),
            Margin = new Thickness(0, 8, 0, 0),
            IsExpanded = false,
            Style = TryFindResource("LayoutEditorExpanderStyle") as Style,
            Content = advanced
        });
    }

    private void AddSlotProperties(StackPanel panel, LayoutSlot slot)
    {
        if (_layoutEditorSelection is not { SlotKind: var slotKind, ParentContainerId: { } parentId } ||
            !ShouldShowApplicationTriggerProperties(slotKind))
        {
            panel.Children.Add(CreateEmptyHint("Settings.Layout.EditorNoSelection"));
            return;
        }

        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        if (LayoutElementQueryService.FindContainer(profile, parentId) is not
            { ContainerKind: LayoutContainerKind.HoverSwitch } container)
        {
            panel.Children.Add(CreateEmptyHint("Settings.Layout.EditorNoSelection"));
            return;
        }

        AddApplicationTriggerProperties(panel, container);
    }

    internal static bool ShouldShowApplicationTriggerProperties(LayoutSlotKind slotKind) =>
        slotKind == LayoutSlotKind.Triggered;

    private void AddApplicationTriggerProperties(
        StackPanel panel,
        LayoutContainerElement container)
    {
        panel.Children.Add(new TextBlock
        {
            Text = Loc.Get("Settings.Layout.PropertyApplicationTriggers"),
            Margin = new Thickness(0, 10, 0, 2),
            FontWeight = FontWeights.SemiBold
        });
        panel.Children.Add(CreateEmptyHint("Settings.Layout.PropertyApplicationTriggersHint"));

        var triggers = container.ApplicationTriggers.ToArray();
        var focusPendingRow = _focusLastApplicationTriggerRow;
        _focusLastApplicationTriggerRow = false;
        for (var index = 0; index < triggers.Length; index++)
        {
            var triggerIndex = index;
            var trigger = triggers[index];
            var isPlaceholderTrigger = string.Equals(
                trigger.ProcessName,
                "process-name",
                StringComparison.OrdinalIgnoreCase);
            var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });

            var processBox = new TextBox
            {
                Text = isPlaceholderTrigger ? string.Empty : trigger.ProcessName,
                MinWidth = 0,
                Margin = new Thickness(0, 0, 4, 0),
                Style = TryFindResource("LayoutEditorTextBoxStyle") as Style,
                ToolTip = Loc.Get("Settings.Layout.PropertyApplicationTriggerProcess")
            };
            var placeholderText = new TextBlock
            {
                Text = Loc.Get("Settings.Layout.PropertyApplicationTriggerPlaceholder"),
                Margin = new Thickness(10, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
                Visibility = string.IsNullOrWhiteSpace(processBox.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed
            };
            SetDynamicResource(placeholderText, TextBlock.ForegroundProperty, "MenuSecondaryTextBrush");
            processBox.TextChanged += (_, _) =>
            {
                placeholderText.Visibility = string.IsNullOrWhiteSpace(processBox.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            };
            if (focusPendingRow && triggerIndex == triggers.Length - 1)
            {
                processBox.Loaded += (_, _) =>
                {
                    processBox.Focus();
                    processBox.SelectAll();
                };
            }

            void Commit()
            {
                if (_layoutPropertySyncing)
                {
                    return;
                }

                var candidateText = processBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(candidateText))
                {
                    if (isPlaceholderTrigger)
                    {
                        return;
                    }

                    var remainingTriggers = triggers
                        .Where((_, itemIndex) => itemIndex != triggerIndex)
                        .ToArray();
                    UpdateApplicationTriggers(container, _ => remainingTriggers);
                    return;
                }

                var updatedTriggers = triggers.ToArray();
                updatedTriggers[triggerIndex] = new LayoutApplicationTrigger(candidateText);
                UpdateApplicationTriggers(container, _ => updatedTriggers);
            }

            processBox.LostFocus += (_, _) => Commit();
            processBox.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Enter)
                {
                    Commit();
                    args.Handled = true;
                }
            };

            var inputHost = new Grid();
            inputHost.Children.Add(processBox);
            inputHost.Children.Add(placeholderText);
            var processPanel = new StackPanel();
            processPanel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Settings.Layout.PropertyApplicationTriggerProcess"),
                Opacity = 0.7,
                FontSize = 10
            });
            processPanel.Children.Add(inputHost);
            row.Children.Add(processPanel);

            var remove = new Button
            {
                Content = "X",
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Margin = new Thickness(2, 0, 0, 2),
                VerticalAlignment = VerticalAlignment.Bottom,
                ToolTip = Loc.Get("Settings.Layout.PropertyApplicationTriggerRemove"),
                Style = TryFindResource("SettingsActionButtonStyle") as Style
            };
            remove.Click += (_, _) =>
            {
                var updatedTriggers = triggers
                    .Where((_, itemIndex) => itemIndex != triggerIndex)
                    .ToArray();
                UpdateApplicationTriggers(container, _ => updatedTriggers);
            };
            row.Children.Add(remove);
            Grid.SetColumn(remove, 1);
            panel.Children.Add(row);
        }

        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0)
        };
        var add = new Button
        {
            Content = Loc.Get("Settings.Layout.PropertyApplicationTriggerAdd"),
            Margin = new Thickness(0, 0, 8, 4),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        add.Click += (_, _) =>
        {
            _focusLastApplicationTriggerRow = true;
            UpdateApplicationTriggers(
                container,
                current => current.Append(new LayoutApplicationTrigger("process-name")).ToArray());
        };
        actions.Children.Add(add);

        var browse = new Button
        {
            Content = Loc.Get("Settings.Layout.PropertyApplicationTriggerBrowse"),
            Margin = new Thickness(0, 0, 0, 4),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        browse.Click += (_, _) =>
        {
            var existing = container.ApplicationTriggers
                .Select(trigger => trigger.ProcessName)
                .ToArray();
            var picker = new ApplicationPickerWindow(this, existing, _coordinator.Current.Theme);
            if (picker.ShowDialog() != true || string.IsNullOrWhiteSpace(picker.SelectedProcessName))
            {
                return;
            }

            var processName = picker.SelectedProcessName.Trim();
            UpdateApplicationTriggers(
                container,
                current => LayoutPropertyEditService.AppendApplicationTrigger(current, processName));
        };
        actions.Children.Add(browse);
        panel.Children.Add(actions);
    }

    private void AddEdgeContainerProperties(StackPanel panel, LayoutCollapseContainer edge)
    {
        var resetButton = new Button
        {
            Content = Loc.Get("Settings.Layout.PropertyResetContainerDefault"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 8),
            Style = TryFindResource("SettingsActionButtonStyle") as Style,
            ToolTip = Loc.Get("Settings.Layout.PropertyResetContainerDefaultHint")
        };
        resetButton.Click += (_, _) => ResetEdgeContainerProperties(edge);
        panel.Children.Add(resetButton);

        AddEnumRow(panel, "Settings.Layout.PropertyEdge", edge.Attachment.AttachmentSide,
            Enum.GetValues<LayoutEdge>().ToDictionary(value => value, GetEdgeResourceKey),
            value => UpdateEdgeContainer(edge, current => current with
            {
                Attachment = current.Attachment with { AttachmentSide = value }
            }));
        AddSliderRow(panel, "Settings.Layout.PropertyTriggerThickness", edge.TriggerThicknessDip, 2, 24,
            value => UpdateEdgeContainer(edge, current => current with { TriggerThicknessDip = value }),
            FormatDip);
        AddSliderRow(panel, "Settings.Layout.PropertyProximity", edge.ProximityDip, 0, 256,
            value => UpdateEdgeContainer(edge, current => current with { ProximityDip = value }),
            FormatDip);
        var advanced = new StackPanel();
        AddCheckRow(advanced, "Settings.Layout.PropertyAnimation", edge.Animation.Enabled,
            value => UpdateEdgeContainer(
                edge,
                current => current with { Animation = current.Animation with { Enabled = value } }));
        AddSliderRow(advanced, "Settings.Layout.PropertyDuration", edge.Animation.DurationMilliseconds, 0, 2_000,
            value => UpdateEdgeContainer(
                edge,
                current => current with { Animation = current.Animation with { DurationMilliseconds = value } }),
            value => Loc.Get("Settings.Layout.UnitMilliseconds", value));
        AddSliderRow(advanced, "Settings.Layout.PropertyDelay", edge.Animation.DelayMilliseconds, 0, 2_000,
            value => UpdateEdgeContainer(
                edge,
                current => current with { Animation = current.Animation with { DelayMilliseconds = value } }),
            value => Loc.Get("Settings.Layout.UnitMilliseconds", value));
        AddEnumRow(
            advanced,
            "Settings.Layout.PropertyEasing",
            edge.Animation.Easing,
            new Dictionary<LayoutEasingKind, string>
            {
                [LayoutEasingKind.Linear] = "Settings.Layout.PropertyEasingLinear",
                [LayoutEasingKind.EaseOut] = "Settings.Layout.PropertyEasingEaseOut",
                [LayoutEasingKind.EaseInOut] = "Settings.Layout.PropertyEasingEaseInOut"
            },
            value => UpdateEdgeContainer(
                edge,
                current => current with { Animation = current.Animation with { Easing = value } }));
        panel.Children.Add(new Expander
        {
            Header = Loc.Get("Settings.Layout.EditorAdvancedBehavior"),
            Margin = new Thickness(0, 8, 0, 0),
            IsExpanded = false,
            Style = TryFindResource("LayoutEditorExpanderStyle") as Style,
            Content = advanced
        });
    }

    private void UpdateWidget(LayoutWidgetElement widget, Func<WidgetSettings, WidgetSettings> update)
    {
        if (_layoutPropertySyncing)
        {
            return;
        }

        TryApplyProfile(profile =>
        {
            var current = LayoutElementQueryService.Find(profile, widget.InstanceId) as LayoutWidgetElement;
            return current is not null && LayoutPropertyEditService.TryUpdateWidgetSettings(
                profile,
                widget.InstanceId,
                update(current.Settings),
                out var updated) ? updated : null;
        });
    }

    private void AddSkinRow(StackPanel panel, LayoutWidgetElement widget)
    {
        var definitions = ComponentSkinCatalog.ForComponent(widget.TypeId)
            .Where(definition => definition.SkinId == ComponentSkinCatalog.DefaultSkinId ||
                widget.Settings is CommandWidgetSettings { Command: MediaCommandKind.PlayPause })
            .ToArray();
        if (definitions.Length == 0)
        {
            return;
        }

        var row = CreatePropertyRow("Settings.Layout.PropertySkin");
        var combo = new ComboBox
        {
            ToolTip = Loc.Get("Settings.Layout.PropertySkinHint"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var current = ComponentSkinCatalog.Normalize(
            widget.TypeId,
            widget.SkinId,
            widget.SkinVersion,
            widget.SkinSettings);
        var selectedIndex = 0;
        foreach (var definition in definitions)
        {
            var item = new ComboBoxItem
            {
                Content = Loc.Get(definition.DisplayNameResourceKey),
                Tag = definition,
                ToolTip = definition.SkinId == ComponentSkinCatalog.DefaultSkinId
                    ? Loc.Get("Settings.Layout.PropertySkinHint")
                    : Loc.Get("Settings.Skin.ExamplePlayPauseName")
            };
            if (string.Equals(current?.SkinId ?? ComponentSkinCatalog.DefaultSkinId,
                definition.SkinId,
                StringComparison.Ordinal))
            {
                selectedIndex = combo.Items.Count;
            }
            combo.Items.Add(item);
        }

        combo.SelectedIndex = selectedIndex;
        combo.SelectionChanged += (_, _) =>
        {
            if (_layoutPropertySyncing ||
                combo.SelectedItem is not ComboBoxItem { Tag: ComponentSkinDefinition selected })
            {
                return;
            }

            var assignment = selected.SkinId == ComponentSkinCatalog.DefaultSkinId
                ? null
                : new ComponentSkinAssignment(selected.SkinId, selected.Version);
            PreviewWidgetSkin(widget, assignment);
        };
        row.Children.Add(combo);
        Grid.SetColumn(combo, 1);
        panel.Children.Add(row);

        var previewPending = _hasSkinPreview &&
            _skinPreviewProfileKey == _layoutEditorProfileKey &&
            string.Equals(_skinPreviewInstanceId, widget.InstanceId, StringComparison.Ordinal);
        if (!previewPending)
        {
            return;
        }

        // 皮肤预览进行中才显示保存/取消；平时只保留一行皮肤选择，避免属性面板被说明文字撑高。
        // Save/cancel appear only while a skin preview is pending; the idle row stays a single
        // combo so the property panel is not inflated by description text.
        var actionsRow = new Grid { Margin = new Thickness(112, 2, 0, 2) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var saveButton = new Button
        {
            Content = Loc.Get("Settings.Layout.PropertySkinSave"),
            Style = TryFindResource("SettingsActionButtonStyle") as Style
        };
        saveButton.Click += (_, _) => SaveSkinPreview();
        var cancelButton = new Button
        {
            Content = Loc.Get("Settings.Layout.PropertySkinCancel"),
            Style = TryFindResource("SettingsActionButtonStyle") as Style,
            Margin = new Thickness(6, 0, 0, 0)
        };
        cancelButton.Click += (_, _) => CancelSkinPreview();
        actions.Children.Add(saveButton);
        actions.Children.Add(cancelButton);
        actionsRow.Children.Add(actions);
        panel.Children.Add(actionsRow);
    }

    private void PreviewWidgetSkin(LayoutWidgetElement widget, ComponentSkinAssignment? assignment)
    {
        if (_layoutPropertySyncing)
        {
            return;
        }

        var persisted = LayoutElementQueryService.Find(
            _coordinator.Current.Layout.Get(_layoutEditorProfileKey),
            widget.InstanceId) as LayoutWidgetElement;
        var current = persisted is null ? null : ComponentSkinService.Normalize(persisted);
        if (current == assignment)
        {
            ClearSkinPreview();
        }
        else
        {
            _hasSkinPreview = true;
            _skinPreviewProfileKey = _layoutEditorProfileKey;
            _skinPreviewInstanceId = widget.InstanceId;
            _skinPreviewAssignment = assignment;
        }
        RefreshLayoutEditor();
    }

    private LayoutProfile ApplySkinPreview(LayoutProfile profile)
    {
        if (!_hasSkinPreview ||
            _skinPreviewProfileKey != _layoutEditorProfileKey ||
            string.IsNullOrWhiteSpace(_skinPreviewInstanceId))
        {
            return profile;
        }

        if (ComponentSkinEditService.TryUpdateWidgetSkin(
            profile,
            _skinPreviewInstanceId,
            _skinPreviewAssignment,
            out var preview))
        {
            return preview;
        }

        ClearSkinPreview();
        return profile;
    }

    private void SaveSkinPreview()
    {
        if (!_hasSkinPreview ||
            _skinPreviewProfileKey != _layoutEditorProfileKey ||
            string.IsNullOrWhiteSpace(_skinPreviewInstanceId))
        {
            return;
        }

        var instanceId = _skinPreviewInstanceId;
        var assignment = _skinPreviewAssignment;
        ClearSkinPreview();
        if (!TryApplyProfile(profile => ComponentSkinEditService.TryUpdateWidgetSkin(
            profile,
            instanceId,
            assignment,
            out var updated) ? updated : null))
        {
            RefreshLayoutEditor();
        }
    }

    private void CancelSkinPreview()
    {
        ClearSkinPreview();
        RefreshLayoutEditor();
    }

    private void ClearSkinPreview()
    {
        _hasSkinPreview = false;
        _skinPreviewInstanceId = null;
        _skinPreviewAssignment = null;
    }

    private void UpdateInlineContainer(
        LayoutContainerElement container,
        Func<LayoutContainerElement, LayoutContainerElement> update)
    {
        if (_layoutPropertySyncing)
        {
            return;
        }

        TryApplyProfile(profile =>
        {
            if (LayoutElementQueryService.Find(profile, container.InstanceId) is not LayoutContainerElement current)
            {
                return null;
            }

            var next = update(current);
            return LayoutPropertyEditService.TryUpdateContainer(
                profile,
                current.InstanceId,
                next.ProximityDip,
                next.ContentAlignment,
                next.SecondaryContentAlignment,
                next.Animation,
                out var updated) ? updated : null;
        });
    }

    private void UpdateApplicationTriggers(
        LayoutContainerElement container,
        Func<IReadOnlyList<LayoutApplicationTrigger>, IReadOnlyList<LayoutApplicationTrigger>> update)
    {
        if (_layoutPropertySyncing)
        {
            return;
        }

        TryApplyProfile(profile =>
        {
            if (LayoutElementQueryService.Find(profile, container.InstanceId) is not LayoutContainerElement current)
            {
                return null;
            }

            var next = update(current.ApplicationTriggers);
            return LayoutPropertyEditService.TryUpdateApplicationTriggers(
                profile,
                current.InstanceId,
                next,
                out var updated) ? updated : null;
        });
    }

    private void ResetInlineContainerProperties(LayoutContainerElement container)
    {
        if (_layoutPropertySyncing)
        {
            return;
        }

        TryApplyProfile(profile => LayoutPropertyEditService.TryResetContainer(
            profile,
            container.InstanceId,
            out var updated) ? updated : null);
    }

    private void ResetEdgeContainerProperties(LayoutCollapseContainer container)
    {
        if (_layoutPropertySyncing)
        {
            return;
        }

        TryApplyProfile(profile => LayoutPropertyEditService.TryResetCollapse(
            profile,
            container.InstanceId,
            out var updated) ? updated : null);
    }

    private void ResetWidgetProperties(LayoutWidgetElement widget)
    {
        if (_layoutPropertySyncing)
        {
            return;
        }

        TryApplyProfile(profile => LayoutPropertyEditService.TryResetWidgetProperties(
            profile,
            widget.InstanceId,
            out var updated,
            _componentSettingsMapper) ? updated : null);
    }

    private void UpdateEdgeContainer(
        LayoutCollapseContainer container,
        Func<LayoutCollapseContainer, LayoutCollapseContainer> update)
    {
        if (_layoutPropertySyncing)
        {
            return;
        }

        if (!TryApplyProfile(profile =>
        {
            if (LayoutElementQueryService.Find(profile, container.InstanceId) is not LayoutCollapseContainer current)
            {
                return null;
            }

            var next = update(current);
            return LayoutPropertyEditService.TryUpdateCollapse(
                profile,
                current.InstanceId,
                next.Attachment.AttachmentSide,
                GetUnavailableTaskbarEdge(),
                next.TriggerThicknessDip,
                next.ProximityDip,
                next.Animation,
                out var updated) ? updated : null;
        }))
        {
            LayoutEditorMessageText.Text = Loc.Get("Settings.Layout.EditorTaskbarEdgeUnavailable");
        }
    }

    private void AddSliderRow(
        Panel panel,
        string labelKey,
        int value,
        int minimum,
        int maximum,
        Action<int> update,
        Func<int, string>? format = null,
        IReadOnlyList<int>? sampleValues = null)
    {
        var row = CreatePropertyRow(labelKey);
        var formatter = format ?? (current => current.ToString(CultureInfo.InvariantCulture));
        var controlGroup = new Grid();
        controlGroup.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star)
        });
        controlGroup.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            TickFrequency = Math.Max(1, (maximum - minimum) / 10),
            Value = Math.Clamp(value, minimum, maximum),
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var maxInputLength = Math.Max(
            minimum.ToString(CultureInfo.InvariantCulture).Length,
            maximum.ToString(CultureInfo.InvariantCulture).Length) + 1;
        var numberInput = new TextBox
        {
            Text = value.ToString(CultureInfo.InvariantCulture),
            FontSize = 12,
            MaxLength = maxInputLength,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            AllowDrop = false,
            Style = TryFindResource("LayoutEditorInlineNumberTextBoxStyle") as Style
        };
        DataObject.AddCopyingHandler(numberInput, (_, args) =>
        {
            if (args.IsDragDrop)
            {
                args.CancelCommand();
            }
        });
        numberInput.PreviewTextInput += (_, args) =>
        {
            foreach (var ch in args.Text)
            {
                var allowed = char.IsAsciiDigit(ch) || (minimum < 0 && ch == '-');
                if (!allowed)
                {
                    args.Handled = true;
                    return;
                }
            }
        };
        var unitText = new TextBlock
        {
            Text = ResolveUnitSuffix(formatter(value), value),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            IsHitTestVisible = false
        };
        SetDynamicResource(unitText, TextBlock.ForegroundProperty, "MenuPrimaryTextBrush");
        var valueContent = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        valueContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        valueContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        valueContent.Children.Add(numberInput);
        valueContent.Children.Add(unitText);
        Grid.SetColumn(unitText, 1);
        var valueBadge = new Border
        {
            MinWidth = 0,
            MinHeight = 28,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(6, 4, 6, 4),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Cursor = Cursors.IBeam,
            Child = valueContent
        };
        void UpdateValueBoxBorder()
        {
            var resourceKey = numberInput.IsKeyboardFocused
                ? "SliderFillBrush"
                : valueBadge.IsMouseOver
                    ? "LayoutEditorAccentBrush"
                    : "MenuBorderBrush";
            SetDynamicResource(valueBadge, Border.BorderBrushProperty, resourceKey);
        }
        SetDynamicResource(valueBadge, Border.BackgroundProperty, "MenuBackdropSurfaceBrush");
        UpdateValueBoxBorder();
        valueBadge.MouseEnter += (_, _) => UpdateValueBoxBorder();
        valueBadge.MouseLeave += (_, _) => UpdateValueBoxBorder();
        numberInput.GotKeyboardFocus += (_, _) => UpdateValueBoxBorder();
        numberInput.LostKeyboardFocus += (_, _) => UpdateValueBoxBorder();
        valueBadge.MouseLeftButtonDown += (_, args) =>
        {
            if (!numberInput.IsKeyboardFocused)
            {
                numberInput.Focus();
                numberInput.SelectAll();
                args.Handled = true;
            }
        };
        var requiredWidth = MeasureSliderBadgeWidth(valueBadge, unitText, formatter, value, minimum, maximum, sampleValues);
        valueBadge.Width = requiredWidth;
        _activeSliderBadgeRows?.Add((valueBadge, requiredWidth));
        var currentValue = value;
        slider.ValueChanged += (_, _) =>
        {
            var rounded = Math.Clamp((int)Math.Round(slider.Value), minimum, maximum);
            currentValue = rounded;
            numberInput.Text = rounded.ToString(CultureInfo.InvariantCulture);
            unitText.Text = ResolveUnitSuffix(formatter(rounded), rounded);
        };
        var sliderDragInProgress = false;
        var sliderCommitQueued = false;
        void CommitSlider()
        {
            if (sliderCommitQueued)
            {
                return;
            }

            var next = Math.Clamp((int)Math.Round(slider.Value), minimum, maximum);
            if (next == value)
            {
                return;
            }

            sliderCommitQueued = true;
            update(next);
        }

        slider.AddHandler(
            Thumb.DragStartedEvent,
            new DragStartedEventHandler((_, _) => sliderDragInProgress = true));
        slider.AddHandler(
            Thumb.DragCompletedEvent,
            new DragCompletedEventHandler((_, _) =>
            {
                sliderDragInProgress = false;
                CommitSlider();
            }));
        // Clicking a Slider track changes Value without raising DragCompleted.
        // Commit after WPF finishes the track click, while keeping drag updates
        // to one layout mutation per completed gesture.
        slider.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (sliderDragInProgress)
            {
                return;
            }

            slider.Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(CommitSlider));
        };
        slider.KeyUp += (_, _) => CommitSlider();
        void CommitInput()
        {
            if (!int.TryParse(numberInput.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                numberInput.Text = currentValue.ToString(CultureInfo.InvariantCulture);
                unitText.Text = ResolveUnitSuffix(formatter(currentValue), currentValue);
                return;
            }

            parsed = Math.Clamp(parsed, minimum, maximum);
            currentValue = parsed;
            slider.Value = parsed;
            numberInput.Text = parsed.ToString(CultureInfo.InvariantCulture);
            unitText.Text = ResolveUnitSuffix(formatter(parsed), parsed);
            if (parsed != value)
            {
                update(parsed);
            }
        }

        numberInput.LostFocus += (_, _) => CommitInput();
        numberInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitInput();
                e.Handled = true;
            }
        };
        controlGroup.Children.Add(slider);
        controlGroup.Children.Add(valueBadge);
        Grid.SetColumn(valueBadge, 1);
        row.Children.Add(controlGroup);
        Grid.SetColumn(controlGroup, 1);
        panel.Children.Add(row);
    }

    private void AddCheckRow(
        Panel panel,
        string labelKey,
        bool value,
        Action<bool> update,
        string? hintKey = null)
    {
        var check = new CheckBox
        {
            Content = new TextBlock
            {
                Text = Loc.Get(labelKey),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            },
            IsChecked = value,
            Margin = new Thickness(0, 3, 0, 3),
            Style = TryFindResource("SettingsCheckBoxStyle") as Style,
            ToolTip = hintKey is null ? null : Loc.Get(hintKey)
        };
        check.Checked += (_, _) => update(true);
        check.Unchecked += (_, _) => update(false);
        panel.Children.Add(check);
        if (hintKey is not null)
        {
            panel.Children.Add(CreatePropertyHint(hintKey));
        }
    }

    private TextBlock CreatePropertyHint(string resourceKey)
    {
        var hint = new TextBlock
        {
            Text = Loc.Get(resourceKey),
            Margin = new Thickness(44, -3, 0, 6),
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap
        };
        SetDynamicResource(hint, TextBlock.ForegroundProperty, "MenuSecondaryTextBrush");
        return hint;
    }

    private void AddEnumRow<TEnum>(
        Panel panel,
        string labelKey,
        TEnum value,
        IReadOnlyDictionary<TEnum, string> labels,
        Action<TEnum> update)
        where TEnum : struct, Enum
    {
        var row = CreatePropertyRow(labelKey);
        var combo = new ComboBox
        {
            MinWidth = 0
        };
        var selectedIndex = 0;
        foreach (var pair in labels)
        {
            var item = new ComboBoxItem
            {
                Content = Loc.Get(pair.Value),
                Tag = pair.Key,
                IsEnabled = typeof(TEnum) != typeof(LayoutEdge) ||
                    GetUnavailableTaskbarEdge() is not { } unavailable ||
                    !Equals(pair.Key, unavailable)
            };
            if (EqualityComparer<TEnum>.Default.Equals(pair.Key, value))
            {
                selectedIndex = combo.Items.Count;
            }
            combo.Items.Add(item);
        }

        combo.SelectedIndex = selectedIndex;
        combo.SelectionChanged += (_, _) =>
        {
            if (!_layoutPropertySyncing && combo.SelectedItem is ComboBoxItem { Tag: TEnum selected })
            {
                update(selected);
            }
        };
        row.Children.Add(combo);
        Grid.SetColumn(combo, 1);
        combo.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(row);
    }

    private Grid CreatePropertyRow(string labelKey)
    {
        var row = new Grid
        {
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock
        {
            Text = Loc.Get(labelKey),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = Loc.Get(labelKey),
            Style = TryFindResource("SettingsRowDescriptionStyle") as Style
        });
        return row;
    }

    private static string FormatDip(int value) =>
        Loc.Get("Settings.Layout.UnitDip", value);

    private static string FormatLineCount(int value) =>
        Loc.Get(value == 1 ? "Settings.Layout.UnitLine" : "Settings.Layout.UnitLines", value);

    private static string FormatBandCount(int value) =>
        Loc.Get(value == 1 ? "Settings.Layout.UnitBand" : "Settings.Layout.UnitBands", value);

    private static string ResolveUnitSuffix(string formatted, int value)
    {
        var numberText = value.ToString(CultureInfo.InvariantCulture);
        return formatted.StartsWith(numberText, StringComparison.Ordinal)
            ? formatted[numberText.Length..]
            : string.Empty;
    }

    private double MeasureSliderBadgeWidth(
        Border badge,
        TextBlock valueText,
        Func<int, string> formatter,
        int value,
        int minimum,
        int maximum,
        IReadOnlyList<int>? sampleValues)
    {
        var fontFamily = valueText.ReadLocalValue(TextBlock.FontFamilyProperty) == DependencyProperty.UnsetValue
            ? FontFamily
            : valueText.FontFamily;
        var typeface = new Typeface(fontFamily, valueText.FontStyle, valueText.FontWeight, valueText.FontStretch);
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (pixelsPerDip <= 0)
        {
            pixelsPerDip = 1.0;
        }

        var candidates = new HashSet<int> { value, minimum, maximum };
        if (minimum < 0 && maximum > 0)
        {
            candidates.Add(0);
        }

        if (sampleValues is not null)
        {
            foreach (var sample in sampleValues)
            {
                if (sample >= minimum && sample <= maximum)
                {
                    candidates.Add(sample);
                }
            }
        }

        var maxTextWidth = 0d;
        foreach (var candidate in candidates)
        {
            var formatted = new FormattedText(
                formatter(candidate),
                CultureInfo.CurrentUICulture,
                FlowDirection,
                typeface,
                valueText.FontSize,
                Brushes.Black,
                pixelsPerDip);
            maxTextWidth = Math.Max(maxTextWidth, formatted.WidthIncludingTrailingWhitespace);
        }

        const double textSafetyBuffer = 8.0;
        var horizontalBorderWidth = badge.BorderThickness.Left + badge.BorderThickness.Right;
        var horizontalPadding = badge.Padding.Left + badge.Padding.Right;
        return Math.Max(66.0, Math.Ceiling(maxTextWidth + horizontalPadding + horizontalBorderWidth + textSafetyBuffer));
    }

    private LayoutDropTarget? ResolveAddTarget()
    {
        if (_layoutEditorSelection is { } selection)
        {
            if (selection.Kind == LayoutEditorNodeKind.EdgeContainer)
            {
                return new LayoutDropTarget(selection.InstanceId, LayoutSlotKind.Expanded);
            }
            if (selection.Kind == LayoutEditorNodeKind.InlineContainer)
            {
                return new LayoutDropTarget(selection.InstanceId, selection.SlotKind);
            }
            if (selection.ParentContainerId is not null)
            {
                return new LayoutDropTarget(selection.ParentContainerId, selection.SlotKind);
            }
        }

        var profile = _coordinator.Current.Layout.Get(_layoutEditorProfileKey);
        return profile.Containers.FirstOrDefault() is { } first
            ? new LayoutDropTarget(first.InstanceId, LayoutSlotKind.Primary)
            : null;
    }

    private LayoutSlotKind ResolveVisibleSlot(LayoutContainerElement container) =>
        ResolveVisibleSlot(container, ResolvePreviewPointerNear(), ResolvePreviewApplicationTriggered());

    internal static LayoutSlotKind ResolveVisibleSlot(
        LayoutContainerElement container,
        bool pointerNear,
        bool applicationTriggered) =>
        container.ContainerKind == LayoutContainerKind.HoverSwitch
            ? ResolvePreviewSelectionSlot(pointerNear, applicationTriggered)
            : LayoutSlotKind.Primary;

    private LayoutEditorSelection? ResolveSelection(LayoutProfile profile, string instanceId)
    {
        if (LayoutSlotGeometry.TryParseSelectionId(instanceId, out var slotContainerId, out var slotKind) &&
            LayoutGridConstraintService.FindContainer(profile, slotContainerId) is { } slotOwner)
        {
            return new LayoutEditorSelection(
                instanceId,
                LayoutEditorNodeKind.Slot,
                slotContainerId,
                slotKind,
                slotOwner.GetSlot(slotKind));
        }

        foreach (var container in profile.Containers)
        {
            if (container.InstanceId == instanceId)
            {
                return new LayoutEditorSelection(
                    instanceId,
                    LayoutEditorNodeKind.InlineContainer,
                    null,
                    ResolveContainerSelectionSlot(
                        container.ContainerKind,
                        _layoutEditorSelection?.SlotKind ?? LayoutSlotKind.Primary),
                    container);
            }
            if (ResolveSlotSelection(container.PrimarySlot, container.InstanceId, LayoutSlotKind.Primary, instanceId) is { } primary)
            {
                return primary;
            }
            if (ResolveSlotSelection(container.SecondarySlot, container.InstanceId, LayoutSlotKind.Secondary, instanceId) is { } secondary)
            {
                return secondary;
            }
            if (ResolveSlotSelection(
                    container.TriggeredSlot ?? LayoutSlot.Empty("triggered"),
                    container.InstanceId,
                    LayoutSlotKind.Triggered,
                    instanceId) is { } triggered)
            {
                return triggered;
            }
        }

        foreach (var edge in profile.CollapseContainers)
        {
            if (edge.InstanceId == instanceId)
            {
                return new LayoutEditorSelection(
                    instanceId,
                    LayoutEditorNodeKind.EdgeContainer,
                    null,
                    LayoutSlotKind.Expanded,
                    edge);
            }
            if (ResolveSlotSelection(edge.ExpandedSlot, edge.InstanceId, LayoutSlotKind.Expanded, instanceId) is { } widget)
            {
                return widget;
            }
        }

        return null;
    }

    private static LayoutEditorSelection? ResolveSlotSelection(
        LayoutSlot slot,
        string parentId,
        LayoutSlotKind slotKind,
        string instanceId)
    {
        foreach (var child in slot.Children)
        {
            if (child.InstanceId == instanceId)
            {
                return child switch
                {
                    LayoutWidgetElement widget => new LayoutEditorSelection(
                        instanceId,
                        LayoutEditorNodeKind.Widget,
                        parentId,
                        slotKind,
                        widget),
                    LayoutContainerElement container => new LayoutEditorSelection(
                        instanceId,
                        LayoutEditorNodeKind.InlineContainer,
                        parentId,
                        slotKind,
                        container),
                    _ => null
                };
            }

            if (child is LayoutContainerElement nested)
            {
                if (ResolveSlotSelection(nested.PrimarySlot, nested.InstanceId, LayoutSlotKind.Primary, instanceId) is { } primary)
                {
                    return primary;
                }
                if (ResolveSlotSelection(nested.SecondarySlot, nested.InstanceId, LayoutSlotKind.Secondary, instanceId) is { } secondary)
                {
                    return secondary;
                }
                if (ResolveSlotSelection(
                        nested.TriggeredSlot ?? LayoutSlot.Empty("triggered"),
                        nested.InstanceId,
                        LayoutSlotKind.Triggered,
                        instanceId) is { } triggered)
                {
                    return triggered;
                }
            }
        }

        return null;
    }

    private void UpdateLayoutEditorButtons()
    {
        var hasSelection = _layoutEditorSelection is not null;
        LayoutRemoveButton.IsEnabled = hasSelection;
        LayoutSaveConfigurationButton.IsEnabled = true;
        if (LayoutUndoButton is not null)
        {
            LayoutUndoButton.IsEnabled = _layoutEditorViewModel?.CanUndo == true;
        }
        if (LayoutRedoButton is not null)
        {
            LayoutRedoButton.IsEnabled = _layoutEditorViewModel?.CanRedo == true;
        }
    }

    private LayoutEdge? GetUnavailableTaskbarEdge()
    {
        return _coordinator.Current.Window.HostMode == WindowHostMode.Taskbar
            ? TaskbarEdgeService.TryResolveCurrent(ResolveSettingsTaskbarDevice())
            : null;
    }

    private LayoutProfileKey ResolveCurrentLayoutProfile()
    {
        var settings = _coordinator.Current.Window;
        var vertical = settings.LayoutMode switch
        {
            PlayerLayoutMode.Vertical => true,
            PlayerLayoutMode.Horizontal => false,
            _ when settings.HostMode == WindowHostMode.Taskbar =>
                TaskbarEdgeService.TryResolveCurrentVerticalLayout(ResolveSettingsTaskbarDevice()) == true,
            _ => false
        };
        return LayoutRuntimeService.ResolveProfileKey(vertical);
    }

    private static void AddComboOption<T>(ComboBox combo, T value, string resourceKey)
    {
        combo.Items.Add(new ComboBoxItem
        {
            Content = Loc.Get(resourceKey),
            Tag = value
        });
    }

    private static int FindFirstEnabledIndex(ComboBox combo)
    {
        for (var index = 0; index < combo.Items.Count; index++)
        {
            if (combo.Items[index] is ComboBoxItem { IsEnabled: true })
            {
                return index;
            }
        }
        return -1;
    }

    private static void SetDynamicResource(
        FrameworkElement element,
        DependencyProperty property,
        string resourceKey) =>
        element.SetResourceReference(property, resourceKey);

    private WidgetSettings CreateDefaultWidgetSettings(string typeId)
    {
        if (_componentSettingsMapper.TryCreateDefaultSettings(typeId, out var settings))
        {
            return settings;
        }

        throw new ArgumentException(
            $"Unknown layout component TypeId: {typeId}",
            nameof(typeId));
    }

    private string GetWidgetTitle(LayoutWidgetElement widget)
    {
        return widget.Settings switch
        {
            CommandWidgetSettings command => GetCommandOptionLabel(command.Command),
            MediaTextWidgetSettings text when widget.TypeId == ComponentTypeIds.MediaText =>
                GetMediaTextOptionLabel(text.TextKind),
            LyricsWidgetSettings lyrics when widget.TypeId == ComponentTypeIds.Lyrics =>
                GetLyricsDisplayOptionLabel(lyrics.DisplayMode),
            MetricsWidgetSettings metrics => GetMetricOptionLabel(metrics.Metric),
            WirelessBatteryWidgetSettings battery => FormatWirelessBatteryWidgetTitle(battery),
            _ when _componentRegistry.TryGet(widget.TypeId, out var definition) =>
                Loc.Get(definition.Metadata.NameResourceKey),
            _ => widget.TypeId
        };
    }

    private static string FormatWirelessBatteryWidgetTitle(WirelessBatteryWidgetSettings battery)
    {
        var baseTitle = Loc.Get("Settings.LayoutWidget.WirelessBatteryTitle");
        if (battery.MatchMode == WirelessBatteryMatchMode.SpecificDevice &&
            !string.IsNullOrWhiteSpace(battery.TargetDeviceName))
        {
            return $"{baseTitle} · {battery.TargetDeviceName}";
        }

        return battery.DeviceCategory == WirelessDeviceCategory.Any
            ? baseTitle
            : $"{baseTitle} · {Loc.Get(GetWirelessDeviceCategoryKey(battery.DeviceCategory))}";
    }

    private static string GetCommandOptionLabel(MediaCommandKind command) =>
        Loc.Get(GetCommandOptionKey(command));

    private static string GetMediaTextOptionLabel(MediaTextKind kind) => kind switch
    {
        MediaTextKind.Title => Loc.Get("Settings.Layout.PropertyTextTitle"),
        MediaTextKind.Artist => Loc.Get("Settings.Layout.PropertyTextArtist"),
        MediaTextKind.Source => Loc.Get("Settings.Layout.PropertyTextSource"),
        MediaTextKind.TitleAndArtist => Loc.Get("Settings.Layout.PropertyTextTitleAndArtist"),
        _ => Loc.Get("Settings.LayoutWidget.MediaTextTitle")
    };

    private static string GetLyricsDisplayOptionLabel(LyricsDisplayMode mode) => mode switch
    {
        LyricsDisplayMode.CurrentLine => Loc.Get("Settings.Layout.PropertyLyricsCurrentLine"),
        LyricsDisplayMode.FloatingThreeLine => Loc.Get("Settings.Layout.PropertyLyricsFloatingThreeLine"),
        _ => Loc.Get("Settings.Layout.PropertyLyricsCurrentAndNext")
    };

    private static string GetMetricOptionLabel(MetricKind metric) =>
        Loc.Get(GetMetricOptionKey(metric));

    private static string GetSlotName(LayoutSlotKind slotKind) => Loc.Get(GetSlotResourceKey(slotKind));

    private static string GetSlotResourceKey(LayoutSlotKind slotKind) => slotKind switch
    {
        LayoutSlotKind.Secondary => "Settings.Layout.EditorNearContent",
        LayoutSlotKind.Expanded => "Settings.Layout.EditorExpandedContent",
        LayoutSlotKind.Triggered => "Settings.Layout.EditorTriggeredContent",
        _ => "Settings.Layout.EditorLeaveContent"
    };

    private static string GetEdgeName(LayoutEdge edge) => Loc.Get(GetEdgeResourceKey(edge));

    private static string GetEdgeResourceKey(LayoutEdge edge) => edge switch
    {
        LayoutEdge.Top => "Settings.Layout.EdgeTop",
        LayoutEdge.Right => "Settings.Layout.EdgeRight",
        LayoutEdge.Bottom => "Settings.Layout.EdgeBottom",
        LayoutEdge.Left => "Settings.Layout.EdgeLeft",
        _ => "Settings.Layout.EdgeTop"
    };

    private static string GetCommandOptionKey(MediaCommandKind command) => command switch
    {
        MediaCommandKind.Previous => "Main.Control.Previous",
        MediaCommandKind.PlayPause => "Main.Control.Play",
        MediaCommandKind.Next => "Main.Control.Next",
        MediaCommandKind.SelectSource => "Main.Menu.ShowSource",
        MediaCommandKind.AdjustVolume => "Main.Volume.Current",
        MediaCommandKind.SelectOutputDevice => "Main.Device.Output",
        MediaCommandKind.SelectInputDevice => "Main.Device.Input",
        _ => "Settings.Layout.PropertyCommand"
    };

    private static string GetMetricOptionKey(MetricKind metric) => metric switch
    {
        MetricKind.SystemMemory => "Settings.Layout.PropertyMetricMemory",
        MetricKind.SystemCpu => "Settings.Layout.PropertyMetricCpu",
        MetricKind.SystemGpu => "Settings.Layout.PropertyMetricGpu",
        MetricKind.ProcessMemory => "Settings.Layout.PropertyMetricApp",
        MetricKind.CpuTemperature => "Settings.Layout.PropertyMetricCpuTemperature",
        MetricKind.GpuTemperature => "Settings.Layout.PropertyMetricGpuTemperature",
        _ => "Settings.Layout.PropertyMetric"
    };

    private static string GetComponentCategoryResourceKey(ComponentCategory category) => category switch
    {
        ComponentCategory.Media => "Settings.Layout.CategoryMedia",
        ComponentCategory.Controls => "Settings.Layout.CategoryControls",
        ComponentCategory.Audio => "Settings.Layout.CategoryAudio",
        ComponentCategory.System => "Settings.Layout.CategorySystem",
        ComponentCategory.Plugin => "Settings.Layout.CategoryPlugins",
        _ => "Settings.Layout.CategoryLayout"
    };

    private static ComponentCategory ToLegacyComponentCategory(
        AFMedia.Components.Abstractions.ComponentCategory category) => category switch
    {
        AFMedia.Components.Abstractions.ComponentCategory.Media => ComponentCategory.Media,
        AFMedia.Components.Abstractions.ComponentCategory.Playback => ComponentCategory.Controls,
        AFMedia.Components.Abstractions.ComponentCategory.Audio => ComponentCategory.Audio,
        AFMedia.Components.Abstractions.ComponentCategory.System => ComponentCategory.System,
        AFMedia.Components.Abstractions.ComponentCategory.Plugin => ComponentCategory.Plugin,
        _ => ComponentCategory.Layout
    };

    private sealed class LayoutDropTargetAdorner(UIElement adornedElement) : Adorner(adornedElement)
    {
        private static readonly Brush Fill = new SolidColorBrush(Color.FromArgb(46, 86, 156, 255));
        private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(86, 156, 255));
        private static readonly Pen Outline = new(Accent, 2);

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            var width = AdornedElement.RenderSize.Width;
            var height = AdornedElement.RenderSize.Height;
            var bounds = new Rect(1, 1, Math.Max(0, width - 2), Math.Max(0, height - 2));
            drawingContext.DrawRoundedRectangle(Fill, Outline, bounds, 4, 4);
            if (width >= height)
            {
                drawingContext.DrawRoundedRectangle(
                    Accent,
                    null,
                    new Rect(Math.Max(1, width - 5), 5, 3, Math.Max(0, height - 10)),
                    1.5,
                    1.5);
            }
            else
            {
                drawingContext.DrawRoundedRectangle(
                    Accent,
                    null,
                    new Rect(5, Math.Max(1, height - 5), Math.Max(0, width - 10), 3),
                    1.5,
                    1.5);
            }
        }
    }

    internal enum LayoutEditorNodeKind
    {
        InlineContainer,
        EdgeContainer,
        Widget,
        Slot
    }

    private sealed record LayoutDropTarget(string ContainerId, LayoutSlotKind SlotKind);

    private sealed record PaletteEntry(
        string Token,
        string Label,
        string Description,
        ComponentCategory Category);

    internal sealed record LayoutEditorSelection(
        string InstanceId,
        LayoutEditorNodeKind Kind,
        string? ParentContainerId,
        LayoutSlotKind SlotKind,
        object Model);
}
