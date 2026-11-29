using System.Windows;
using AFMedia.LayoutEditor.Wpf.Input;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LayoutPointerMapperTests
{
    [TestMethod]
    public void ConvertsCanvasPointToPaddedGridCell()
    {
        var cell = LayoutPointerMapper.ToCell(new Point(52, 28), 8, 6);

        Assert.AreEqual(0, cell.X);
        Assert.AreEqual(-3, cell.Y);
    }

    [TestMethod]
    public void ConvertsScaledCanvasPointBackToLogicalGridCell()
    {
        var cell = LayoutPointerMapper.ToCell(new Point(104, 48), 8, 6, 1.25, 0.875);

        Assert.AreEqual(5, cell.X);
        Assert.AreEqual(0, cell.Y);
    }
}
