using AFMedia.Controls;
using AFMedia.Models;
using AFMedia.Services;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class WirelessCoolerTests
{
    [TestMethod]
    public void CoolerHasADistinctGlyphFromUnknownBattery()
    {
        Assert.AreNotEqual(WirelessBatteryViewModel.ResolveGlyphForKind("other"),
            WirelessBatteryViewModel.ResolveGlyphForKind("cooler"));
    }

    private static readonly WirelessDeviceBatteryInfo Fan = new("bt:{one}", "FlyDigi BS2PRO", "Bluetooth", "cooler",
        null, null, null, false, false, false, true);
    private static readonly WirelessCoolerInfo Sample = new(1700, 1688, 0, true,
        [1700, 2400, 3000, 4000], [true, true, true, false]);

    [TestMethod]
    public void FanUpdatesDoNotReplaceOtherCardsOrRebindSimilarDevices()
    {
        var other = Fan with { Key = "bt:{two}" };
        var mouse = new WirelessDeviceBatteryInfo("bt:mouse", "Mouse", "Bluetooth", "mouse",
            81, null, null, false, false, false, true);
        var snapshot = new WirelessDeviceBatterySnapshot(12, [Fan, other, mouse], true, true, true);
        Assert.AreSame(snapshot, snapshot.WithCooler(mouse.Key, Sample));
        var live = snapshot.WithCooler("BT:{ONE}", Sample);
        Assert.AreEqual("1700 RPM", live.Devices[0].LevelText);
        Assert.AreSame(other, live.Devices[1]);
        Assert.AreSame(mouse, live.Devices[2]);
        Assert.AreEqual(12L, live.Timestamp);
        var lost = live.WithCooler(Fan.Key, null).Devices[0];
        Assert.IsNull(lost.Cooler);
        Assert.IsFalse(lost.Connected);
        Assert.DoesNotContain("%", lost.LevelText);
        Assert.IsFalse(live.WithCooler(Fan.Key, Sample with { Presets = [] }).Devices[0].Connected);
    }

    [TestMethod]
    public void FanSelectionNeedsLiveGearAndMatchingTargetNotTachometer()
    {
        var fixedFan = Sample with { Gear = 3, TargetRpm = 3000 };
        Assert.IsTrue(fixedFan.Matches(3, 3000));
        Assert.IsFalse(fixedFan.Matches(3, 1700));
        Assert.IsFalse(fixedFan.Matches(2, 2400));
        Assert.IsFalse(Sample.CanSelect(4));
        Assert.IsFalse(Sample.CanSelect(0));
        Assert.IsFalse(Sample.CanSelect(5));
        Assert.IsFalse((Sample with { Running = false }).CanSelect(1));
    }

    [TestMethod]
    public void LegacyBluetoothBatteryIsSuppressedBeforeNotificationAndNormalScanKeepsLiveTelemetry()
    {
        var legacy = Fan with { Kind = "other", Percent = 5, Charging = true, Level = "5%", Full = true };
        var row = WirelessBatteryPluginService.MergeDevice(legacy, Fan with { Cooler = Sample });
        Assert.IsTrue(row.IsCooler);
        Assert.IsNull(row.Percent);
        Assert.IsNull(row.Level);
        Assert.IsFalse(row.Charging);
        Assert.IsFalse(row.Full);
        Assert.AreSame(Sample, row.Cooler);
        Assert.IsNull(WirelessBatteryPluginService.MergeDevice(legacy, Fan with { Key = "bt:{else}", Cooler = Sample }).Cooler);
        Assert.IsNull(WirelessBatteryPluginService.MergeDevice(legacy with { Connected = false }, row).Cooler);
        var gamepad = legacy with { Name = "FlyDigi Apex 5" };
        Assert.AreSame(gamepad, WirelessBatteryPluginService.MergeDevice(gamepad, null));
    }

    [TestMethod]
    public async Task GearSelectionSurvivesTelemetryAndWaitsForHardware()
    {
        var card = new CoolerCard(Fan.Key, Sample);
        var strong = card.Buttons[2];
        var ack = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task<bool> Select(string key, int gear, int speed)
        {
            calls++;
            Assert.AreEqual((Fan.Key, 3, 3000), (key, gear, speed));
            return ack.Task;
        }
        var pending = card.SelectAsync(3, Select);
        card.Update(Sample with { Rpm = 1850 });
        Assert.AreSame(strong, card.Buttons[2]);
        Assert.AreEqual("1850 RPM", card.Rpm);
        Assert.IsFalse(strong.Active);
        Assert.IsTrue(card.Buttons.All(b => !b.Enabled));
        await card.SelectAsync(1, Select);
        Assert.AreEqual(1, calls);
        card.Update(Sample with { Gear = 3, TargetRpm = 3000 });
        ack.SetResult(true);
        await pending;
        Assert.IsTrue(strong.Active);
        Assert.IsTrue(card.Buttons[0].Enabled);
        Assert.IsFalse(card.Buttons[3].Enabled);
    }

    [TestMethod]
    public async Task LostConnectionAndRejectedSelectionsNeverDisplayAnAssumedGear()
    {
        var card = new CoolerCard(Fan.Key, Sample);
        await card.SelectAsync(2, (_, _, _) => Task.FromResult(false));
        Assert.IsFalse(card.Buttons.Any(b => b.Active));
        card.Update(null);
        Assert.IsTrue(card.Buttons.All(b => !b.Enabled));
        Assert.AreEqual("— RPM", card.Rpm);
        await card.SelectAsync(2, (_, _, _) => throw new InvalidOperationException("offline"));
    }

    [TestMethod]
    public async Task SmartSwitchUsesTelemetryAndRestoresThePreviousPreset()
    {
        var fixedMode = Sample with { Gear = 2, TargetRpm = 2400, SmartSupported = true, ReturnGear = 2 };
        Assert.IsTrue(fixedMode.CanToggleSmart);
        Assert.IsFalse((fixedMode with { ReturnGear = 5 }).CanToggleSmart);
        Assert.IsFalse((fixedMode with { SmartSupported = false }).CanToggleSmart);
        var card = new CoolerCard(Fan.Key, fixedMode);
        var reply = new TaskCompletionSource<bool?>();
        Task<bool> Restore(string key, int gear, int rpm)
        {
            Assert.AreEqual((Fan.Key, 2, 2400), (key, gear, rpm));
            card.Update(fixedMode);
            return Task.FromResult(true);
        }
        Task<bool> Disable(string key, int gear)
        {
            Assert.AreEqual(Fan.Key, key);
            Assert.AreEqual(2, gear);
            card.Update(fixedMode);
            return Task.FromResult(true);
        }
        var switching = card.ToggleSmartAsync(_ => reply.Task, Disable, Restore);
        Assert.IsFalse(card.SmartOn);
        Assert.IsFalse(card.CanToggleSmart);
        reply.SetResult(null);
        await switching;
        Assert.IsFalse(card.SmartOn);
        Assert.AreEqual("Main.Cooler.NoTemperature", card.Hint);
        card.Update(fixedMode with { Gear = 0, TargetRpm = 2750, SmartManaged = true });
        Assert.IsTrue(card.SmartOn);
        Assert.IsTrue(card.CanToggleSmart);
        await card.ToggleSmartAsync(_ => throw new InvalidOperationException(), Disable, Restore);
        Assert.IsFalse(card.SmartOn);
        Assert.IsTrue(card.Buttons[1].Active);
    }

    [TestMethod]
    public async Task SmartTemperatureUpdatesRunIndependentlyOfTheUiDispatcherAndStopOnDispose()
    {
        var updates = 0;
        var loop = new CoolerTemperatureUpdateLoop(
            isActive: () => true,
            readTemperature: () => 64,
            sendTemperature: _ => { Interlocked.Increment(ref updates); return Task.FromResult(true); },
            report: _ => { },
            interval: TimeSpan.FromMilliseconds(25));

        loop.Start();
        await Task.Delay(180);
        Assert.IsGreaterThanOrEqualTo(4, updates, $"Expected repeated background updates, got {updates}.");
        loop.Dispose();
        var stoppedAt = updates;
        await Task.Delay(90);
        Assert.AreEqual(stoppedAt, updates);
    }
}
