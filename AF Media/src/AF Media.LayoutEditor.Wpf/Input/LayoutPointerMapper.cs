using System.Windows;

namespace AFMedia.LayoutEditor.Wpf.Input;

/// <summary>
/// Pure grid coordinate conversion used by the WPF editor. Keeping this out of
/// SettingsWindow makes pointer math testable without constructing a window.
/// </summary>
public static class LayoutPointerMapper
{
    public static (int X, int Y) ToCell(Point canvasPoint, int cellSizeDip, int paddingCells)
        => ToCell(canvasPoint, cellSizeDip, paddingCells, 1, 1);

    public static (int X, int Y) ToCell(
        Point canvasPoint,
        int cellSizeDip,
        int paddingCells,
        double scaleX,
        double scaleY,
        int originX = 0,
        int originY = 0)
    {
        var cell = Math.Max(cellSizeDip, 1);
        var horizontalScale = Math.Max(Math.Abs(scaleX), 0.01);
        var verticalScale = Math.Max(Math.Abs(scaleY), 0.01);
        var logicalX = canvasPoint.X / cell - paddingCells;
        var logicalY = canvasPoint.Y / cell - paddingCells;
        var mappedX = logicalX >= originX
            ? originX + (logicalX - originX) / horizontalScale
            : logicalX;
        var mappedY = logicalY >= originY
            ? originY + (logicalY - originY) / verticalScale
            : logicalY;
        return (
            (int)Math.Floor(mappedX),
            (int)Math.Floor(mappedY));
    }
}
