using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMedia.Layout.Models;

namespace AFMedia.LayoutEditor.Wpf.Controls;

/// <summary>
/// Owns design-only ghost and hover-cell visuals for the editor canvas.
/// </summary>
public sealed class LayoutEditorOverlay
{
    private Border? _ghost;
    private Border? _hoverCell;

    public void ShowGhost(
        Canvas canvas,
        LayoutGridRect rect,
        int cell,
        int paddingCells,
        bool valid,
        double scaleX = 1,
        double scaleY = 1,
        int originX = 0,
        int originY = 0)
    {
        _ghost ??= new Border
        {
            IsHitTestVisible = false,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(3)
        };
        _ghost.SetResourceReference(Border.BorderBrushProperty, "LayoutEditorAccentBrush");
        EnsureChild(canvas, _ghost);
        Canvas.SetLeft(_ghost, MapCoordinate(rect.X, paddingCells, originX, cell, scaleX));
        Canvas.SetTop(_ghost, MapCoordinate(rect.Y, paddingCells, originY, cell, scaleY));
        _ghost.Width = Math.Max(0, rect.Width * cell * scaleX);
        _ghost.Height = Math.Max(0, rect.Height * cell * scaleY);
        _ghost.Background = canvas.TryFindResource(valid ? "LayoutEditorDropBrush" : "LayoutEditorInvalidBrush") as Brush
            ?? Brushes.Transparent;
        _ghost.Visibility = Visibility.Visible;
    }

    public void ShowHoverCell(
        Canvas canvas,
        int x,
        int y,
        int cell,
        int paddingCells,
        double scaleX = 1,
        double scaleY = 1,
        int originX = 0,
        int originY = 0)
    {
        _hoverCell ??= new Border
        {
            IsHitTestVisible = false,
            BorderThickness = new Thickness(1)
        };
        _hoverCell.SetResourceReference(Border.BorderBrushProperty, "LayoutEditorAccentBrush");
        EnsureChild(canvas, _hoverCell);
        Canvas.SetLeft(_hoverCell, MapCoordinate(x, paddingCells, originX, cell, scaleX));
        Canvas.SetTop(_hoverCell, MapCoordinate(y, paddingCells, originY, cell, scaleY));
        _hoverCell.Width = cell * scaleX;
        _hoverCell.Height = cell * scaleY;
        _hoverCell.Visibility = Visibility.Visible;
    }

    public void HideGhost() => _ghost?.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);

    public void HideHoverCell() => _hoverCell?.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);

    public void Reset()
    {
        _ghost = null;
        _hoverCell = null;
    }

    private static void EnsureChild(Canvas canvas, UIElement child)
    {
        if (ReferenceEquals(VisualTreeHelper.GetParent(child), canvas))
        {
            return;
        }

        if (VisualTreeHelper.GetParent(child) is Panel previousParent)
        {
            previousParent.Children.Remove(child);
        }

        canvas.Children.Add(child);
    }

    private static double MapCoordinate(
        int coordinate,
        int paddingCells,
        int origin,
        int cell,
        double scale)
    {
        var mapped = coordinate >= origin
            ? origin + (coordinate - origin) * scale
            : coordinate;
        return (mapped + paddingCells) * cell;
    }
}
