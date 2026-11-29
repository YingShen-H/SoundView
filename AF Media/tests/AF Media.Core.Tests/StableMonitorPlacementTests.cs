using AFMedia.Models;
using AFMedia.Services;
using SoundView.Core.Models;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class StableMonitorPlacementTests
{
    [TestMethod]
    public void StableMonitorPlacementsStayIndependentAndIncludeFloatingOffsets()
    {
        var first = new ScreenPlacementState(30, 40, 3) { FloatingOffsetXDip = 70, FloatingOffsetYDip = 80 };
        var second = new ScreenPlacementState(90, 100, 4) { FloatingOffsetXDip = 140, FloatingOffsetYDip = 180 };
        var settings = PlacementSettings.Default.WithMonitorPlacement("hardware:a", first)
            .WithMonitorPlacement("hardware:b", second);

        Assert.AreEqual(first, settings.GetMonitorPlacement("hardware:a"));
        Assert.AreEqual(second, settings.GetMonitorPlacement("hardware:b"));
        Assert.AreEqual(ScreenPlacementState.FromSettings(PlacementSettings.Default), settings.GetMonitorPlacement("hardware:new"));
    }

    [TestMethod]
    public void MissingStablePlacementUsesGlobalsEvenWhenAnOldNumberHasARecord()
    {
        var settings = PlacementSettings.Default.WithScreenPlacement(2, new(230, 40, 2));

        Assert.AreEqual(ScreenPlacementState.FromSettings(settings), settings.GetMonitorPlacement("hardware:a"));
        Assert.AreEqual(ScreenPlacementState.FromSettings(settings), settings.GetMonitorPlacement(null));
    }

    [TestMethod]
    public void ExplicitReselectionMigratesOnlyTheRequestedLegacyNumber()
    {
        var legacy = new ScreenPlacementState(250, 30, 5);
        var settings = PlacementSettings.Default.WithScreenPlacement(2, legacy)
            .WithScreenPlacement(7, new(700, 10, 4));

        var migrated = settings.MigrateScreenPlacement(2, "hardware:a");

        Assert.AreEqual(legacy, migrated.GetMonitorPlacement("hardware:a"));
        Assert.AreEqual(settings.ScreenPlacements, migrated.ScreenPlacements);
        Assert.AreEqual(ScreenPlacementState.FromSettings(settings), migrated.GetMonitorPlacement("hardware:b"));
    }

    [TestMethod]
    public void MigrationDoesNotOverwriteAnExistingDevicePlacement()
    {
        var current = new ScreenPlacementState(90, 30, 2) { FloatingOffsetXDip = 120, FloatingOffsetYDip = 200 };
        var settings = PlacementSettings.Default.WithScreenPlacement(2, new(250, 10, 4))
            .WithMonitorPlacement("hardware:a", current);

        Assert.AreEqual(settings, settings.MigrateScreenPlacement(2, "hardware:a"));
        Assert.AreEqual(settings, settings.MigrateScreenPlacement(0, "hardware:other"));
        Assert.AreEqual(settings, settings.MigrateScreenPlacement(99, "hardware:other"));
    }

    [TestMethod]
    public void DuplicateSerialDiscoveryWhileOfflineKeepsTheSelectedMonitorsPosition()
    {
        var selected = new MonitorSelection("Desk monitor", new("serial:shared", "path:desk"));
        var other = new MonitorInfo(@"\\.\DISPLAY1", "Other monitor", 0, 0, 1920, 1080, true,
            new("serial:shared", "path:other", IsAmbiguous: true));
        var window = WindowSettings.Default with { PreferredMonitor = selected };
        var current = MonitorSelectionService.NormalizeSelection(selected, [other]);
        var oldKey = MonitorSelectionService.GetPlacementKey(selected.Identity);
        var newKey = MonitorSelectionService.GetPlacementKey(current?.Identity);
        var state = new ScreenPlacementState(140, 36, 5) { FloatingOffsetXDip = 120, FloatingOffsetYDip = 200 };
        var settings = PlacementSettings.Default.WithMonitorPlacement(oldKey, state);

        Assert.IsNull(MonitorSelectionService.Resolve(window, [other]));
        Assert.AreEqual("connection:PATH:DESK", newKey);
        var migrated = settings.MigrateMonitorPlacement(oldKey, newKey);
        Assert.AreEqual(state, migrated.GetMonitorPlacement(newKey));
        Assert.AreEqual(state, migrated.GetMonitorPlacement(oldKey));

        var saved = state with { ManualOffsetDip = 150 };
        Assert.AreEqual(saved, settings.WithMonitorPlacement(newKey, saved)
            .MigrateMonitorPlacement(oldKey, newKey).GetMonitorPlacement(newKey));
    }

    [TestMethod]
    public void GlobalPlacementUpdatesDoNotCreateAnIdentityRecord()
    {
        var state = new ScreenPlacementState(123, 45, 3) { FloatingOffsetXDip = 90, FloatingOffsetYDip = 100 };

        var settings = PlacementSettings.Default.WithMonitorPlacement(null, state);

        Assert.AreEqual(123, settings.ManualOffsetDip);
        Assert.AreEqual(45, settings.ManualVerticalOffsetDip);
        Assert.AreEqual(3, settings.TaskbarTopOffsetDip);
        Assert.IsNull(settings.MonitorPlacements);
        Assert.IsNull(settings.GetMonitorPlacement(null).FloatingOffsetXDip);
    }
}
