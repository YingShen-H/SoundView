using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
        Assert.IsTrue(automatic.IsEarbuds);
        Assert.AreEqual(views["specific"].IconGlyph, automatic.IconGlyph);
        surface.SetWirelessBatterySnapshot(WirelessDeviceBatterySnapshot.Empty);
        Assert.IsNull(automatic.DeviceKey);
        Assert.AreEqual(glyph, automatic.IconGlyph);
        Assert.AreNotEqual(views["specific"].IconGlyph, glyph);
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
        var snapshot = WirelessDeviceBatterySnapshot.Empty with { Devices = [hidden, mouse, keyboard, buds] };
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
        surface.SetWirelessBatterySnapshot(snapshot with { Devices = [buds, keyboard with { Asleep = true, Percent = 34 }, mouse] });
        surface.Apply(profile, pointerNear: false);
        buttons = Buttons();
        Assert.AreEqual("keyboard", Vm("first").DeviceKey);
        Assert.IsTrue(Vm("first").IsAsleep);
        Assert.AreEqual("34%", Vm("first").DisplayText);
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
