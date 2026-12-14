using System.IO;
using System.IO.Compression;
using System.Text.Json;
using AFMedia.Components.Abstractions;
using AFMedia.Components;
using AFMedia.Components.Plugins;
using AFMedia.Controls;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class WirelessBatteryPluginTests
{
    [TestMethod]
    public async Task PluginCatalogImportsTogglesAndUninstallsZipWithHostedExecutableName()
    {
        var root = Path.Combine(Path.GetTempPath(), "SoundViewPluginTests-" + Guid.NewGuid().ToString("N"));
        var sourceDir = Path.Combine(root, "src");
        var pluginsDir = Path.Combine(root, "plugins");
        var statePath = Path.Combine(pluginsDir, "plugins-state.json");
        var zipPath = Path.Combine(root, "sample.zip");
        Directory.CreateDirectory(sourceDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(sourceDir, "plugin.json"), """
            {
              "schemaVersion": 1,
              "id": "sample-battery",
              "name": "Sample Battery",
              "version": "1.0.0",
              "entryExecutable": "custom-tool.exe",
              "capabilities": ["widget:plugin.wireless-battery"]
            }
            """);
            await File.WriteAllBytesAsync(Path.Combine(sourceDir, "custom-tool.exe"), [0x4D, 0x5A]);
            ZipFile.CreateFromDirectory(sourceDir, zipPath);

            var catalog = new PluginCatalogService(() => pluginsDir, () => statePath);
            var installed = await catalog.ImportFromZipAsync(zipPath);

            Assert.AreEqual("sample-battery", installed.Manifest.Id);
            Assert.IsTrue(installed.IsEnabled);
            Assert.AreEqual("SoundView.exe", Path.GetFileName(installed.ExecutablePath));
            Assert.IsTrue(File.Exists(installed.ExecutablePath));
            Assert.IsTrue(catalog.IsCapabilityActive("widget:plugin.wireless-battery"));

            catalog.SetPluginEnabled("sample-battery", false);
            Assert.IsFalse(catalog.IsCapabilityActive("widget:plugin.wireless-battery"));

            catalog.SetPluginEnabled("sample-battery", true);
            Assert.IsTrue(catalog.IsCapabilityActive("widget:plugin.wireless-battery"));

            var removed = await catalog.UninstallPluginAsync("sample-battery");
            Assert.IsTrue(removed);
            Assert.IsEmpty(catalog.GetInstalledPlugins());
            Assert.IsFalse(catalog.IsCapabilityActive("widget:plugin.wireless-battery"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task PluginCatalogRejectsZipSlipEntries()
    {
        var root = Path.Combine(Path.GetTempPath(), "SoundViewZipSlipTests-" + Guid.NewGuid().ToString("N"));
        var pluginsDir = Path.Combine(root, "plugins");
        var statePath = Path.Combine(pluginsDir, "plugins-state.json");
        var zipPath = Path.Combine(root, "evil.zip");
        Directory.CreateDirectory(root);

        try
        {
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("../../escaped.txt");
                using var writer = new StreamWriter(entry.Open());
                await writer.WriteAsync("bad");
            }

            var catalog = new PluginCatalogService(() => pluginsDir, () => statePath);
            var threw = false;
            try
            {
                await catalog.ImportFromZipAsync(zipPath);
            }
            catch (InvalidDataException)
            {
                threw = true;
            }

            Assert.IsTrue(threw);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public void Schema5MapperRoundTripsWirelessBatterySettings()
    {
        var mapper = new Schema5ComponentSettingsMapper(CompositeComponentRegistry.CreateDefault());
        var widget = new LayoutWidgetElement(
            "battery-1",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.WirelessBattery,
            new WirelessBatteryWidgetSettings(
                WirelessBatteryMatchMode.SpecificDevice,
                WirelessDeviceCategory.Mouse,
                "logi:C539:1",
                "PRO X SUPERLIGHT",
                WirelessBatteryDisplayMode.IconAndPercent,
                12,
                600,
                WirelessBatteryIconStyle.Ring));

        Assert.IsTrue(mapper.TryMapSettings(widget, out var mapped));
        Assert.IsInstanceOfType<WirelessBatterySettings>(mapped);
        var battery = (WirelessBatterySettings)mapped;
        Assert.AreEqual(WirelessBatteryMatchMode.SpecificDevice, battery.MatchMode);
        Assert.AreEqual("logi:C539:1", battery.TargetDeviceKey);
        Assert.AreEqual("PRO X SUPERLIGHT", battery.TargetDeviceName);
        Assert.AreEqual(12, battery.FontSizeDip);
        Assert.AreEqual(600, battery.FontWeight);
        Assert.AreEqual(WirelessBatteryIconStyle.Ring, battery.IconStyle);

        Assert.IsTrue(mapper.TryMapToSchema5(battery, out var mappedTypeId, out var schema5));
        Assert.AreEqual(ComponentTypeIds.WirelessBattery, mappedTypeId);
        Assert.AreEqual(widget.Settings, schema5);
    }

    [TestMethod]
    public void LayoutEditorPaletteHidesWirelessBatteryUnlessPluginCapabilityIsActive()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        var hiddenVm = new LayoutEditorViewModel(
            document,
            localize: key => key,
            isComponentAvailable: typeId => typeId != ComponentTypeIds.WirelessBattery);
        Assert.IsFalse(hiddenVm.Palette.Any(item => item.Token == ComponentTypeIds.WirelessBattery));
        Assert.IsFalse(hiddenVm.PaletteGroups.Any(group => group.Category == ComponentCategory.Plugin));

        var visibleVm = new LayoutEditorViewModel(
            document,
            localize: key => key,
            isComponentAvailable: _ => true);
        var pluginGroup = visibleVm.PaletteGroups.SingleOrDefault(group => group.Category == ComponentCategory.Plugin);
        Assert.IsNotNull(pluginGroup);
        Assert.AreEqual("Settings.Layout.CategoryPlugins", pluginGroup.DisplayName);
        var categories = Enum.GetValues<WirelessDeviceCategory>();
        Assert.HasCount(categories.Length, pluginGroup.Items);
        foreach (var category in categories)
        {
            Assert.IsTrue(pluginGroup.Items.Any(item =>
                item.Token == $"{ComponentTypeIds.WirelessBattery}|{(int)category}"));
        }
    }

    [TestMethod]
    public void WirelessBatterySettingsNormalizesAndPersistsDevicePreferences()
    {
        var root = Path.Combine(Path.GetTempPath(), "SoundViewBatterySettingsTests-" + Guid.NewGuid().ToString("N"));
        var pluginsDir = Path.Combine(root, "plugins");
        var statePath = Path.Combine(pluginsDir, "plugins-state.json");
        var settingsPath = Path.Combine(pluginsDir, "wireless-battery-settings.json");
        Directory.CreateDirectory(pluginsDir);

        try
        {
            var catalog = new PluginCatalogService(() => pluginsDir, () => statePath);
            using var service = new WirelessBatteryPluginService(catalog, () => settingsPath);

            var updated = service.UpdateSettings(new WirelessBatteryPluginSettings(
                PollIntervalSeconds: 1,
                KeepAsleepHours: 500,
                DefaultLowThreshold: 2,
                EnableHistoryAndForecast: true,
                ShowTimeRemainingOnCard: true,
                ShowChartOnCard: true,
                ShowMouseDpiOnCard: true,
                OpenCardOnHover: true,
                LowBatteryNotification: true,
                VibrateOnLowBattery: true));

            Assert.AreEqual(5, updated.PollIntervalSeconds);
            Assert.AreEqual(168, updated.KeepAsleepHours);
            Assert.AreEqual(5, updated.DefaultLowThreshold);
            Assert.IsTrue(updated.OpenCardOnHover);

            service.UpdateDevicePreferences("logi:G903", pref => pref with
            {
                CustomName = "  我的 G903  ",
                LowBatteryThreshold = 25,
                HiddenInList = true,
                HideDpi = false
            });

            using var reloaded = new WirelessBatteryPluginService(catalog, () => settingsPath);
            var sample = new WirelessDeviceBatteryInfo(
                "logi:G903",
                "G903 LIGHTSPEED",
                "Logitech Receiver",
                "mouse",
                36,
                null,
                null,
                false,
                false,
                false,
                true);
            Assert.AreEqual("我的 G903", reloaded.CurrentSettings.ResolveDisplayName(sample));
            Assert.AreEqual(25, reloaded.CurrentSettings.ResolveLowThreshold("logi:G903"));
            Assert.IsTrue(reloaded.CurrentSettings.GetDevicePreferences("logi:G903").HiddenInList);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public void WirelessDeviceBatteryInfoDeserializesDpiStatsAndHistory12h()
    {
        const string json = """
        {
          "key": "logi:C539:1",
          "name": "Logitech G903 LIGHTSPEED",
          "via": "Logitech Receiver",
          "kind": "mouse",
          "percent": 36,
          "charging": false,
          "full": false,
          "asleep": false,
          "connected": true,
          "measuredAt": 1765700000,
          "hwVid": 1133,
          "hwPid": 16528,
          "supportsVibration": false,
          "dpi": {
            "active": 3,
            "stages": [400, 800, 1600, 3200],
            "editable": false
          },
          "stats": {
            "remainingHours": 14.5,
            "dischargeRatePerHour": 2.48,
            "earlyEstimate": true,
            "readings": 12,
            "monitoredSecs": 3600
          },
          "history12h": [
            { "t": 1765696400, "level": 39, "charging": false, "start": true },
            { "t": 1765700000, "level": 36, "charging": false, "start": false }
          ]
        }
        """;

        var device = JsonSerializer.Deserialize<WirelessDeviceBatteryInfo>(json);
        Assert.IsNotNull(device);
        Assert.AreEqual(1133, device.HwVid);
        Assert.AreEqual(16528, device.HwPid);
        Assert.IsNotNull(device.Dpi);
        Assert.AreEqual(3, device.Dpi.Active);
        CollectionAssert.AreEqual(new[] { 400, 800, 1600, 3200 }, device.Dpi.Stages.ToArray());
        Assert.IsFalse(device.Dpi.Editable);
        Assert.IsNotNull(device.Stats);
        Assert.AreEqual(14.5, device.Stats.RemainingHours);
        Assert.IsTrue(device.Stats.EarlyEstimate);
        Assert.IsNotNull(device.History12h);
        Assert.HasCount(2, device.History12h);
        Assert.IsTrue(device.History12h[0].IsSegmentStart);
    }

    [TestMethod]
    public void SpecificBindingDoesNotSwitchToAnotherUnitOfTheSameModel()
    {
        var mouse = new WirelessDeviceBatteryInfo(
            "mouse:a", "Mouse", "USB", "mouse", 32, null, null, false, false, false, true);
        var other = mouse with { Key = "mouse:b", Percent = 85 };
        var binding = new WirelessBatterySettings(WirelessBatteryMatchMode.SpecificDevice,
            WirelessDeviceCategory.Mouse, "MOUSE:A", mouse.Name);
        Assert.AreSame(mouse, ComponentLayoutSurface.MatchWirelessDevice(binding, [other, mouse]));
        Assert.IsNull(ComponentLayoutSurface.MatchWirelessDevice(binding, [other]));
        Assert.AreSame(other, ComponentLayoutSurface.MatchWirelessDevice(binding with { TargetDeviceKey = null }, [other]));
        Assert.AreSame(other, ComponentLayoutSurface.MatchWirelessDevice(
            new WirelessBatterySettings(DeviceCategory: WirelessDeviceCategory.Mouse), [other]));
    }

    [TestMethod]
    public void HoverShowsOnlyTheMatchedDeviceWhileClickShowsAllVisibleDevices()
    {
        var mouse = new WirelessDeviceBatteryInfo(
            "logi:mouse", "Mouse", "USB", "mouse", 32, null, null, false, false, false, true);
        var keyboard = mouse with { Key = "bt:keyboard", Kind = "keyboard", Name = "Keyboard" };
        var hidden = mouse with { Key = "extra", Name = "Hidden" };
        var settings = new WirelessBatteryPluginSettings(DevicePreferences: new()
        {
            [hidden.Key] = new(HiddenInList: true)
        }).Normalize();
        WirelessDeviceBatteryInfo[] devices = [keyboard, mouse, hidden];

        CollectionAssert.AreEqual(new[] { mouse }, settings.GetCardDevices(devices, true, "LOGI:MOUSE").ToArray());
        CollectionAssert.AreEqual(new[] { keyboard, mouse }, settings.GetCardDevices(devices, false, mouse.Key).ToArray());
        Assert.IsEmpty(settings.GetCardDevices(devices, true, hidden.Key));
        Assert.IsEmpty(settings.GetCardDevices(devices, true, null));
    }

    [TestMethod]
    public void WirelessBatteryPluginDefaultsEnableHoverCardBatteryColorAndChargingIcon()
    {
        var defaults = WirelessBatteryPluginSettings.Default;
        Assert.IsTrue(defaults.OpenCardOnHover);
        Assert.IsTrue(defaults.ColorByBatteryLevel);
        Assert.IsTrue(defaults.ShowChargingIndicator);
    }

    [TestMethod]
    public void WirelessBatteryViewModelComputesToneChargingBoltAndContextMenuCallback()
    {
        string? contextInstanceId = null;
        object? contextAnchor = null;
        var vm = new AFMedia.Components.Wpf.Plugins.WirelessBattery.WirelessBatteryViewModel(
            "battery-1",
            new WirelessBatterySettings(),
            contextMenuRequested: (id, anchor) =>
            {
                contextInstanceId = id;
                contextAnchor = anchor;
            });

        vm.IsConnected = true;
        vm.LowBatteryThreshold = 15;
        vm.BatteryPercent = 80;
        Assert.AreEqual(1, vm.BatteryTone);

        vm.BatteryPercent = 20;
        Assert.AreEqual(2, vm.BatteryTone);

        vm.BatteryPercent = 10;
        Assert.AreEqual(3, vm.BatteryTone);

        vm.IsCharging = true;
        Assert.AreEqual(1, vm.BatteryTone);
        Assert.IsTrue(vm.ShowChargingBolt);

        vm.ShowChargingIndicator = false;
        Assert.IsFalse(vm.ShowChargingBolt);

        vm.ColorByBatteryLevel = false;
        Assert.AreEqual(0, vm.BatteryTone);

        var anchorObj = new object();
        vm.RequestContextMenu(anchorObj);
        Assert.AreEqual("battery-1", contextInstanceId);
        Assert.AreSame(anchorObj, contextAnchor);
    }
}
