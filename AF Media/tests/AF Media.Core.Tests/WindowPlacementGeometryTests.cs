using AFMedia.Interop;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class WindowPlacementGeometryTests
{
    private static readonly NativeMethods.Rect Monitor = new()
    {
        Left = 0,
        Top = 0,
        Right = 1920,
        Bottom = 1080
    };

    [TestMethod]
    public void BottomCollapseRemainsInsideTheCurrentMonitor()
    {
        var target = MainWindow.CalculateSafeEdgeCollapseTarget(
            edge: 4,
            new NativeMethods.Rect { Left = 400, Top = 900, Right = 800, Bottom = 944 },
            Monitor);

        Assert.AreEqual(1036, target.Top);
        Assert.AreEqual(1080, target.Bottom);
    }

    [TestMethod]
    public void TopCollapseRemainsInsideTheCurrentMonitor()
    {
        var target = MainWindow.CalculateSafeEdgeCollapseTarget(
            edge: 3,
            new NativeMethods.Rect { Left = 400, Top = 100, Right = 800, Bottom = 144 },
            Monitor);

        Assert.AreEqual(0, target.Top);
        Assert.AreEqual(44, target.Bottom);
    }

    [TestMethod]
    public void SideCollapseDoesNotCrossTheAdjacentMonitor()
    {
        var left = MainWindow.CalculateSafeEdgeCollapseTarget(
            edge: 1,
            new NativeMethods.Rect { Left = 100, Top = 400, Right = 500, Bottom = 444 },
            Monitor);
        var right = MainWindow.CalculateSafeEdgeCollapseTarget(
            edge: 2,
            new NativeMethods.Rect { Left = 1400, Top = 400, Right = 1800, Bottom = 444 },
            Monitor);

        Assert.AreEqual(0, left.Left);
        Assert.AreEqual(400, left.Right);
        Assert.AreEqual(1920, right.Right);
        Assert.AreEqual(1520, right.Left);
    }

    [TestMethod]
    public void EdgeAnimationDurationShortensForShortSafeTargetTravel()
    {
        var from = new NativeMethods.Rect { Left = 400, Top = 900, Right = 800, Bottom = 944 };
        var target = new NativeMethods.Rect { Left = 400, Top = 1036, Right = 800, Bottom = 1080 };

        var duration = MainWindow.CalculateEdgeAnimationDurationMilliseconds(from, target);

        Assert.IsLessThan(MainWindow.EdgeAnimationDurationMilliseconds, duration);
        Assert.AreEqual(120, duration);
    }

    [TestMethod]
    public void EdgeAnimationDurationKeepsTheReferenceDurationForLongTravel()
    {
        var from = new NativeMethods.Rect { Left = 400, Top = 300, Right = 800, Bottom = 344 };
        var target = new NativeMethods.Rect { Left = 400, Top = 1036, Right = 800, Bottom = 1080 };

        var duration = MainWindow.CalculateEdgeAnimationDurationMilliseconds(from, target);

        Assert.AreEqual(MainWindow.EdgeAnimationDurationMilliseconds, duration);
    }
}
