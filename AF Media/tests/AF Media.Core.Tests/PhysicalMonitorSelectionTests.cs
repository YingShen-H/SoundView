using AFMedia.Models;
using AFMedia.Services;
using SoundView.Core.Models;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class PhysicalMonitorSelectionTests
{
    [TestMethod]
    public void FixedSelectionFollowsHardwareWhenDisplayNumbersSwap()
    {
        var selected = Monitor(1, "serial:a", "path:a");
        var settings = Fixed(selected);
        var moved = Monitor(4, "serial:a", "path:new");

        var resolved = MonitorSelectionService.Resolve(settings,
            [Monitor(1, "serial:b", "path:b", primary: true), moved]);

        Assert.AreEqual(moved, resolved);
    }

    [TestMethod]
    public void NonConsecutiveDisplayNumbersDoNotBecomeListIndices()
    {
        var selected = Monitor(12, "serial:a", "path:a");

        var resolved = MonitorSelectionService.Resolve(Fixed(selected),
            [Monitor(3, "serial:b", "path:b", primary: true), selected]);

        Assert.AreEqual(selected, resolved);
    }

    [TestMethod]
    public void OfflineSelectionDoesNotAdoptNewHardwareUsingItsOldNumberOrPath()
    {
        var selected = Monitor(2, "serial:a", "path:a");
        var replacement = Monitor(2, "serial:b", "path:a", primary: true);
        var settings = Fixed(selected);

        Assert.IsNull(MonitorSelectionService.Resolve(settings, [replacement]));
        Assert.AreEqual("serial:a",
            MonitorSelectionService.NormalizeSelection(settings.PreferredMonitor, [replacement])?.Identity.HardwareId);
        Assert.IsNull(MonitorSelectionService.Resolve(settings, []));
        var reconnected = selected with { Id = DisplayId(9), HardwareIdentity = new("serial:a", "path:new") };
        Assert.AreEqual(reconnected, MonitorSelectionService.Resolve(settings, [replacement, reconnected]));
    }

    [TestMethod]
    public void AutomaticSelectionFollowsTheCurrentPrimaryMonitor()
    {
        var first = Monitor(2, "serial:a", "path:a", primary: true);
        var second = Monitor(8, "serial:b", "path:b");

        Assert.AreEqual(first, MonitorSelectionService.Resolve(WindowSettings.Default, [first, second]));
        Assert.AreEqual(second with { IsPrimary = true }, MonitorSelectionService.Resolve(WindowSettings.Default,
            [first with { IsPrimary = false }, second with { IsPrimary = true }]));
        Assert.IsNull(MonitorSelectionService.Resolve(WindowSettings.Default, []));
    }

    [TestMethod]
    public void LegacyNumberOnlySelectionRequiresConfirmation()
    {
        var settings = WindowSettings.Default with { PreferredScreenIndex = 2 };

        Assert.IsTrue(MonitorSelectionService.RequiresMonitorConfirmation(settings));
        Assert.IsNull(MonitorSelectionService.Resolve(settings, [Monitor(2, "serial:new", "path:new", primary: true)]));
        Assert.IsFalse(MonitorSelectionService.RequiresMonitorConfirmation(WindowSettings.Default));
    }

    [TestMethod]
    public void IdentityQueryFailureKeepsFixedSelectionOffline()
    {
        var settings = Fixed(Monitor(2, "serial:a", "path:a"));
        var unknown = Monitor(2, null, null, primary: true) with { HardwareIdentity = null };

        Assert.IsNull(MonitorSelectionService.Resolve(settings, [unknown]));
        Assert.IsNull(MonitorSelectionService.CreateSelection(unknown));
        Assert.IsNull(MonitorSelectionService.CreateSelection(unknown with { HardwareIdentity = new(null, null, true) }));
    }

    [TestMethod]
    public void MissingSerialRestoresOnlyThroughTheSameConnectionIgnoringPathCase()
    {
        var settings = Fixed(Monitor(2, null, "PATH:A"));
        var sameConnection = Monitor(9, null, "path:a");

        Assert.AreEqual(sameConnection.Id, MonitorSelectionService.Resolve(settings, [sameConnection])?.Id);
        Assert.IsNull(MonitorSelectionService.Resolve(settings, [Monitor(2, null, "path:b", primary: true)]));
    }

    [TestMethod]
    public void ConnectionOnlySelectionLearnsSerialOnTheSameConnection()
    {
        var settings = Fixed(Monitor(2, null, "PATH:A"));
        var identified = Monitor(9, "serial:a", "path:a");

        Assert.AreEqual("connection:PATH:A", MonitorSelectionService.GetPlacementKey(settings.PreferredMonitor!.Identity));
        Assert.AreEqual(identified, MonitorSelectionService.Resolve(settings, [identified]));

        var normalized = MonitorSelectionService.NormalizeSelection(settings.PreferredMonitor, [identified]);
        Assert.IsNotNull(normalized);
        Assert.AreEqual("hardware:serial:a", MonitorSelectionService.GetPlacementKey(normalized.Identity));

        var reconnected = Monitor(4, "serial:a", "path:new");
        var replacement = Monitor(9, "serial:b", "path:a", primary: true);
        Assert.AreEqual(reconnected,
            MonitorSelectionService.Resolve(settings with { PreferredMonitor = normalized }, [replacement, reconnected]));
    }

    [TestMethod]
    [DataRow(2, "path:b")]
    [DataRow(3, "PATH:A")]
    public void ConnectionOnlySelectionKeepsItsIdentityWhenTheConnectionIsUnusable(int otherDisplay, string otherConnection)
    {
        var settings = Fixed(Monitor(2, null, "path:a"));
        var identified = Monitor(2, "serial:a", "path:a");
        var other = Monitor(otherDisplay, null, otherConnection);

        Assert.IsNull(MonitorSelectionService.Resolve(settings, [identified, other]));
        Assert.IsNull(MonitorSelectionService.Resolve(settings, [other, identified]));
        Assert.AreEqual(settings.PreferredMonitor,
            MonitorSelectionService.NormalizeSelection(settings.PreferredMonitor, [identified, other]));
    }

    [TestMethod]
    [DataRow("serial:duplicate")]
    [DataRow(null)]
    public void DuplicateSerialUsesConnectionAndRemembersAmbiguityAcrossReconnects(string? savedHardware)
    {
        var settings = Fixed(Monitor(2, savedHardware, "path:a"));
        var first = Monitor(5, "serial:duplicate", "path:a");
        var second = Monitor(9, "serial:duplicate", "path:b");

        var resolved = MonitorSelectionService.Resolve(settings, [first, second]);
        Assert.IsNotNull(resolved);
        Assert.AreEqual(first.Id, resolved.Id);
        Assert.IsTrue(resolved.HardwareIdentity!.IsAmbiguous);
        settings = settings with { PreferredMonitor = MonitorSelectionService.NormalizeSelection(settings.PreferredMonitor, [first, second]) };
        Assert.IsTrue(settings.PreferredMonitor!.Identity.IsAmbiguous);
        Assert.AreEqual("connection:PATH:A", MonitorSelectionService.GetPlacementKey(settings.PreferredMonitor.Identity));
        Assert.IsNull(MonitorSelectionService.Resolve(settings, [second]));
        Assert.IsNotNull(MonitorSelectionService.Resolve(settings, [first]));
    }

    [TestMethod]
    public void CloneTargetsOnOneLogicalSourceNeverChooseTheFirstTarget()
    {
        var settings = Fixed(Monitor(2, "serial:a", "path:a"));
        var first = Monitor(2, "serial:a", "path:a");
        var second = Monitor(2, "serial:b", "path:b");

        Assert.IsNull(MonitorSelectionService.Resolve(settings, [first, second]));
        Assert.IsNull(MonitorSelectionService.Resolve(settings, [second, first]));
        var normalized = MonitorSelectionService.NormalizeSelection(settings.PreferredMonitor, [first, second]);
        Assert.IsFalse(normalized!.Identity.IsAmbiguous);
        var extended = Monitor(4, "serial:a", "path:changed", primary: true);
        Assert.AreEqual(extended, MonitorSelectionService.Resolve(settings with { PreferredMonitor = normalized }, [extended]));
    }

    [TestMethod]
    public void CloneDoesNotHideDuplicateSerialFromAnUnclonedTarget()
    {
        var first = Monitor(2, "serial:a", "path:a");
        var second = Monitor(2, "serial:b", "path:b");
        var duplicate = Monitor(3, "serial:a", "path:c", primary: true);
        var settings = Fixed(first);

        Assert.IsNull(MonitorSelectionService.Resolve(settings, [first, second, duplicate]));
        var normalized = MonitorSelectionService.NormalizeSelection(settings.PreferredMonitor, [first, second, duplicate]);
        Assert.IsTrue(normalized!.Identity.IsAmbiguous);
    }

    [TestMethod]
    public void DuplicateConnectionTargetsNeverChooseTheFirstTarget()
    {
        var settings = Fixed(Monitor(2, null, "path:a"));
        var first = Monitor(2, null, "path:a");
        var second = Monitor(3, null, "PATH:A");

        Assert.IsNull(MonitorSelectionService.Resolve(settings, [first, second]));
        Assert.IsNull(MonitorSelectionService.Resolve(settings, [second, first]));
    }

    [TestMethod]
    public void CollisionEvidenceRemainsOnTheSavedSelectionEvenWhenItsHardwareIsOffline()
    {
        var settings = Fixed(Monitor(2, "serial:a", "path:a"));
        var clone = Monitor(3, null, null, primary: true) with
        {
            HardwareIdentity = new(null, null, true, ["serial:a"])
        };

        var normalized = MonitorSelectionService.NormalizeSelection(settings.PreferredMonitor, [clone]);

        Assert.IsTrue(normalized!.Identity.IsAmbiguous);
        Assert.IsNull(MonitorSelectionService.Resolve(settings with { PreferredMonitor = normalized },
            [Monitor(8, "serial:a", "path:b", primary: true)]));
    }

    [TestMethod]
    public void PlacementKeysPreferUniqueHardwareAndNormalizeConnectionCase()
    {
        Assert.AreEqual("hardware:serial:a", MonitorSelectionService.GetPlacementKey(new("serial:a", "path:a")));
        Assert.AreEqual("hardware:serial:a", MonitorSelectionService.GetPlacementKey(new("serial:a", "path:b")));
        Assert.AreEqual("connection:PATH:A", MonitorSelectionService.GetPlacementKey(new(null, "path:a")));
        Assert.AreEqual("connection:PATH:A", MonitorSelectionService.GetPlacementKey(new("serial:a", "PATH:A", true)));
        Assert.AreEqual("connection:PATH:A", MonitorSelectionService.GetPlacementKey(new("serial:a", "PATH:A", false, ["serial:a"])));
        Assert.IsNull(MonitorSelectionService.GetPlacementKey(new(null, null, true)));
        Assert.IsNull(MonitorSelectionService.GetPlacementKey(null));
        Assert.AreNotEqual(MonitorSelectionService.GetPlacementKey(new("EDID:QUJD:QQ==", null)),
            MonitorSelectionService.GetPlacementKey(new("EDID:qujd:QQ==", null)));
    }

    private static WindowSettings Fixed(MonitorInfo monitor) => WindowSettings.Default with
    {
        PreferredScreenIndex = 2,
        PreferredMonitor = MonitorSelectionService.CreateSelection(monitor)
    };

    private static MonitorInfo Monitor(int number, string? hardware, string? connection, bool primary = false) =>
        new(DisplayId(number), $"Monitor {hardware ?? connection}", 0, 0, 1920, 1080, primary,
            new(hardware, connection));

    private static string DisplayId(int number) => $@"\\.\DISPLAY{number}";
}
