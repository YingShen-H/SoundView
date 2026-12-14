using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AFMedia.Components.Wpf.Controls;

/// <summary>
/// Centers the rendered glyph outline instead of the font's advance box and baseline.
/// </summary>
public sealed class CenteredIconGlyph : Control
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph),
        typeof(string),
        typeof(CenteredIconGlyph),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IconGeometryProperty = DependencyProperty.Register(
        nameof(IconGeometry), typeof(Geometry), typeof(CenteredIconGlyph),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Geometry? IconGeometry
    {
        get => (Geometry?)GetValue(IconGeometryProperty);
        set => SetValue(IconGeometryProperty, value);
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (Foreground is null || RenderSize.Width <= 0 || RenderSize.Height <= 0)
        {
            return;
        }

        if (IconGeometry is { } icon)
        {
            var box = icon.Bounds;
            if (box.IsEmpty || box.Width == 0 || box.Height == 0) return;
            var scale = Math.Min(RenderSize.Width / box.Width, RenderSize.Height / box.Height);
            drawingContext.PushTransform(new MatrixTransform(scale, 0, 0, scale,
                (RenderSize.Width - box.Width * scale) / 2 - box.X * scale,
                (RenderSize.Height - box.Height * scale) / 2 - box.Y * scale));
            drawingContext.DrawGeometry(Foreground, null, icon);
            drawingContext.Pop();
            return;
        }

        if (string.IsNullOrEmpty(Glyph)) return;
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
}
