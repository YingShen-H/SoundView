using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMedia.Components.Plugins;

namespace AFMedia.Components.Wpf.Controls;

/// <summary>
/// Renders earbuds and fans as vectors and other peripheral icons as centered Segoe glyphs.
/// </summary>
public sealed class WirelessDeviceIcon : Control
{
    public const string CoolerGlyph = "\uE9F5";
    private static readonly Geometry FanBlade = Geometry.Parse(
        "M 7,6 C 4.4,4.8 5.6,1.4 9.4,1.4 C 12.8,1.4 11.8,4 9,6 Q 8,5.5 7,6 Z");

    private static readonly Geometry LeftEarbudGeometry = Geometry.Parse(
        "M 2.2,5.3 C 2.2,3.3 3.7,2.2 5.3,2.2 C 6.4,2.2 7.0,3.1 7.0,4.6 L 7.0,13.1 C 7.0,13.7 6.5,14.1 5.9,14.1 C 5.3,14.1 4.9,13.7 4.9,13.1 L 4.9,8.2 C 3.4,8.0 2.2,6.9 2.2,5.3 Z");

    private static readonly Geometry RightEarbudGeometry = Geometry.Parse(
        "M 13.8,5.3 C 13.8,3.3 12.3,2.2 10.7,2.2 C 9.6,2.2 9.0,3.1 9.0,4.6 L 9.0,13.1 C 9.0,13.7 9.5,14.1 10.1,14.1 C 10.7,14.1 11.1,13.7 11.1,13.1 L 11.1,8.2 C 12.6,8.0 13.8,6.9 13.8,5.3 Z");

    public static readonly DependencyProperty IconStyleProperty = DependencyProperty.Register(
        nameof(IconStyle), typeof(WirelessBatteryIconStyle), typeof(WirelessDeviceIcon),
        new FrameworkPropertyMetadata(WirelessBatteryIconStyle.Plain, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
        nameof(Percent), typeof(int?), typeof(WirelessDeviceIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public WirelessBatteryIconStyle IconStyle
    {
        get => (WirelessBatteryIconStyle)GetValue(IconStyleProperty);
        set => SetValue(IconStyleProperty, value);
    }

    public int? Percent
    {
        get => (int?)GetValue(PercentProperty);
        set => SetValue(PercentProperty, value);
    }

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph),
        typeof(string),
        typeof(WirelessDeviceIcon),
        new FrameworkPropertyMetadata("\uE83F", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsEarbudsProperty = DependencyProperty.Register(
        nameof(IsEarbuds),
        typeof(bool),
        typeof(WirelessDeviceIcon),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public bool IsEarbuds
    {
        get => (bool)GetValue(IsEarbudsProperty);
        set => SetValue(IsEarbudsProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (Foreground is null || RenderSize.Width <= 0 || RenderSize.Height <= 0)
        {
            return;
        }

        // Decoration depends on the reading, not on the user-selected glyph.
        if (IconStyle == WirelessBatteryIconStyle.Plain || Percent is null)
        {
            DrawDevice(drawingContext);
            return;
        }

        var size = Math.Min(RenderSize.Width, RenderSize.Height);
        var center = new Point(RenderSize.Width / 2, RenderSize.Height / 2);
        var thickness = Math.Max(1, size * 0.087);
        var fraction = Math.Clamp(Percent ?? 0, 0, 100) / 100d;
        var ring = IconStyle == WirelessBatteryIconStyle.Ring;
        var pen = new Pen(Foreground, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var radius = (size - thickness) / 2;
        var left = new Point(center.X - radius, center.Y + radius);
        var right = new Point(center.X + radius, center.Y + radius);
        drawingContext.PushOpacity(0.22);
        if (ring)
            drawingContext.DrawEllipse(null, pen, center, radius, radius);
        else
            drawingContext.DrawLine(pen, left, right);
        drawingContext.Pop();

        if (fraction > 0)
        {
            if (!ring)
            {
                drawingContext.DrawLine(pen, left, new Point(left.X + 2 * radius * fraction, left.Y));
            }
            else if (fraction >= 1)
            {
                drawingContext.DrawEllipse(null, pen, center, radius, radius);
            }
            else
            {
                var angle = fraction * Math.Tau;
                var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
                var arc = new StreamGeometry();
                using (var ctx = arc.Open())
                {
                    ctx.BeginFigure(new Point(center.X, center.Y - radius), false, false);
                    ctx.ArcTo(end, new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true, false);
                }
                arc.Freeze();
                drawingContext.DrawGeometry(null, pen, arc);
            }
        }

        var scale = ring ? 0.76 : 0.92;
        drawingContext.PushTransform(new TranslateTransform(0, ring ? 0 : -thickness));
        drawingContext.PushTransform(new ScaleTransform(scale, scale, center.X, center.Y));
        DrawDevice(drawingContext);
        drawingContext.Pop();
        drawingContext.Pop();
    }

    private void DrawDevice(DrawingContext drawingContext)
    {
        if (Glyph == CoolerGlyph)
        {
            var scaleFactor = Math.Min(RenderSize.Width, RenderSize.Height) / 16;
            drawingContext.PushTransform(new TranslateTransform(RenderSize.Width / 2, RenderSize.Height / 2));
            drawingContext.PushTransform(new ScaleTransform(scaleFactor, scaleFactor));
            drawingContext.PushTransform(new TranslateTransform(-8, -8));
            for (var i = 0; i < 4; i++)
            {
                drawingContext.PushTransform(new RotateTransform(i * 90, 8, 8));
                drawingContext.DrawGeometry(Foreground, null, FanBlade);
                drawingContext.Pop();
            }
            drawingContext.DrawEllipse(Foreground, null, new Point(8, 8), 1.45, 1.45);
            drawingContext.Pop();
            drawingContext.Pop();
            drawingContext.Pop();
            return;
        }

        if (IsEarbuds)
        {
            RenderEarbuds(drawingContext);
            return;
        }

        if (string.IsNullOrEmpty(Glyph))
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var text = new FormattedText(
            Glyph,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
            FontSize,
            Foreground,
            dpi.PixelsPerDip);
        var outline = text.BuildGeometry(new Point(0, 0));
        var bounds = outline.Bounds;
        if (bounds.IsEmpty)
        {
            return;
        }

        var offset = new Vector(
            ((RenderSize.Width - bounds.Width) / 2) - bounds.Left,
            ((RenderSize.Height - bounds.Height) / 2) - bounds.Top);
        drawingContext.PushTransform(new TranslateTransform(offset.X, offset.Y));
        drawingContext.DrawGeometry(Foreground, null, outline);
        drawingContext.Pop();
    }

    private void RenderEarbuds(DrawingContext drawingContext)
    {
        var targetSize = Math.Min(RenderSize.Width, RenderSize.Height);
        var iconSize = Math.Min(targetSize, Math.Max(10.0, FontSize * 1.08));
        var scale = iconSize / 16.0;
        var offsetX = (RenderSize.Width - iconSize) / 2.0;
        var offsetY = (RenderSize.Height - iconSize) / 2.0;

        var pen = new Pen(Foreground, 1.25)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        if (pen.CanFreeze)
        {
            pen.Freeze();
        }

        drawingContext.PushTransform(new TranslateTransform(offsetX, offsetY));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawGeometry(null, pen, LeftEarbudGeometry);
        drawingContext.DrawGeometry(null, pen, RightEarbudGeometry);
        drawingContext.DrawEllipse(Foreground, null, new Point(4.0, 5.1), 0.75, 0.75);
        drawingContext.DrawEllipse(Foreground, null, new Point(12.0, 5.1), 0.75, 0.75);
        drawingContext.Pop();
        drawingContext.Pop();
    }
}
