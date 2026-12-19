using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Components.Wpf.BuiltIn.InputDevice;
using AFMedia.Components.Plugins;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.Models;
using AFMedia.Controls;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Models;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ComponentLayoutSurfaceTests
{
    [STATestMethod]
    public void DesignDragUsesFractionalScreenScale()
    {
        using var source = new HwndSource(new HwndSourceParameters("Layout drag test")
        {
            Width = 200,
            Height = 200
        });
        var surface = new Border { RenderTransform = new ScaleTransform(0.7, 0.7) };
        var root = new Canvas { Children = { surface } };
        source.RootVisual = root;
        root.UpdateLayout();
        var device = source.CompositionTarget.TransformToDevice;

        var (x, y) = ComponentLayoutSurface.GetDesignScreenScale(surface);

        Assert.AreEqual(0.7 * device.M11, x, 0.0001);
        Assert.AreEqual(0.7 * device.M22, y, 0.0001);
    }

    [STATestMethod]
    public void SelectedMiddleContainerRaisesItsDesignLayerAboveAdjacentContainers()
    {
        _ = Application.Current ?? new Application();
        var profile = LayoutDefaultTemplates.LoadDocument().Get(AFMedia.Layout.Models.LayoutProfileKey.Horizontal);
        using var surface = new ComponentLayoutSurface();

        surface.SetDesignMode(true);
        surface.Apply(profile, pointerNear: true);
        surface.SetDesignSelection("media-interaction::slot::secondary");

        var root = (Canvas)surface.Children[0];
        var selectedWidth = profile.Containers
            .OfType<AFMedia.Layout.Models.LayoutContainerElement>()
            .Single(item => item.InstanceId == "media-interaction")
            .GridBounds!.Width * profile.Grid.CellSizeDip;
        var selected = root.Children
            .OfType<FrameworkElement>()
            .Single(element => Math.Abs(element.Width - selectedWidth) < 0.01);
        var adjacent = root.Children
            .OfType<UIElement>()
            .Where(child => !ReferenceEquals(child, selected))
            .ToArray();

        Assert.IsGreaterThan(
            adjacent.Select(Panel.GetZIndex).DefaultIfEmpty(0).Max(),
            Panel.GetZIndex(selected),
            "选中的中间容器必须盖过相邻容器，否则边缘缩放手柄无法命中。");
    }

    [STATestMethod]
    public void DesignResizeHandlesUseSmallGrayTargetsAtTheFrameEdges()
    {
        _ = Application.Current ?? new Application();
        var profile = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        using var surface = new ComponentLayoutSurface();

        surface.SetDesignMode(true);
        surface.Apply(profile, pointerNear: true);
        surface.SetDesignSelection("media-interaction::slot::secondary");
        surface.Measure(new Size(900, 300));
        surface.Arrange(new Rect(0, 0, 900, 300));
        surface.UpdateLayout();

        var resizeCursors = new[]
        {
            Cursors.SizeWE,
            Cursors.SizeNWSE,
            Cursors.SizeNS,
            Cursors.SizeNESW
        };
        var handles = EnumerateVisualDescendants(surface)
            .OfType<Thumb>()
            .Where(thumb => resizeCursors.Contains(thumb.Cursor))
            .Where(thumb => VisualTreeHelper.GetParent(thumb) is UIElement
            {
                Visibility: Visibility.Visible
            })
            .ToArray();

        Assert.HasCount(8, handles, "预览框应显示八个方向的缩放手柄。");
        var handleLayer = VisualTreeHelper.GetParent(handles[0]);
        var overlay = VisualTreeHelper.GetParent(handleLayer);
        var selectedFrame = VisualTreeHelper.GetParent(overlay) as Border;
        Assert.IsNotNull(selectedFrame);
        Assert.AreEqual(Brushes.Gray, selectedFrame.BorderBrush);
        Assert.AreEqual(new Thickness(1), selectedFrame.BorderThickness);
        var overlayElement = (FrameworkElement)overlay;
        Assert.AreEqual(selectedFrame.ActualWidth, overlayElement.ActualWidth, 0.001,
            "容器内容必须占满外框宽度，避免右边的组件被裁切。");
        Assert.AreEqual(selectedFrame.ActualHeight, overlayElement.ActualHeight, 0.001,
            "容器内容必须占满外框高度，避免底边的组件被裁切。");
        var layer = (FrameworkElement)handleLayer;
        var clip = layer.Clip as RectangleGeometry;
        Assert.IsNotNull(clip, "手柄层应使用圆角裁剪，避免四角超出预览框。");
        Assert.AreEqual(layer.ActualWidth, clip.Rect.Width, 0.001);
        Assert.AreEqual(layer.ActualHeight, clip.Rect.Height, 0.001);
        Assert.IsFalse(clip.FillContains(new Point(0, 0)), "圆角外的部分应被裁剪。");
        Assert.IsTrue(clip.FillContains(new Point(3, 3)), "四角手柄的可见部分应保留。");
        foreach (var handle in handles)
        {
            Assert.AreEqual(4.0, handle.Width, 0.001);
            Assert.AreEqual(4.0, handle.Height, 0.001);
            Assert.AreEqual(Brushes.DimGray, handle.Background);
            Assert.AreEqual(Brushes.DimGray, handle.BorderBrush);
            Assert.AreNotEqual(
                DependencyProperty.UnsetValue,
                handle.ReadLocalValue(Control.TemplateProperty),
                "缩放手柄必须显式使用纯色模板，避免系统默认模板绘制白色立体方块。");
            Assert.AreEqual(typeof(Border), handle.Template?.VisualTree?.Type,
                "缩放手柄模板只应绘制纯色方块，不应包含默认立体装饰。");
            Assert.AreEqual(1, handle.Opacity, 0.001,
                "灰色缩放手柄应保持不透明。");
            Assert.AreEqual(new Thickness(0), handle.Margin,
                "缩放手柄应贴住预览框内缘。");
        }
    }

    [STATestMethod]
    public void NonUniformSurfaceScaleKeepsComponentContentAspectRatio()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument()
            .Get(LayoutProfileKey.Horizontal);
        var profile = baseline with
        {
            Surface = baseline.Surface with
                {
                    LengthScalePercent = 90,
                    ThicknessScalePercent = 70
                }
        };
        using var surface = new ComponentLayoutSurface();

        surface.Apply(profile, pointerNear: true);

        var root = (Canvas)surface.Children[0];
        var transform = root.LayoutTransform as ScaleTransform;
        Assert.IsNotNull(transform);
        Assert.AreEqual(transform.ScaleX, transform.ScaleY, 0.0001,
            "长度和厚度分别缩小时，组件根节点必须等比缩放，避免所有图标和文字被压扁。");
    }

    [STATestMethod]
    public void ComponentRootIsCenteredInsideItsSurface()
    {
        _ = Application.Current ?? new Application();
        var profile = LayoutDefaultTemplates.LoadDocument()
            .Get(LayoutProfileKey.Horizontal);
        using var surface = new ComponentLayoutSurface();

        surface.Apply(profile, pointerNear: true);

        var root = (Canvas)surface.Children[0];
        Assert.AreEqual(HorizontalAlignment.Center, root.HorizontalAlignment);
        Assert.AreEqual(VerticalAlignment.Center, root.VerticalAlignment);
    }

    [STATestMethod]
    public void DesignTriggeredPreviewSlotRemainsIndependentAfterPointerStateIsApplied()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = baseline.Containers.Single(item => item.InstanceId == "media-interaction");
        var triggerWidget = container.SecondarySlot.Children
            .OfType<LayoutWidgetElement>()
            .First() with
        {
            InstanceId = "trigger-preview-widget",
            GridBounds = new LayoutGridRect(0, 0, 6, 3)
        };
        var profile = baseline with
        {
            Containers = baseline.Containers
                .Select(item => item.InstanceId == container.InstanceId
                    ? item with
                    {
                        TriggeredSlot = new LayoutSlot(
                            "triggered",
                            [triggerWidget])
                    }
                    : item)
                .ToArray()
        };
        using var surface = new ComponentLayoutSurface();

        surface.SetDesignMode(true);
        surface.Apply(profile, pointerNear: true);
        surface.SetApplicationTriggered(true);
        surface.SetHoverSwitchState(false);

        var host = FindThreeSlotHost((Canvas)surface.Children[0]);
        Assert.IsNotNull(host);
        Assert.AreEqual(Visibility.Hidden, host.Children[1].Visibility);
        Assert.AreEqual(Visibility.Visible, host.Children[2].Visibility);
    }

    [STATestMethod]
    public void RuntimeNearSlotTakesPriorityWhileApplicationTriggerRemainsActive()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = baseline.Containers.Single(item => item.InstanceId == "media-interaction");
        var triggerWidget = container.SecondarySlot.Children
            .OfType<LayoutWidgetElement>()
            .First() with
        {
            InstanceId = "trigger-preview-widget",
            GridBounds = new LayoutGridRect(0, 0, 6, 3)
        };
        var profile = baseline with
        {
            Containers = baseline.Containers
                .Select(item => item.InstanceId == container.InstanceId
                    ? item with
                    {
                        TriggeredSlot = new LayoutSlot("triggered", [triggerWidget]),
                        Animation = item.Animation with { Enabled = false, DurationMilliseconds = 0 }
                    }
                    : item)
                .ToArray()
        };
        using var surface = new ComponentLayoutSurface();

        surface.Apply(profile, pointerNear: false);
        surface.SetApplicationTriggered(true);
        surface.SetPointerNear(true);

        var host = FindThreeSlotHost((Canvas)surface.Children[0]);
        Assert.IsNotNull(host);
        Assert.AreEqual(Visibility.Hidden, host.Children[0].Visibility);
        Assert.AreEqual(Visibility.Visible, host.Children[1].Visibility);
        Assert.AreEqual(Visibility.Hidden, host.Children[2].Visibility);
    }

    [STATestMethod]
    public void DesignPreviewStateSwitchesIndependentNearAndTriggeredSlots()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = baseline.Containers.Single(item => item.InstanceId == "media-interaction");
        var nearWidget = container.SecondarySlot.Children.OfType<LayoutWidgetElement>().First() with
        {
            InstanceId = "near-preview-widget"
        };
        var triggeredWidget = nearWidget with
        {
            InstanceId = "triggered-preview-widget",
            Settings = new MediaTextWidgetSettings(MediaTextKind.Artist, false, 14, 1)
        };
        var profile = baseline with
        {
            Containers = baseline.Containers.Select(item => item.InstanceId == container.InstanceId
                ? item with
                {
                    SecondarySlot = new LayoutSlot("near", [nearWidget]),
                    TriggeredSlot = new LayoutSlot("triggered", [triggeredWidget]),
                    Animation = item.Animation with { Enabled = false, DurationMilliseconds = 0 }
                }
                : item).ToArray()
        };
        using var surface = new ComponentLayoutSurface();

        surface.SetDesignMode(true);
        surface.Apply(profile, pointerNear: false);

        SettingsWindow.ApplyPreviewState(surface, pointerNear: true, applicationTriggered: false);
        var host = FindThreeSlotHost((Canvas)surface.Children[0]);
        Assert.IsNotNull(host);
        Assert.AreEqual(Visibility.Hidden, host.Children[0].Visibility);
        Assert.AreEqual(Visibility.Visible, host.Children[1].Visibility);
        Assert.AreEqual(Visibility.Hidden, host.Children[2].Visibility);

        SettingsWindow.ApplyPreviewState(surface, pointerNear: false, applicationTriggered: true);
        Assert.AreEqual(Visibility.Hidden, host.Children[0].Visibility);
        Assert.AreEqual(Visibility.Hidden, host.Children[1].Visibility);
        Assert.AreEqual(Visibility.Visible, host.Children[2].Visibility);

        using var runtimeSurface = new ComponentLayoutSurface();
        runtimeSurface.Apply(profile, pointerNear: false);
        runtimeSurface.SetApplicationTriggered(true);
        var runtimeHost = FindThreeSlotHost((Canvas)runtimeSurface.Children[0]);
        Assert.IsNotNull(runtimeHost);
        Assert.AreEqual(Visibility.Hidden, runtimeHost.Children[0].Visibility);
        Assert.AreEqual(Visibility.Hidden, runtimeHost.Children[1].Visibility);
        Assert.AreEqual(Visibility.Visible, runtimeHost.Children[2].Visibility);
    }

    [STATestMethod]
    public void NearAndTriggeredSlotsRenderIndependentDesignFrames()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = baseline.Containers.Single(item => item.InstanceId == "media-interaction");
        var nearBounds = new LayoutGridRect(2, 0, 12, 5);
        var triggeredBounds = new LayoutGridRect(16, 0, 10, 5);
        var profile = baseline with
        {
            Containers = baseline.Containers.Select(item => item.InstanceId == container.InstanceId
                ? item with
                {
                    SecondarySlot = item.SecondarySlot with { GridBounds = nearBounds },
                    TriggeredSlot = (item.TriggeredSlot ?? LayoutSlot.Empty("triggered")) with
                    {
                        GridBounds = triggeredBounds
                    }
                }
                : item).ToArray()
        };
        using var surface = new ComponentLayoutSurface();

        surface.SetDesignMode(true);
        surface.Apply(profile, pointerNear: true);

        var root = (Canvas)surface.Children[0];
        var nearFrame = FindTaggedElement(root, "media-interaction::slot::secondary");
        var triggeredFrame = FindTaggedElement(root, "media-interaction::slot::triggered");
        Assert.IsNotNull(nearFrame);
        Assert.IsNotNull(triggeredFrame);
        Assert.AreEqual(nearBounds.Width * profile.Grid.CellSizeDip, nearFrame.Width);
        Assert.AreEqual(triggeredBounds.Width * profile.Grid.CellSizeDip, triggeredFrame.Width);
        Assert.AreEqual(nearBounds.X * profile.Grid.CellSizeDip, Canvas.GetLeft(nearFrame));
        Assert.AreEqual(triggeredBounds.X * profile.Grid.CellSizeDip, Canvas.GetLeft(triggeredFrame));
    }

    [STATestMethod]
    public void HoverContentFramesHaveNoSelectableParentFrame()
    {
        _ = Application.Current ?? new Application();
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        using var surface = new ComponentLayoutSurface();
        surface.SetDesignMode(true);
        surface.Apply(profile, pointerNear: true);
        var host = FindThreeSlotHost(surface);
        Assert.IsNotNull(host);

        for (var parent = VisualTreeHelper.GetParent(host); parent != surface;
             parent = VisualTreeHelper.GetParent(parent))
        {
            Assert.IsNotInstanceOfType<Border>(parent,
                "三个状态的内容框之外不应再绘制可选中的父框。");
        }

        SettingsWindow.ApplyPreviewState(surface, pointerNear: false, applicationTriggered: false);
        var leave = FindTaggedElement(host, "media-interaction");
        Assert.IsNotNull(leave, "隐藏父框后，离开时内容仍须有自己的编辑边框。");
        Assert.AreEqual(Visibility.Visible, host.Children[0].Visibility);
        Assert.AreEqual(Visibility.Visible, leave.Visibility);
        surface.SetDesignSelection("media-interaction");
        var visibleHandles = EnumerateVisualDescendants(surface).OfType<Thumb>()
            .Where(thumb => VisualTreeHelper.GetParent(thumb) is UIElement { Visibility: Visibility.Visible }).ToArray();
        Assert.HasCount(8, visibleHandles, "离开时内容仍须支持八方向缩放。");
    }

    [STATestMethod]
    public void ResizingLeaveContentUpdatesItsClippingCanvasWithoutRebuilding()
    {
        _ = Application.Current ?? new Application();
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        using var surface = new ComponentLayoutSurface();
        surface.SetDesignMode(true);
        surface.Apply(profile, pointerNear: false);
        var owner = profile.Containers.Single(item => item.InstanceId == "media-interaction");
        var bounds = owner.GridBounds!;
        var resized = owner with { GridBounds = bounds with { Width = bounds.Width + 5, Height = bounds.Height + 2 } };
        surface.RefreshDesignGeometry(profile with
        {
            Containers = profile.Containers.Select(item => item.InstanceId == owner.InstanceId ? resized : item).ToArray()
        });
        var frame = (Border)FindTaggedElement(surface, owner.InstanceId)!;
        var clipCanvas = (Canvas)VisualTreeHelper.GetParent(frame);
        var content = ((Grid)frame.Child).Children.OfType<Canvas>().Single();
        var width = (bounds.Width + 5) * profile.Grid.CellSizeDip;
        var height = (bounds.Height + 2) * profile.Grid.CellSizeDip;
        Assert.AreEqual((double)width, clipCanvas.Width, "离开框放大后，裁切画布必须同步扩大。");
        Assert.AreEqual((double)height, clipCanvas.Height);
        Assert.AreEqual((double)width, content.Width);
        Assert.AreEqual((double)height, content.Height);
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StaticAndEdgeContainersKeepTheirContentCanvasInSyncAcrossResizes(bool edge)
    {
        _ = Application.Current ?? new Application();
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var owner = profile.Containers.First(item => item.ContainerKind == LayoutContainerKind.Static) with
        {
            GridBounds = new LayoutGridRect(0, 0, 20, 12),
            PrimarySlot = LayoutSlot.Empty("content")
        };
        var collapse = new LayoutCollapseContainer("edge", true, new LayoutGridRect(0, 12, 20, 12),
            new LayoutAttachment(owner.InstanceId, LayoutEdge.Bottom), 6, 72,
            LayoutAnimationSettings.Default, LayoutSlot.Empty("expanded"));
        profile = profile with { Containers = [owner], CollapseContainers = [collapse] };
        using var surface = new ComponentLayoutSurface();
        surface.SetDesignMode(true);
        if (edge) surface.ApplyEdge(profile, collapse);
        else surface.Apply(profile, pointerNear: false);
        var frame = edge ? (Border)surface.Children[0] : (Border)((Canvas)surface.Children[0]).Children[0];
        var root = ((Grid)frame.Child).Children.OfType<Canvas>().Single();
        var content = root.Children.OfType<Canvas>().Single();
        foreach (var width in new[] { 25, 22, 28, 4 })
        {
            var height = width == 4 ? 3 : 14;
            var resized = new LayoutGridRect(0, edge ? 12 : 0, width, height);
            surface.RefreshDesignGeometry(profile with
            {
                Containers = [edge ? owner : owner with { GridBounds = resized }],
                CollapseContainers = [edge ? collapse with { GridBounds = resized } : collapse]
            });
            Assert.AreEqual((double)(width * profile.Grid.CellSizeDip), root.Width, "外框变化后，旧的裁切画布不能继续拦截新区域。");
            Assert.AreEqual(root.Width, content.Width);
            Assert.AreEqual((double)(height * profile.Grid.CellSizeDip), content.Height);
            surface.Measure(new Size(700, 300));
            surface.Arrange(new Rect(0, 0, 700, 300));
            surface.UpdateLayout();
            Assert.AreEqual((double)(width * profile.Grid.CellSizeDip), frame.ActualWidth, 0.001,
                "空容器也应按网格缩小，不能被运行时的占位最小宽度锁住。");
            Assert.AreEqual((double)(height * profile.Grid.CellSizeDip), frame.ActualHeight, 0.001);
        }
    }

    [STATestMethod]
    public void AutomaticBatteryFollowsAwakeDevicesAndUsesTheirIcons()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = baseline.Containers.First(c => c.ContainerKind == LayoutContainerKind.Static) with
        {
            GridBounds = new LayoutGridRect(0, 0, 30, 5),
            PrimarySlot = new LayoutSlot("content", [
                Widget("auto", 0, new()),
                Widget("mouse", 10, new(DeviceCategory: WirelessDeviceCategory.Mouse)),
                Widget("specific", 20, new(WirelessBatteryMatchMode.SpecificDevice, TargetDeviceKey: "buds"))
            ])
        };
        static LayoutWidgetElement Widget(string id, int x, WirelessBatteryWidgetSettings settings) =>
            new(id, true, LayoutGeometry.Auto, AFMedia.Components.Abstractions.ComponentTypeIds.WirelessBattery,
                settings, GridBounds: new LayoutGridRect(x, 0, 10, 5));
        using var surface = new ComponentLayoutSurface();
        surface.Apply(baseline with { Containers = [container], CollapseContainers = [] }, pointerNear: false);
        surface.Measure(new Size(480, 120));
        surface.Arrange(new Rect(0, 0, 480, 120));
        surface.UpdateLayout();
        var views = EnumerateVisualDescendants(surface).OfType<WirelessBatteryView>()
            .Select(v => (WirelessBatteryViewModel)v.DataContext).ToDictionary(vm => vm.InstanceId);
        var automatic = views["auto"];
        var glyph = automatic.IconGlyph;
        var mouse = new WirelessDeviceBatteryInfo("m", "Mouse", "USB", "mouse", 32, null, null, false, false, false, true);
        var buds = mouse with { Key = "buds", Name = "Buds", Kind = "earbuds", Percent = 86 };
        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty with { Devices = [mouse, buds] });
        Assert.AreEqual("32%", automatic.DisplayText);
        Assert.AreEqual(views["mouse"].IconGlyph, automatic.IconGlyph);
        Assert.AreNotEqual(glyph, automatic.IconGlyph);
        Assert.IsTrue(views["specific"].IsEarbuds);

        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty with { Devices = [mouse with { Asleep = true }, buds] });
        Assert.AreEqual("buds", automatic.DeviceKey);
        Assert.AreEqual("86%", automatic.DisplayText);
        Assert.AreEqual("32%", views["mouse"].DisplayText);
        Assert.AreEqual(0, views["mouse"].BatteryTone);
        Assert.IsLessThan(automatic.DisplayOpacity, views["mouse"].DisplayOpacity);
        Assert.IsTrue(automatic.IsEarbuds);
        Assert.AreEqual(views["specific"].IconGlyph, automatic.IconGlyph);
        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty);
        Assert.IsNull(automatic.DeviceKey);
        Assert.AreEqual(glyph, automatic.IconGlyph);
        Assert.AreNotEqual(views["specific"].IconGlyph, glyph);
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FixedBatteryCompactsOnlyItsOwnLaneAndSlotUntilReconnect(bool vertical)
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Get(
            vertical ? LayoutProfileKey.Vertical : LayoutProfileKey.Horizontal);
        LayoutGridRect Bounds(int start, int lane, int length = 3, int span = 2) => vertical
            ? new(lane, start, span, length) : new(start, lane, length, span);
        var fixedWidget = new WirelessBatteryWidgetSettings(WirelessBatteryMatchMode.SpecificDevice,
            WirelessDeviceCategory.Mouse, "bound", "Mouse");
        var container = baseline.Containers.First() with
        {
            ContainerKind = LayoutContainerKind.HoverSwitch,
            Orientation = LayoutFlowOrientation.Automatic,
            GridBounds = Bounds(0, 0, 24, 5),
            PrimarySlot = new LayoutSlot("content", [
                BatteryWidget("after", Bounds(6, 0)),
                BatteryWidget("bound", Bounds(2, 0), fixedWidget),
                BatteryWidget("other-lane", Bounds(6, 2)),
                BatteryWidget("spanning", Bounds(10, 0, 3, 4)),
                BatteryWidget("behind-span", Bounds(14, 0))
            ]),
            SecondarySlot = new LayoutSlot("hover", [BatteryWidget("other-slot", Bounds(6, 0))]),
            TriggeredSlot = null
        };
        var second = container with
        {
            InstanceId = "other-container",
            ContainerKind = LayoutContainerKind.Static,
            GridBounds = Bounds(24, 0, 10, 5),
            PrimarySlot = new LayoutSlot("content", [BatteryWidget("outside", Bounds(6, 0))]),
            SecondarySlot = LayoutSlot.Empty("hover")
        };
        using var surface = new ComponentLayoutSurface();
        surface.Apply(baseline with { Containers = [container, second], CollapseContainers = [] }, false);
        var widgets = EnumerateVisualDescendants(surface).OfType<ContentControl>()
            .Where(view => view.Content is WirelessBatteryViewModel)
            .ToDictionary(view => ((WirelessBatteryViewModel)view.Content).InstanceId,
                view => (FrameworkElement)view.Parent);
        double Position(string id) => (vertical ? Canvas.GetTop(widgets[id]) : Canvas.GetLeft(widgets[id]))
            / baseline.Grid.CellSizeDip;

        var bound = new WirelessDeviceBatteryInfo("bound", "Mouse", "USB", "mouse", 38,
            null, null, false, false, false, true);
        var sameName = bound with { Key = "second" };
        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty with
        {
            Devices = [sameName, bound with { Connected = false }]
        });
        Assert.AreEqual(Visibility.Collapsed, widgets["bound"].Visibility);
        Assert.AreEqual(3d, Position("after"));
        Assert.AreEqual(6d, Position("other-lane"));
        Assert.AreEqual(6d, Position("other-slot"));
        Assert.AreEqual(6d, Position("outside"));
        Assert.AreEqual(10d, Position("spanning"));
        Assert.IsGreaterThanOrEqualTo(13d, Position("behind-span"));
        Assert.AreEqual(Bounds(6, 0), container.PrimarySlot.Children[0].GridBounds);

        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty);
        Assert.AreEqual(3d, Position("after"));
        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty with
        {
            Devices = [bound with { Asleep = true, Connected = false }]
        });
        Assert.AreEqual(Visibility.Visible, widgets["bound"].Visibility);
        Assert.AreEqual(6d, Position("after"));
        Assert.AreEqual(14d, Position("behind-span"));
        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty with { Devices = [bound] });
        Assert.AreEqual(Visibility.Visible, widgets["bound"].Visibility);
        Assert.AreEqual(6d, Position("after"));
    }

    private static LayoutWidgetElement BatteryWidget(string id, LayoutGridRect bounds,
        WirelessBatteryWidgetSettings? settings = null) =>
        new(id, true, LayoutGeometry.Auto, AFMedia.Components.Abstractions.ComponentTypeIds.WirelessBattery,
            settings ?? new(), GridBounds: bounds);

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OfflineBatteryRetainsItsIdentityInEditorAndPalette(bool designMode)
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var container = baseline.Containers.First() with
        {
            PrimarySlot = new LayoutSlot("content", [BatteryWidget("fixed", new(0, 0, 8, 4),
                new(WirelessBatteryMatchMode.SpecificDevice, WirelessDeviceCategory.Mouse, "a", "Desk mouse"))])
        };
        using var surface = new ComponentLayoutSurface { IsPreview = !designMode };
        surface.SetDesignMode(designMode);
        surface.SetWirelessBatterySettings(new(DevicePreferences: new() { ["a"] = new(IconKind: "earbuds") }));
        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty);
        surface.Apply(baseline with { Containers = [container], CollapseContainers = [] }, false);

        var view = EnumerateVisualDescendants(surface).OfType<ContentControl>()
            .Single(item => item.Content is WirelessBatteryViewModel);
        var battery = (WirelessBatteryViewModel)view.Content;
        Assert.AreEqual("Desk mouse", battery.DeviceName);
        Assert.IsTrue(battery.IsEarbuds);
        Assert.IsLessThan(1d, battery.DisplayOpacity);
        Assert.AreEqual(AFMedia.Services.Localization.Get("Main.Plugin.WirelessBatteryOffline"), battery.DisplayText);
        for (var parent = view.Parent as FrameworkElement; parent is not null; parent = parent.Parent as FrameworkElement)
            Assert.AreEqual(Visibility.Visible, parent.Visibility);
    }

    [STATestMethod]
    public void CarouselOrderSurvivesReorderingAndAdvancesPastExcludedOrDisconnectedDevices()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var container = baseline.Containers.First() with
        {
            GridBounds = new(0, 0, 20, 5),
            PrimarySlot = new LayoutSlot("content", [
                BatteryWidget("filtered", new(0, 0, 10, 5), new(ExcludedDeviceKeys: ["SKIP"])),
                BatteryWidget("all", new(10, 0, 10, 5))
            ])
        };
        using var surface = new ComponentLayoutSurface();
        surface.Apply(baseline with { Containers = [container], CollapseContainers = [] }, false);
        surface.SetWirelessBatterySettings(new(DevicePreferences: new()
        {
            ["hidden"] = new(HiddenInList: true), ["fan"] = new(IconKind: "earbuds")
        }));
        var first = new WirelessDeviceBatteryInfo("first", "Mouse", "USB", "mouse", 37,
            null, null, false, false, false, true);
        var second = first with { Key = "second" };
        var skip = first with { Key = "skip" };
        var fan = first with { Key = "fan", Kind = "cooler", Percent = null,
            Cooler = new(1500, 1600, 1, true, [1600, 2100, 2800, 3600], [true, true, true, true]) };
        var hidden = first with { Key = "hidden" };
        var offline = first with { Key = "offline", Connected = false };
        var initial = WirelessDeviceBatterySnapshot.Empty with
        {
            Devices = [first, first with { Key = "FIRST" }, second, hidden, skip, offline, fan]
        };
        surface.SetWirelessBatterySnapshot(initial);
        var views = EnumerateVisualDescendants(surface).OfType<ContentControl>()
            .Where(view => view.Content is WirelessBatteryViewModel)
            .ToDictionary(view => ((WirelessBatteryViewModel)view.Content).InstanceId);
        var filtered = (WirelessBatteryViewModel)views["filtered"].Content;
        var all = (WirelessBatteryViewModel)views["all"].Content;
        void Next(string id) => views[id].RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,
            Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });

        Next("filtered");
        Assert.AreEqual("second", filtered.DeviceKey);
        surface.SetWirelessBatterySnapshot(initial with { Devices = [skip, second, first, fan, hidden, offline] });
        Next("all");
        Assert.AreEqual("second", all.DeviceKey);
        surface.SetWirelessBatterySnapshot(initial with { Devices = [first, second with { Connected = false }, hidden, skip, offline, fan] });
        Assert.AreEqual("skip", all.DeviceKey);
        Assert.AreEqual("fan", filtered.DeviceKey);
        Assert.IsTrue(filtered.IsEarbuds);
        Assert.AreEqual("1500", filtered.DisplayText);
        Assert.IsNull(filtered.BatteryPercent);
        surface.SetWirelessBatterySnapshot(initial with { Devices = [first, skip, fan, first with { Key = "new" }] });
        Next("filtered");
        Assert.AreEqual("new", filtered.DeviceKey);
        surface.SetWirelessBatterySnapshot(initial with { Devices = [skip, hidden, offline] });
        Assert.IsNull(filtered.DeviceKey);
        Assert.AreEqual(Visibility.Visible, ((Grid)views["filtered"].Parent).Visibility);
    }

    [TestMethod]
    public void CarouselDeviceListExcludesUnavailableAndUnreadableBatteryDevicesButKeepsZeroAndCooler()
    {
        var active = new WirelessDeviceBatteryInfo("active", "Mouse", "USB", "mouse", 37,
            null, null, false, false, false, true);
        var devices = new[]
        {
            active,
            active with { Key = "sleeping", Asleep = true },
            active with { Key = "disconnected", Connected = false },
            active with { Key = "unknown", Percent = null, Level = null },
            active with { Key = "zero", Percent = 0 },
            active with { Key = "level-only", Percent = null, Level = "48%" },
            active with { Key = "fan", Kind = "cooler", Percent = null, Level = null },
            active with { Key = "hidden" },
            active with { Key = "next" }
        };
        var settings = new WirelessBatteryPluginSettings(DevicePreferences: new()
        {
            ["hidden"] = new(HiddenInList: true)
        });

        var actual = ComponentLayoutSurface.GetAvailableCarouselDevices(settings, devices)
            .Select(device => device.Key).ToArray();

        CollectionAssert.AreEqual(new[] { "active", "zero", "level-only", "fan", "next" }, actual);
    }

    [STATestMethod]
    public void TimedCarouselPausesOnlyTheHoveredWidgetAndLeavesManualWidgetsAlone()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var timed = new WirelessBatteryWidgetSettings(AutoRotate: true, RotationSeconds: 3);
        var container = baseline.Containers.First() with
        {
            GridBounds = new(0, 0, 40, 5),
            PrimarySlot = new LayoutSlot("content", [
                BatteryWidget("paused", new(0, 0, 10, 5), timed),
                BatteryWidget("rotating", new(10, 0, 10, 5), timed),
                BatteryWidget("manual", new(20, 0, 10, 5)),
                BatteryWidget("card", new(30, 0, 10, 5), timed)
            ])
        };
        using var surface = new ComponentLayoutSurface();
        surface.Apply(baseline with { Containers = [container], CollapseContainers = [] }, false);
        var first = new WirelessDeviceBatteryInfo("first", "Mouse", "USB", "mouse", 37,
            null, null, false, false, false, true);
        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty with
        {
            Devices =
            [
                first,
                first with { Key = "unknown", Percent = null, Level = null },
                first with { Key = "third" }
            ]
        });
        surface.Measure(new Size(400, 120));
        surface.Arrange(new Rect(0, 0, 400, 120));
        surface.UpdateLayout();
        var buttons = EnumerateVisualDescendants(surface).OfType<Button>().Where(button => button.Name == "BatteryButton")
            .ToDictionary(button => ((WirelessBatteryViewModel)button.DataContext).InstanceId);
        WirelessBatteryViewModel Vm(string id) => (WirelessBatteryViewModel)buttons[id].DataContext;
        Vm("paused").RequestHover(true, buttons["paused"]);
        Vm("card").RequestHover(true, buttons["card"]);
        Vm("card").IsHoverCardOpen = true;
        Vm("card").RequestHover(false, buttons["card"]);
        var frame = new DispatcherFrame();
        string? rotatedDeviceKey = null;
        surface.WirelessBatterySelectionChanged += battery =>
        {
            if (battery.InstanceId == "rotating")
            {
                rotatedDeviceKey = battery.DeviceKey;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            }
        };
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timeout.Tick += (_, _) => frame.Continue = false;
        timeout.Start();
        Dispatcher.PushFrame(frame);
        timeout.Stop();

        Assert.AreEqual("first", Vm("paused").DeviceKey);
        Assert.AreEqual("first", Vm("card").DeviceKey);
        Assert.AreEqual("first", Vm("manual").DeviceKey);
        Assert.AreEqual("third", rotatedDeviceKey);
        Assert.AreEqual("third", Vm("rotating").DeviceKey);
        Assert.IsFalse(Vm("rotating").IsAsleep);
    }

    [STATestMethod]
    public void AutomaticBatteryWheelCyclesOnlyVisibleCardsAndKeepsSelectionByKey()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        static LayoutWidgetElement Widget(string id, int x, WirelessBatteryWidgetSettings settings) =>
            new(id, true, LayoutGeometry.Auto, AFMedia.Components.Abstractions.ComponentTypeIds.WirelessBattery,
                settings, GridBounds: new LayoutGridRect(x, 0, 10, 5));
        var container = baseline.Containers.First(c => c.ContainerKind == LayoutContainerKind.Static) with
        {
            GridBounds = new LayoutGridRect(0, 0, 40, 5),
            PrimarySlot = new LayoutSlot("content", [
                Widget("first", 0, new()), Widget("second", 10, new()),
                Widget("mouse", 20, new(DeviceCategory: WirelessDeviceCategory.Mouse)),
                Widget("fixed", 30, new(WirelessBatteryMatchMode.SpecificDevice, TargetDeviceKey: "buds"))
            ])
        };
        using var surface = new ComponentLayoutSurface();
        var profile = baseline with { Containers = [container], CollapseContainers = [] };
        surface.Apply(profile, pointerNear: false);
        surface.SetWirelessBatterySettings(new(DevicePreferences: new()
        {
            ["hidden"] = new(HiddenInList: true),
            ["keyboard"] = new(CustomName: "Office", LowBatteryThreshold: 42)
        }));
        var mouse = new WirelessDeviceBatteryInfo("mouse", "Mouse", "USB", "mouse", 32, null, null, false, false, false, true);
        var keyboard = mouse with { Key = "keyboard", Name = "Keyboard", Kind = "keyboard", Percent = 35 };
        var buds = mouse with { Key = "buds", Name = "Buds", Kind = "earbuds", Percent = 86, Charging = true };
        var hidden = mouse with { Key = "hidden" };
        var unknown = mouse with { Key = "unknown", Name = "Unknown device", Percent = null, Level = null };
        var snapshot = WirelessDeviceBatterySnapshot.Empty with { Devices = [hidden, mouse, keyboard, unknown, buds] };
        surface.SetWirelessBatterySnapshot(snapshot);
        Dictionary<string, Button> Buttons()
        {
            surface.Measure(new Size(560, 120));
            surface.Arrange(new Rect(0, 0, 560, 120));
            surface.UpdateLayout();
            return EnumerateVisualDescendants(surface).OfType<Button>().Where(b => b.Name == "BatteryButton")
                .ToDictionary(b => ((WirelessBatteryViewModel)b.DataContext).InstanceId);
        }
        var buttons = Buttons();
        WirelessBatteryViewModel Vm(string id) => (WirelessBatteryViewModel)buttons[id].DataContext;
        bool Scroll(string id, int delta)
        {
            var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = buttons[id] };
            buttons[id].RaiseEvent(args);
            return args.Handled;
        }

        Assert.IsTrue(Scroll("first", 120));
        Assert.AreEqual("buds", Vm("first").DeviceKey);
        Assert.IsTrue(Vm("first").IsEarbuds && Vm("first").IsCharging);
        Assert.AreEqual("mouse", Vm("second").DeviceKey);
        Assert.IsTrue(Scroll("first", -120));
        Assert.AreEqual("mouse", Vm("first").DeviceKey);
        Assert.IsTrue(Scroll("first", -120));
        Assert.AreEqual("Office", Vm("first").DeviceName);
        Assert.AreEqual("35%", Vm("first").DisplayText);
        Assert.AreEqual(42, Vm("first").LowBatteryThreshold);
        Assert.AreEqual("\uE765", Vm("first").IconGlyph);
        Assert.IsFalse(Vm("first").IsEarbuds || Vm("first").IsCharging);
        Scroll("mouse", 120);
        Scroll("fixed", -120);
        Assert.AreEqual("hidden", Vm("mouse").DeviceKey);
        Assert.AreEqual("buds", Vm("fixed").DeviceKey);
        surface.SetWirelessBatterySnapshot(snapshot with
        {
            Devices = [buds, unknown, keyboard with { Asleep = true, Percent = 34 }, mouse]
        });
        surface.Apply(profile, pointerNear: false);
        buttons = Buttons();
        Assert.AreEqual("buds", Vm("first").DeviceKey);
        Assert.IsFalse(Vm("first").IsAsleep);
        Assert.AreEqual("86%", Vm("first").DisplayText);
        Assert.IsTrue(Scroll("first", 120));
        Assert.AreEqual("mouse", Vm("first").DeviceKey, "滚轮应越过休眠键盘切到下一个可用设备。");
        Assert.IsFalse(Vm("first").IsAsleep);
        Assert.IsTrue(Scroll("first", -120));
        Assert.AreEqual("buds", Vm("first").DeviceKey, "反向滚动也应跳过休眠键盘。");
        surface.SetWirelessBatterySnapshot(snapshot with
        {
            Devices = [hidden, mouse with { Connected = false }, keyboard with { Asleep = true }, unknown]
        });
        Assert.IsNull(Vm("first").DeviceKey, "无有读数且可用的设备时，不显示休眠、断连或未知电量设备。");
        surface.SetWirelessBatterySnapshot(snapshot with { Devices = [keyboard] });
        Assert.AreEqual("keyboard", Vm("first").DeviceKey, "设备恢复在线且唤醒后重新加入轮播。");
        Assert.IsFalse(Vm("first").IsAsleep);
        surface.SetWirelessBatterySnapshot(snapshot with { Devices = [unknown] });
        Assert.IsNull(Vm("first").DeviceKey, "未知电量设备不应单独占据轮播组件。");
        surface.SetWirelessBatterySnapshot(snapshot with { Devices = [unknown with { Percent = 17 }] });
        Assert.AreEqual("unknown", Vm("first").DeviceKey, "电量读数恢复后设备应重新加入轮播。");
        Assert.AreEqual("17%", Vm("first").DisplayText);
        surface.SetWirelessBatterySnapshot(snapshot with { Devices = [hidden, buds] });
        Assert.AreEqual("buds", Vm("first").DeviceKey);
        Scroll("first", 120);
        Assert.AreEqual("buds", Vm("first").DeviceKey);
        surface.SetWirelessBatterySnapshot(snapshot with { Devices = [hidden] });
        Scroll("first", -120);
        Assert.IsNull(Vm("first").DeviceKey);
        Assert.AreEqual("--%", Vm("first").DisplayText);
    }

    [STATestMethod]
    public void ConnectedDeviceWithoutBatteryReadingShowsUnknownAndReadableTooltip()
    {
        _ = Application.Current ?? new Application();
        Application.Current!.Resources["Main.Plugin.WirelessBatteryUnreadable"] = "电量不可读";
        Application.Current.Resources["Main.Plugin.WirelessBatteryUnknownShort"] = "未知";
        var baseline = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var container = baseline.Containers.First(c => c.ContainerKind == LayoutContainerKind.Static) with
        {
            GridBounds = new LayoutGridRect(0, 0, 12, 5),
            PrimarySlot = new LayoutSlot("content", [BatteryWidget("mg10", new(0, 0, 12, 5),
                new(WirelessBatteryMatchMode.SpecificDevice, WirelessDeviceCategory.Headset, "mg10", "XIBERIA MG-10"))])
        };
        using var surface = new ComponentLayoutSurface();
        surface.Apply(baseline with { Containers = [container], CollapseContainers = [] }, pointerNear: false);
        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty with
        {
            Devices = [new WirelessDeviceBatteryInfo("mg10", "XIBERIA MG-10", "2.4 GHz 接收器",
                "headset", null, null, null, false, false, false, true)]
        });

        surface.Measure(new Size(300, 100));
        surface.Arrange(new Rect(0, 0, 300, 100));
        surface.UpdateLayout();
        var button = EnumerateVisualDescendants(surface).OfType<Button>().Single(item => item.Name == "BatteryButton");
        var viewModel = (WirelessBatteryViewModel)button.DataContext;

        Assert.AreEqual("未知", viewModel.DisplayText);
        Assert.IsTrue(viewModel.IsConnected);
        Assert.IsNull(viewModel.BatteryPercent);
        Assert.AreEqual(AFMedia.Services.Localization.Get("Main.Plugin.WirelessBatteryUnreadable"),
            viewModel.BatteryStatusToolTip);
    }

    [STATestMethod]
    public void InputDeviceWidgetClickAndWheelRaiseLayoutEvents()
    {
        _ = Application.Current ?? new Application();
        var baseline = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = baseline.Containers.First(item => item.ContainerKind == LayoutContainerKind.Static);
        var inputWidget = container.PrimarySlot.Children.OfType<LayoutWidgetElement>().First() with
        {
            TypeId = AFMedia.Components.Abstractions.ComponentTypeIds.PlaybackCommand,
            Settings = new CommandWidgetSettings(MediaCommandKind.SelectInputDevice, 24),
            InstanceId = "test-input-device",
            Enabled = true,
            GridBounds = new LayoutGridRect(0, 0, 3, 3)
        };
        var profile = baseline with
        {
            Containers = baseline.Containers
                .Select(item => item.InstanceId == container.InstanceId
                    ? item with { PrimarySlot = new LayoutSlot("content", [inputWidget]) }
                    : item)
                .ToArray()
        };
        using var surface = new ComponentLayoutSurface();
        var commands = new List<(MediaCommandKind Command, FrameworkElement? Target)>();
        var wheels = new List<(MediaCommandKind Command, int Delta, FrameworkElement? Target)>();
        var hovers = new List<(bool IsHovered, FrameworkElement? Target)>();
        surface.CommandRequested += (_, args) => commands.Add((args.Command, args.PlacementTarget));
        surface.WheelRequested += (_, args) => wheels.Add((args.Command, args.Delta, args.PlacementTarget));
        surface.InputDeviceHoverChanged += (_, args) => hovers.Add((args.IsHovered, args.PlacementTarget));

        surface.Apply(profile, pointerNear: false);
        surface.Measure(new Size(900, 300));
        surface.Arrange(new Rect(0, 0, 900, 300));
        surface.UpdateLayout();

        var view = EnumerateVisualDescendants(surface)
            .OfType<InputDeviceView>()
            .Single(item => (item.DataContext as InputDeviceViewModel)?.InstanceId == "test-input-device");
        var button = EnumerateVisualDescendants(view).OfType<Button>().Single(item => item.Name == "DeviceButton");
        var host = VisualTreeHelper.GetParent(view);
        while (host is not null && host is not ContentControl)
        {
            host = VisualTreeHelper.GetParent(host);
        }
        Assert.IsNotNull(host);
        Assert.IsTrue(ComponentLayoutSurface.GetIsInteractiveElement(host));

        button.Command.Execute(button);
        Assert.HasCount(1, commands);
        Assert.AreEqual(MediaCommandKind.SelectInputDevice, commands[0].Command);
        Assert.AreSame(button, commands[0].Target);

        var wheelArgs = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
        {
            RoutedEvent = UIElement.PreviewMouseWheelEvent,
            Source = button
        };
        button.RaiseEvent(wheelArgs);
        Assert.IsTrue(wheelArgs.Handled);
        Assert.HasCount(1, wheels);
        Assert.AreEqual(MediaCommandKind.SelectInputDevice, wheels[0].Command);
        Assert.AreEqual(120, wheels[0].Delta);
        Assert.AreSame(button, wheels[0].Target);

        button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
        {
            RoutedEvent = UIElement.MouseEnterEvent,
            Source = button
        });
        button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
        {
            RoutedEvent = UIElement.MouseLeaveEvent,
            Source = button
        });
        Assert.HasCount(2, hovers);
        Assert.IsTrue(hovers[0].IsHovered);
        Assert.AreSame(button, hovers[0].Target);
        Assert.IsFalse(hovers[1].IsHovered);
        Assert.AreSame(button, hovers[1].Target);
    }

    private static Grid? FindThreeSlotHost(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is Grid grid &&
                grid.Children.Count == 3 &&
                grid.Children.OfType<Grid>().Count() == 3)
            {
                return grid;
            }

            if (FindThreeSlotHost(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static FrameworkElement? FindTaggedElement(DependencyObject root, string tag)
    {
        if (root is FrameworkElement { Tag: string value } element && value == tag)
        {
            return element;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindTaggedElement(VisualTreeHelper.GetChild(root, index), tag) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    private static IEnumerable<DependencyObject> EnumerateVisualDescendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;

            foreach (var descendant in EnumerateVisualDescendants(child))
            {
                yield return descendant;
            }
        }
    }

}
