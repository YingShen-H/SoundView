using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AFMedia.Components.Wpf.Plugins.WirelessBattery;

public sealed record BatteryHistoryChartPoint(
    long Timestamp,
    int Level,
    bool Charging = false,
    bool IsSegmentStart = false);

/// <summary>
/// Plots the past 12 hours of real battery readings and the next 12 hours forecast.
/// Respects segment-start gaps so unmeasured intervals are never bridged.
/// </summary>
public sealed class BatteryHistoryChartControl : Control
{
    private const double WindowSeconds = BatteryChartTimeline.HalfWindow;

    public static readonly DependencyProperty CompactOverviewProperty = DependencyProperty.Register(
        nameof(CompactOverview), typeof(bool), typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool CompactOverview
    {
        get => (bool)GetValue(CompactOverviewProperty);
        set => SetValue(CompactOverviewProperty, value);
    }

    public static readonly DependencyProperty HistoryPointsProperty = DependencyProperty.Register(
        nameof(HistoryPoints),
        typeof(IReadOnlyList<BatteryHistoryChartPoint>),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CurrentPercentProperty = DependencyProperty.Register(
        nameof(CurrentPercent),
        typeof(int?),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsChargingProperty = DependencyProperty.Register(
        nameof(IsCharging),
        typeof(bool),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsAsleepProperty = DependencyProperty.Register(
        nameof(IsAsleep),
        typeof(bool),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsConnectedProperty = DependencyProperty.Register(
        nameof(IsConnected),
        typeof(bool),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelFontWeightProperty = DependencyProperty.Register(
        nameof(LabelFontWeight), typeof(FontWeight), typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(FontWeights.Normal, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DischargeRatePerHourProperty = DependencyProperty.Register(
        nameof(DischargeRatePerHour),
        typeof(double?),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ChargeRatePerHourProperty = DependencyProperty.Register(
        nameof(ChargeRatePerHour),
        typeof(double?),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ReferenceTimestampProperty = DependencyProperty.Register(
        nameof(ReferenceTimestamp),
        typeof(long),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LowThresholdProperty = DependencyProperty.Register(
        nameof(LowThreshold),
        typeof(int),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(15, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush),
        typeof(Brush),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridLineBrushProperty = DependencyProperty.Register(
        nameof(GridLineBrush),
        typeof(Brush),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelBrushProperty = DependencyProperty.Register(
        nameof(LabelBrush),
        typeof(Brush),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PastLabelProperty = DependencyProperty.Register(
        nameof(PastLabel),
        typeof(string),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata("12 小时前", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty NowLabelProperty = DependencyProperty.Register(
        nameof(NowLabel),
        typeof(string),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata("现在", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FutureLabelProperty = DependencyProperty.Register(
        nameof(FutureLabel),
        typeof(string),
        typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata("12 小时后", FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<BatteryHistoryChartPoint>? HistoryPoints
    {
        get => (IReadOnlyList<BatteryHistoryChartPoint>?)GetValue(HistoryPointsProperty);
        set => SetValue(HistoryPointsProperty, value);
    }

    public int? CurrentPercent
    {
        get => (int?)GetValue(CurrentPercentProperty);
        set => SetValue(CurrentPercentProperty, value);
    }

    public bool IsCharging
    {
        get => (bool)GetValue(IsChargingProperty);
        set => SetValue(IsChargingProperty, value);
    }

    public bool IsAsleep
    {
        get => (bool)GetValue(IsAsleepProperty);
        set => SetValue(IsAsleepProperty, value);
    }

    public bool IsConnected
    {
        get => (bool)GetValue(IsConnectedProperty);
        set => SetValue(IsConnectedProperty, value);
    }

    public FontWeight LabelFontWeight
    {
        get => (FontWeight)GetValue(LabelFontWeightProperty);
        set => SetValue(LabelFontWeightProperty, value);
    }

    public double? DischargeRatePerHour
    {
        get => (double?)GetValue(DischargeRatePerHourProperty);
        set => SetValue(DischargeRatePerHourProperty, value);
    }

    public double? ChargeRatePerHour
    {
        get => (double?)GetValue(ChargeRatePerHourProperty);
        set => SetValue(ChargeRatePerHourProperty, value);
    }

    public long ReferenceTimestamp
    {
        get => (long)GetValue(ReferenceTimestampProperty);
        set => SetValue(ReferenceTimestampProperty, value);
    }

    public int LowThreshold
    {
        get => (int)GetValue(LowThresholdProperty);
        set => SetValue(LowThresholdProperty, value);
    }

    public Brush? AccentBrush
    {
        get => (Brush?)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public Brush? GridLineBrush
    {
        get => (Brush?)GetValue(GridLineBrushProperty);
        set => SetValue(GridLineBrushProperty, value);
    }

    public Brush? LabelBrush
    {
        get => (Brush?)GetValue(LabelBrushProperty);
        set => SetValue(LabelBrushProperty, value);
    }

    public string PastLabel
    {
        get => (string)GetValue(PastLabelProperty);
        set => SetValue(PastLabelProperty, value);
    }

    public string NowLabel
    {
        get => (string)GetValue(NowLabelProperty);
        set => SetValue(NowLabelProperty, value);
    }

    public string FutureLabel
    {
        get => (string)GetValue(FutureLabelProperty);
        set => SetValue(FutureLabelProperty, value);
    }

    public static readonly DependencyProperty NoReadingLabelProperty = DependencyProperty.Register(
        nameof(NoReadingLabel), typeof(string), typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata("无读数", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForecastLabelProperty = DependencyProperty.Register(
        nameof(ForecastLabel), typeof(string), typeof(BatteryHistoryChartControl),
        new FrameworkPropertyMetadata("预测", FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyPropertyKey ReadoutPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(Readout), typeof(string), typeof(BatteryHistoryChartControl), new PropertyMetadata(null));
    public static readonly DependencyProperty ReadoutProperty = ReadoutPropertyKey.DependencyProperty;
    public string? Readout => (string?)GetValue(ReadoutProperty);

    public string NoReadingLabel
    {
        get => (string)GetValue(NoReadingLabelProperty);
        set => SetValue(NoReadingLabelProperty, value);
    }

    public string ForecastLabel
    {
        get => (string)GetValue(ForecastLabelProperty);
        set => SetValue(ForecastLabelProperty, value);
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ClearValue(ReadoutPropertyKey);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var width = RenderSize.Width;
        var height = RenderSize.Height;
        if (width < 60 || height < 44)
        {
            return;
        }

        // Keep the whole plot interactive, including spaces between readings.
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        const double left = 4.0;
        const double rightPad = 4.0;
        var top = CompactOverview ? 18.0 : 6.0;
        const double bottomPad = 18.0;
        var right = width - rightPad;
        var bottom = height - bottomPad;
        var plotWidth = right - left;
        var plotHeight = bottom - top;
        if (plotWidth <= 10 || plotHeight <= 10)
        {
            return;
        }

        var halfWidth = plotWidth / 2.0;
        var nowX = left + halfWidth;
        double LevelToY(double pct) => top + (1.0 - Math.Clamp(pct, 0.0, 100.0) / 100.0) * plotHeight;

        var gridBrush = GridLineBrush ?? new SolidColorBrush(Color.FromArgb(48, 128, 128, 128));
        var gridPen = new Pen(gridBrush, 0.9)
        {
            DashStyle = new DashStyle([2.0, 3.0], 0)
        };
        if (gridPen.CanFreeze) gridPen.Freeze();

        drawingContext.DrawLine(gridPen, new Point(left, LevelToY(100)), new Point(right, LevelToY(100)));
        drawingContext.DrawLine(gridPen, new Point(left, LevelToY(50)), new Point(right, LevelToY(50)));
        drawingContext.DrawLine(gridPen, new Point(left, LevelToY(0)), new Point(right, LevelToY(0)));
        drawingContext.DrawLine(gridPen, new Point(nowX, top), new Point(nowX, bottom));

        var accent = ResolveAccentBrush();
        var nowSec = ReferenceTimestamp > 0
            ? ReferenceTimestamp
            : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var startSec = nowSec - (long)WindowSeconds;

        var livePercent = IsConnected && !IsAsleep && CurrentPercent is >= 0 and <= 100 ? CurrentPercent : null;
        var rate = IsCharging ? ChargeRatePerHour : DischargeRatePerHour;
        var timeline = new BatteryChartTimeline(HistoryPoints, nowSec, livePercent,
            rate is > 0 ? (IsCharging ? rate.Value : -rate.Value) : 0);
        var points = HistoryPoints;
        if (points is { Count: > 0 })
        {
            var historyPen = new Pen(accent, 1.8)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            if (historyPen.CanFreeze) historyPen.Freeze();

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var hasOpenSegment = false;
                var lastX = left;
                void StartSegment(Point start)
                {
                    if (CompactOverview)
                    {
                        // Close each area independently: a gap in readings must stay empty.
                        if (hasOpenSegment) ctx.LineTo(new Point(lastX, bottom), false, false);
                        ctx.BeginFigure(new Point(start.X, bottom), true, false);
                        ctx.LineTo(start, false, false);
                    }
                    else ctx.BeginFigure(start, false, false);
                }
                BatteryHistoryChartPoint? prevPoint = null;
                foreach (var pt in points)
                {
                    if (pt.Timestamp < startSec)
                    {
                        prevPoint = pt;
                        continue;
                    }

                    if (pt.Timestamp > nowSec + 120)
                    {
                        continue;
                    }

                    var x = left + Math.Clamp((pt.Timestamp - startSec) / WindowSeconds, 0.0, 1.0) * halfWidth;
                    var y = LevelToY(pt.Level);

                    if (!hasOpenSegment || pt.IsSegmentStart)
                    {
                        if (prevPoint is not null && !pt.IsSegmentStart && prevPoint.Timestamp < startSec)
                        {
                            StartSegment(new Point(left, LevelToY(prevPoint.Level)));
                            ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
                        }
                        else
                        {
                            StartSegment(new Point(x, y));
                        }
                        hasOpenSegment = true;
                    }
                    else
                    {
                        ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
                    }

                    lastX = x;
                    prevPoint = pt;
                }

                if (hasOpenSegment && livePercent is { } curPct)
                {
                    ctx.LineTo(new Point(nowX, LevelToY(curPct)), isStroked: true, isSmoothJoin: true);
                    lastX = nowX;
                }
                if (CompactOverview && hasOpenSegment) ctx.LineTo(new Point(lastX, bottom), false, false);
            }

            if (geometry.CanFreeze) geometry.Freeze();
            if (CompactOverview)
            {
                drawingContext.PushOpacity(0.09);
                drawingContext.DrawGeometry(accent, null, geometry);
                drawingContext.Pop();
            }
            drawingContext.DrawGeometry(null, historyPen, geometry);
        }

        if (livePercent is { } pct)
        {
            var nowY = LevelToY(pct);
            var hours = timeline.ForecastHours;
            if (hours > 0)
            {
                var endX = nowX + hours / 12.0 * halfWidth;
                var endY = LevelToY(pct + timeline.RatePerHour * hours);
                var forecastPen = new Pen(accent, 1.5)
                {
                    DashStyle = new DashStyle([3.0, 3.0], 0),
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                if (forecastPen.CanFreeze) forecastPen.Freeze();
                drawingContext.DrawLine(forecastPen, new Point(nowX, nowY), new Point(endX, endY));
            }

            var rim = CompactOverview && Background is not null ? new Pen(Background, 1.5) : null;
            drawingContext.DrawEllipse(accent, rim, new Point(nowX, nowY), 3.8, 3.8);
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var textBrush = LabelBrush ?? Foreground ?? new SolidColorBrush(Color.FromRgb(110, 118, 129));
        if (IsMouseOver)
        {
            var time = timeline.TimeAt((Mouse.GetPosition(this).X - left) / plotWidth);
            var x = nowX + (time - nowSec) / (double)WindowSeconds * halfWidth;
            drawingContext.DrawLine(new Pen(textBrush, 1), new Point(x, top), new Point(x, bottom));
            if (timeline.Read(time) is { } sample)
            {
                drawingContext.DrawEllipse(accent, null, new Point(x, LevelToY(sample.Marker)), 3.5, 3.5);
            }

            var text = timeline.Readout(time, NowLabel, NoReadingLabel, ForecastLabel);
            if (text != Readout) SetValue(ReadoutPropertyKey, text);
        }

        var typeface = new Typeface(FontFamily, FontStyle, LabelFontWeight, FontStretch);
        if (CompactOverview && livePercent is { } level)
        {
            var reading = new FormattedText($"{level}%", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface,
                11, accent, dpi.PixelsPerDip);
            var at = new Point(nowX - reading.Width / 2, Math.Max(0, LevelToY(level) - reading.Height - 5));
            drawingContext.DrawRoundedRectangle(Background, null, new Rect(at.X - 2, at.Y, reading.Width + 4, reading.Height), 2, 2);
            drawingContext.DrawText(reading, at);
        }
        var labelY = bottom + 3.0;
        DrawLabel(drawingContext, PastLabel, left, labelY, 0.0, typeface, textBrush, dpi.PixelsPerDip);
        DrawLabel(drawingContext, NowLabel, nowX, labelY, 0.5, typeface, textBrush, dpi.PixelsPerDip);
        DrawLabel(drawingContext, FutureLabel, right, labelY, 1.0, typeface, textBrush, dpi.PixelsPerDip);
    }

    private static void DrawLabel(
        DrawingContext dc,
        string text,
        double anchorX,
        double y,
        double alignFraction,
        Typeface typeface,
        Brush brush,
        double pixelsPerDip)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            10.5,
            brush,
            pixelsPerDip);
        dc.DrawText(formatted, new Point(anchorX - formatted.Width * alignFraction, y));
    }

    private Brush ResolveAccentBrush()
    {
        if (AccentBrush is not null)
        {
            return AccentBrush;
        }

        var color = ResolveBatteryColor(CurrentPercent, IsCharging, LowThreshold);
        var brush = new SolidColorBrush(color);
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    public static Color ResolveBatteryColor(int? percent, bool isCharging, int lowThreshold)
    {
        if (isCharging)
        {
            return Color.FromRgb(22, 163, 74);
        }

        if (percent is null or < 0)
        {
            return Color.FromRgb(107, 114, 128);
        }

        if (percent <= lowThreshold)
        {
            return Color.FromRgb(220, 38, 38);
        }

        if (percent <= Math.Min(100, lowThreshold + 12))
        {
            return Color.FromRgb(217, 119, 6);
        }

        return Color.FromRgb(22, 163, 74);
    }
}
