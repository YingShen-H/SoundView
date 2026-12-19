using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using AFMedia.Components.Abstractions;
using AFMedia.Components;
using AFMedia.Components.Plugins;
using AFMedia.Controls;
using SettingsWindow = AFMedia.Settings.SettingsWindow;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Editing;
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
    public void CompactModesFreeGridCellsAndRestoreOnlyTheSpaceStillAvailable()
    {
        var settings = new WirelessBatteryWidgetSettings(DeviceCategory: WirelessDeviceCategory.Mouse);
        var original = new LayoutGridRect(9, 0, 8, 2);
        var widget = new LayoutWidgetElement("mouse", true, LayoutGeometry.Auto, ComponentTypeIds.WirelessBattery,
            settings, GridBounds: original);
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        {
            InstanceId = "always-trailing", GridBounds = new LayoutGridRect(0, 0, 18, 5),
            PrimarySlot = new LayoutSlot("primary", [widget])
        };
        var profile = new LayoutProfile(LayoutProfileKey.Horizontal, PlayerLayoutMode.Horizontal,
            LayoutSurfaceSettings.Default, LayoutGridSettings.Default, [container], []);
        Assert.AreEqual(original with { Width = 2 }, Switch(WirelessBatteryDisplayMode.IconOnly));
        Assert.AreEqual(original with { Width = 3 }, Switch(WirelessBatteryDisplayMode.PercentOnly));
        profile = JsonSerializer.Deserialize<LayoutProfile>(JsonSerializer.Serialize(profile))!;
        Assert.AreEqual(original, Switch(WirelessBatteryDisplayMode.IconAndPercent));
        Assert.AreEqual(settings, Current().Settings);

        Switch(WirelessBatteryDisplayMode.IconOnly);
        var neighbor = widget with { InstanceId = "other", GridBounds = new LayoutGridRect(13, 0, 3, 2) };
        var add = LayoutGridConstraintService.TryAddWidget(profile, container.InstanceId, LayoutSlotKind.Primary, neighbor);
        Assert.IsTrue(add.Success, add.Failure.ToString());
        profile = add.Updated!;
        Assert.AreEqual(original with { Width = 4 }, Switch(WirelessBatteryDisplayMode.IconAndPercent));
        Assert.AreEqual(neighbor, LayoutElementQueryService.Find(profile, neighbor.InstanceId));
        Assert.AreEqual(container.GridBounds, profile.Containers.Single().GridBounds);

        LayoutWidgetElement Current() => (LayoutWidgetElement)LayoutElementQueryService.Find(profile, widget.InstanceId)!;
        LayoutGridRect Switch(WirelessBatteryDisplayMode mode)
        {
            var next = ((WirelessBatteryWidgetSettings)Current().Settings) with { DisplayMode = mode };
            Assert.IsTrue(LayoutPropertyEditService.TryUpdateWidgetSettings(profile, widget.InstanceId, next, out var updated));
            profile = updated;
            return Current().GridBounds!;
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
        var mouse = new PaletteBatteryDevice("usb:mouse", "G903", WirelessDeviceCategory.Mouse);
        hiddenVm.SetConnectedBatteryDevices([mouse]);
        Assert.IsFalse(hiddenVm.Palette.Any(item => item.TypeId == ComponentTypeIds.WirelessBattery));
        Assert.IsFalse(hiddenVm.PaletteGroups.Any(group => group.Category == ComponentCategory.Plugin));

        var visibleVm = new LayoutEditorViewModel(
            document,
            localize: key => key,
            isComponentAvailable: _ => true);
        var pluginGroup = visibleVm.PaletteGroups.SingleOrDefault(group => group.Category == ComponentCategory.Plugin);
        Assert.IsNotNull(pluginGroup);
        Assert.AreEqual("Settings.Layout.CategoryPlugins", pluginGroup.DisplayName);
        Assert.AreEqual($"{ComponentTypeIds.WirelessBattery}|0", pluginGroup.Items.Single().Token);
        visibleVm.SetConnectedBatteryDevices([mouse]);
        Assert.AreEqual("usb:mouse", pluginGroup.ConnectedDevices.Single().BatteryDeviceKey);
        Assert.HasCount(2, pluginGroup.Items);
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
                IconKind = "  Keyboard ",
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
            Assert.AreEqual("keyboard", reloaded.CurrentSettings.ResolveIconKind("LOGI:G903", sample.Kind));
            Assert.AreEqual("mouse", reloaded.CurrentSettings.ResolveIconKind("logi:G903:second", sample.Kind));
            reloaded.UpdateDevicePreferences(sample.Key, pref => pref with { IconKind = null });
            using var restored = new WirelessBatteryPluginService(catalog, () => settingsPath);
            Assert.AreEqual("mouse", restored.CurrentSettings.ResolveIconKind(sample.Key, sample.Kind));
            Assert.AreEqual("我的 G903", restored.CurrentSettings.ResolveDisplayName(sample));
            Assert.IsTrue(restored.CurrentSettings.GetDevicePreferences(sample.Key).HiddenInList);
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
    public void PaletteOptInPersistsIndependentlyOfCardsAndExistingDeviceSettings()
    {
        var root = Directory.CreateTempSubdirectory("SoundViewPalette-");
        try
        {
            var catalog = new PluginCatalogService(() => root.FullName, () => Path.Combine(root.FullName, "state.json"));
            var path = Path.Combine(root.FullName, "wireless-battery-settings.json");
            File.WriteAllText(path, """
                {"devicePreferences":{"mouse:a":{"customName":"Desk","iconKind":"keyboard","hiddenInList":true}}}
                """);
            using var service = new WirelessBatteryPluginService(catalog, () => path);
            var saved = service.CurrentSettings.GetDevicePreferences("mouse:a");
            Assert.IsFalse(saved.ShowInPalette);
            Assert.IsFalse(service.CurrentSettings.GetDevicePreferences("mouse:b").ShowInPalette);
            service.UpdateDevicePreferences("mouse:a", item => item with { ShowInPalette = true });
            service.UpdateDevicePreferences("mouse:b", item => item with { ShowInPalette = true });

            using var reopened = new WirelessBatteryPluginService(catalog, () => path);
            var both = reopened.CurrentSettings;
            Assert.AreEqual(saved with { ShowInPalette = true }, both.GetDevicePreferences("MOUSE:A"));
            Assert.IsTrue(both.GetDevicePreferences("MOUSE:B").ShowInPalette);
            var mouse = new WirelessDeviceBatteryInfo("mouse:a", "Mouse", "USB", "mouse", 38, null, null,
                false, false, false, true);
            WirelessDeviceBatteryInfo[] live = [mouse, mouse with { Key = "mouse:b" }, mouse with { Key = "mouse:c" }];
            CollectionAssert.AreEqual(live[1..], both.GetCardDevices(live, false, null).ToArray());
            CollectionAssert.AreEqual(live[1..], ComponentLayoutSurface.GetCarouselDevices(both, live).ToArray());
            reopened.UpdateDevicePreferences("mouse:a", item => item with { ShowInPalette = false });
            reopened.UpdateDevicePreferences("mouse:b", item => item with { ShowInPalette = false });
            using var restored = new WirelessBatteryPluginService(catalog, () => path);
            Assert.AreEqual(saved, restored.CurrentSettings.GetDevicePreferences("mouse:a"));
            Assert.IsFalse(restored.CurrentSettings.GetDevicePreferences("mouse:b").ShowInPalette);
            CollectionAssert.AreEqual(live[1..], ComponentLayoutSurface.GetCarouselDevices(restored.CurrentSettings, live).ToArray());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task IgnoringADeviceFiltersSnapshotsAndRestoresLatestReadingWithPreferencesAndHistory()
    {
        var root = Directory.CreateTempSubdirectory("SoundViewIgnored-");
        try
        {
            var catalog = new PluginCatalogService(() => root.FullName, () => Path.Combine(root.FullName, "state.json"));
            var path = Path.Combine(root.FullName, "wireless-battery-settings.json");
            var order = new List<string>();
            using var service = new WirelessBatteryPluginService(catalog, () => path,
                key => { order.Add("history:" + key); return Task.FromResult(true); });
            var first = new WirelessDeviceBatteryInfo("mouse:a", "Mouse", "USB", "mouse", 12,
                null, null, false, false, false, true, History12h: [new(100, 40)]);
            var second = first with { Key = "mouse:b" };
            var prefs = new WirelessDeviceUserPreferences("Desk", 18, HiddenInList: true,
                IconKind: "keyboard", ShowInPalette: true);
            service.UpdateDevicePreferences(first.Key, _ => prefs);
            SetSnapshot(service, first, second);
            var hidden = new TaskCompletionSource<WirelessDeviceBatterySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            var restored = new TaskCompletionSource<WirelessDeviceBatterySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.SnapshotChanged += (_, snapshot) =>
            {
                if (snapshot.Devices.Count == 1) hidden.TrySetResult(snapshot);
                else restored.TrySetResult(snapshot);
            };

            await service.ForgetDeviceAsync("MOUSE:A");
            var filtered = await hidden.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.AreEqual(second, filtered.Devices.Single());
            Assert.AreEqual(second, service.CurrentSnapshot.Devices.Single());
            Assert.AreEqual(second.Key, service.GetKnownDevices().Single().Key);
            Assert.AreEqual(new KnownWirelessDeviceItem(first.Key, first.Name, first.Via, first.Kind, true),
                service.GetIgnoredDevices().Single());
            Assert.IsTrue(service.CurrentSettings.IsIgnored(first.Key));
            Assert.IsFalse(service.CurrentSettings.IsIgnored(second.Key));
            Assert.AreEqual(prefs, service.CurrentSettings.GetDevicePreferences(first.Key));
            var latest = first with { Percent = 7, Connected = false, Asleep = true };
            SetSnapshot(service, latest, second);
            Assert.AreEqual(second, service.CurrentSnapshot.Devices.Single());

            await service.RestoreDeviceAsync("MOUSE:A");
            var shown = await restored.Task.WaitAsync(TimeSpan.FromSeconds(3));
            CollectionAssert.AreEqual(new[] { latest, second }, shown.Devices.ToArray());
            Assert.AreSame(latest, service.CurrentSnapshot.Devices[0]);
            Assert.AreEqual(prefs, service.CurrentSettings.GetDevicePreferences(first.Key));
            Assert.IsEmpty(service.GetIgnoredDevices());
            Assert.HasCount(2, service.GetKnownDevices());
            Assert.AreEqual(second, service.CurrentSettings.GetCardDevices(shown.Devices, false, null).Single());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task IgnoredIdentitySurvivesRestartAndCanBeRestoredOfflineWithoutStartingPlugin()
    {
        var root = Directory.CreateTempSubdirectory("SoundViewIgnoredOffline-");
        try
        {
            var catalog = new PluginCatalogService(() => root.FullName, () => Path.Combine(root.FullName, "state.json"));
            var path = Path.Combine(root.FullName, "wireless-battery-settings.json");
            var mouse = new WirelessDeviceBatteryInfo("mouse:a", "Mouse", "Receiver", "mouse", 12,
                null, null, false, false, false, false);
            using (var service = new WirelessBatteryPluginService(catalog, () => path))
            {
                SetSnapshot(service, mouse);
                service.UpdateDevicePreferences(mouse.Key, pref => pref with { ShowInPalette = true, CustomName = "Desk" });
                await service.ForgetDeviceAsync(mouse.Key);
                service.UpdateDevicePreferences(mouse.Key, pref => pref with { IconKind = "keyboard" });
            }
            using var reopened = new WirelessBatteryPluginService(catalog, () => path);
            var offline = new KnownWirelessDeviceItem(mouse.Key, mouse.Name, mouse.Via, mouse.Kind, false);
            Assert.AreEqual(offline, reopened.GetIgnoredDevices().Single());
            Assert.IsEmpty(reopened.GetKnownDevices());
            Assert.IsTrue(reopened.CurrentSettings.IsIgnored("MOUSE:A"));
            await reopened.RestoreDeviceAsync("MOUSE:A");
            Assert.AreEqual(offline, reopened.GetKnownDevices().Single());
            Assert.AreEqual(WirelessDeviceBatterySnapshot.Empty, reopened.CurrentSnapshot);
            using var restored = new WirelessBatteryPluginService(catalog, () => path);
            Assert.IsEmpty(restored.GetIgnoredDevices());
            SetSnapshot(restored, mouse with { Connected = true });
            Assert.AreEqual("Desk", restored.CurrentSettings.ResolveDisplayName(restored.CurrentSnapshot.Devices.Single()));
            Assert.AreEqual("keyboard", restored.CurrentSettings.ResolveIconKind(mouse.Key, mouse.Kind));
            Assert.IsTrue(restored.CurrentSettings.GetDevicePreferences(mouse.Key).ShowInPalette);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task IgnoringManagedCoolerKeepsTemperatureControlActive()
    {
        var root = Directory.CreateTempSubdirectory("SoundViewIgnoredFan-");
        try
        {
            var catalog = new PluginCatalogService(() => root.FullName, () => Path.Combine(root.FullName, "state.json"));
            using var service = new WirelessBatteryPluginService(catalog, () => Path.Combine(root.FullName, "config.json"));
            var fan = new WirelessDeviceBatteryInfo("fan", "BS2 PRO", "Bluetooth", "cooler", null,
                null, null, false, false, false, true)
            {
                Cooler = new WirelessCoolerInfo(1500, 1600, 0, true, [1600, 2100, 2800, 3600], [true, true, true, true])
                    { SmartManaged = true }
            };
            SetSnapshot(service, fan);
            await service.ForgetDeviceAsync(fan.Key);
            Assert.IsEmpty(service.CurrentSnapshot.Devices);
            Assert.IsTrue(service.HasManagedCoolers);
            await service.RestoreDeviceAsync(fan.Key);
            Assert.AreSame(fan, service.CurrentSnapshot.Devices.Single());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task PermanentRemovalClearsSettingsAfterHistoryAndLayoutCleanupAreConfirmed()
    {
        var root = Directory.CreateTempSubdirectory("SoundViewPermanentlyRemoved-");
        try
        {
            var catalog = new PluginCatalogService(() => root.FullName, () => Path.Combine(root.FullName, "state.json"));
            var path = Path.Combine(root.FullName, "wireless-battery-settings.json");
            var order = new List<string>();
            using var service = new WirelessBatteryPluginService(catalog, () => path,
                key => { order.Add("history:" + key); return Task.FromResult(true); });
            var first = new WirelessDeviceBatteryInfo("mouse:a", "Mouse A", "USB", "mouse", 41, null, null, false, false, false, true);
            var second = first with { Key = "mouse:b", Name = "Mouse B" };
            SetSnapshot(service, first, second);
            var firstPreferences = new WirelessDeviceUserPreferences("Desk A", 18, HiddenInList: true, IconKind: "keyboard", ShowInPalette: true);
            var secondPreferences = new WirelessDeviceUserPreferences("Desk B", 22, IconKind: "mouse");
            service.UpdateDevicePreferences(first.Key, _ => firstPreferences);
            service.UpdateDevicePreferences(second.Key, _ => secondPreferences);
            service.UpdateSettings(service.CurrentSettings with
            {
                CardDeviceOrder = [first.Key, second.Key, "other:device"],
                UnpinnedCardDeviceKeys = [first.Key, second.Key],
                FlydigiCustomCoolingConfigs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                { [first.Key] = "AQID", [second.Key] = "BAUG" }
            });
            await service.ForgetDeviceAsync(first.Key);
            await service.RemoveDevicePermanentlyAsync("MOUSE:A", () => { order.Add("layouts"); return Task.CompletedTask; });

            CollectionAssert.AreEqual(new[] { "history:mouse:a", "layouts" }, order);
            Assert.IsFalse(service.CurrentSettings.IsIgnored(first.Key));
            Assert.AreEqual(new WirelessDeviceUserPreferences(), service.CurrentSettings.GetDevicePreferences(first.Key));
            Assert.AreEqual(secondPreferences, service.CurrentSettings.GetDevicePreferences(second.Key));
            CollectionAssert.AreEqual(new[] { second.Key, "other:device" }, service.CurrentSettings.CardDeviceOrder!);
            CollectionAssert.AreEqual(new[] { second.Key }, service.CurrentSettings.UnpinnedCardDeviceKeys!);
            Assert.IsFalse(service.CurrentSettings.FlydigiCustomCoolingConfigs.ContainsKey(first.Key));
            Assert.AreEqual("BAUG", service.CurrentSettings.FlydigiCustomCoolingConfigs[second.Key]);
            Assert.IsFalse(service.GetKnownDevices().Any(device => device.Key == first.Key));
            Assert.IsFalse(service.CurrentSnapshot.Devices.Any(device => device.Key == first.Key));

            using var reopened = new WirelessBatteryPluginService(catalog, () => path);
            Assert.IsFalse(reopened.CurrentSettings.IsIgnored(first.Key));
            Assert.AreEqual(new WirelessDeviceUserPreferences(), reopened.CurrentSettings.GetDevicePreferences(first.Key));
            SetSnapshot(reopened, first);
            Assert.AreEqual(first.Name, reopened.CurrentSettings.ResolveDisplayName(first));
            Assert.AreEqual(first.Kind, reopened.CurrentSettings.ResolveIconKind(first.Key, first.Kind));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task PermanentRemovalLeavesIgnoredDeviceAndSettingsIntactIfHistoryCannotBeDeleted()
    {
        var root = Directory.CreateTempSubdirectory("SoundViewPermanentRemovalFailure-");
        try
        {
            var catalog = new PluginCatalogService(() => root.FullName, () => Path.Combine(root.FullName, "state.json"));
            var path = Path.Combine(root.FullName, "wireless-battery-settings.json");
            using var service = new WirelessBatteryPluginService(catalog, () => path, _ => Task.FromResult(false));
            var device = new WirelessDeviceBatteryInfo("mouse:a", "Mouse A", "USB", "mouse", 41, null, null, false, false, false, false);
            SetSnapshot(service, device);
            var preferences = new WirelessDeviceUserPreferences("Desk A", 18, IconKind: "keyboard");
            service.UpdateDevicePreferences(device.Key, _ => preferences);
            await service.ForgetDeviceAsync(device.Key);
            var layoutsTouched = false;

            await Assert.ThrowsExactlyAsync<IOException>(async () => await service.RemoveDevicePermanentlyAsync(
                device.Key, () => { layoutsTouched = true; return Task.CompletedTask; }));

            Assert.IsFalse(layoutsTouched);
            Assert.IsTrue(service.CurrentSettings.IsIgnored(device.Key));
            Assert.AreEqual(preferences, service.CurrentSettings.GetDevicePreferences(device.Key));
            Assert.AreEqual(device.Key, service.GetIgnoredDevices().Single().Key);
        }
        finally { root.Delete(recursive: true); }
    }



    [TestMethod]
    public async Task PermanentRemovalKeepsDeviceIgnoredWhenPluginHistoryCleanupFails()
    {
        var root = Directory.CreateTempSubdirectory("SoundViewPermanentRemovalFailure-");
        try
        {
            var catalog = new PluginCatalogService(() => root.FullName, () => Path.Combine(root.FullName, "state.json"));
            var path = Path.Combine(root.FullName, "wireless-battery-settings.json");
            using var service = new WirelessBatteryPluginService(catalog, () => path,
                _ => Task.FromResult(false));
            var device = new WirelessDeviceBatteryInfo("mouse:a", "Mouse A", "USB", "mouse", 41, null, null, false, false, false, false);
            SetSnapshot(service, device);
            var pref = new WirelessDeviceUserPreferences("Desk A", 18, IconKind: "keyboard");
            service.UpdateDevicePreferences(device.Key, _ => pref);
            await service.ForgetDeviceAsync(device.Key);
            var touchedLayouts = false;
            await Assert.ThrowsExactlyAsync<IOException>(async () => await service.RemoveDevicePermanentlyAsync(
                device.Key, () => { touchedLayouts = true; return Task.CompletedTask; }));
            Assert.IsFalse(touchedLayouts);
            Assert.IsTrue(service.CurrentSettings.IsIgnored(device.Key));
            Assert.AreEqual(pref, service.CurrentSettings.GetDevicePreferences(device.Key));
            Assert.AreEqual(device.Key, service.GetIgnoredDevices().Single().Key);
        }
        finally { root.Delete(recursive: true); }
    }

    private static void SetSnapshot(WirelessBatteryPluginService service, params WirelessDeviceBatteryInfo[] devices) =>
        typeof(WirelessBatteryPluginService).GetField("_snapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(service, new WirelessDeviceBatterySnapshot(1, devices, true, true, true));

    [TestMethod]
    public void IconOverrideIsVisualOnlyAndUnknownIconsFallBackToBuiltInChoices()
    {
        var cooler = new WirelessDeviceBatteryInfo("fan", "BS2 PRO", "USB", "cooler", null, null, null,
            false, false, false, true)
        {
            Cooler = new WirelessCoolerInfo(1500, 1600, 1, true, [1600, 2100, 2800, 3600], [true, true, true, true])
        };
        var settings = new WirelessBatteryPluginSettings(DevicePreferences: new()
        {
            [cooler.Key] = new(IconKind: "earbuds"),
            ["other"] = new(IconKind: "custom.png")
        }).Normalize();

        Assert.AreEqual("earbuds", settings.ResolveIconKind(cooler.Key, cooler.Kind));
        Assert.IsTrue(cooler.IsCooler);
        Assert.AreEqual("1500 RPM", cooler.LevelText);
        Assert.IsTrue(cooler.Cooler.CanSelect(2));
        Assert.IsFalse(settings.DevicePreferences!.ContainsKey("other"));
        Assert.AreEqual("headset", settings.ResolveIconKind("other", "Headset"));
        Assert.AreEqual("other", settings.ResolveIconKind("other", "unknown"));
    }

    [TestMethod]
    public void UnknownWirelessBatteryIsShownAsUnavailableInsteadOfZeroPercent()
    {
        var device = new WirelessDeviceBatteryInfo("xiberia:mg10", "XIBERIA MG-10", "2.4 GHz receiver",
            "headset", null, null, null, false, false, false, true);

        Assert.IsTrue(AFMedia.Services.WirelessBatteryLevelText.IsUnreadable(device));
        Assert.AreEqual(AFMedia.Services.Localization.Get("Main.Plugin.WirelessBatteryUnreadable"),
            AFMedia.Services.WirelessBatteryLevelText.Format(device));
        Assert.AreEqual(AFMedia.Services.Localization.Get("Main.Plugin.WirelessBatteryUnknownShort"),
            AFMedia.Services.WirelessBatteryLevelText.Format(device, compact: true));
        Assert.IsFalse(AFMedia.Services.WirelessBatteryLevelText.IsUnreadable(device with { Percent = 48 }));
        Assert.AreEqual("48%", AFMedia.Services.WirelessBatteryLevelText.Format(device with { Percent = 48 }));
        Assert.IsFalse(AFMedia.Services.WirelessBatteryLevelText.IsUnreadable(device with { Percent = 0 }));
        Assert.AreEqual("0%", AFMedia.Services.WirelessBatteryLevelText.Format(device with { Percent = 0 }));
        Assert.IsFalse(AFMedia.Services.WirelessBatteryLevelText.IsUnreadable(device with { Connected = false }));
        Assert.IsFalse(AFMedia.Services.WirelessBatteryLevelText.IsUnreadable(device with { Connected = false, Asleep = true }));
        Assert.IsFalse(AFMedia.Services.WirelessBatteryLevelText.IsUnreadable(device with { Connected = true, Asleep = true }));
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
    public void ChartUsesLocalTimeActualReadingsAndInterpolatedMarker()
    {
        var at = new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 14))).ToUnixTimeSeconds();
        var series = new BatteryChartTimeline([
            new(at - 5400, 34), new(at - 600, 34), new(at + 600, 32)
        ], at + 3600, 30, -2);

        Assert.AreEqual(at, series.TimeAt(11d / 24));
        Assert.AreEqual(series.Now, series.TimeAt(0.5));
        Assert.AreEqual("20:00   34%   ±0% / 1 h", series.Readout(at, "现在", "无读数", "预测"));
        Assert.AreEqual(33d, series.Read(at)?.Marker);
        Assert.AreEqual("现在   30%   −4% / 1 h", series.Readout(series.Now, "现在", "无读数", "预测"));
        Assert.AreEqual("22:00   ≈ 28%   −2% / 1 h   (预测)", series.Readout(at + 7200, "现在", "无读数", "预测"));
    }

    [TestMethod]
    public void ChartNeverInventsReadingsInGapsAfterDisconnectOrBeyondForecast()
    {
        var series = new BatteryChartTimeline([
            new(600, 72), new(5000, 60, IsSegmentStart: true), new(5100, 59)
        ], 6000, null, -5);
        Assert.IsNull(series.Read(599));
        Assert.AreEqual(72d, series.Read(600)?.Level);
        Assert.IsNull(series.Read(601));
        Assert.EndsWith("无读数", series.Readout(4000, "现在", "无读数", "预测"));
        Assert.DoesNotContain("/ 1 h", series.Readout(5100, "现在", "无读数", "预测"));
        Assert.IsNull(series.Read(5101));
        Assert.IsNull(series.Read(6600));
        var charging = series with { LivePercent = 90, RatePerHour = 10 };
        Assert.AreEqual(100d, charging.Read(9600)?.Level);
        Assert.IsNull(charging.Read(9601));
        var low = series with { LivePercent = 5 };
        Assert.AreEqual(0d, low.Read(9600)?.Level);
        Assert.IsNull(low.Read(9601));
    }

    [TestMethod]
    public void BatteryPaletteStyleSourceDoesNotLeakAcrossSameNameDevicesOrLegacyCategoryWidgets()
    {
        var category = new WirelessBatteryWidgetSettings(DeviceCategory: WirelessDeviceCategory.Mouse,
            IconStyle: WirelessBatteryIconStyle.Bar);
        var first = new WirelessBatteryWidgetSettings(WirelessBatteryMatchMode.SpecificDevice,
            WirelessDeviceCategory.Mouse, "mouse-1", "G903", IconStyle: WirelessBatteryIconStyle.Ring);
        var second = first with { TargetDeviceKey = "mouse-2", IconStyle = WirelessBatteryIconStyle.Bar };
        var carousel = new WirelessBatteryWidgetSettings(AutoRotate: true, RotationSeconds: 22,
            ExcludedDeviceKeys: ["mouse-1"]);
        WirelessBatteryWidgetSettings[] widgets = [category, first, second, carousel];
        Assert.AreSame(first, SettingsWindow.ResolveBatterySource("MOUSE-1", second, widgets));
        Assert.AreSame(second, SettingsWindow.ResolveBatterySource("mouse-2", category, widgets));
        Assert.IsNull(SettingsWindow.ResolveBatterySource("mouse-3", second, widgets));
        Assert.AreSame(carousel, SettingsWindow.ResolveBatterySource(null, first, widgets));
        var selected = first with { IconStyle = WirelessBatteryIconStyle.Plain };
        Assert.AreSame(selected, SettingsWindow.ResolveBatterySource("mouse-1", selected, widgets));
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

        vm.BatteryPercent = null;
        Assert.AreEqual(0, vm.BatteryTone, "A charging symbol or missing percentage must not acquire a battery color.");
        vm.BatteryPercent = 10;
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
