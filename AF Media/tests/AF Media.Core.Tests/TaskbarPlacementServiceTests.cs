using AFMedia.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class TaskbarPlacementServiceTests
{
    [TestMethod]
    [DataRow(96u)]
    [DataRow(120u)]
    [DataRow(144u)]
    [DataRow(168u)]
    [DataRow(192u)]
    public void ScanningAcceptsTheSameLogicalButtonWidthAtEveryMonitorDpi(uint dpi)
    {
        var scale = dpi / 96d;

        Assert.IsTrue(TaskbarPlacementService.IsScannableButtonSize(220 * scale, 48 * scale, dpi));
        Assert.IsTrue(TaskbarPlacementService.IsScannableButtonSize(260 * scale, 48 * scale, dpi));
        Assert.IsFalse(TaskbarPlacementService.IsScannableButtonSize(300 * scale, 48 * scale, dpi));
        Assert.IsFalse(TaskbarPlacementService.IsScannableButtonSize(0, 48 * scale, dpi));
        Assert.IsFalse(TaskbarPlacementService.IsScannableButtonSize(48 * scale, 0, dpi));
    }

    [TestMethod]
    public void AdditionalIconsMovePlayerLeftOnlyByTheRequiredDistance()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            0, 2560, 432, 8,
            [new OccupiedRange(1008, 1800), new OccupiedRange(2000, 2552)],
            preferredLeft: 616);

        Assert.AreEqual(576, left);
        Assert.AreEqual(40, 616 - left);
    }

    [TestMethod]
    public void ObstacleOnTheLeftMovesPlayerRightOnlyByTheRequiredDistance()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            0, 1920, 100, 8,
            [new OccupiedRange(8, 300), new OccupiedRange(1500, 1912)],
            preferredLeft: 280);

        Assert.AreEqual(300, left);
    }

    [TestMethod]
    public void UsesTheNearestGapInsteadOfTheLeftmostOrLargestGap()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            0, 1920, 100, 8,
            [new OccupiedRange(200, 400), new OccupiedRange(700, 900)],
            preferredLeft: 650);

        Assert.AreEqual(600, left);
    }

    [TestMethod]
    public void NearestGapCanBeOnTheRight()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            0, 1920, 100, 8,
            [new OccupiedRange(400, 800)],
            preferredLeft: 770);

        Assert.AreEqual(800, left);
    }

    [TestMethod]
    public void EquallyCloseGapsChooseTheLeftPositionConsistently()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            0, 1920, 100, 8,
            [new OccupiedRange(450, 550)],
            preferredLeft: 450);

        Assert.AreEqual(350, left);
    }

    [TestMethod]
    public void AvoidanceUsesScreenCoordinatesOnNegativeCoordinateMonitors()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            -1920, 0, 432, 8,
            [new OccupiedRange(-900, -200)],
            preferredLeft: -1300);

        Assert.AreEqual(-1332, left);
    }

    [TestMethod]
    public void ExactWidthGapIsAValidNearbyPosition()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            0, 1920, 100, 8,
            [new OccupiedRange(8, 300), new OccupiedRange(400, 600)],
            preferredLeft: 350);

        Assert.AreEqual(300, left);
    }

    [TestMethod]
    public void RemovingIconsKeepsTheCurrentSafePosition()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            0, 2560, 432, 8,
            [new OccupiedRange(1008, 1800)],
            preferredLeft: 616);

        var afterRemoval = TaskbarPlacementService.FindBestLeft(
            0, 2560, 432, 8,
            [new OccupiedRange(1052, 1800)],
            preferredLeft: left);

        Assert.AreEqual(576, left);
        Assert.AreEqual(left, afterRemoval);
    }

    [TestMethod]
    public void ClearCurrentPositionRemainsUnchanged()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            0, 1920, 100, 8,
            [new OccupiedRange(400, 800)],
            preferredLeft: 300);

        Assert.AreEqual(300, left);
    }

    [TestMethod]
    [DataRow(96, 0, 2560)]
    [DataRow(120, -3200, 3200)]
    [DataRow(144, -2560, 2560)]
    [DataRow(168, 0, 3840)]
    [DataRow(192, 0, 5120)]
    public void AvoidancePreservesLogicalSpacingAtDifferentMonitorScales(
        int dpi, int taskbarLeft, int taskbarWidth)
    {
        var scale = dpi / 96d;
        var margin = (int)Math.Round(8 * scale);
        var playerWidth = (int)Math.Ceiling(432 * scale);
        var currentLeft = taskbarLeft + (int)Math.Round(616 * scale);
        var iconLeft = taskbarLeft + (int)Math.Round(1016 * scale);

        var left = TaskbarPlacementService.FindBestLeft(
            taskbarLeft, taskbarLeft + taskbarWidth, playerWidth, margin,
            [new OccupiedRange(iconLeft - margin, taskbarLeft + taskbarWidth)],
            preferredLeft: currentLeft);

        Assert.AreEqual(taskbarLeft + (int)Math.Round(576 * scale), left);
        Assert.AreEqual((int)Math.Round(40 * scale), currentLeft - left);
        Assert.AreEqual(margin, iconLeft - (left + playerWidth));
    }

    [TestMethod]
    public void InitialPlacementWithoutACurrentPositionKeepsTheDefaultPolicy()
    {
        var left = TaskbarPlacementService.FindBestLeft(
            0, 1920, 100, 8,
            [new OccupiedRange(400, 800)]);

        Assert.AreEqual(8, left);
    }
}
