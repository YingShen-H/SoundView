using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AFMedia.Components.Abstractions;
using AFMedia.Components.Plugins;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Editing;
using AFMedia.Layout.Models;
using AFMedia.Layout.Runtime;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class WirelessBatteryDeviceLayoutRemovalTests
{
    [TestMethod]
    public void RemovesOnlyTheSelectedDeviceFromNestedAndNamedLayouts()
    {
        const string targetKey = "bt:{mouse-a}";
        const string otherKey = "bt:{mouse-b}";
        var target = Specific("target", targetKey);
        var other = Specific("other", otherKey);
        var generic = new LayoutWidgetElement("generic", true, LayoutGeometry.Auto,
            ComponentTypeIds.WirelessBattery, new WirelessBatteryWidgetSettings(DeviceCategory: WirelessDeviceCategory.Mouse));
        var carousel = generic with { InstanceId = "carousel", Settings = new WirelessBatteryWidgetSettings(
            AutoRotate: true, ExcludedDeviceKeys: [targetKey, otherKey]) };
        var nested = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        { InstanceId = "nested", PrimarySlot = new LayoutSlot("content", [target, other]) };
        var top = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        { InstanceId = "top", PrimarySlot = new LayoutSlot("content", [nested, generic, carousel]) };
        var hover = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.HoverSwitch) with
        { InstanceId = "hover", TriggeredSlot = new LayoutSlot("triggered", [Specific("triggered", targetKey)]) };
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal with
        {
            Containers = [top, hover],
            CollapseContainers = [LayoutGridConstraintService.CreateCollapseContainer(
                top, LayoutEdge.Right, new LayoutGridRect(0, 0, 2, 1)) with
            { ExpandedSlot = new LayoutSlot("expanded", [Specific("expanded", targetKey)]) }]
        };
        var document = LayoutDefaultTemplates.LoadDocument() with
        {
            Horizontal = profile,
            Vertical = profile with { Key = LayoutProfileKey.Vertical, LayoutMode = PlayerLayoutMode.Vertical }
        };

        var result = WirelessBatteryDeviceLayoutRemoval.Remove(document, targetKey);

        Assert.AreEqual(6, result.RemovedWidgetCount);
        Assert.AreEqual(2, result.ClearedCarouselExclusionCount);
        foreach (var cleanedProfile in new[] { result.Document.Horizontal, result.Document.Vertical })
        {
            var nestedAfter = (LayoutContainerElement)cleanedProfile.Containers[0].PrimarySlot.Children[0];
            CollectionAssert.AreEqual(new[] { "other" }, nestedAfter.PrimarySlot.Children.Select(item => item.InstanceId).ToArray());
            CollectionAssert.AreEqual(new[] { "generic", "carousel" },
                cleanedProfile.Containers[0].PrimarySlot.Children.Skip(1).Select(item => item.InstanceId).ToArray());
            Assert.IsEmpty(cleanedProfile.Containers[1].TriggeredSlot!.Children);
            Assert.IsEmpty(cleanedProfile.CollapseContainers.Single().ExpandedSlot.Children);
            var carouselAfter = (WirelessBatteryWidgetSettings)((LayoutWidgetElement)
                cleanedProfile.Containers[0].PrimarySlot.Children[2]).Settings;
            CollectionAssert.AreEqual(new[] { otherKey }, carouselAfter.ExcludedDeviceKeys!);
        }
    }

    [TestMethod]
    public void LeavesTheDocumentAloneWhenNoDeviceWidgetMatches()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        var result = WirelessBatteryDeviceLayoutRemoval.Remove(document, "missing-device");
        Assert.AreSame(document, result.Document);
        Assert.AreEqual(0, result.RemovedWidgetCount);
        Assert.AreEqual(0, result.ClearedCarouselExclusionCount);
    }

    [TestMethod]
    public void MatchesDeviceKeysWithoutCaseSensitivity()
    {
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        { PrimarySlot = new LayoutSlot("content", [Specific("target", "BT:{MOUSE-A}")]) };
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal with { Containers = [container] };
        var document = LayoutDefaultTemplates.LoadDocument() with { Horizontal = profile };
        var result = WirelessBatteryDeviceLayoutRemoval.Remove(document, "bt:{mouse-a}");
        Assert.AreEqual(1, result.RemovedWidgetCount);
        Assert.IsEmpty(result.Document.Horizontal.Containers[0].PrimarySlot.Children);
        Assert.AreSame(document.Vertical, result.Document.Vertical);
    }

    [TestMethod]
    public void KeepsNeighboringDeviceWithSharedPrefixAndOnlyClearsExplicitIdentityParts()
    {
        const string targetKey = "bt:{mouse-a}";
        var target = Specific("target", targetKey);
        var targetLeft = Specific("target-left", targetKey + "#L");
        var neighbor = Specific("neighbor", targetKey + "-old");
        var carousel = new LayoutWidgetElement("carousel", true, LayoutGeometry.Auto,
            ComponentTypeIds.WirelessBattery, new WirelessBatteryWidgetSettings(AutoRotate: true,
                ExcludedDeviceKeys: [targetKey + "#L", targetKey + "-old"]));
        var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
        { PrimarySlot = new LayoutSlot("content", [target, targetLeft, neighbor, carousel]) };
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal with { Containers = [container] };
        var document = LayoutDefaultTemplates.LoadDocument() with { Horizontal = profile };

        var result = WirelessBatteryDeviceLayoutRemoval.Remove(document, targetKey);

        var children = result.Document.Horizontal.Containers[0].PrimarySlot.Children;
        CollectionAssert.AreEqual(new[] { "neighbor", "carousel" }, children.Select(child => child.InstanceId).ToArray());
        var settings = (WirelessBatteryWidgetSettings)((LayoutWidgetElement)children[1]).Settings;
        CollectionAssert.AreEqual(new[] { targetKey + "-old" }, settings.ExcludedDeviceKeys!);
        Assert.AreEqual(2, result.RemovedWidgetCount);
        Assert.AreEqual(1, result.ClearedCarouselExclusionCount);
    }

    [TestMethod]
    public void ActiveAndBackupLayoutRemovalDoesNotRotateOrModifyUnrelatedBackupContents()
    {
        var directory = Path.Combine(Path.GetTempPath(), "WirelessBatteryActiveBackupRemoval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        try
        {
            ConfigurationDataPathService.Configure(directory);
            var target = Specific("target", "mouse:a");
            var other = Specific("neighbor", "mouse:ab");
            var activeContainer = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
            { PrimarySlot = new LayoutSlot("active", [target, other]) };
            var backupContainer = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
            { PrimarySlot = new LayoutSlot("backup", [target]) };
            var defaults = LayoutDefaultTemplates.LoadDocument();
            var active = defaults with { Horizontal = defaults.Horizontal with { Containers = [activeContainer] } };
            var backup = defaults with { Horizontal = defaults.Horizontal with { Containers = [backupContainer] } };
            var activePath = ConfigurationDataPathService.LayoutFilePath;
            var backupPath = activePath + ".bak";
            Directory.CreateDirectory(Path.GetDirectoryName(activePath)!);
            File.WriteAllText(activePath, JsonSerializer.Serialize(active));
            var unrelatedBackup = defaults with { Horizontal = defaults.Horizontal with { Containers = [
                LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
                { PrimarySlot = new LayoutSlot("backup-unrelated", [other]) }] } };
            var sentinel = JsonSerializer.Serialize(unrelatedBackup);
            File.WriteAllText(backupPath, sentinel);

            var removed = LayoutSettingsService.RemoveDeviceBindingsFromActiveAndBackup("mouse:a", active);

            Assert.AreEqual(1, removed.RemovedWidgetCount);
            Assert.AreEqual(sentinel, File.ReadAllText(backupPath), "An unrelated backup should not be changed.");
            var activeSaved = JsonSerializer.Deserialize<LayoutDocument>(File.ReadAllText(activePath), LayoutJsonOptions())!;
            CollectionAssert.AreEqual(new[] { "neighbor" }, activeSaved.Horizontal.Containers[0].PrimarySlot.Children.Select(child => child.InstanceId).ToArray());

            File.WriteAllText(activePath, JsonSerializer.Serialize(active));
            File.WriteAllText(backupPath, JsonSerializer.Serialize(backup));
            File.WriteAllText(activePath, JsonSerializer.Serialize(active));
            File.WriteAllText(backupPath, JsonSerializer.Serialize(backup));
            removed = LayoutSettingsService.RemoveDeviceBindingsFromActiveAndBackup("mouse:a", active);
            Assert.AreEqual(2, removed.RemovedWidgetCount);
            var backupSaved = JsonSerializer.Deserialize<LayoutDocument>(File.ReadAllText(backupPath), LayoutJsonOptions())!;
            Assert.IsEmpty(backupSaved.Horizontal.Containers[0].PrimarySlot.Children);
        }
        finally
        {
            ConfigurationDataPathService.Configure(originalRoot);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void RemovesDeviceBindingsFromSavedNamedLayoutsAndPreservesOtherProfilesAndActiveName()
    {
        var directory = Path.Combine(Path.GetTempPath(), "WirelessBatteryNamedLayoutRemoval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        try
        {
            ConfigurationDataPathService.Configure(directory);
            var target = Specific("target", "mouse:a");
            var generic = new LayoutWidgetElement("generic", true, LayoutGeometry.Auto,
                ComponentTypeIds.WirelessBattery, new WirelessBatteryWidgetSettings(DeviceCategory: WirelessDeviceCategory.Mouse));
            var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
            { PrimarySlot = new LayoutSlot("content", [target, generic]) };
            var defaults = LayoutDefaultTemplates.LoadDocument();
            var active = defaults with
            { Horizontal = defaults.Horizontal with { Containers = [container] } };
            var configurationPath = Path.Combine(directory, "AF Media", "profiles", "preview-configurations.json");
            Directory.CreateDirectory(Path.GetDirectoryName(configurationPath)!);
            LayoutPreviewConfigurationService.SaveFile(configurationPath,
                [new LayoutPreviewConfiguration("日常", DateTimeOffset.UnixEpoch, active),
                 new LayoutPreviewConfiguration("游戏", DateTimeOffset.UnixEpoch, defaults)], "游戏");
            Assert.AreEqual("mouse:a", ((WirelessBatteryWidgetSettings)((LayoutWidgetElement)
                LayoutPreviewConfigurationService.LoadStateFile(configurationPath)
                    .Configurations.Single(item => item.Name == "日常").Layout.Horizontal.Containers[0]
                    .PrimarySlot.Children[0]).Settings).TargetDeviceKey);

            var removed = LayoutPreviewConfigurationService.RemoveDeviceBindingsFromFile(configurationPath, "mouse:a");

            Assert.AreEqual(1, removed);
            var loaded = LayoutPreviewConfigurationService.LoadStateFile(configurationPath);
            Assert.AreEqual("游戏", loaded.ActiveConfigurationName);
            var dailyWidgets = loaded.Configurations.Single(item => item.Name == "日常").Layout.Horizontal.Containers[0].PrimarySlot.Children;
            Assert.AreEqual("generic", dailyWidgets.Single().InstanceId);
            Assert.IsNotEmpty(loaded.Configurations.Single(item => item.Name == "游戏").Layout.Horizontal.Containers);
        }
        finally
        {
            ConfigurationDataPathService.Configure(originalRoot);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void RemovesDeviceBindingsFromSavedLayoutBackupsToo()
    {
        var directory = Path.Combine(Path.GetTempPath(), "WirelessBatteryLayoutBackupRemoval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        try
        {
            ConfigurationDataPathService.Configure(directory);
            var widget = Specific("backup-device", "mouse:a");
            var container = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
            { PrimarySlot = new LayoutSlot("content", [widget]) };
            var defaults = LayoutDefaultTemplates.LoadDocument();
            var layout = defaults with { Horizontal = defaults.Horizontal with { Containers = [container] } };
            var backupPath = ConfigurationDataPathService.LayoutFilePath + ".bak";
            Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
            File.WriteAllText(ConfigurationDataPathService.LayoutFilePath, JsonSerializer.Serialize(layout));
            var backup = JsonSerializer.Serialize(layout);
            File.WriteAllText(backupPath, backup);

            var removed = LayoutSettingsService.RemoveDeviceBindingsFromBackup("mouse:a");

            Assert.AreEqual(1, removed);
            var saved = File.ReadAllText(backupPath);
            using var parsed = JsonDocument.Parse(saved);
            Assert.IsFalse(parsed.RootElement.GetRawText().Contains("mouse:a", StringComparison.Ordinal));
            StringAssert.Contains(File.ReadAllText(ConfigurationDataPathService.LayoutFilePath), "mouse:a");
        }
        finally
        {
            ConfigurationDataPathService.Configure(originalRoot);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static LayoutWidgetElement Specific(string id, string key) => new(
        id, true, LayoutGeometry.Auto, ComponentTypeIds.WirelessBattery,
        new WirelessBatteryWidgetSettings(WirelessBatteryMatchMode.SpecificDevice, WirelessDeviceCategory.Mouse, key, "Mouse"));

    private static JsonSerializerOptions LayoutJsonOptions()
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
