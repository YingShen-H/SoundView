using System.Windows;
using AFMedia.Layout.Models;

namespace AFMedia.LayoutEditor.Wpf.Preview;

public sealed class LayoutDesignElementEventArgs(
    string instanceId,
    DependencyObject source,
    bool isContainer = false) : EventArgs
{
    public string InstanceId { get; } = instanceId;
    public DependencyObject Source { get; } = source;
    public bool IsContainer { get; } = isContainer;
}

public sealed class LayoutDesignPreviewStateEventArgs(
    string containerId,
    bool pointerNear) : EventArgs
{
    public string ContainerId { get; } = containerId;
    public bool PointerNear { get; } = pointerNear;
}

public enum LayoutDesignResizeHandle
{
    Left,
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft
}

public sealed class LayoutDesignResizeEventArgs(
    string instanceId,
    LayoutDesignResizeHandle handle,
    double horizontalDeltaDip,
    double verticalDeltaDip) : EventArgs
{
    public string InstanceId { get; } = instanceId;
    public LayoutDesignResizeHandle Handle { get; } = handle;
    public double HorizontalDeltaDip { get; } = horizontalDeltaDip;
    public double VerticalDeltaDip { get; } = verticalDeltaDip;

    public LayoutDesignResizeEventArgs(string instanceId, LayoutEdge edge, double deltaDip)
        : this(
            instanceId,
            edge switch
            {
                LayoutEdge.Left => LayoutDesignResizeHandle.Left,
                LayoutEdge.Top => LayoutDesignResizeHandle.Top,
                LayoutEdge.Right => LayoutDesignResizeHandle.Right,
                _ => LayoutDesignResizeHandle.Bottom
            },
            edge is LayoutEdge.Left or LayoutEdge.Right ? deltaDip : 0,
            edge is LayoutEdge.Top or LayoutEdge.Bottom ? deltaDip : 0)
    {
    }
}

public sealed class LayoutDesignMoveEventArgs(
    string instanceId,
    bool isContainer,
    double horizontalDeltaDip,
    double verticalDeltaDip) : EventArgs
{
    public string InstanceId { get; } = instanceId;
    public bool IsContainer { get; } = isContainer;
    public double HorizontalDeltaDip { get; } = horizontalDeltaDip;
    public double VerticalDeltaDip { get; } = verticalDeltaDip;
}

public sealed class LayoutDesignDeleteEventArgs(
    string instanceId,
    FrameworkElement source,
    Point position) : EventArgs
{
    public string InstanceId { get; } = instanceId;
    public FrameworkElement Source { get; } = source;
    public Point Position { get; } = position;
}

/// <summary>
/// 设计模式下组件拖动越过阈值的事件参数：宿主据此启动 ExistingWidget 拖放。
/// Event args for a widget drag crossing the threshold in design mode; the host
/// starts an ExistingWidget drag-drop from it.
/// </summary>
public sealed class LayoutDesignWidgetDragEventArgs(
    string instanceId,
    UIElement source,
    Point grabOffsetDip = default) : EventArgs
{
    public string InstanceId { get; } = instanceId;
    public UIElement Source { get; } = source;
    public Point GrabOffsetDip { get; } = grabOffsetDip;
}
