using System.Windows.Controls;
using AFMedia.LayoutEditor.Wpf.Controls;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LayoutEditorOverlayTests
{
    [STATestMethod]
    public void ShowHoverCell_WhenCanvasChanges_MovesVisualToNewCanvas()
    {
        var overlay = new LayoutEditorOverlay();
        var firstCanvas = new Canvas();
        var secondCanvas = new Canvas();

        overlay.ShowHoverCell(firstCanvas, 0, 0, 10, 1);
        overlay.ShowHoverCell(secondCanvas, 1, 1, 10, 1);

        Assert.IsEmpty(firstCanvas.Children);
        Assert.HasCount(1, secondCanvas.Children);
    }

    [STATestMethod]
    public void PreviewCanvasAcceptsDropWhenItsHostEnablesIt()
    {
        var canvas = new LayoutEditorCanvas();
        var host = new Border { AllowDrop = true, Child = canvas };

        Assert.IsTrue(host.AllowDrop);
        Assert.IsTrue(canvas.AllowDrop);
        Assert.IsTrue(canvas.GridSurface.AllowDrop);
    }
}
