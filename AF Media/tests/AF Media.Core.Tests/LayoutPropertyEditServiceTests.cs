using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Editing;
using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LayoutPropertyEditServiceTests
{
    [TestMethod]
    public void ClearingLeaveContentPreservesOtherStatesAndApplicationTriggers()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var original = profile.Containers.Single(item => item.InstanceId == "media-interaction");
        var owner = original with
        {
            TriggeredSlot = new LayoutSlot("triggered",
                [LayoutGridConstraintService.CreateWidget(BuiltInWidgetTypeIds.Command)]),
            ApplicationTriggers = [new LayoutApplicationTrigger("notepad")]
        };
        profile = profile with
        {
            Containers = profile.Containers.Select(item => item.InstanceId == owner.InstanceId ? owner : item).ToArray()
        };
        Assert.IsTrue(LayoutPropertyEditService.TryClearPrimaryContent(profile, owner.InstanceId, out var updated));
        var remaining = updated.Containers.Single(item => item.InstanceId == owner.InstanceId);
        Assert.HasCount(0, remaining.PrimarySlot.Children);
        Assert.AreEqual(owner.PrimarySlot.GridBounds, remaining.PrimarySlot.GridBounds);
        Assert.AreEqual(owner.SecondarySlot, remaining.SecondarySlot);
        Assert.AreEqual(owner.TriggeredSlot, remaining.TriggeredSlot);
        Assert.AreSame(owner.ApplicationTriggers, remaining.ApplicationTriggers);
        Assert.AreEqual(owner.GridBounds, remaining.GridBounds);
        Assert.HasCount(profile.Containers.Count, updated.Containers);
    }

    [TestMethod]
    public void WidgetSettingsUpdateAndResetPreserveSemanticCommand()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        var profile = document.Horizontal;
        var widget = profile.Containers
            .SelectMany(container => container.PrimarySlot.Children)
            .OfType<LayoutWidgetElement>()
            .First(item => item.TypeId == BuiltInWidgetTypeIds.Command);

        var changed = LayoutPropertyEditService.TryUpdateWidgetSettings(
            profile,
            widget.InstanceId,
            new CommandWidgetSettings(MediaCommandKind.Next, 48),
            out var updated);

        Assert.IsTrue(changed);
        Assert.AreEqual(MediaCommandKind.Next, FindWidget(updated, widget.InstanceId).Settings.As<CommandWidgetSettings>().Command);

        Assert.IsTrue(LayoutPropertyEditService.TryResetWidgetProperties(
            updated,
            widget.InstanceId,
            out var reset));
        Assert.AreEqual(MediaCommandKind.Next, FindWidget(reset, widget.InstanceId).Settings.As<CommandWidgetSettings>().Command);
        Assert.AreEqual(CommandWidgetSettings.DefaultButtonSizeDip,
            FindWidget(reset, widget.InstanceId).Settings.As<CommandWidgetSettings>().ButtonSizeDip);
    }

    [TestMethod]
    public void ResettingDeviceAppearanceDoesNotConvertTheWidgetToACarousel()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var owner = profile.Containers[0];
        var binding = new WirelessBatteryWidgetSettings(WirelessBatteryMatchMode.SpecificDevice,
            WirelessDeviceCategory.Any, "fan-1", "Cooler");
        var widget = new LayoutWidgetElement("fan", true, LayoutGeometry.Auto, ComponentTypeIds.WirelessBattery,
            binding with { IconStyle = WirelessBatteryIconStyle.Bar });
        profile = profile with { Containers = [owner with { PrimarySlot = new LayoutSlot("primary", [widget]) }] };

        Assert.IsTrue(LayoutPropertyEditService.TryResetWidgetProperties(profile, widget.InstanceId, out var reset));
        var resetBinding = (WirelessBatteryWidgetSettings)FindWidget(reset, widget.InstanceId).Settings;
        Assert.AreEqual(binding.MatchMode, resetBinding.MatchMode);
        Assert.AreEqual(binding.DeviceCategory, resetBinding.DeviceCategory);
        Assert.AreEqual(binding.TargetDeviceKey, resetBinding.TargetDeviceKey);
        Assert.AreEqual(binding.TargetDeviceName, resetBinding.TargetDeviceName);
    }

    [TestMethod]
    public void WidgetSettingsUpdateAlsoWritesWidgetsInsideCollapseContainers()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        var source = LayoutGridConstraintService.CreateWidget(BuiltInWidgetTypeIds.Command);
        var collapse = new LayoutCollapseContainer(
            "collapse-test",
            true,
            new LayoutGridRect(0, 0, 3, 2),
            new LayoutAttachment(document.Horizontal.Containers[0].InstanceId, LayoutEdge.Bottom),
            6,
            72,
            LayoutAnimationSettings.Default,
            new LayoutSlot("expanded", [source]));
        var profile = document.Horizontal with { CollapseContainers = [collapse] };

        Assert.IsTrue(LayoutPropertyEditService.TryUpdateWidgetSettings(
            profile,
            source.InstanceId,
            new CommandWidgetSettings(MediaCommandKind.Next, 52),
            out var updated));

        var result = LayoutElementQueryService.Find(updated, source.InstanceId) as LayoutWidgetElement;
        Assert.IsNotNull(result);
        Assert.AreEqual(52, result.Settings.As<CommandWidgetSettings>().ButtonSizeDip);
        Assert.AreEqual(MediaCommandKind.Next, result.Settings.As<CommandWidgetSettings>().Command);
    }

    [TestMethod]
    public void ApplicationTriggersAreStoredOnTheirHoverContainer()
    {
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        {
            InstanceId = "hover"
        };
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default,
            LayoutGridSettings.Default,
            [container],
            []);

        Assert.IsTrue(LayoutPropertyEditService.TryUpdateApplicationTriggers(
            profile,
            container.InstanceId,
            [
                new LayoutApplicationTrigger("Game.exe", "C:\\Games\\Game.exe"),
                new LayoutApplicationTrigger("Other.exe")
            ],
            out var updated));

        CollectionAssert.AreEqual(
            new[] { "Game", "Other" },
            updated.Containers[0].ApplicationTriggers.Select(trigger => trigger.ProcessName).ToArray());
        Assert.IsNull(updated.Containers[0].ApplicationTriggers[0].ExecutablePath);
    }

    [TestMethod]
    public void MultipleNewApplicationTriggerRowsAreNotCollapsed()
    {
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        {
            InstanceId = "hover-multiple"
        };
        var profile = new LayoutProfile(
            LayoutProfileKey.Horizontal,
            PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default,
            LayoutGridSettings.Default,
            [container],
            []);

        Assert.IsTrue(LayoutPropertyEditService.TryUpdateApplicationTriggers(
            profile,
            container.InstanceId,
            [
                new LayoutApplicationTrigger("process-name"),
                new LayoutApplicationTrigger("process-name")
            ],
            out var updated));

        Assert.HasCount(2, updated.Containers[0].ApplicationTriggers);
    }

    [TestMethod]
    public void AppendingApplicationTriggerAddsOneRowPerDistinctProcessName()
    {
        var existing = new[] { new LayoutApplicationTrigger("DeltaForceClient-Win64-Shipping") };

        var appended = LayoutPropertyEditService.AppendApplicationTrigger(existing, "NarakaBladepoint");

        CollectionAssert.AreEqual(
            new[] { "DeltaForceClient-Win64-Shipping", "NarakaBladepoint" },
            appended.Select(trigger => trigger.ProcessName).ToArray());
        Assert.AreSame(appended, LayoutPropertyEditService.AppendApplicationTrigger(appended, "NarakaBladepoint"));
    }

    [TestMethod]
    public void AppendingApplicationTriggerIgnoresCaseSuffixPathAndBlankNames()
    {
        var existing = new[] { new LayoutApplicationTrigger("DeltaForceClient-Win64-Shipping") };

        // 大小写、.exe 后缀与完整路径都指向同一个进程，因此都不应再追加一行。
        Assert.AreSame(existing, LayoutPropertyEditService.AppendApplicationTrigger(
            existing, "deltaforceclient-win64-shipping"));
        Assert.AreSame(existing, LayoutPropertyEditService.AppendApplicationTrigger(
            existing, @"C:\Games\DeltaForceClient-Win64-Shipping.exe"));
        Assert.AreSame(existing, LayoutPropertyEditService.AppendApplicationTrigger(existing, "   "));
    }

    [TestMethod]
    public void AppendedApplicationTriggerStoresBareProcessNameWithoutPath()
    {
        var appended = LayoutPropertyEditService.AppendApplicationTrigger([], "  Notepad.exe ");

        Assert.HasCount(1, appended);
        Assert.AreEqual("Notepad", appended[0].ProcessName);
        Assert.IsNull(appended[0].ExecutablePath);
    }

    private static LayoutWidgetElement FindWidget(LayoutProfile profile, string instanceId) =>
        profile.Containers
            .SelectMany(container => container.PrimarySlot.Children.Concat(container.SecondarySlot.Children))
            .OfType<LayoutWidgetElement>()
            .First(item => item.InstanceId == instanceId);
}

file static class WidgetSettingsExtensions
{
    public static T As<T>(this WidgetSettings settings) where T : WidgetSettings =>
        settings as T ?? throw new AssertFailedException($"Expected {typeof(T).Name}.");
}
