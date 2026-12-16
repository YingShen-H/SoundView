using System.IO;
using System.Text.Json;
using AFMedia.Controls;
using AFMedia.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class WirelessBatteryCardArrangementTests
{
    private static WirelessDeviceBatteryInfo Device(string key) =>
        new(key, "same name", "USB", "mouse", 57, null, null, false, false, false, true);

    [TestMethod]
    public void DefaultPinsPreventDraggingEitherEndOfASwap()
    {
        var settings = WirelessBatteryPluginSettings.Default;
        Assert.IsTrue(settings.IsDevicePinned("mouse"));
        settings = settings.SetDevicePinned("mouse", false);
        Assert.IsFalse(settings.IsDevicePinned("MOUSE"));
        Assert.IsTrue(settings.IsDevicePinned("keyboard"));
        string[] keys = ["mouse", "keyboard"];
        Assert.AreSame(settings, settings.SwapUnpinnedDevices("keyboard", "mouse", keys));
        Assert.AreSame(settings, settings.SwapUnpinnedDevices("mouse", "keyboard", keys));
        Assert.IsTrue(settings.SetDevicePinned("mouse", true).IsDevicePinned("mouse"));
    }

    [TestMethod]
    public void SwapPersistsAcrossPollsAndRestartWithoutChangingHoverOrCarousel()
    {
        var root = Directory.CreateTempSubdirectory("AFMediaCards-");
        try
        {
            var catalog = new PluginCatalogService(() => root.FullName, () => Path.Combine(root.FullName, "state.json"));
            var path = Path.Combine(root.FullName, "wireless-battery-settings.json");
            WirelessDeviceBatteryInfo[] devices = [Device("left"), Device("locked"), Device("right")];
            using (var service = new WirelessBatteryPluginService(catalog, () => path))
            {
                var unlocked = service.CurrentSettings.SetDevicePinned("left", false).SetDevicePinned("right", false);
                service.UpdateSettings(unlocked.SwapUnpinnedDevices("right", "left", ["left", "locked", "right"]));
            }

            using var reopened = new WirelessBatteryPluginService(catalog, () => path);
            var settings = reopened.CurrentSettings;
            Assert.IsFalse(settings.IsDevicePinned("RIGHT"));
            Assert.IsTrue(settings.IsDevicePinned("locked"));
            WirelessDeviceBatteryInfo[] poll = [devices[1], devices[0], devices[2], Device("new")];
            CollectionAssert.AreEqual(new[] { "right", "locked", "left", "new" },
                settings.GetCardDevices(poll, false, null).Select(d => d.Key).ToArray());
            Assert.AreEqual(devices[0], settings.GetCardDevices(poll, true, "LEFT").Single());
            CollectionAssert.AreEqual(poll, ComponentLayoutSurface.GetCarouselDevices(settings, poll).ToArray());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void HiddenOrAbsentDevicesKeepTheirSlotsWhenTheyReturn()
    {
        var settings = new WirelessBatteryPluginSettings(CardDeviceOrder: ["mouse", "hidden", "key", "fan"],
            UnpinnedCardDeviceKeys: ["mouse", "hidden", "key"]);
        string[] visible = ["mouse", "key", "fan"];
        Assert.AreSame(settings, settings.SwapUnpinnedDevices("mouse", "hidden", visible));
        settings = settings.SwapUnpinnedDevices("mouse", "key", visible);
        CollectionAssert.AreEqual(new[] { "key", "hidden", "mouse", "fan" }, settings.CardDeviceOrder);
        var live = new[] { Device("MOUSE"), Device("key"), Device("KEY"), Device("fan"), Device("hidden") };
        CollectionAssert.AreEqual(new[] { "key", "hidden", "MOUSE", "fan" },
            settings.GetCardDevices(live, false, null).Select(d => d.Key).ToArray());
    }

    [TestMethod]
    public void NormalizeCleansDuplicateAndBlankArrangementKeys()
    {
        var json = """{"cardDeviceOrder":[" mouse ","MOUSE","key","  ","fan"],"unpinnedCardDeviceKeys":[" mouse ","MOUSE","  ","key"]}""";
        var settings = JsonSerializer.Deserialize<WirelessBatteryPluginSettings>(json)!.Normalize();
        CollectionAssert.AreEqual(new[] { "mouse", "key", "fan" }, settings.CardDeviceOrder);
        CollectionAssert.AreEqual(new[] { "mouse", "key" }, settings.UnpinnedCardDeviceKeys);
    }

    [TestMethod]
    public void ChartFacesSurvivePollingIndependentlyAndUnavailableReadingsFallBackToSummary()
    {
        var settings = WirelessBatteryPluginSettings.Default with { EnableHistoryAndForecast = true, ShowChartOnCard = true };
        var mouse = new WirelessBatteryCardFace();
        var key = new WirelessBatteryCardFace();
        mouse.Update(settings, Device("mouse"));
        key.Update(settings, Device("key"));
        mouse.ToggleChart();
        Assert.IsFalse(key.ShowChart);
        key.ToggleChart();
        mouse.Update(settings.SetDevicePinned("mouse", false), Device("MOUSE") with { Percent = 53 });
        Assert.IsTrue(mouse.ShowChart && key.ShowChart);
        Assert.IsFalse(mouse.IsPinned);
        mouse.Update(settings, Device("mouse") with { Percent = null, Asleep = true });
        mouse.ToggleChart();
        Assert.IsFalse(mouse.ShowChart);
        Assert.IsTrue(key.ShowChart);
        key.Update(settings with { ShowChartOnCard = false }, Device("key"));
        Assert.IsFalse(key.ShowChart);
        key.Update(settings, Device("key") with { Kind = "cooler" });
        Assert.IsFalse(key.CanShowChart);
    }

    [STATestMethod]
    public void InputOnNestedButtonContentAndSelectorsDoesNotStartCardGesture()
    {
        var text = new System.Windows.Controls.TextBlock();
        var button = new System.Windows.Controls.Button { Content = new System.Windows.Controls.Border { Child = text } };
        button.Measure(new System.Windows.Size(90, 28));
        Assert.IsTrue(WirelessBatteryCardGesture.IsInteractive(text));
        Assert.IsTrue(WirelessBatteryCardGesture.IsInteractive(new System.Windows.Controls.ComboBox()));
        Assert.IsFalse(WirelessBatteryCardGesture.IsInteractive(new System.Windows.Controls.TextBlock()));
    }

    [STATestMethod]
    public void DragReturningToOriginCannotBecomeAClickEvenOnPinnedCards()
    {
        var start = new System.Windows.Point(20, 20);
        var gesture = new WirelessBatteryCardGesture("key", start);
        gesture.Move(new System.Windows.Point(20.1, 20.1));
        Assert.IsFalse(gesture.Moved);
        gesture.Move(new System.Windows.Point(20 + System.Windows.SystemParameters.MinimumHorizontalDragDistance + 1, 20));
        gesture.Move(start);
        Assert.IsTrue(gesture.Moved);
    }
}
