using AFMedia.Models;
using AFMedia.Services;
using AFMedia.Components.Abstractions;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Widgets;

namespace AFMedia.Core.Tests;

/// <summary>
/// 指南第 10 节自动化测试矩阵：最小尺寸、连接、重叠、删除、折叠依附、包含、缩小、四边缩放、HoverSwitch 与尺寸。
/// </summary>
[TestClass]
public sealed class LayoutGridConstraintTests
{
    // ---------- 最小尺寸 ----------

    [TestMethod]
    public void UnitContainer_IsValid()
    {
        var profile = Profile(Container("a", LayoutGridRect.Unit(0, 0)));
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(profile));
    }

    [TestMethod]
    public void ZeroSizeContainer_CannotBePlaced()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 3, 2)));
        Assert.IsFalse(LayoutGridConstraintService.CanPlaceContainer(
            profile,
            new LayoutGridRect(4, 0, 0, 1)));
    }

    [TestMethod]
    public void ZeroSizeContainer_IsRejectedBySetGridBounds()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 3, 2)));
        var result = LayoutGridConstraintService.TrySetGridBounds(
            profile,
            "a",
            new LayoutGridRect(0, 0, 0, 2));
        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.OutOfGrid, result.Failure);
    }

    [TestMethod]
    public void NegativeSizeContainer_IsRejectedBySetGridBounds()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 3, 2)));
        var result = LayoutGridConstraintService.TrySetGridBounds(
            profile,
            "a",
            new LayoutGridRect(2, 0, -2, 2));
        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.OutOfGrid, result.Failure);
    }

    // ---------- 连接 ----------

    [TestMethod]
    public void EdgeAdjacentContainers_AreConnected()
    {
        var profile = Profile(
            Container("a", new LayoutGridRect(0, 0, 3, 2)),
            Container("b", new LayoutGridRect(3, 0, 3, 2)));
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(profile));
    }

    [TestMethod]
    public void CornerContact_IsDisconnected()
    {
        var profile = Profile(
            Container("a", new LayoutGridRect(0, 0, 3, 2)),
            Container("b", new LayoutGridRect(3, 2, 3, 2)));
        var errors = LayoutGridConstraintService.ValidateProfile(profile);
        Assert.IsTrue(errors.Any(error =>
            error.InstanceId == "b" &&
            error.Failure == LayoutGridFailure.DisconnectedContainerGraph));
    }

    [TestMethod]
    public void Move_BreakingConnectivity_IsRejected()
    {
        var profile = Profile(
            Container("a", new LayoutGridRect(0, 0, 3, 2)),
            Container("b", new LayoutGridRect(3, 0, 3, 2)));
        var result = LayoutGridConstraintService.TryMove(profile, "b", 0, 2);
        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.DisconnectedContainerGraph, result.Failure);
    }

    [TestMethod]
    public void Move_KeepingConnectivity_IsAccepted()
    {
        var profile = Profile(
            Container("a", new LayoutGridRect(0, 0, 3, 2)),
            Container("b", new LayoutGridRect(3, 0, 3, 2)),
            Container("c", new LayoutGridRect(3, 2, 3, 2)));
        // c 移到 a 下方，与 a 共享水平边，整体仍是边连通图。
        var result = LayoutGridConstraintService.TryMove(profile, "c", -3, 0);
        Assert.IsTrue(result.Success);
        Assert.AreEqual(LayoutGridFailure.None, result.Failure);
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(result.Updated!));
    }

    [TestMethod]
    public void CanPlaceContainer_AppendedWithGap_IsRejected()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 24, 8)));
        // 与现有容器相隔一格的追加位置无法构成边连通图。
        Assert.IsFalse(LayoutGridConstraintService.CanPlaceContainer(
            profile,
            new LayoutGridRect(25, 0, 3, 3)));
    }

    [TestMethod]
    public void CanPlaceContainer_AppendedFlushToExisting_IsAccepted()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 24, 8)));
        Assert.IsTrue(LayoutGridConstraintService.CanPlaceContainer(
            profile,
            new LayoutGridRect(24, 0, 3, 3)));
    }

    // ---------- 重叠 ----------

    [TestMethod]
    public void OverlappingContainers_AreRejected()
    {
        var profile = Profile(
            Container("a", new LayoutGridRect(0, 0, 3, 2)),
            Container("b", new LayoutGridRect(4, 0, 3, 2)));
        var result = LayoutGridConstraintService.TrySetGridBounds(
            profile,
            "b",
            new LayoutGridRect(1, 0, 3, 2));
        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.Overlap, result.Failure);
    }

    [TestMethod]
    public void AdjacentNonOverlappingContainers_AreAccepted()
    {
        var profile = Profile(
            Container("a", new LayoutGridRect(0, 0, 3, 2)),
            Container("b", new LayoutGridRect(4, 0, 3, 2)));
        var result = LayoutGridConstraintService.TrySetGridBounds(
            profile,
            "b",
            new LayoutGridRect(3, 0, 3, 2));
        Assert.IsTrue(result.Success);
        Assert.AreEqual(LayoutGridFailure.None, result.Failure);
    }

    // ---------- 删除与禁用 ----------

    [TestMethod]
    public void Remove_LastNonCollapseContainer_IsRejected()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 3, 2)));
        var result = LayoutGridConstraintService.TryRemove(profile, "a");
        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.LastNonCollapseContainer, result.Failure);
    }

    [TestMethod]
    public void Disable_LastNonCollapseContainer_IsRejected()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 3, 2)));
        var result = LayoutGridConstraintService.TrySetEnabled(profile, "a", false);
        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.LastNonCollapseContainer, result.Failure);
    }

    [TestMethod]
    public void Remove_AnchoredCollapseAnchor_IsRejected()
    {
        var anchor = Container("anchor", new LayoutGridRect(0, 0, 3, 2));
        var other = Container("other", new LayoutGridRect(3, 0, 2, 2));
        var collapse = Collapse("c", new LayoutGridRect(5, 0, 2, 2), "anchor", LayoutEdge.Right);
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default,
            LayoutGridSettings.Default,
            [anchor, other],
            [collapse]);

        var result = LayoutGridConstraintService.TryRemove(profile, "anchor");
        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.AnchorInUse, result.Failure);
    }

    // ---------- 折叠依附 ----------

    [TestMethod]
    public void Collapse_FourSides_AreValid()
    {
        foreach (var side in Enum.GetValues<LayoutEdge>())
        {
            var anchor = Container("anchor", new LayoutGridRect(2, 2, 3, 2));
            var (x, y) = side switch
            {
                LayoutEdge.Top => (2, 0),
                LayoutEdge.Bottom => (2, 4),
                LayoutEdge.Left => (0, 2),
                _ => (5, 2)
            };
            var collapse = Collapse("c", new LayoutGridRect(x, y, 2, 2), "anchor", side);
            var profile = new LayoutProfile(
                LayoutProfileKey.Horizontal,
                PlayerLayoutMode.Horizontal,
                LayoutSurfaceSettings.Default,
                LayoutGridSettings.Default,
                [anchor],
                [collapse]);
            Assert.IsTrue(
                LayoutGridConstraintService.IsProfileValid(profile),
                $"attachment side {side} must be valid");
        }
    }

    [TestMethod]
    public void Collapse_MissingAnchor_IsRejected()
    {
        var profile = Profile(Container("anchor", new LayoutGridRect(0, 0, 3, 2)));
        var collapse = Collapse("c", new LayoutGridRect(3, 0, 2, 2), "missing", LayoutEdge.Right);
        profile = profile with { CollapseContainers = [collapse] };

        var errors = LayoutGridConstraintService.ValidateProfile(profile);
        Assert.IsTrue(errors.Any(error =>
            error.InstanceId == "c" &&
            error.Failure == LayoutGridFailure.MissingAnchor));
    }

    [TestMethod]
    public void Collapse_TouchingSecondContainerOnSameSide_IsRejected()
    {
        var a = Container("a", new LayoutGridRect(0, 0, 3, 2));
        var b = Container("b", new LayoutGridRect(0, 2, 3, 2));
        // 折叠容器同时接触 a 与 b 的右侧边（跨越两个容器的纵向范围）。
        var collapse = Collapse("c", new LayoutGridRect(3, 0, 2, 4), "a", LayoutEdge.Right);
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default,
            LayoutGridSettings.Default,
            [a, b],
            [collapse]);

        var errors = LayoutGridConstraintService.ValidateProfile(profile);
        Assert.IsTrue(errors.Any(error =>
            error.InstanceId == "c" &&
            error.Failure == LayoutGridFailure.MultipleAttachmentSides));
    }

    [TestMethod]
    public void Collapse_TouchingSecondContainerOnOtherSide_IsRejected()
    {
        var a = Container("a", new LayoutGridRect(0, 0, 3, 2));
        var b = Container("b", new LayoutGridRect(3, 2, 2, 1));
        var collapse = Collapse("c", new LayoutGridRect(3, 0, 2, 2), "a", LayoutEdge.Right);
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default,
            LayoutGridSettings.Default,
            [a, b],
            [collapse]);

        var errors = LayoutGridConstraintService.ValidateProfile(profile);
        Assert.IsTrue(errors.Any(error =>
            error.InstanceId == "c" &&
            error.Failure == LayoutGridFailure.CollapseTouchesOtherContainer));
    }

    [TestMethod]
    public void Collapse_AnchoredToCollapseContainer_IsRejected()
    {
        var anchor = Container("anchor", new LayoutGridRect(0, 0, 3, 2));
        var first = Collapse("first", new LayoutGridRect(3, 0, 2, 2), "anchor", LayoutEdge.Right);
        var second = Collapse("second", new LayoutGridRect(5, 0, 2, 2), "first", LayoutEdge.Right);
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default,
            LayoutGridSettings.Default,
            [anchor],
            [first, second]);

        var errors = LayoutGridConstraintService.ValidateProfile(profile);
        Assert.IsTrue(errors.Any(error =>
            error.InstanceId == "second" &&
            error.Failure == LayoutGridFailure.MissingAnchor));
    }

    [TestMethod]
    public void Collapse_ResolvesSharedEdge()
    {
        var anchor = Container("anchor", new LayoutGridRect(0, 0, 4, 3));
        var collapse = Collapse("c", new LayoutGridRect(4, 1, 2, 1), "anchor", LayoutEdge.Right);
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default,
            LayoutGridSettings.Default,
            [anchor],
            [collapse]);

        var info = LayoutGridConstraintService.ResolveAttachment(collapse, profile);
        Assert.IsTrue(info.Valid);
        Assert.AreEqual("anchor", info.Anchor?.InstanceId);
        Assert.AreEqual(LayoutEdge.Right, info.Side);
        Assert.AreEqual(new LayoutGridRect(4, 1, 1, 1), info.SharedEdge);
    }

    // ---------- 组件包含 ----------

    [TestMethod]
    public void Widget_FlushToAllEdges_IsValid()
    {
        var container = Container("a", new LayoutGridRect(0, 0, 3, 2));
        container = container with
        {
            PrimarySlot = new LayoutSlot("content", [Widget("w", new LayoutGridRect(0, 0, 3, 2))])
        };
        var profile = Profile(container);
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(profile));
    }

    [TestMethod]
    public void Widget_OutsideContainer_IsRejected()
    {
        var container = Container("a", new LayoutGridRect(0, 0, 3, 2));
        container = container with
        {
            PrimarySlot = new LayoutSlot("content", [Widget("w", new LayoutGridRect(0, 0, 4, 2))])
        };
        var profile = Profile(container);

        var errors = LayoutGridConstraintService.ValidateProfile(profile);
        Assert.IsTrue(errors.Any(error =>
            error.InstanceId == "w" &&
            error.Failure == LayoutGridFailure.WidgetOutsideContainer));
    }

    [TestMethod]
    public void OverlappingWidgets_AreRejected()
    {
        var container = Container("a", new LayoutGridRect(0, 0, 6, 4));
        container = container with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("w1", new LayoutGridRect(0, 0, 3, 2)),
                Widget("w2", new LayoutGridRect(2, 1, 3, 2))
            ])
        };
        var profile = Profile(container);

        var errors = LayoutGridConstraintService.ValidateProfile(profile);
        Assert.IsTrue(errors.Any(error =>
            error.Failure == LayoutGridFailure.WidgetOverlap));
    }

    // ---------- 容器缩小 ----------

    [TestMethod]
    public void Resize_EmptyContainer_ShrinksToUnitAndNoFurther()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 3, 2)));

        var right = LayoutGridConstraintService.TryResize(profile, "a", LayoutEdge.Right, -2);
        Assert.IsTrue(right.Success);
        var bottom = LayoutGridConstraintService.TryResize(right.Updated!, "a", LayoutEdge.Bottom, -1);
        Assert.IsTrue(bottom.Success);
        var bounds = LayoutGridConstraintService.FindContainer(bottom.Updated!, "a")!.GridBounds;
        Assert.AreEqual(new LayoutGridRect(0, 0, 1, 1), bounds);

        var further = LayoutGridConstraintService.TryResize(bottom.Updated!, "a", LayoutEdge.Right, -1);
        Assert.IsFalse(further.Success);
        Assert.AreEqual(LayoutGridFailure.OutOfGrid, further.Failure);
    }

    [TestMethod]
    public void Resize_ContainerWithChildren_StopsAtUnionBoundary()
    {
        var container = Container("a", new LayoutGridRect(0, 0, 4, 4));
        container = container with
        {
            PrimarySlot = new LayoutSlot("content", [Widget("w", new LayoutGridRect(0, 0, 2, 1))])
        };
        var profile = Profile(container);

        var shrink = LayoutGridConstraintService.TryResize(profile, "a", LayoutEdge.Right, -1);
        Assert.IsTrue(shrink.Success);
        Assert.AreEqual(3, shrink.Updated!.Containers[0].GridBounds!.Width);

        // 恰好贴住组件右边界仍然合法。
        var flush = LayoutGridConstraintService.TryResize(shrink.Updated, "a", LayoutEdge.Right, -1);
        Assert.IsTrue(flush.Success);
        Assert.AreEqual(2, flush.Updated!.Containers[0].GridBounds!.Width);

        // 再缩一格就会漏出组件，必须失败。
        var expose = LayoutGridConstraintService.TryResize(flush.Updated, "a", LayoutEdge.Right, -1);
        Assert.IsFalse(expose.Success);
        Assert.AreEqual(LayoutGridFailure.ContainerWouldExposeChild, expose.Failure);
    }

    [TestMethod]
    public void Resize_LeftShiftsChildrenToKeepScreenPosition()
    {
        var container = Container("a", new LayoutGridRect(2, 2, 5, 4));
        container = container with
        {
            PrimarySlot = new LayoutSlot("content", [Widget("w", new LayoutGridRect(1, 0, 2, 2))])
        };
        var profile = Profile(container);

        var result = LayoutGridConstraintService.TryResize(profile, "a", LayoutEdge.Left, 1);
        Assert.IsTrue(result.Success);
        var updated = result.Updated!.Containers[0];
        Assert.AreEqual(new LayoutGridRect(3, 2, 4, 4), updated.GridBounds);
        var widget = updated.PrimarySlot.Children.OfType<LayoutWidgetElement>().Single();
        Assert.AreEqual(0, widget.GridBounds!.X);
    }

    // ---------- 四边缩放 ----------

    [TestMethod]
    public void Resize_LeftEdge_UpdatesPositionAndWidth()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 3, 2)));
        var result = LayoutGridConstraintService.TryResize(profile, "a", LayoutEdge.Left, 1);
        Assert.IsTrue(result.Success);
        Assert.AreEqual(new LayoutGridRect(1, 0, 2, 2), result.Updated!.Containers[0].GridBounds);
    }

    [TestMethod]
    public void Resize_RightEdge_UpdatesWidthOnly()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 3, 2)));
        var result = LayoutGridConstraintService.TryResize(profile, "a", LayoutEdge.Right, -1);
        Assert.IsTrue(result.Success);
        Assert.AreEqual(new LayoutGridRect(0, 0, 2, 2), result.Updated!.Containers[0].GridBounds);
    }

    [TestMethod]
    public void EditorResize_MiddleContainerCanExpandAndReflowAdjacentContainer()
    {
        var profile = LayoutDefaultTemplates.LoadDocument()
            .Get(LayoutProfileKey.Horizontal);

        var result = LayoutGridConstraintService.TryResize(
            profile,
            "media-interaction",
            0,
            0,
            1,
            0,
            fitChildrenToBounds: true,
            reflowAdjacentContainers: true);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        Assert.AreEqual(
            new LayoutGridRect(10, 0, 31, 5),
            LayoutGridConstraintService.FindContainer(result.Updated!, "media-interaction")!.GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(41, 0, 18, 5),
            LayoutGridConstraintService.FindContainer(result.Updated!, "always-trailing")!.GridBounds);
    }

    [TestMethod]
    public void EditorResize_MiddleContainerStopsAtChildBoundary()
    {
        var middle = Container("middle", new LayoutGridRect(0, 0, 4, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("leading", new LayoutGridRect(0, 0, 1, 1)),
                Widget("trailing", new LayoutGridRect(2, 0, 2, 1))
            ])
        };
        var profile = Profile(
            middle,
            Container("trailing-container", new LayoutGridRect(4, 0, 3, 3)));

        var result = LayoutGridConstraintService.TryResize(
            profile,
            "middle",
            0,
            0,
            -1,
            0,
            fitChildrenToBounds: true,
            reflowAdjacentContainers: true);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.ContainerWouldExposeChild, result.Failure);
        Assert.AreEqual(
            middle.GridBounds,
            LayoutGridConstraintService.FindContainer(result.Updated ?? profile, "middle")!.GridBounds);
    }

    [TestMethod]
    public void Resize_BottomRightHandle_UpdatesBothAxesAtomically()
    {
        var profile = Profile(Container("a", new LayoutGridRect(0, 0, 3, 2)));

        var result = LayoutGridConstraintService.TryResize(profile, "a", 0, 0, 2, 3);

        Assert.IsTrue(result.Success);
        Assert.AreEqual(new LayoutGridRect(0, 0, 5, 5), result.Updated!.Containers[0].GridBounds);
    }

    [TestMethod]
    public void Resize_TopLeftHandle_UpdatesBothAxesAtomically()
    {
        var profile = Profile(Container("a", new LayoutGridRect(4, 4, 4, 4)));

        var result = LayoutGridConstraintService.TryResize(profile, "a", -2, -1, 0, 0);

        Assert.IsTrue(result.Success);
        Assert.AreEqual(new LayoutGridRect(2, 3, 6, 5), result.Updated!.Containers[0].GridBounds);
    }

    [TestMethod]
    public void Resize_WidgetPastRightAndBottom_ExpandsOwner()
    {
        var container = Container("a", new LayoutGridRect(2, 2, 3, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [Widget("w", new LayoutGridRect(1, 1, 2, 2))])
        };

        var result = LayoutGridConstraintService.TryResize(
            Profile(container), "w", 0, 0, 2, 1, expandWidgetOwner: true);

        Assert.IsTrue(result.Success);
        Assert.AreEqual(new LayoutGridRect(2, 2, 5, 4), result.Updated!.Containers[0].GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(1, 1, 4, 3),
            result.Updated.Containers[0].PrimarySlot.Children.OfType<LayoutWidgetElement>().Single().GridBounds);
    }

    [TestMethod]
    public void Resize_WidgetExpansion_ReflowsAdjacentContainer()
    {
        var middle = Container("middle", new LayoutGridRect(0, 0, 3, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("w", new LayoutGridRect(2, 0, 1, 2))
            ])
        };
        var trailing = Container("trailing", new LayoutGridRect(3, 0, 3, 3));

        var result = LayoutGridConstraintService.TryResize(
            Profile(middle, trailing),
            "w",
            0,
            0,
            1,
            0,
            expandWidgetOwner: true,
            reflowAdjacentContainers: true);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        Assert.AreEqual(
            new LayoutGridRect(0, 0, 4, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, "middle")!.GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(4, 0, 3, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, "trailing")!.GridBounds);
    }

    [TestMethod]
    public void Resize_WidgetShrink_ContractsOwnerAndReflowsAdjacentContainer()
    {
        var middle = Container("middle", new LayoutGridRect(0, 0, 4, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("w", new LayoutGridRect(1, 0, 3, 1))
            ])
        };
        var trailing = Container("trailing", new LayoutGridRect(4, 0, 3, 3));

        var result = LayoutGridConstraintService.TryResize(
            Profile(middle, trailing),
            "w",
            0,
            0,
            -1,
            0,
            expandWidgetOwner: true,
            reflowAdjacentContainers: true);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        Assert.AreEqual(
            new LayoutGridRect(0, 0, 3, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, "middle")!.GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(3, 0, 3, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, "trailing")!.GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(1, 0, 2, 1),
            LayoutGridConstraintService.FindAny(result.Updated!, "w") is LayoutWidgetElement widget
                ? widget.GridBounds
                : null);
    }

    [TestMethod]
    public void Resize_WidgetShrink_DoesNotContractOwnerPastSiblingWidget()
    {
        var middle = Container("middle", new LayoutGridRect(0, 0, 4, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("w", new LayoutGridRect(1, 0, 3, 1)),
                Widget("sibling", new LayoutGridRect(3, 1, 1, 1))
            ])
        };
        var trailing = Container("trailing", new LayoutGridRect(4, 0, 3, 3));

        var result = LayoutGridConstraintService.TryResize(
            Profile(middle, trailing),
            "w",
            0,
            0,
            -1,
            0,
            expandWidgetOwner: true,
            reflowAdjacentContainers: true);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        Assert.AreEqual(
            new LayoutGridRect(0, 0, 4, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, "middle")!.GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(4, 0, 3, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, "trailing")!.GridBounds);
    }

    [TestMethod]
    public void Resize_WidgetInsideTrailingContainer_DoesNotExpandOwner()
    {
        var trailing = Container("trailing", new LayoutGridRect(4, 0, 4, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("volume", new LayoutGridRect(0, 0, 2, 1), BuiltInWidgetTypeIds.Command)
            ])
        };

        var result = LayoutGridConstraintService.TryResize(
            Profile(trailing),
            "volume",
            0,
            0,
            1,
            0,
            expandWidgetOwner: false,
            reflowAdjacentContainers: false);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        Assert.AreEqual(
            new LayoutGridRect(4, 0, 4, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, "trailing")!.GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(0, 0, 3, 1),
            LayoutGridConstraintService.FindAny(result.Updated!, "volume") is LayoutWidgetElement widget
                ? widget.GridBounds
                : null);
    }

    [TestMethod]
    public void Resize_WidgetInsideAlwaysTrailingContainer_CannotExpandOwnerEvenWhenRequested()
    {
        var trailing = Container(LayoutContainerInstanceIds.Trailing, new LayoutGridRect(4, 0, 4, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("volume", new LayoutGridRect(0, 0, 2, 1), BuiltInWidgetTypeIds.Command)
            ])
        };

        var result = LayoutGridConstraintService.TryResize(
            Profile(trailing),
            "volume",
            0,
            0,
            3,
            0,
            expandWidgetOwner: true,
            reflowAdjacentContainers: true);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.WidgetOutsideContainer, result.Failure);
    }

    [TestMethod]
    public void Resize_WidgetInsideAlwaysTrailingContainer_CanResizeWithinOwnerWithoutChangingOwnerBounds()
    {
        var trailing = Container(LayoutContainerInstanceIds.Trailing, new LayoutGridRect(4, 0, 4, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("volume", new LayoutGridRect(0, 0, 2, 1), BuiltInWidgetTypeIds.Command)
            ])
        };

        var result = LayoutGridConstraintService.TryResize(
            Profile(trailing),
            "volume",
            0,
            0,
            1,
            0,
            expandWidgetOwner: true,
            reflowAdjacentContainers: true);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        Assert.AreEqual(
            new LayoutGridRect(4, 0, 4, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, LayoutContainerInstanceIds.Trailing)!.GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(0, 0, 3, 1),
            LayoutGridConstraintService.FindAny(result.Updated!, "volume") is LayoutWidgetElement widget
                ? widget.GridBounds
                : null);
    }

    [TestMethod]
    public void Resize_WidgetInsideAlwaysTrailingContainer_ShrinkDoesNotContractOwnerOrShiftMiddleContainer()
    {
        var middle = Container(LayoutContainerInstanceIds.Middle, new LayoutGridRect(0, 0, 4, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("title", new LayoutGridRect(0, 1, 3, 1))
            ])
        };
        var trailing = Container(LayoutContainerInstanceIds.Trailing, new LayoutGridRect(4, 0, 4, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("volume", new LayoutGridRect(0, 1, 3, 1), BuiltInWidgetTypeIds.Command)
            ])
        };

        var result = LayoutGridConstraintService.TryResize(
            Profile(middle, trailing),
            "volume",
            0,
            0,
            -1,
            0,
            expandWidgetOwner: true,
            reflowAdjacentContainers: true);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        Assert.AreEqual(
            new LayoutGridRect(0, 0, 4, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, LayoutContainerInstanceIds.Middle)!.GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(4, 0, 4, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, LayoutContainerInstanceIds.Trailing)!.GridBounds);
        Assert.AreEqual(
            new LayoutGridRect(0, 1, 2, 1),
            LayoutGridConstraintService.FindAny(result.Updated!, "volume") is LayoutWidgetElement widget
                ? widget.GridBounds
                : null);
    }

    [TestMethod]
    public void Resize_TrailingContainerItself_RemainsResizable()
    {
        var trailing = Container(LayoutContainerInstanceIds.Trailing, new LayoutGridRect(4, 0, 4, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("volume", new LayoutGridRect(0, 0, 2, 1), BuiltInWidgetTypeIds.Command)
            ])
        };

        var result = LayoutGridConstraintService.TryResize(
            Profile(trailing),
            LayoutContainerInstanceIds.Trailing,
            0,
            0,
            2,
            0,
            fitChildrenToBounds: false,
            reflowAdjacentContainers: true);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        Assert.AreEqual(
            new LayoutGridRect(4, 0, 6, 3),
            LayoutGridConstraintService.FindContainer(result.Updated!, LayoutContainerInstanceIds.Trailing)!.GridBounds);
    }

    [TestMethod]
    public void Move_WidgetPastTopLeft_ExpandsOwnerAndKeepsOtherWidgetAbsolutePosition()
    {
        var container = Container("a", new LayoutGridRect(4, 4, 5, 4)) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("moving", new LayoutGridRect(0, 0, 2, 2)),
                Widget("still", new LayoutGridRect(3, 1, 2, 2))
            ])
        };

        var result = LayoutGridConstraintService.TryMove(
            Profile(container), "moving", -2, -1, expandWidgetOwner: true);

        Assert.IsTrue(result.Success);
        var updated = result.Updated!.Containers[0];
        Assert.AreEqual(new LayoutGridRect(2, 3, 7, 5), updated.GridBounds);
        var moving = updated.PrimarySlot.Children.OfType<LayoutWidgetElement>().Single(item => item.InstanceId == "moving");
        var still = updated.PrimarySlot.Children.OfType<LayoutWidgetElement>().Single(item => item.InstanceId == "still");
        Assert.AreEqual(new LayoutGridRect(0, 0, 2, 2), moving.GridBounds);
        Assert.AreEqual(new LayoutGridRect(5, 2, 2, 2), still.GridBounds);
        Assert.AreEqual(7, updated.GridBounds!.X + still.GridBounds!.X);
        Assert.AreEqual(5, updated.GridBounds.Y + still.GridBounds.Y);
    }

    [TestMethod]
    public void Resize_WidgetExpansionOverlappingContainer_IsRejected()
    {
        var first = Container("a", new LayoutGridRect(0, 0, 3, 3)) with
        {
            PrimarySlot = new LayoutSlot("content", [Widget("w", new LayoutGridRect(1, 0, 2, 2))])
        };
        var second = Container("b", new LayoutGridRect(3, 0, 3, 3));

        var result = LayoutGridConstraintService.TryResize(
            Profile(first, second), "w", 0, 0, 1, 0, expandWidgetOwner: true);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.Overlap, result.Failure);
    }

    [TestMethod]
    public void Resize_WidgetExpansionPastGrid_IsRejected()
    {
        var container = Container("a", new LayoutGridRect(46, 0, 2, 2)) with
        {
            PrimarySlot = new LayoutSlot("content", [Widget("w", new LayoutGridRect(0, 0, 2, 2))])
        };

        var result = LayoutGridConstraintService.TryResize(
            Profile(container), "w", 0, 0, 1, 0, expandWidgetOwner: true);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.OutOfGrid, result.Failure);
    }

    [TestMethod]
    public void Drag_FromAnyDirection_NormalizesRect()
    {
        var rect = LayoutGridRect.FromDrag(5, 4, 2, 1);
        Assert.AreEqual(new LayoutGridRect(2, 1, 4, 4), rect);
    }

    [TestMethod]
    public void Drag_UnitClick_ProducesUnitRect()
    {
        var rect = LayoutGridRect.FromDrag(3, 3, 3, 3);
        Assert.AreEqual(LayoutGridRect.Unit(3, 3), rect);
    }

    // ---------- HoverSwitch ----------

    [TestMethod]
    public void HoverSwitch_TwoStates_AreEachValid()
    {
        var container = Container("a", new LayoutGridRect(0, 0, 6, 4), LayoutContainerKind.HoverSwitch);
        container = container with
        {
            PrimarySlot = new LayoutSlot("leave", [Widget("leave", new LayoutGridRect(0, 0, 2, 1))]),
            SecondarySlot = new LayoutSlot("near", [Widget("near", new LayoutGridRect(0, 0, 3, 2))])
        };
        var profile = Profile(container);
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(profile));
    }

    [TestMethod]
    public void HoverSwitch_ResizeMustContainBothStateUnions()
    {
        var container = Container("a", new LayoutGridRect(0, 0, 4, 3), LayoutContainerKind.HoverSwitch);
        container = container with
        {
            PrimarySlot = new LayoutSlot("leave", [Widget("leave", new LayoutGridRect(0, 0, 3, 1))]),
            SecondarySlot = new LayoutSlot("near", [Widget("near", new LayoutGridRect(0, 0, 2, 2))])
        };
        var profile = Profile(container);

        var toUnion = LayoutGridConstraintService.TryResize(profile, "a", LayoutEdge.Right, -1);
        Assert.IsTrue(toUnion.Success);
        Assert.AreEqual(3, toUnion.Updated!.Containers[0].GridBounds!.Width);

        var belowUnion = LayoutGridConstraintService.TryResize(toUnion.Updated, "a", LayoutEdge.Right, -1);
        Assert.IsFalse(belowUnion.Success);
        Assert.AreEqual(LayoutGridFailure.ContainerWouldExposeChild, belowUnion.Failure);
    }

    [TestMethod]
    public void HoverSwitch_InteractiveWidgetInLeaveState_IsRejected()
    {
        var container = Container("a", new LayoutGridRect(0, 0, 6, 4), LayoutContainerKind.HoverSwitch);
        container = container with
        {
            PrimarySlot = new LayoutSlot("leave", [Widget("w", new LayoutGridRect(0, 0, 2, 2), BuiltInWidgetTypeIds.Command)])
        };
        var profile = Profile(container);

        var errors = LayoutGridConstraintService.ValidateProfile(profile);
        Assert.IsTrue(errors.Any(error =>
            error.InstanceId == "w" &&
            error.Failure == LayoutGridFailure.WidgetNotAllowed));
    }

    [TestMethod]
    public void HoverSwitchValidationUsesTheInjectedSettingsMapper()
    {
        var container = Container("a", new LayoutGridRect(0, 0, 6, 4), LayoutContainerKind.HoverSwitch) with
        {
            PrimarySlot = new LayoutSlot("leave", [Widget("w", new LayoutGridRect(0, 0, 2, 2), BuiltInWidgetTypeIds.Command)])
        };
        var mapper = new TrackingSettingsMapper(new Schema5ComponentSettingsMapper());

        var errors = LayoutGridConstraintService.ValidateProfile(Profile(container), mapper);

        Assert.IsTrue(errors.Any(error =>
            error.InstanceId == "w" &&
            error.Failure == LayoutGridFailure.WidgetNotAllowed));
        Assert.AreEqual(1, mapper.MapCalls);
    }

    [TestMethod]
    public void HoverSwitchTriggeredSlotAcceptsWidgets()
    {
        var container = Container("a", new LayoutGridRect(0, 0, 6, 4), LayoutContainerKind.HoverSwitch);
        var profile = Profile(container);
        var widget = LayoutGridConstraintService.CreateWidget(BuiltInWidgetTypeIds.Command) with
        {
            GridBounds = new LayoutGridRect(0, 0, 2, 2)
        };

        var result = LayoutGridConstraintService.TryAddWidget(
            profile,
            container.InstanceId,
            LayoutSlotKind.Triggered,
            widget);

        Assert.IsTrue(result.Success);
        Assert.IsNotNull(result.Updated!.Containers[0].TriggeredSlot);
        Assert.AreEqual(
            widget.InstanceId,
            result.Updated.Containers[0].TriggeredSlot!.Children.Single().InstanceId);
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(result.Updated));
    }

    [TestMethod]
    public void HoverSwitchSlots_CanMoveAndResizeIndependently()
    {
        var container = Container("hover", new LayoutGridRect(0, 0, 12, 8), LayoutContainerKind.HoverSwitch) with
        {
            SecondarySlot = new LayoutSlot("near", [Widget("near-widget", new LayoutGridRect(0, 0, 3, 2))],
                new LayoutGridRect(0, 0, 5, 4)),
            TriggeredSlot = new LayoutSlot("triggered", [Widget("trigger-widget", new LayoutGridRect(0, 0, 3, 2))],
                new LayoutGridRect(0, 4, 5, 4))
        };
        var profile = Profile(container);

        var moved = LayoutGridConstraintService.TryMove(profile, "hover::slot::secondary", 2, 1);
        Assert.IsTrue(moved.Success, $"near slot move failed: {moved.Failure}");
        var resized = LayoutGridConstraintService.TryResize(moved.Updated!, "hover::slot::secondary", 0, 0, 2, 1);

        Assert.IsTrue(resized.Success, $"near slot resize failed: {resized.Failure}");
        Assert.AreEqual(new LayoutGridRect(2, 1, 7, 5),
            resized.Updated!.Containers[0].SecondarySlot.GridBounds);
        Assert.AreEqual(new LayoutGridRect(0, 4, 5, 4),
            resized.Updated.Containers[0].TriggeredSlot!.GridBounds);
        Assert.AreEqual(new LayoutGridRect(0, 0, 3, 2),
            resized.Updated.Containers[0].TriggeredSlot!.Children[0].GridBounds);
        Assert.AreEqual(new LayoutGridRect(0, 0, 3, 2),
            resized.Updated.Containers[0].SecondarySlot.Children[0].GridBounds);
    }

    [TestMethod]
    [DataRow(LayoutSlotKind.Secondary)]
    [DataRow(LayoutSlotKind.Triggered)]
    public void EditorSlotResizeGrowsHiddenOwnerAndReflowsNeighborsWithoutResizingOtherContent(LayoutSlotKind kind)
    {
        var owner = Container("hover", new LayoutGridRect(0, 0, 12, 8), LayoutContainerKind.HoverSwitch) with
        {
            SecondarySlot = new LayoutSlot("near", [Widget("near-widget", new LayoutGridRect(1, 1, 3, 2))]),
            TriggeredSlot = new LayoutSlot("triggered", [Widget("trigger-widget", new LayoutGridRect(2, 1, 3, 2))])
        };
        var trailing = Container("trailing", new LayoutGridRect(12, 0, 4, 8));
        var result = LayoutGridConstraintService.TryResizeToBoundary(Profile(owner, trailing),
            LayoutSlotGeometry.GetSelectionId(owner.InstanceId, kind), 0, 0, 4, 2);
        Assert.IsTrue(result.Success, result.Failure.ToString());
        var updated = result.Updated!.Containers.Single(item => item.InstanceId == "hover");
        Assert.AreEqual(new LayoutGridRect(0, 0, 16, 10), updated.GridBounds);
        Assert.AreEqual(new LayoutGridRect(0, 0, 16, 10), updated.GetSlot(kind).GridBounds);
        var other = kind == LayoutSlotKind.Secondary ? LayoutSlotKind.Triggered : LayoutSlotKind.Secondary;
        Assert.AreEqual(new LayoutGridRect(0, 0, 12, 8), updated.GetSlot(other).GridBounds);
        Assert.AreEqual(owner.GetSlot(other).Children[0].GridBounds, updated.GetSlot(other).Children[0].GridBounds);
        Assert.AreEqual(owner.GetSlot(kind).Children[0].GridBounds, updated.GetSlot(kind).Children[0].GridBounds);
        Assert.AreEqual(new LayoutGridRect(16, 0, 4, 8), result.Updated.Containers.Single(item => item.InstanceId == "trailing").GridBounds);
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(result.Updated));
    }

    [TestMethod]
    public void EditorSlotResizePastTopLeftKeepsOtherStatesAtTheirScreenPositions()
    {
        var owner = Container("hover", new LayoutGridRect(4, 3, 12, 8), LayoutContainerKind.HoverSwitch) with
        {
            SecondarySlot = new LayoutSlot("near", [Widget("near-widget", new LayoutGridRect(1, 1, 3, 2))]),
            TriggeredSlot = new LayoutSlot("triggered", [Widget("trigger-widget", new LayoutGridRect(2, 1, 3, 2))])
        };
        var result = LayoutGridConstraintService.TryResizeToBoundary(Profile(owner),
            "hover::slot::secondary", -2, -1, 0, 0);
        Assert.IsTrue(result.Success, result.Failure.ToString());
        var updated = result.Updated!.Containers.Single();
        Assert.AreEqual(new LayoutGridRect(2, 2, 14, 9), updated.GridBounds);
        Assert.AreEqual(new LayoutGridRect(0, 0, 14, 9), updated.SecondarySlot.GridBounds);
        Assert.AreEqual(new LayoutGridRect(3, 2, 3, 2), updated.SecondarySlot.Children[0].GridBounds);
        Assert.AreEqual(new LayoutGridRect(2, 1, 12, 8), updated.TriggeredSlot!.GridBounds);
        Assert.AreEqual(owner.TriggeredSlot!.Children[0].GridBounds, updated.TriggeredSlot.Children[0].GridBounds);
    }

    [TestMethod]
    public void RemovingTriggeredSlot_PreservesNearSlotAndHoverContainer()
    {
        var container = Container("hover", new LayoutGridRect(0, 0, 12, 8), LayoutContainerKind.HoverSwitch) with
        {
            SecondarySlot = new LayoutSlot("near", [Widget("near-widget", new LayoutGridRect(0, 0, 3, 2))],
                new LayoutGridRect(0, 0, 5, 4)),
            TriggeredSlot = new LayoutSlot("triggered", [Widget("trigger-widget", new LayoutGridRect(0, 0, 3, 2))],
                new LayoutGridRect(0, 4, 5, 4))
        };

        var removed = LayoutGridConstraintService.TryRemove(Profile(container), "hover::slot::triggered");

        Assert.IsTrue(removed.Success, $"triggered slot removal failed: {removed.Failure}");
        var updated = removed.Updated!.Containers.Single();
        Assert.AreEqual("near-widget", updated.SecondarySlot.Children.Single().InstanceId);
        Assert.IsEmpty(updated.TriggeredSlot!.Children);
        Assert.IsNull(updated.TriggeredSlot.GridBounds);
    }

    [TestMethod]
    public void ResizingWidgetInNearSlotCannotExpandIndependentSlot()
    {
        var container = Container("hover", new LayoutGridRect(0, 0, 12, 8), LayoutContainerKind.HoverSwitch) with
        {
            SecondarySlot = new LayoutSlot("near", [Widget("near-widget", new LayoutGridRect(0, 0, 3, 2))],
                new LayoutGridRect(0, 0, 5, 4)),
            TriggeredSlot = new LayoutSlot("triggered", [], new LayoutGridRect(0, 4, 5, 4))
        };

        var resized = LayoutGridConstraintService.TryResize(
            Profile(container),
            "near-widget",
            0,
            0,
            3,
            0,
            expandWidgetOwner: true);

        Assert.IsFalse(resized.Success, $"near widget resize should stop at the slot boundary: {resized.Failure}");
        Assert.AreEqual(LayoutGridFailure.WidgetOutsideContainer, resized.Failure);
        Assert.IsNull(resized.Updated);
    }

    [TestMethod]
    public void ResizingWidgetInTriggeredSlotCannotExpandIndependentSlot()
    {
        var container = Container("hover", new LayoutGridRect(0, 0, 12, 8), LayoutContainerKind.HoverSwitch) with
        {
            TriggeredSlot = new LayoutSlot(
                "triggered",
                [Widget("trigger-widget", new LayoutGridRect(3, 1, 2, 2))],
                new LayoutGridRect(0, 0, 5, 4))
        };

        var resized = LayoutGridConstraintService.TryResize(
            Profile(container),
            "trigger-widget",
            0,
            0,
            1,
            0,
            expandWidgetOwner: true);

        Assert.IsFalse(resized.Success, $"trigger widget resize should stop at the slot boundary: {resized.Failure}");
        Assert.AreEqual(LayoutGridFailure.WidgetOutsideContainer, resized.Failure);
        Assert.IsNull(resized.Updated);
    }

    [TestMethod]
    public void EditorResize_PastTriggeredSlotEdge_StopsAtItsLastAvailableCell()
    {
        var slotBounds = new LayoutGridRect(1, 0, 6, 6);
        var container = Container("hover", new LayoutGridRect(0, 0, 8, 6), LayoutContainerKind.HoverSwitch) with
        {
            TriggeredSlot = new LayoutSlot("triggered", [Widget("trigger-widget", new LayoutGridRect(2, 1, 2, 2))],
                slotBounds)
        };

        var result = LayoutGridConstraintService.TryResizeToBoundary(
            Profile(container), "trigger-widget", 0, 0, 5, 0,
            expandWidgetOwner: true, reflowAdjacentContainers: true);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        var owner = result.Updated!.Containers.Single();
        Assert.AreEqual(container.GridBounds, owner.GridBounds);
        Assert.AreEqual(slotBounds, owner.TriggeredSlot!.GridBounds);
        Assert.AreEqual(new LayoutGridRect(2, 1, 4, 2), owner.TriggeredSlot.Children.Single().GridBounds);
    }

    [TestMethod]
    public void EditorResize_DiagonalPastSibling_StopsAtSiblingAndContinuesOnFreeAxis()
    {
        var bounds = new LayoutGridRect(0, 0, 10, 7);
        var sibling = Widget("sibling", new LayoutGridRect(6, 0, 2, 7));
        var trailing = Container(LayoutContainerInstanceIds.Trailing, bounds) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("volume", new LayoutGridRect(1, 1, 2, 2), BuiltInWidgetTypeIds.Command),
                sibling
            ])
        };

        var result = LayoutGridConstraintService.TryResizeToBoundary(
            Profile(trailing), "volume", 0, 0, 5, 3,
            expandWidgetOwner: true, reflowAdjacentContainers: true);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        var owner = result.Updated!.Containers.Single();
        Assert.AreEqual(bounds, owner.GridBounds);
        Assert.AreEqual(new LayoutGridRect(1, 1, 5, 5), owner.PrimarySlot.Children[0].GridBounds);
        Assert.AreEqual(sibling, owner.PrimarySlot.Children[1]);
    }

    [TestMethod]
    [DataRow(6, 0, 4, 4, 4, 14)]
    [DataRow(6, 3, 2, 6, 14, 3)]
    public void EditorResize_DiagonalPastTwoSiblings_ChoosesClosestFittingSize(
        int rightX, int rightY, int lowerX, int lowerY, int expectedWidth, int expectedHeight)
    {
        var bounds = new LayoutGridRect(0, 0, 14, 14);
        var rightSibling = Widget("right-sibling", new LayoutGridRect(rightX, rightY, 1, 1));
        var lowerSibling = Widget("lower-sibling", new LayoutGridRect(lowerX, lowerY, 1, 1));
        var trailing = Container(LayoutContainerInstanceIds.Trailing, bounds) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("widget", new LayoutGridRect(0, 0, 2, 2)),
                rightSibling,
                lowerSibling
            ])
        };

        var result = LayoutGridConstraintService.TryResizeToBoundary(
            Profile(trailing), "widget", 0, 0, 12, 12);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        var owner = result.Updated!.Containers.Single();
        Assert.AreEqual(bounds, owner.GridBounds);
        Assert.AreEqual(new LayoutGridRect(0, 0, expectedWidth, expectedHeight), owner.PrimarySlot.Children[0].GridBounds);
        Assert.AreEqual(rightSibling, owner.PrimarySlot.Children[1]);
        Assert.AreEqual(lowerSibling, owner.PrimarySlot.Children[2]);
    }

    [TestMethod]
    public void EditorResize_ShrinkingHeightClearsSibling_WidthReachesContainerEdge()
    {
        var bounds = new LayoutGridRect(0, 0, 10, 6);
        var trailing = Container(LayoutContainerInstanceIds.Trailing, bounds) with
        {
            PrimarySlot = new LayoutSlot("content", [
                Widget("widget", new LayoutGridRect(0, 0, 4, 4)),
                Widget("sibling", new LayoutGridRect(5, 3, 1, 1))
            ])
        };

        var result = LayoutGridConstraintService.TryResizeToBoundary(
            Profile(trailing), "widget", 0, 0, 8, -1);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        var owner = result.Updated!.Containers.Single();
        Assert.AreEqual(bounds, owner.GridBounds);
        Assert.AreEqual(new LayoutGridRect(0, 0, 10, 3), owner.PrimarySlot.Children[0].GridBounds);
    }

    [TestMethod]
    public void EditorResize_PastGridWithReflow_FindsFarthestLegalSize()
    {
        var profile = Profile(
            Container("resizing", new LayoutGridRect(0, 0, 4, 4)),
            Container("neighbor", new LayoutGridRect(4, 2, 2, 4)),
            Container("lower-left", new LayoutGridRect(0, 4, 4, 2)),
            Container("base", new LayoutGridRect(0, 6, 150, 2)),
            Container("obstacle", new LayoutGridRect(129, 4, 21, 2))) with
        {
            Grid = LayoutGridSettings.Default with { Columns = LayoutGridSettings.MaximumColumns }
        };

        // At a delta of 128 the moving neighbor overlaps the obstacle. At larger
        // deltas it clears the obstacle before hitting the grid edge.
        var result = LayoutGridConstraintService.TryResizeToBoundary(
            profile, "resizing", 0, 0, LayoutGridSettings.MaximumColumns, 0);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        Assert.AreEqual(new LayoutGridRect(0, 0, 254, 4), result.Updated!.Containers[0].GridBounds);
    }

    [TestMethod]
    public void HoverSwitchSlotCannotShrinkPastItsChildren()
    {
        var container = Container("hover", new LayoutGridRect(0, 0, 12, 8), LayoutContainerKind.HoverSwitch) with
        {
            SecondarySlot = new LayoutSlot("near", [Widget("near-widget", new LayoutGridRect(0, 0, 5, 4))],
                new LayoutGridRect(0, 0, 6, 4))
        };

        var result = LayoutGridConstraintService.TryResizeSlot(
            Profile(container),
            container.InstanceId,
            LayoutSlotKind.Secondary,
            0,
            0,
            -2,
            0);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(LayoutGridFailure.WidgetOutsideContainer, result.Failure);
        Assert.IsNull(result.Updated);
    }

    [TestMethod]
    public void AddingWidgetByGlobalDrag_StoresBoundsRelativeToIndependentSlot()
    {
        var container = Container("hover", new LayoutGridRect(10, 2, 12, 8), LayoutContainerKind.HoverSwitch) with
        {
            SecondarySlot = new LayoutSlot(
                "near",
                [],
                new LayoutGridRect(2, 1, 5, 4)),
            TriggeredSlot = new LayoutSlot(
                "triggered",
                [Widget("trigger-widget", new LayoutGridRect(0, 0, 2, 2))],
                new LayoutGridRect(8, 1, 4, 4))
        };

        var result = LayoutGridConstraintService.TryCreateFromDrag(
            Profile(container),
            LayoutPlacementTool.Widget(BuiltInWidgetTypeIds.MediaText, "hover", LayoutSlotKind.Secondary),
            12,
            3,
            13,
            4);

        Assert.IsTrue(result.Success, result.Failure.ToString());
        var nearWidget = result.Updated!.Containers.Single().SecondarySlot.Children
            .OfType<LayoutWidgetElement>().Single();
        Assert.AreEqual(new LayoutGridRect(0, 0, 2, 2), nearWidget.GridBounds);
        Assert.AreEqual(new LayoutGridRect(8, 1, 4, 4),
            result.Updated.Containers.Single().TriggeredSlot!.GridBounds);
    }

    [TestMethod]
    public void AddingAndMovingWidgetInTriggeredSlotKeepsNearSlotIndependent()
    {
        var container = Container("hover", new LayoutGridRect(10, 2, 12, 8), LayoutContainerKind.HoverSwitch) with
        {
            SecondarySlot = new LayoutSlot(
                "near",
                [Widget("near-widget", new LayoutGridRect(0, 0, 2, 2))],
                new LayoutGridRect(0, 0, 5, 4)),
            TriggeredSlot = new LayoutSlot(
                "triggered",
                [],
                new LayoutGridRect(6, 1, 5, 4))
        };
        var profile = Profile(container);
        var widget = Widget("trigger-widget", new LayoutGridRect(1, 1, 2, 2));

        var added = LayoutGridConstraintService.TryAddWidget(
            profile,
            container.InstanceId,
            LayoutSlotKind.Triggered,
            widget);
        Assert.IsTrue(added.Success, added.Failure.ToString());

        var moved = LayoutGridConstraintService.TryMove(
            added.Updated!,
            widget.InstanceId,
            1,
            1);
        Assert.IsTrue(moved.Success, moved.Failure.ToString());

        var updated = moved.Updated!.Containers.Single();
        Assert.AreEqual(new LayoutGridRect(0, 0, 2, 2),
            updated.SecondarySlot.Children.OfType<LayoutWidgetElement>().Single().GridBounds);
        Assert.AreEqual(new LayoutGridRect(2, 2, 2, 2),
            updated.TriggeredSlot!.Children.OfType<LayoutWidgetElement>().Single().GridBounds);
    }

    // ---------- 尺寸 ----------

    [TestMethod]
    public void GridRectToDip_MultipliesByCellSize()
    {
        var size = LayoutRuntimeService.GridRectToDip(new LayoutGridRect(0, 0, 3, 2), 8);
        Assert.AreEqual(24, size.WidthDip);
        Assert.AreEqual(16, size.HeightDip);
    }

    [TestMethod]
    public void DesiredSize_ExcludesLeadingEmptyCells()
    {
        var profile = Profile(Container("a", new LayoutGridRect(10, 5, 3, 2)));
        var size = LayoutRuntimeService.CalculateDesiredSize(profile);
        Assert.AreEqual(24, size.WidthDip);
        Assert.AreEqual(16, size.HeightDip);
    }

    // ---------- 辅助 ----------

    private static LayoutProfile Profile(params LayoutContainerElement[] containers) => new(
        LayoutProfileKey.Horizontal,
        PlayerLayoutMode.Horizontal,
        LayoutSurfaceSettings.Default,
        LayoutGridSettings.Default,
        containers,
        []);

    private static LayoutContainerElement Container(
        string id,
        LayoutGridRect bounds,
        LayoutContainerKind kind = LayoutContainerKind.Static) => new(
        id,
        true,
        LayoutGeometry.Auto,
        kind,
        LayoutFlowOrientation.Automatic,
        LayoutContentAlignment.Center,
        LayoutContentAlignment.Center,
        kind == LayoutContainerKind.HoverSwitch
            ? LayoutTriggerMode.PointerNear
            : LayoutTriggerMode.Always,
        0,
        kind == LayoutContainerKind.HoverSwitch
            ? LayoutAnimationSettings.Default
            : new LayoutAnimationSettings(false, 0, 0, LayoutEasingKind.Linear),
        LayoutSlot.Empty(kind == LayoutContainerKind.HoverSwitch ? "leave" : "content"),
        LayoutSlot.Empty(kind == LayoutContainerKind.HoverSwitch ? "near" : "unused"),
        bounds);

    private static LayoutCollapseContainer Collapse(
        string id,
        LayoutGridRect bounds,
        string anchorId,
        LayoutEdge side) => new(
        id,
        true,
        bounds,
        new LayoutAttachment(anchorId, side),
        6,
        72,
        LayoutAnimationSettings.Default,
        LayoutSlot.Empty("expanded"));

    private static LayoutWidgetElement Widget(
        string id,
        LayoutGridRect bounds,
        string typeId = BuiltInWidgetTypeIds.MediaText) => new(
        id,
        true,
        LayoutGeometry.Auto,
        typeId,
        typeId == BuiltInWidgetTypeIds.Command
            ? new CommandWidgetSettings(MediaCommandKind.PlayPause, 24)
            : new MediaTextWidgetSettings(MediaTextKind.Title, false, 12, 1),
        null,
        null,
        null,
            bounds);

    private sealed class TrackingSettingsMapper(IComponentSettingsMapper inner) : IComponentSettingsMapper
    {
        public int MapCalls { get; private set; }

        public bool TryCreateDefaultSettings(string typeId, out WidgetSettings settings) =>
            inner.TryCreateDefaultSettings(typeId, out settings);

        public bool TryMapSettings(LayoutWidgetElement widget, out IComponentSettings componentSettings)
        {
            MapCalls++;
            return inner.TryMapSettings(widget, out componentSettings);
        }

        public bool TryMapToSchema5(IComponentSettings componentSettings, out string typeId, out WidgetSettings settings) =>
            inner.TryMapToSchema5(componentSettings, out typeId, out settings);

        public bool TryMeasure(LayoutProfile profile, LayoutWidgetElement widget, out (int Width, int Height) measurement) =>
            inner.TryMeasure(profile, widget, out measurement);
    }
}
