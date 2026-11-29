using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AFMedia.Layout.Editing;
using AFMedia.LayoutEditor.Wpf.Controls;
using AFMedia.Services;

namespace AFMedia.LayoutEditor.Wpf.Input;

/// <summary>
/// Owns the WPF pointer state machine for the layout surface.
/// Layout mutation and preview calculation remain host callbacks so this
/// controller does not depend on SettingsWindow or application services.
/// 预览固定显示：不再提供画布拖动平移与滚轮缩放，空白处单击仍清除选中。
/// The preview is fixed in place: canvas panning and wheel zoom are removed,
/// while a plain click on empty canvas still clears the selection.
/// </summary>
public sealed class LayoutEditorPointerController
{
    private readonly LayoutEditorInteractionState _interaction;

    public LayoutEditorPointerController(LayoutEditorInteractionState interaction)
    {
        _interaction = interaction;
    }

    public void HandleMouseLeftButtonDown(
        LayoutEditorCanvas host,
        LayoutPlacementTool? placementTool,
        Action<Canvas, Point, bool> updateGhost)
    {
        if (placementTool is null)
        {
            // 空白画布按下不再平移；清除选中统一在抬起时处理。
            // Pressing empty canvas no longer pans; selection clearing is handled on release.
            return;
        }

        var canvas = host.GridSurface;
        var point = Mouse.GetPosition(canvas);
        _interaction.BeginDrawing(point);
        updateGhost(canvas, point, false);
        canvas.CaptureMouse();
    }

    public void HandleMouseMove(
        LayoutEditorCanvas host,
        LayoutPlacementTool? placementTool,
        Action<Canvas, Point, bool> updateGhost,
        Action<Canvas, Point> updateHover)
    {
        var canvas = host.GridSurface;
        if (_interaction.IsDrawing)
        {
            var point = Mouse.GetPosition(canvas);
            _interaction.DragMoved |= HasMoved(point);
            updateGhost(canvas, point, _interaction.DragMoved);
            return;
        }

        if (placementTool is not null)
        {
            updateGhost(canvas, Mouse.GetPosition(canvas), false);
            return;
        }

        updateHover(canvas, Mouse.GetPosition(canvas));
    }

    public void HandleMouseLeftButtonUp(
        LayoutEditorCanvas host,
        LayoutPlacementTool? placementTool,
        Action clearSelection,
        Action<Canvas, Point, LayoutPlacementTool, bool> commitPlacement,
        Action<Canvas> hideGhost,
        Action clearPlacementTool)
    {
        var canvas = host.GridSurface;
        if (!_interaction.IsDrawing)
        {
            // 无放置工具的普通抬起：视为单击空白画布，清除当前选中。
            // A plain release without a placement tool counts as an empty-canvas
            // click and clears the current selection.
            if (placementTool is null)
            {
                clearSelection();
            }

            return;
        }

        var point = Mouse.GetPosition(canvas);
        var dragging = _interaction.DragMoved || HasMoved(point);
        _interaction.EndDrawing();
        canvas.ReleaseMouseCapture();
        if (placementTool is { } tool)
        {
            commitPlacement(canvas, point, tool, dragging);
            hideGhost(canvas);
            clearPlacementTool();
        }
    }

    private bool HasMoved(Point point) =>
        Math.Abs(point.X - _interaction.DrawStart.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(point.Y - _interaction.DrawStart.Y) >= SystemParameters.MinimumVerticalDragDistance;

    public void HandleMouseLeave(
        LayoutEditorCanvas host,
        Action<Canvas> hideGhost,
        Action hideHover)
    {
        var canvas = host.GridSurface;
        if (_interaction.IsDrawing)
        {
            _interaction.EndDrawing();
            canvas.ReleaseMouseCapture();
            hideGhost(canvas);
        }

        hideHover();
    }

    public bool HandlePreviewKeyDown(
        LayoutEditorCanvas host,
        LayoutPlacementTool? placementTool,
        Action clearPlacementTool,
        Action<Canvas> hideGhost,
        Action clearMessage)
    {
        if (placementTool is null)
        {
            return false;
        }

        clearPlacementTool();
        hideGhost(host.GridSurface);
        clearMessage();
        return true;
    }
}
