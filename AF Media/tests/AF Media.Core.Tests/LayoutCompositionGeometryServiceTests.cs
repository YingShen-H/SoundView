using AFMedia.Layout.Models;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Editing;
using AFMedia.Layout.Runtime;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LayoutCompositionGeometryServiceTests
{
    [TestMethod]
    public void HorizontalScaleMapsLengthToWidthAndThicknessToHeight()
    {
        var profile = Profile(PlayerLayoutMode.Horizontal, length: 110, thickness: 80);

        var scale = LayoutCompositionGeometryService.GetSurfaceScale(profile);
        var size = LayoutCompositionGeometryService.CalculateScaledCompositionSize(profile);

        Assert.AreEqual(1.10, scale.X, 0.0001);
        Assert.AreEqual(0.80, scale.Y, 0.0001);
        Assert.AreEqual(8.8, size.WidthDip, 0.0001);
        Assert.AreEqual(6.4, size.HeightDip, 0.0001);
    }

    [TestMethod]
    public void VerticalScaleMapsThicknessToWidthAndLengthToHeight()
    {
        var profile = Profile(PlayerLayoutMode.Vertical, length: 115, thickness: 90);

        var scale = LayoutCompositionGeometryService.GetSurfaceScale(profile);
        var size = LayoutCompositionGeometryService.CalculateScaledCompositionSize(profile);

        Assert.AreEqual(0.90, scale.X, 0.0001);
        Assert.AreEqual(1.15, scale.Y, 0.0001);
        Assert.AreEqual(7.2, size.WidthDip, 0.0001);
        Assert.AreEqual(9.2, size.HeightDip, 0.0001);
    }

    [TestMethod]
    public void ExpandForSurfacePreservesWidgetSizeAndAddsGridSpace()
    {
        var first = Container("first", new LayoutGridRect(0, 0, 5, 2)) with
        {
            PrimarySlot = new LayoutSlot(
                "content",
                [Widget("first-widget", new LayoutGridRect(0, 0, 5, 2))])
        };
        var second = Container("second", new LayoutGridRect(5, 0, 5, 2)) with
        {
            PrimarySlot = new LayoutSlot(
                "content",
                [Widget("second-widget", new LayoutGridRect(0, 0, 5, 2))])
        };
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default with { LengthScalePercent = 125 },
            new LayoutGridSettings(10, 2, 8),
            [first, second],
            []);

        var expanded = LayoutCompositionGeometryService.ExpandForSurface(profile);
        var expandedFirst = expanded.Containers[0];
        var expandedSecond = expanded.Containers[1];

        Assert.AreEqual(100, expanded.Surface.LengthScalePercent);
        Assert.AreEqual(13, expanded.Grid.Columns);
        Assert.AreEqual(6, expandedFirst.GridBounds!.Width);
        Assert.AreEqual(6, expandedSecond.GridBounds!.X);
        Assert.AreEqual(7, expandedSecond.GridBounds.Width);
        Assert.AreEqual(5, ((LayoutWidgetElement)expandedSecond.PrimarySlot.Children[0]).GridBounds!.Width);
    }

    [TestMethod]
    public void ExpandForSurfaceKeepsIndependentSlotsWithinTheirContainer()
    {
        var triggerWidget = new LayoutGridRect(1, 1, 1, 1);
        var switcher = Container("switcher", new LayoutGridRect(1, 2, 4, 4)) with
        {
            ContainerKind = LayoutContainerKind.HoverSwitch,
            SecondarySlot = new LayoutSlot("near", [], new LayoutGridRect(0, 2, 2, 2)),
            TriggeredSlot = new LayoutSlot(
                "triggered",
                [Widget("trigger-widget", triggerWidget)],
                new LayoutGridRect(2, 2, 2, 2))
        };
        var neighbor = Container("neighbor", new LayoutGridRect(5, 2, 4, 4));
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default with { LengthScalePercent = 125, ThicknessScalePercent = 125 },
            new LayoutGridSettings(9, 6, 8),
            [switcher, neighbor],
            []);

        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(profile));

        var expanded = LayoutCompositionGeometryService.ExpandForSurface(profile);
        var addition = LayoutGridConstraintService.TryAddWidget(
            expanded, neighbor.InstanceId, LayoutSlotKind.Primary, Widget("added", LayoutGridRect.Unit(0, 0)));

        Assert.IsTrue(addition.Success, addition.Failure.ToString());
        var transformed = expanded.Containers[0];
        Assert.AreEqual(new LayoutGridRect(1, 2, 5, 5), transformed.GridBounds);
        Assert.AreEqual(new LayoutGridRect(3, 3, 2, 2), transformed.TriggeredSlot!.GridBounds);
        Assert.AreEqual(transformed.TriggeredSlot.GridBounds!.X, transformed.SecondarySlot.GridBounds!.Right);
        Assert.AreEqual(triggerWidget, transformed.TriggeredSlot.Children[0].GridBounds);
    }

    [TestMethod]
    public void ExpandForSurfaceStopsLengthShrinkWhenWidgetsReachTheBodyEdges()
    {
        var profile = LayoutDefaultTemplates.LoadHorizontal() with
        {
            Surface = LayoutSurfaceSettings.Default with
            {
                LengthScalePercent = 70,
                ThicknessScalePercent = 100
            }
        };

        var expanded = LayoutCompositionGeometryService.ExpandForSurface(profile);

        Assert.AreEqual(100, expanded.Surface.LengthScalePercent,
            "组件已经触及布局边界时，长度缩小必须停止，不能继续压缩图标和文字。");
        Assert.AreEqual(100, expanded.Surface.ThicknessScalePercent);
    }

    private static LayoutContainerElement Container(string id, LayoutGridRect bounds) =>
        new(
            id,
            true,
            LayoutGeometry.Auto,
            LayoutContainerKind.Static,
            LayoutFlowOrientation.Horizontal,
            LayoutContentAlignment.Center,
            LayoutContentAlignment.Center,
            LayoutTriggerMode.Always,
            0,
            LayoutAnimationSettings.Default,
            LayoutSlot.Empty("content"),
            LayoutSlot.Empty("unused"),
            bounds);

    private static LayoutWidgetElement Widget(string id, LayoutGridRect bounds) =>
        new(
            id,
            true,
            LayoutGeometry.Auto,
            BuiltInWidgetTypeIds.MediaText,
            new MediaTextWidgetSettings(MediaTextKind.Title, false, 14, 1),
            GridBounds: bounds);

    private static LayoutProfile Profile(PlayerLayoutMode mode, int length, int thickness) =>
        new(
            LayoutProfileKey.Horizontal,
            mode,
            LayoutSurfaceSettings.Default with
            {
                LengthScalePercent = length,
                ThicknessScalePercent = thickness
            },
            new LayoutGridSettings(1, 1, 8),
            [],
            []);
}
