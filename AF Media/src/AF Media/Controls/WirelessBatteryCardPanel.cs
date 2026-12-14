using System.Windows;
using System.Windows.Controls;

namespace AFMedia.Controls;

/// <summary>Two centered rows in device order, with the extra card on the bottom.</summary>
public sealed class WirelessBatteryCardPanel : Panel
{
    private const double Gap = 4;
    private double _topHeight;
    private double _bottomHeight;

    internal static double RowWidth(int count, double cardWidth)
    {
        var columns = Math.Max(1, (count + 1) / 2);
        return columns * cardWidth + (columns - 1) * Gap;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = InternalChildren.Count;
        if (count == 0) return default;
        var top = count / 2;
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : RowWidth(count, 272);
        var cardWidth = Math.Max(0, (width + Gap) / (count - top) - Gap);
        _topHeight = _bottomHeight = 0;
        for (var i = 0; i < count; i++)
        {
            var child = InternalChildren[i];
            child.Measure(new Size(cardWidth, double.PositiveInfinity));
            if (i < top) _topHeight = Math.Max(_topHeight, child.DesiredSize.Height);
            else _bottomHeight = Math.Max(_bottomHeight, child.DesiredSize.Height);
        }
        return new Size(width, _topHeight + _bottomHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var count = InternalChildren.Count;
        if (count == 0) return finalSize;
        var top = count / 2;
        var stride = (finalSize.Width + Gap) / (count - top);
        var inset = count % 2 == 0 ? 0 : stride / 2;
        for (var i = 0; i < count; i++)
        {
            var x = i < top ? inset + i * stride : (i - top) * stride;
            InternalChildren[i].Arrange(new Rect(x, i < top ? 0 : _topHeight,
                Math.Max(0, stride - Gap), i < top ? _topHeight : _bottomHeight));
        }
        return finalSize;
    }
}
