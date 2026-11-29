using AFMedia.Interop;
using AFMedia.Layout.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class PhysicalTaskbarEdgeTests
{
    [TestMethod]
    [DataRow(0, 0, 1920, 50, LayoutEdge.Top)]
    [DataRow(1870, 0, 1920, 1080, LayoutEdge.Right)]
    [DataRow(0, 1030, 1920, 1080, LayoutEdge.Bottom)]
    [DataRow(0, 0, 50, 1080, LayoutEdge.Left)]
    public void FullLengthTaskbarUsesItsActualOrientation(int left, int top, int right, int bottom, LayoutEdge expected)
    {
        const int monitorLeft = -1920;
        const int monitorTop = -1080;
        var monitor = new NativeMethods.Rect { Left = monitorLeft, Top = monitorTop, Right = 0, Bottom = 0 };
        var taskbar = new NativeMethods.Rect
        {
            Left = monitorLeft + left,
            Top = monitorTop + top,
            Right = monitorLeft + right,
            Bottom = monitorTop + bottom
        };

        Assert.AreEqual(expected, TaskbarEdgeService.Resolve(taskbar, monitor));
    }
}
