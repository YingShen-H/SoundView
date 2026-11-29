using AFMedia.Layout.Editing;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Models;
using AFMedia.Services;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LayoutPreviewSlotResolverTests
{
    [TestMethod]
    public void LeavePreviewRetainsItsExistingResizeTargetAndNearPreviewTargetsItsOwnFrame()
    {
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        {
            InstanceId = "hover-1"
        };
        var leave = SettingsWindow.CreatePreviewSlotSelection(container, LayoutSlotKind.Primary);
        var near = SettingsWindow.CreatePreviewSlotSelection(container, LayoutSlotKind.Secondary);

        Assert.AreEqual("hover-1", leave.InstanceId);
        Assert.AreEqual(SettingsWindow.LayoutEditorNodeKind.InlineContainer, leave.Kind);
        Assert.AreEqual(LayoutSlotKind.Primary, leave.SlotKind);
        Assert.AreEqual("hover-1::slot::secondary", near.InstanceId);
        Assert.AreEqual(SettingsWindow.LayoutEditorNodeKind.Slot, near.Kind);
    }

    [TestMethod]
    public void TriggeredPreviewSelectionTargetsTheTriggeredSlotInsteadOfItsContainer()
    {
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        {
            InstanceId = "hover-1",
            TriggeredSlot = LayoutSlot.Empty("triggered")
        };

        var selection = SettingsWindow.CreatePreviewSlotSelection(container, LayoutSlotKind.Triggered);

        Assert.AreEqual("hover-1::slot::triggered", selection.InstanceId);
        Assert.AreEqual("hover-1", selection.ParentContainerId);
        Assert.AreEqual(LayoutSlotKind.Triggered, selection.SlotKind);
        Assert.AreEqual(SettingsWindow.LayoutEditorNodeKind.Slot, selection.Kind);
        Assert.IsInstanceOfType<LayoutSlot>(selection.Model);
    }

    [TestMethod]
    public void TriggeredPreviewTitleIncludesApplicationTriggerLabel()
    {
        var title = SettingsWindow.GetPreviewSlotTitle(
            LayoutSlotKind.Triggered,
            key => key switch
            {
                "Settings.Layout.EditorTriggeredContent" => "触发时内容",
                "Settings.Layout.PropertyApplicationTriggers" => "应用触发条件",
                _ => key
            });

        Assert.AreEqual("触发时内容 - 应用触发条件", title);
    }

    [TestMethod]
    public void PointerNearSelectsNearSlotEvenWhenApplicationTriggerRemainsActive()
    {
        Assert.AreEqual(
            LayoutSlotKind.Triggered,
            SettingsWindow.ResolvePreviewSelectionSlot(pointerNear: false, applicationTriggered: true));
        Assert.AreEqual(
            LayoutSlotKind.Secondary,
            SettingsWindow.ResolvePreviewSelectionSlot(pointerNear: true, applicationTriggered: true));
    }

    [TestMethod]
    public void PointerStateSelectsNearOrLeaveWhenNoApplicationTriggerIsActive()
    {
        Assert.AreEqual(
            LayoutSlotKind.Secondary,
            SettingsWindow.ResolvePreviewSelectionSlot(pointerNear: true, applicationTriggered: false));
        Assert.AreEqual(
            LayoutSlotKind.Primary,
            SettingsWindow.ResolvePreviewSelectionSlot(pointerNear: false, applicationTriggered: false));
    }

    [TestMethod]
    public void TriggeredPreviewSelectionDoesNotSelectItsParentContainer()
    {
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        {
            InstanceId = "hover-1"
        };
        var selection = SettingsWindow.CreatePreviewSlotSelection(container, LayoutSlotKind.Triggered);

        var editorSelectionId = SettingsWindow.ResolvePreviewEditorSelectionId(selection, container.InstanceId);

        Assert.AreEqual(selection.InstanceId, editorSelectionId);
        Assert.AreNotEqual(container.InstanceId, editorSelectionId);
    }

    [TestMethod]
    public void ContainerPreviewSelectionKeepsItsContainerId()
    {
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        {
            InstanceId = "hover-1"
        };
        var selection = new SettingsWindow.LayoutEditorSelection(
            container.InstanceId,
            SettingsWindow.LayoutEditorNodeKind.InlineContainer,
            null,
            LayoutSlotKind.Primary,
            container);

        Assert.AreEqual(
            container.InstanceId,
            SettingsWindow.ResolvePreviewEditorSelectionId(selection, container.InstanceId));
    }

    [TestMethod]
    public void StaticContainerSelectionResetsStaleHoverSlotToPrimary()
    {
        Assert.AreEqual(
            LayoutSlotKind.Primary,
            SettingsWindow.ResolveContainerSelectionSlot(
                LayoutContainerKind.Static,
                LayoutSlotKind.Secondary));
        Assert.AreEqual(
            LayoutSlotKind.Primary,
            SettingsWindow.ResolveContainerSelectionSlot(
                LayoutContainerKind.Static,
                LayoutSlotKind.Triggered));
    }

    [TestMethod]
    public void HoverContainerSelectionPreservesNearAndTriggeredSlots()
    {
        Assert.AreEqual(
            LayoutSlotKind.Secondary,
            SettingsWindow.ResolveContainerSelectionSlot(
                LayoutContainerKind.HoverSwitch,
                LayoutSlotKind.Secondary));
        Assert.AreEqual(
            LayoutSlotKind.Triggered,
            SettingsWindow.ResolveContainerSelectionSlot(
                LayoutContainerKind.HoverSwitch,
                LayoutSlotKind.Triggered));
    }

    [TestMethod]
    public void PaletteDropOwnerFollowsPointerInsteadOfSelectedTriggeredSlot()
    {
        var hover = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        {
            InstanceId = "hover-1",
            GridBounds = new LayoutGridRect(0, 0, 6, 4),
            SecondarySlot = new LayoutSlot("near", [], new LayoutGridRect(0, 0, 6, 4)),
            TriggeredSlot = new LayoutSlot("triggered", [], new LayoutGridRect(0, 0, 6, 4))
        };
        var trailing = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        {
            InstanceId = "trailing-1",
            GridBounds = new LayoutGridRect(8, 0, 6, 4)
        };
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal with
        {
            Containers = [hover, trailing],
            CollapseContainers = []
        };

        var owner = SettingsWindow.ResolvePaletteDropOwner(
            profile,
            cellX: 9,
            cellY: 1,
            _ => LayoutSlotKind.Triggered);

        Assert.IsNotNull(owner);
        Assert.AreEqual("trailing-1", owner.Value.ContainerId);
        Assert.AreEqual(LayoutSlotKind.Primary, owner.Value.SlotKind);
    }

    [TestMethod]
    public void PaletteDropOwnerDoesNotFallbackToSelectedSlotOutsideAnyContainer()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal with
        {
            Containers = [],
            CollapseContainers = []
        };

        var owner = SettingsWindow.ResolvePaletteDropOwner(
            profile,
            cellX: 9,
            cellY: 1,
            _ => LayoutSlotKind.Triggered);

        Assert.IsNull(owner);
    }

    [TestMethod]
    public void DropTargetsTheVisibleSlotAfterClearingSelection()
    {
        var hover = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        {
            InstanceId = "hover",
            GridBounds = new LayoutGridRect(4, 2, 8, 4),
            PrimarySlot = new LayoutSlot("leave", [], new LayoutGridRect(0, 0, 3, 4)),
            SecondarySlot = new LayoutSlot("near", [], new LayoutGridRect(2, 0, 3, 4)),
            TriggeredSlot = new LayoutSlot("triggered", [], new LayoutGridRect(4, 0, 4, 4))
        };
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal with
        {
            Containers = [hover],
            CollapseContainers = []
        };

        var triggeredOwner = SettingsWindow.ResolvePaletteDropOwner(
            profile, 9, 3, container => SettingsWindow.ResolveVisibleSlot(container, false, true));
        var nearOwner = SettingsWindow.ResolvePaletteDropOwner(
            profile, 7, 3, container => SettingsWindow.ResolveVisibleSlot(container, true, true));
        var leaveOwner = SettingsWindow.ResolvePaletteDropOwner(
            profile, 5, 3, container => SettingsWindow.ResolveVisibleSlot(container, false, false));

        Assert.AreEqual(LayoutSlotKind.Triggered, triggeredOwner?.SlotKind);
        Assert.AreEqual(LayoutSlotKind.Secondary, nearOwner?.SlotKind);
        Assert.AreEqual(LayoutSlotKind.Primary, leaveOwner?.SlotKind);
    }

    [TestMethod]
    public void PreviewUsesActualScaleWhenPackedLayoutCannotShrink()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var packed = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        {
            GridBounds = new LayoutGridRect(4, 2, 8, 4),
            PrimarySlot = new LayoutSlot("content", [new LayoutWidgetElement(
                "packed-widget", true, LayoutGeometry.Auto, "test", new ArtworkWidgetSettings(0, false, false),
                GridBounds: new LayoutGridRect(0, 0, 8, 4))])
        };
        profile = profile with
        {
            Surface = profile.Surface with { LengthScalePercent = 70 },
            Containers = [packed],
            CollapseContainers = []
        };

        var (preview, scale) = SettingsWindow.PrepareLayoutEditorPreview(profile);

        Assert.AreEqual(1d, scale);
        Assert.AreEqual(packed.GridBounds, preview.Containers.Single().GridBounds);
        Assert.AreEqual(70, SettingsWindow.ResolveLayoutEditorGridProfile(profile).Surface.LengthScalePercent);
    }

    [TestMethod]
    public void GeometryEditUsesExpandedLegacyGridWithoutExpandingItAgain()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        {
            GridBounds = new LayoutGridRect(4, 2, 8, 4)
        };
        profile = profile with
        {
            Surface = profile.Surface with { LengthScalePercent = 125 },
            Containers = [container],
            CollapseContainers = []
        };

        var edit = SettingsWindow.ResolveLayoutEditorGridProfile(profile);
        var (preview, scale) = SettingsWindow.PrepareLayoutEditorPreview(edit);
        var owner = SettingsWindow.ResolvePaletteDropOwner(edit, 13, 3);

        Assert.AreEqual(100, edit.Surface.LengthScalePercent);
        Assert.AreEqual(new LayoutGridRect(4, 2, 10, 4), edit.Containers.Single().GridBounds);
        Assert.AreEqual(edit.Containers.Single().GridBounds, preview.Containers.Single().GridBounds);
        Assert.AreEqual(1d, scale);
        Assert.AreEqual(container.InstanceId, owner?.ContainerId);
    }
}
