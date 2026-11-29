using AFMedia.Layout.Defaults;
using AFMedia.Layout.Models;
using AFMedia.Layout.Runtime;
using AFMedia.Models;
using AFMedia.Services;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class TriggeredContentGeometryTests
{
    [TestMethod]
    public void HorizontalTriggeredContentUsesSeparateRowWithoutChangingSourceLayout()
    {
        var source = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = source.Containers.Single(item => item.InstanceId == "media-interaction");
        var trigger = container.SecondarySlot.Children.OfType<LayoutWidgetElement>().First() with
        {
            InstanceId = "trigger-widget",
            GridBounds = new LayoutGridRect(0, 0, 4, 2)
        };
        var profile = source with
        {
            Containers = source.Containers.Select(item => item.InstanceId == container.InstanceId
                ? item with { TriggeredSlot = new LayoutSlot("triggered", [trigger]) }
                : item).ToArray()
        };

        var arranged = LayoutTriggeredContentGeometryService.Arrange(
            profile,
            new HashSet<string>([container.InstanceId]));
        var arrangedContainer = arranged.Containers.Single(item => item.InstanceId == container.InstanceId);

        Assert.AreEqual(container.GridBounds!.Width, arrangedContainer.GridBounds!.Width);
        Assert.AreEqual(container.GridBounds.Height * 2, arrangedContainer.GridBounds.Height);
        Assert.AreEqual(container.GridBounds.Height, arrangedContainer.TriggeredSlot!.Children
            .OfType<LayoutWidgetElement>().Single().GridBounds!.Y);
        Assert.AreEqual(0, trigger.GridBounds!.Y);
        Assert.IsFalse(arrangedContainer.GridBounds.Overlaps(
            arranged.Containers.Single(item => item.InstanceId == "always-trailing").GridBounds!));
    }

    [TestMethod]
    public void VerticalTriggeredContentUsesSeparateColumn()
    {
        var source = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Vertical);
        var container = source.Containers.Single(item => item.InstanceId == "media-interaction");
        var trigger = container.SecondarySlot.Children.OfType<LayoutWidgetElement>().First() with
        {
            InstanceId = "trigger-widget",
            GridBounds = new LayoutGridRect(0, 0, 2, 4)
        };
        var profile = source with
        {
            Containers = source.Containers.Select(item => item.InstanceId == container.InstanceId
                ? item with { TriggeredSlot = new LayoutSlot("triggered", [trigger]) }
                : item).ToArray()
        };

        var arranged = LayoutTriggeredContentGeometryService.Arrange(
            profile,
            new HashSet<string>([container.InstanceId]));
        var arrangedContainer = arranged.Containers.Single(item => item.InstanceId == container.InstanceId);

        Assert.AreEqual(container.GridBounds!.Height, arrangedContainer.GridBounds!.Height);
        var body = LayoutGridGeometryService.CalculateBodyGridBounds(profile)!;
        Assert.AreEqual(container.GridBounds.Width + body.Width, arrangedContainer.GridBounds.Width);
        Assert.AreEqual(body.Width, arrangedContainer.TriggeredSlot!.Children
            .OfType<LayoutWidgetElement>().Single().GridBounds!.X);
        Assert.IsFalse(arrangedContainer.GridBounds.Overlaps(
            arranged.Containers.Single(item => item.InstanceId == "always-trailing").GridBounds!));
    }

    [TestMethod]
    public void BottomTaskbarModeKeepsTriggeredAndNearContentInSeparateRows()
    {
        var source = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = source.Containers.Single(item => item.InstanceId == "media-interaction");
        var trigger = container.SecondarySlot.Children.OfType<LayoutWidgetElement>().First() with
        {
            InstanceId = "trigger-widget",
            GridBounds = new LayoutGridRect(0, 0, 4, 2)
        };
        var profile = source with
        {
            Containers = source.Containers.Select(item => item.InstanceId == container.InstanceId
                ? item with { TriggeredSlot = new LayoutSlot("triggered", [trigger]) }
                : item).ToArray()
        };
        var body = LayoutGridGeometryService.CalculateBodyGridBounds(profile)!;

        var arranged = LayoutTriggeredContentGeometryService.Arrange(
            profile,
            new HashSet<string>([container.InstanceId]),
            triggeredBeforeNear: true);

        var arrangedContainer = arranged.Containers.Single(item => item.InstanceId == container.InstanceId);
        var arrangedNearWidget = arrangedContainer.SecondarySlot.Children
            .OfType<LayoutWidgetElement>().First();
        var arrangedTriggerWidget = arrangedContainer.TriggeredSlot!.Children
            .OfType<LayoutWidgetElement>().Single();
        var arrangedTrailing = arranged.Containers.Single(item => item.InstanceId == "always-trailing");

        Assert.AreEqual(container.GridBounds!.Y, arrangedContainer.GridBounds!.Y);
        Assert.AreEqual(container.GridBounds.Height + body.Height, arrangedContainer.GridBounds.Height);
        Assert.AreEqual(body.Height, arrangedNearWidget.GridBounds!.Y -
            container.SecondarySlot.Children.OfType<LayoutWidgetElement>().First().GridBounds!.Y);
        Assert.AreEqual(trigger.GridBounds!.Y, arrangedTriggerWidget.GridBounds!.Y);
        Assert.AreEqual(body.Height, arrangedTrailing.GridBounds!.Y -
            source.Containers.Single(item => item.InstanceId == "always-trailing").GridBounds!.Y);
        Assert.AreEqual(container.GridBounds, profile.Containers.Single(item => item.InstanceId == container.InstanceId).GridBounds);
    }

    [TestMethod]
    public void ExplicitSlotBoundsDisableTransientTriggeredLaneReflow()
    {
        var source = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = source.Containers.Single(item => item.InstanceId == "media-interaction");
        var near = container.SecondarySlot with
        {
            GridBounds = new LayoutGridRect(0, 0, container.GridBounds!.Width, 2)
        };
        var trigger = new LayoutSlot(
            "triggered",
            [new LayoutWidgetElement(
                "trigger-widget",
                true,
                LayoutGeometry.Auto,
                BuiltInWidgetTypeIds.MediaText,
                new MediaTextWidgetSettings(MediaTextKind.Title, false, 12, 1),
                GridBounds: new LayoutGridRect(0, 0, 4, 2))],
            new LayoutGridRect(0, 2, container.GridBounds.Height - 2, 3));
        var profile = source with
        {
            Containers = source.Containers.Select(item => item.InstanceId == container.InstanceId
                ? item with { SecondarySlot = near, TriggeredSlot = trigger }
                : item).ToArray()
        };

        var arranged = LayoutTriggeredContentGeometryService.Arrange(
            profile,
            new HashSet<string>([container.InstanceId]));
        var result = arranged.Containers.Single(item => item.InstanceId == container.InstanceId);

        Assert.AreEqual(container.GridBounds, result.GridBounds);
        Assert.AreEqual(near.GridBounds, result.SecondarySlot.GridBounds);
        Assert.AreEqual(trigger.GridBounds, result.TriggeredSlot!.GridBounds);
        Assert.AreEqual(trigger.Children[0].GridBounds, result.TriggeredSlot.Children[0].GridBounds);
    }

    [TestMethod]
    public void DesignPreviewKeepsTriggeredSlotInPersistedCoordinates()
    {
        var source = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = source.Containers.Single(item => item.InstanceId == "media-interaction");
        var trigger = container.SecondarySlot.Children.OfType<LayoutWidgetElement>().First() with
        {
            InstanceId = "trigger-widget"
        };
        var profile = source with
        {
            Containers = source.Containers.Select(item => item.InstanceId == container.InstanceId
                ? item with { TriggeredSlot = new LayoutSlot("triggered", [trigger]) }
                : item).ToArray()
        };

        var preview = LayoutTriggeredContentGeometryService.Arrange(
            profile,
            new HashSet<string>([container.InstanceId]),
            reserveRuntimeLane: false);

        Assert.AreEqual(profile, preview);
    }

    [TestMethod]
    public void DefaultTriggeredRuntimeProfileKeepsTriggeredSlotInsideOriginalContainerBounds()
    {
        var source = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = source.Containers.Single(item => item.InstanceId == "media-interaction");
        var trigger = container.SecondarySlot.Children.OfType<LayoutWidgetElement>().First() with
        {
            InstanceId = "trigger-widget",
            GridBounds = new LayoutGridRect(0, 0, 4, 2)
        };
        var profile = source with
        {
            Containers = source.Containers.Select(item => item.InstanceId == container.InstanceId
                ? item with { TriggeredSlot = new LayoutSlot("triggered", [trigger]) }
                : item).ToArray()
        };

        var triggeredIds = new HashSet<string>([container.InstanceId], StringComparer.Ordinal);
        var runtimeProfile = LayoutRuntimeService.ResolveVisibleRuntimeProfile(
            profile,
            WindowSettings.Default,
            hasMediaSession: false,
            triggeredIds);
        var runtimeContainer = runtimeProfile.Containers.Single(item => item.InstanceId == container.InstanceId);

        Assert.AreEqual(container.GridBounds, runtimeContainer.GridBounds);
        Assert.AreEqual(trigger.GridBounds, runtimeContainer.TriggeredSlot!.Children.Single().GridBounds);
        Assert.AreEqual(
            LayoutGridGeometryService.CalculateBodyGridBounds(profile),
            LayoutGridGeometryService.CalculateBodyGridBounds(runtimeProfile));
    }

    [TestMethod]
    public void InteractionPreviewDoesNotExpandTriggeredContainerForRuntimeLane()
    {
        var source = LayoutDefaultTemplates.LoadDocument().Get(LayoutProfileKey.Horizontal);
        var container = source.Containers.Single(item => item.InstanceId == "media-interaction");
        var trigger = container.SecondarySlot.Children.OfType<LayoutWidgetElement>().First() with
        {
            InstanceId = "trigger-widget",
            GridBounds = new LayoutGridRect(0, 0, 4, 2)
        };
        var profile = source with
        {
            Containers = source.Containers.Select(item => item.InstanceId == container.InstanceId
                ? item with { TriggeredSlot = new LayoutSlot("triggered", [trigger]) }
                : item).ToArray()
        };

        var preview = SettingsWindow.ArrangeLayoutEditorInteractionPreview(profile, applicationTriggered: true);

        Assert.AreEqual(profile, preview);
    }
}
