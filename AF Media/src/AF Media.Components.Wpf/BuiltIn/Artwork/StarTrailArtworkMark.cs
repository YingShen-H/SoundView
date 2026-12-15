using System.Windows;
using System.Windows.Media;

namespace AFMedia.Components.Wpf.BuiltIn.Artwork;

/// <summary>
/// Renders the monochrome SoundView star-trail emblem used as the no-media artwork placeholder.
/// </summary>
public sealed class StarTrailArtworkMark : FrameworkElement
{
    public static readonly DependencyProperty ForegroundProperty =
        DependencyProperty.Register(
            nameof(Foreground),
            typeof(Brush),
            typeof(StarTrailArtworkMark),
            new FrameworkPropertyMetadata(
                Brushes.Gray,
                FrameworkPropertyMetadataOptions.AffectsRender));

    private const int ArcSegmentSteps = 40;
    private const double SparkTipCardRatio = 110.0 / 134.0;
    private const double SparkTipDiagRatio = 103.0 / 134.0;
    private const double SparkWaistRatio = 41.0 / 134.0;
    private const double PetalInnerRatio = 99.0 / 134.0;
    private const double PetalOuterRatio = 1.0;
    private const double PetalHalfWidthRatio = 5.8 / 134.0;

    private Size _cachedSize;
    private IReadOnlyList<TrailArcGeometry>? _cachedArcs;
    private StreamGeometry? _cachedSparkles;
    private StreamGeometry? _cachedCenterMark;

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        var width = ActualWidth;
        var height = ActualHeight;
        var size = Math.Min(width, height);
        if (size <= 1d || Foreground is null)
        {
            return;
        }

        EnsureGeometries(width, height);
        if (_cachedArcs is null || _cachedSparkles is null || _cachedCenterMark is null)
        {
            return;
        }

        var (baseColor, baseAlpha) = ResolveBrushColor(Foreground);
        var headAlpha = Math.Clamp(baseAlpha * 1.06, 0.25, 0.90);
        var midAlpha = Math.Clamp(baseAlpha * 0.72, 0.18, 0.65);
        var tailAlpha = Math.Clamp(baseAlpha * 0.42, 0.12, 0.42);
        var sparkleAlpha = Math.Clamp(baseAlpha * 1.10, 0.30, 0.92);
        var centerAlpha = Math.Clamp(baseAlpha * 1.18, 0.35, 0.95);

        var headColor = WithOpacity(baseColor, headAlpha);
        var midColor = WithOpacity(baseColor, midAlpha);
        var tailColor = WithOpacity(baseColor, tailAlpha);

        foreach (var arc in _cachedArcs)
        {
            var gradient = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = arc.GradientStart,
                EndPoint = arc.GradientEnd
            };
            gradient.GradientStops.Add(new GradientStop(headColor, 0.0));
            gradient.GradientStops.Add(new GradientStop(midColor, 0.5));
            gradient.GradientStops.Add(new GradientStop(tailColor, 1.0));
            gradient.Freeze();

            drawingContext.DrawGeometry(gradient, null, arc.Geometry);
        }

        var sparkleBrush = new SolidColorBrush(WithOpacity(baseColor, sparkleAlpha));
        sparkleBrush.Freeze();
        drawingContext.DrawGeometry(sparkleBrush, null, _cachedSparkles);

        var centerBrush = new SolidColorBrush(WithOpacity(baseColor, centerAlpha));
        centerBrush.Freeze();
        drawingContext.DrawGeometry(centerBrush, null, _cachedCenterMark);
    }

    private void EnsureGeometries(double width, double height)
    {
        var currentSize = new Size(Math.Round(width, 2), Math.Round(height, 2));
        if (_cachedArcs is not null && _cachedSize == currentSize)
        {
            return;
        }

        _cachedSize = currentSize;
        var minSide = Math.Min(width, height);
        var cx = width * 0.5;
        var cy = height * 0.5;
        var span = minSide * 0.94;
        var radiusUnit = span * 0.360;

        var specs = new List<TrailSpec>(10);
        const int spiralCount = 8;
        for (var i = 0; i < spiralCount; i++)
        {
            var t = (double)i / (spiralCount - 1);
            var rFrac = 0.42 + 0.54 * t;
            var headDeg = (i * 137.508 + 20.0) % 360.0;
            var sweepDeg = 135.0 + (i * 71) % 160;
            var widthFrac = 0.0135 + 0.0046 * ((i * 3) % 3);
            var drift = 0.972 - 0.008 * (i % 3);
            specs.Add(new TrailSpec(rFrac, headDeg, sweepDeg, span * widthFrac, drift));
        }
        specs.Add(new TrailSpec(1.15, 116.0, 208.0, span * 0.0125, 0.985));
        specs.Add(new TrailSpec(1.035, 304.0, 172.0, span * 0.0125, 1.0));

        var arcs = new List<TrailArcGeometry>(specs.Count);
        foreach (var spec in specs)
        {
            var rStart = radiusUnit * spec.RadiusFraction;
            var rEnd = rStart * spec.Drift;
            var wHead = Math.Max(0.85, spec.WidthDip);
            var wTail = Math.Max(0.32, wHead * 0.34);

            arcs.Add(BuildTaperedArc(
                cx,
                cy,
                rStart,
                rEnd,
                spec.HeadDeg,
                spec.SweepDeg,
                wHead,
                wTail));
        }

        _cachedArcs = arcs;
        _cachedSparkles = BuildSparklesGeometry(cx, cy, span, radiusUnit, specs);
        _cachedCenterMark = BuildCenterSparkGeometry(cx, cy, radiusUnit * 0.31);
    }

    private static TrailArcGeometry BuildTaperedArc(
        double cx,
        double cy,
        double rStart,
        double rEnd,
        double headDeg,
        double sweepDeg,
        double wHead,
        double wTail)
    {
        var outerPoints = new Point[ArcSegmentSteps + 1];
        var innerPoints = new Point[ArcSegmentSteps + 1];

        for (var i = 0; i <= ArcSegmentSteps; i++)
        {
            var t = (double)i / ArcSegmentSteps;
            var angle = (headDeg + sweepDeg * t) * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);

            var r = rStart + (rEnd - rStart) * t;
            var hw = 0.5 * (wTail + (wHead - wTail) * Math.Pow(1.0 - t, 1.45));

            outerPoints[i] = new Point(cx + (r + hw) * cos, cy + (r + hw) * sin);
            innerPoints[i] = new Point(cx + Math.Max(0.1, r - hw) * cos, cy + Math.Max(0.1, r - hw) * sin);
        }

        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(outerPoints[0], isFilled: true, isClosed: true);
            for (var i = 1; i <= ArcSegmentSteps; i++)
            {
                ctx.LineTo(outerPoints[i], isStroked: false, isSmoothJoin: false);
            }

            var tailRadius = Math.Max(0.15, wTail * 0.5);
            ctx.ArcTo(
                innerPoints[ArcSegmentSteps],
                new Size(tailRadius, tailRadius),
                0,
                isLargeArc: false,
                SweepDirection.Clockwise,
                isStroked: false,
                isSmoothJoin: false);

            for (var i = ArcSegmentSteps - 1; i >= 0; i--)
            {
                ctx.LineTo(innerPoints[i], isStroked: false, isSmoothJoin: false);
            }

            var headRadius = Math.Max(0.25, wHead * 0.5);
            ctx.ArcTo(
                outerPoints[0],
                new Size(headRadius, headRadius),
                0,
                isLargeArc: false,
                SweepDirection.Clockwise,
                isStroked: false,
                isSmoothJoin: false);
        }
        geometry.Freeze();

        var headRad = headDeg * Math.PI / 180.0;
        var gradRatio = sweepDeg > 180.0 ? (170.0 / sweepDeg) : 1.0;
        var gradEndRad = (headDeg + sweepDeg * gradRatio) * Math.PI / 180.0;
        var rGradEnd = rStart + (rEnd - rStart) * gradRatio;

        return new TrailArcGeometry(
            geometry,
            new Point(cx + rStart * Math.Cos(headRad), cy + rStart * Math.Sin(headRad)),
            new Point(cx + rGradEnd * Math.Cos(gradEndRad), cy + rGradEnd * Math.Sin(gradEndRad)));
    }

    private static StreamGeometry BuildSparklesGeometry(
        double cx,
        double cy,
        double span,
        double radiusUnit,
        IReadOnlyList<TrailSpec> specs)
    {
        var picks = new (int Index, double SizeFraction)[]
        {
            (0, 0.050),
            (3, 0.042),
            (5, 0.036)
        };

        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geometry.Open())
        {
            foreach (var (index, sizeFraction) in picks)
            {
                if (index >= specs.Count)
                {
                    continue;
                }

                var spec = specs[index];
                var rr = radiusUnit * spec.RadiusFraction;
                var rad = spec.HeadDeg * Math.PI / 180.0;
                var hx = cx + rr * Math.Cos(rad);
                var hy = cy + rr * Math.Sin(rad);
                var sr = Math.Max(1.4, span * sizeFraction);

                AddFourPointSparkle(ctx, hx, hy, sr, waist: 0.14);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static void AddFourPointSparkle(
        StreamGeometryContext ctx,
        double cx,
        double cy,
        double radius,
        double waist)
    {
        Span<(double X, double Y)> tips =
        [
            (0.0, -1.0),
            (1.0, 0.0),
            (0.0, 1.0),
            (-1.0, 0.0)
        ];

        var first = new Point(cx + tips[0].X * radius, cy + tips[0].Y * radius);
        ctx.BeginFigure(first, isFilled: true, isClosed: true);

        for (var i = 0; i < 4; i++)
        {
            var a = tips[i];
            var b = tips[(i + 1) % 4];
            var c1 = new Point(cx + a.X * radius * waist, cy + a.Y * radius * waist);
            var c2 = new Point(cx + b.X * radius * waist, cy + b.Y * radius * waist);
            var p3 = new Point(cx + b.X * radius, cy + b.Y * radius);
            ctx.BezierTo(c1, c2, p3, isStroked: false, isSmoothJoin: false);
        }
    }

    // Keep the tray silhouette, but open up the inline star to match the adjacent Fluent glyphs.
    public static Geometry HollowTraySpark { get; } =
        BuildCenterSparkGeometry(12, 12, 12.8, cutoutTip: 0.41, cutoutWaist: 0.60);
    public static Geometry OutputDeviceSpark { get; } =
        BuildCenterSparkGeometry(12, 12, 12.8, cutoutTip: 0.62, cutoutWaist: 0.73);

    private static StreamGeometry BuildCenterSparkGeometry(
        double cx, double cy, double radius, double cutoutTip = 0, double cutoutWaist = 0)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = geometry.Open())
        {
            void AddStar(double tip, double waist)
            {
                for (var k = 0; k < 16; k++)
                {
                    var ang = -Math.PI * 0.5 + k * Math.PI / 8.0;
                    var rr = k % 2 == 0 ? tip * (k % 4 == 0 ? SparkTipCardRatio : SparkTipDiagRatio) : waist;
                    var pt = new Point(cx + rr * Math.Cos(ang), cy + rr * Math.Sin(ang));
                    if (k == 0) ctx.BeginFigure(pt, isFilled: true, isClosed: true);
                    else ctx.LineTo(pt, isStroked: false, isSmoothJoin: false);
                }
            }

            AddStar(radius, radius * SparkWaistRatio);
            // Use a real cutout so the taskbar, glass and high-contrast backgrounds show through.
            if (cutoutTip > 0) AddStar(radius * cutoutTip, radius * SparkWaistRatio * cutoutWaist);

            const int petalSteps = 16;
            for (var k = 0; k < 8; k++)
            {
                var ang = -Math.PI * 0.5 + Math.PI / 8.0 + k * Math.PI / 4.0;
                var ca = Math.Cos(ang);
                var sa = Math.Sin(ang);
                var pa = -sa;
                var pb = ca;

                for (var i = 0; i <= petalSteps; i++)
                {
                    var t = (double)i / petalSteps;
                    var r = radius * (PetalInnerRatio + (PetalOuterRatio - PetalInnerRatio) * t);
                    var w = radius * PetalHalfWidthRatio * Math.Pow(Math.Sin(Math.PI * t), 0.92);
                    var pt = new Point(cx + r * ca + w * pa, cy + r * sa + w * pb);
                    if (i == 0)
                    {
                        ctx.BeginFigure(pt, isFilled: true, isClosed: true);
                    }
                    else
                    {
                        ctx.LineTo(pt, isStroked: false, isSmoothJoin: false);
                    }
                }

                for (var i = petalSteps - 1; i >= 1; i--)
                {
                    var t = (double)i / petalSteps;
                    var r = radius * (PetalInnerRatio + (PetalOuterRatio - PetalInnerRatio) * t);
                    var w = -radius * PetalHalfWidthRatio * Math.Pow(Math.Sin(Math.PI * t), 0.92);
                    var pt = new Point(cx + r * ca + w * pa, cy + r * sa + w * pb);
                    ctx.LineTo(pt, isStroked: false, isSmoothJoin: false);
                }
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static (Color Color, double Alpha) ResolveBrushColor(Brush brush)
    {
        if (brush is SolidColorBrush solid)
        {
            var c = solid.Color;
            return (Color.FromRgb(c.R, c.G, c.B), (c.A / 255.0) * solid.Opacity);
        }

        return (Color.FromRgb(128, 128, 128), brush.Opacity);
    }

    private static Color WithOpacity(Color rgb, double opacity)
    {
        var a = (byte)Math.Clamp(Math.Round(opacity * 255.0), 0, 255);
        return Color.FromArgb(a, rgb.R, rgb.G, rgb.B);
    }

    private readonly record struct TrailSpec(
        double RadiusFraction,
        double HeadDeg,
        double SweepDeg,
        double WidthDip,
        double Drift);

    private readonly record struct TrailArcGeometry(
        StreamGeometry Geometry,
        Point GradientStart,
        Point GradientEnd);
}
