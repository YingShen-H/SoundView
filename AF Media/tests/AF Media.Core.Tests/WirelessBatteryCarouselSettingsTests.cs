using System.Text.Json;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Widgets;
using AFMedia.Models;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class WirelessBatteryCarouselSettingsTests
{
    private readonly Schema5ComponentSettingsMapper _mapper = new();

    [TestMethod]
    public void OldAutomaticMatchLoadsAsManualCarouselWithNoExclusions()
    {
        var legacy = JsonSerializer.Deserialize<WidgetSettings>("""
            { "type": "wireless-battery", "MatchMode": 0, "DeviceCategory": 0 }
            """)!;
        var battery = Map(legacy);
        Assert.IsFalse(battery.AutoRotate);
        Assert.AreEqual(10, battery.RotationSeconds);
        Assert.IsNull(battery.ExcludedDeviceKeys);
    }

    [TestMethod]
    [DataRow(0, 3)]
    [DataRow(3, 3)]
    [DataRow(17, 17)]
    [DataRow(60, 60)]
    [DataRow(600, 60)]
    public void RotationIntervalIsBoundedOnLayoutLoadAndComponentEdit(int seconds, int expected)
    {
        var layout = JsonSerializer.Deserialize<WirelessBatteryWidgetSettings>($$"""
            { "RotationSeconds": {{seconds}} }
            """)!;
        Assert.AreEqual(expected, layout.RotationSeconds);
        Assert.AreEqual(expected, Map(layout).RotationSeconds);
        var component = new WirelessBatterySettings() with { RotationSeconds = seconds };
        Assert.IsTrue(_mapper.TryMapToSchema5(component, out _, out var settings));
        Assert.AreEqual(expected, ((WirelessBatteryWidgetSettings)settings).RotationSeconds);
    }

    [TestMethod]
    public void CarouselEditsStayIndependentThroughUndoAndReopen()
    {
        var original = new WirelessBatteryWidgetSettings(ExcludedDeviceKeys: ["offline"]);
        var first = new LayoutWidgetElement("first", true, LayoutGeometry.Auto, ComponentTypeIds.WirelessBattery, original,
            GridBounds: new LayoutGridRect(0, 0, 8, 2));
        var second = first with { InstanceId = "second", GridBounds = new LayoutGridRect(8, 0, 8, 2) };
        var document = LayoutDefaultTemplates.LoadDocument();
        var container = document.Horizontal.Containers.First(c => c.ContainerKind == LayoutContainerKind.Static) with
        {
            GridBounds = new LayoutGridRect(0, 0, 16, 5),
            PrimarySlot = new LayoutSlot("primary", [first, second])
        };
        var profile = document.Horizontal with { Containers = [container], CollapseContainers = [] };
        var session = new LayoutEditorSession(document.WithProfile(profile));
        var edited = SettingsWindow.SetCarouselDeviceIncluded(original, "mouse:1", included: false) with
        {
            AutoRotate = true, RotationSeconds = 17
        };
        Assert.IsTrue(session.TryApply(current => LayoutPropertyEditService.TryUpdateWidgetSettings(
            current.Horizontal, "first", edited, out var updated) ? current.WithProfile(updated) : null));
        Assert.IsTrue(session.Undo());
        CollectionAssert.AreEqual(new[] { "offline" }, Read(session.Document, "first").ExcludedDeviceKeys);
        Assert.IsTrue(session.Redo());

        var reopened = JsonSerializer.Deserialize<LayoutDocument>(JsonSerializer.Serialize(session.Document))!;
        var battery = Read(reopened, "first");
        Assert.IsTrue(battery.AutoRotate);
        Assert.AreEqual(17, battery.RotationSeconds);
        CollectionAssert.AreEquivalent(new[] { "offline", "mouse:1" }, battery.ExcludedDeviceKeys);
        var other = Read(reopened, "second");
        Assert.IsFalse(other.AutoRotate);
        Assert.AreEqual(10, other.RotationSeconds);
        CollectionAssert.AreEqual(new[] { "offline" }, other.ExcludedDeviceKeys);

        Assert.IsTrue(_mapper.TryMapToSchema5(battery, out _, out var saved));
        var roundTrip = (WirelessBatteryWidgetSettings)saved;
        Assert.IsTrue(roundTrip.AutoRotate);
        Assert.AreEqual(17, roundTrip.RotationSeconds);
        CollectionAssert.AreEquivalent(new[] { "offline", "mouse:1" }, roundTrip.ExcludedDeviceKeys);

        WirelessBatterySettings Read(LayoutDocument source, string key) =>
            Map(((LayoutWidgetElement)LayoutElementQueryService.Find(source.Horizontal, key)!).Settings);
    }

    [TestMethod]
    public void DeviceChoicesFollowVisibilityAndNewDevicesJoinWithoutResettingOfflineExclusions()
    {
        var settings = new WirelessBatteryPluginSettings(DevicePreferences: new()
        {
            ["hidden"] = new(HiddenInList: true),
            ["sleeping"] = new(CustomName: "Office")
        }).Normalize();
        var first = new WirelessDeviceBatteryInfo("mouse:1", "Mouse", "USB", "mouse", 59, null, null,
            false, false, false, true);
        var second = first with { Key = "mouse:2" };
        var sleeping = first with { Key = "sleeping", Connected = false, Asleep = true };
        var battery = new WirelessBatteryWidgetSettings(ExcludedDeviceKeys: ["MOUSE:1"]);
        var initial = SettingsWindow.GetCarouselDeviceChoices(battery, settings,
            [first, second, sleeping, first with { Key = "hidden" }, first with { Key = "offline", Connected = false }]);
        Assert.HasCount(3, initial);
        Assert.AreEqual("Mouse · 1", initial[0].Name);
        Assert.AreEqual("Mouse · 2", initial[1].Name);
        Assert.IsFalse(initial[0].Included);
        Assert.IsTrue(initial[1].Included);
        Assert.AreEqual("Office", initial[2].Name);
        Assert.IsTrue(initial[2].Asleep);
        var telemetry = SettingsWindow.GetCarouselDeviceChoices(battery, settings,
            [first with { Percent = 15 }, second, sleeping]);
        CollectionAssert.AreEqual(initial, telemetry);

        var disconnected = SettingsWindow.GetCarouselDeviceChoices(battery, settings, [second]);
        var changed = SettingsWindow.SetCarouselDeviceIncluded(battery, disconnected.Single().Key, included: false);
        var reconnected = SettingsWindow.GetCarouselDeviceChoices(changed, settings,
            [first, second, first with { Key = "mouse:3" }]);
        CollectionAssert.AreEqual(new[] { false, false, true }, reconnected.Select(device => device.Included).ToArray());
        var restored = SettingsWindow.SetCarouselDeviceIncluded(changed, "mouse:1", included: true);
        CollectionAssert.AreEqual(new[] { "mouse:2" }, restored.ExcludedDeviceKeys);
        Assert.IsNull(SettingsWindow.SetCarouselDeviceIncluded(restored, "mouse:2", included: true).ExcludedDeviceKeys);
    }

    private WirelessBatterySettings Map(WidgetSettings settings)
    {
        var widget = new LayoutWidgetElement("carousel", true, LayoutGeometry.Auto, ComponentTypeIds.WirelessBattery, settings);
        Assert.IsTrue(_mapper.TryMapSettings(widget, out var mapped));
        return (WirelessBatterySettings)mapped;
    }
}
