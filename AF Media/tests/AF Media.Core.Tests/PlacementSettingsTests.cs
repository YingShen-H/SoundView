using AFMedia.Models;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class PlacementSettingsTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void ManualDragExitsAutomaticPlacementWithoutChangingExplicitLocks(bool horizontalLocked, bool verticalLocked)
    {
        var settings = PlacementSettings.Default with
        {
            AutomaticPlacement = true,
            PositionLocked = horizontalLocked,
            VerticalPositionLocked = verticalLocked
        };

        var dragging = settings.BeginManualDrag();

        Assert.IsFalse(dragging.AutomaticPlacement);
        Assert.AreEqual(horizontalLocked, dragging.PositionLocked,
            "Leaving automatic placement must not change the independent horizontal lock.");
        Assert.AreEqual(verticalLocked, dragging.VerticalPositionLocked,
            "Leaving automatic placement must not change the independent vertical lock.");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void ManualModeDoesNotClearExplicitPositionLocks(bool horizontalLocked, bool verticalLocked)
    {
        var settings = PlacementSettings.Default with
        {
            PositionLocked = horizontalLocked,
            VerticalPositionLocked = verticalLocked
        };

        Assert.AreEqual(settings, settings.BeginManualDrag());
    }

    [TestMethod]
    public void LeavingAutomaticPlacementKeepsPerScreenPositionsAndPlacementCache()
    {
        var settings = (PlacementSettings.Default with
        {
            AutomaticPlacement = true,
            PositionLocked = true,
            VerticalPositionLocked = true,
            CachedAutomaticOffsetDip = 80,
            CachedTaskbarWidthDip = 2560,
            CachedPlayerWidthDip = 384,
            CachedTaskbarAlignment = TaskbarAlignment.Center
        }).WithScreenPlacement(2, new ScreenPlacementState(2168, 24, 3));

        var dragging = settings.BeginManualDrag();

        Assert.AreEqual(new ScreenPlacementState(2168, 24, 3), dragging.GetScreenPlacement(2));
        Assert.AreEqual(settings.ScreenPlacements, dragging.ScreenPlacements);
        Assert.AreEqual(80, dragging.CachedAutomaticOffsetDip);
        Assert.AreEqual(2560, dragging.CachedTaskbarWidthDip);
        Assert.AreEqual(384, dragging.CachedPlayerWidthDip);
        Assert.AreEqual(TaskbarAlignment.Center, dragging.CachedTaskbarAlignment);
    }
}
