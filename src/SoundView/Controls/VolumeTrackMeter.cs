using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using SoundView.Core.Configuration;
using Windows.Foundation;

namespace SoundView.App.Controls;

/// <summary>Draws the optional volume tracks without participating in slider input or layout.</summary>
public sealed class VolumeTrackMeter : Canvas
{
    public static readonly DependencyProperty TrackBrushProperty =
        RegisterBrush(nameof(TrackBrush));

    public static readonly DependencyProperty FillBrushProperty =
        RegisterBrush(nameof(FillBrush));

    public static readonly DependencyProperty ActivityBrushProperty =
        RegisterBrush(nameof(ActivityBrush));

    private const double TrackHeight = 6;
    private const double TrackCenter = 13;
    private const double MicroCenter = 20.5;
    private const double MicroSegmentWidth = 2.5;
    private const double MicroPitch = 5.35;
    private const double MicroMinimumLineLength = 0.25;
    private const double MicroHeightRange = 4.9;
    private const double LedSegmentWidth = 3;
    private const double LedPitch = 5;

    private Border? _rail;
    private Border? _fill;
    private Path? _inactiveSegments;
    private Path? _selectedSegments;
    private Path? _signalSegments;
    private RectangleGeometry? _fillClip;
    private RectangleGeometry? _selectedClip;
    private RectangleGeometry? _signalClip;
    private readonly List<LineGeometry> _microSegments = [];
    private VolumeTrackStyle _style;
    private double _volume;
    private double _peak;
    private double _thumbWidth;
    private double _lastGeometryWidth = -1;

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? FillBrush
    {
        get => (Brush?)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public Brush? ActivityBrush
    {
        get => (Brush?)GetValue(ActivityBrushProperty);
        set => SetValue(ActivityBrushProperty, value);
    }

    public VolumeTrackMeter()
    {
        SizeChanged += (_, _) => Draw();
    }

    internal void Update(VolumeTrackStyle style, double volume, double peak, double thumbWidth)
    {
        var styleChanged = _style != style;
        _style = style;
        _volume = volume;
        _peak = peak;
        _thumbWidth = thumbWidth;
        if (styleChanged)
        {
            _lastGeometryWidth = -1;
        }

        if (style == VolumeTrackStyle.Classic)
        {
            Visibility = Visibility.Collapsed;
            return;
        }

        EnsureLayers();
        Visibility = Visibility.Visible;
        Draw();
    }

    private void EnsureLayers()
    {
        if (_rail is not null)
        {
            return;
        }

        _fillClip = new RectangleGeometry();
        _selectedClip = new RectangleGeometry();
        _signalClip = new RectangleGeometry();
        _rail = new Border { Height = TrackHeight, CornerRadius = new CornerRadius(TrackHeight / 2) };
        _fill = new Border
        {
            Height = TrackHeight,
            CornerRadius = new CornerRadius(TrackHeight / 2),
            Clip = _fillClip,
        };
        _inactiveSegments = CreateSegmentPath();
        _selectedSegments = CreateSegmentPath(_selectedClip);
        _selectedSegments.Opacity = 0.65;
        _signalSegments = CreateSegmentPath(_signalClip);
        SetTop(_rail, TrackCenter - TrackHeight / 2);
        SetTop(_fill, TrackCenter - TrackHeight / 2);
        Children.Add(_rail);
        Children.Add(_fill);
        Children.Add(_inactiveSegments);
        Children.Add(_selectedSegments);
        Children.Add(_signalSegments);
        UpdateBrushes();
    }

    private void Draw()
    {
        var width = ActualWidth;
        if (_style == VolumeTrackStyle.Classic || _rail is null || width <= 0)
        {
            return;
        }

        var isLed = _style == VolumeTrackStyle.SegmentedLed;
        if (width != _lastGeometryWidth)
        {
            BuildGeometry(width, isLed);
            _lastGeometryWidth = width;
        }

        // The native Slider reserves half the thumb on each side of its travel.
        var halfThumb = Math.Min(width, _thumbWidth) / 2;
        var faderEnd = _volume <= 0 ? 0 : halfThumb + (width - 2 * halfThumb) * _volume;
        var signalEnd = faderEnd * _peak;
        if (isLed)
        {
            SetClip(_selectedClip!, CompleteSegments(faderEnd), 26);
            SetClip(_signalClip!, CompleteSegments(signalEnd), 26);
        }
        else
        {
            SetClip(_fillClip!, faderEnd, TrackHeight);
            DrawMicroWave(signalEnd);
        }
    }

    private void BuildGeometry(double width, bool isLed)
    {
        _rail!.Width = width;
        _fill!.Width = width;
        var railVisibility = isLed ? Visibility.Collapsed : Visibility.Visible;
        var segmentsVisibility = isLed ? Visibility.Visible : Visibility.Collapsed;
        _rail.Visibility = railVisibility;
        _fill.Visibility = railVisibility;
        _inactiveSegments!.Visibility = segmentsVisibility;
        _selectedSegments!.Visibility = segmentsVisibility;

        _signalSegments!.Width = width;
        _microSegments.Clear();
        if (isLed)
        {
            _signalSegments.StrokeThickness = LedSegmentWidth;
            _signalSegments.Data = CreateLedGeometry(width);
            _inactiveSegments.StrokeThickness = _selectedSegments.StrokeThickness = LedSegmentWidth;
            // WinUI tracks native realization independently for each Shape.
            _inactiveSegments.Data = CreateLedGeometry(width);
            _selectedSegments.Data = CreateLedGeometry(width);
            _inactiveSegments.Width = _selectedSegments.Width = width;
        }
        else
        {
            _signalSegments.StrokeThickness = MicroSegmentWidth;
            _signalSegments.Data = CreateMicroGeometry(width);
        }
    }

    private GeometryGroup CreateMicroGeometry(double width)
    {
        var geometry = new GeometryGroup();
        for (var offset = 0d; offset + MicroSegmentWidth <= width; offset += MicroPitch)
        {
            var x = offset + MicroSegmentWidth / 2;
            var halfLength = MicroMinimumLineLength / 2;
            var segment = new LineGeometry
            {
                StartPoint = new Point(x, MicroCenter - halfLength),
                EndPoint = new Point(x, MicroCenter + halfLength),
            };

            geometry.Children.Add(segment);
            _microSegments.Add(segment);
        }

        return geometry;
    }

    private void DrawMicroWave(double signalEnd)
    {
        var visibleCount = Math.Min(
            _microSegments.Count,
            (int)Math.Floor((signalEnd + MicroPitch - MicroSegmentWidth) / MicroPitch));
        if (visibleCount == 0)
        {
            SetClip(_signalClip!, 0, 26);
            return;
        }

        var extent = (visibleCount - 1) * MicroPitch + MicroSegmentWidth;
        var amplitude = MicroHeightRange * Math.Clamp((_peak - 0.08) / 0.54, 0, 1);
        var firstCrest = 0.34 + 0.10 * (_peak - 0.5);
        var secondCrest = 0.68 - 0.08 * (_peak - 0.5);

        // Use the live peak to shape the wave within the lit part of the meter.
        // Reuse the same lines so the gradient stays anchored to the full track.
        for (var i = 0; i < visibleCount; i++)
        {
            var x = i * MicroPitch + MicroSegmentWidth / 2;
            var position = x / extent;
            var crest = Math.Max(
                MicroCrest(position, firstCrest, 0.24),
                0.65 * MicroCrest(position, secondCrest, 0.18));
            var variation = 0.82 + 0.18 * Math.Cos(i * 0.86 - _peak * 4);
            var growth = Math.Round(amplitude * crest * variation * 2) / 2;
            var halfLength = (MicroMinimumLineLength + growth) / 2;
            var top = MicroCenter - halfLength;
            var segment = _microSegments[i];
            if (segment.StartPoint.Y != top)
            {
                segment.StartPoint = new Point(x, top);
                segment.EndPoint = new Point(x, MicroCenter + halfLength);
            }
        }

        SetClip(_signalClip!, extent, 26);
    }

    private static double MicroCrest(double position, double center, double radius)
    {
        var distance = Math.Max(0, 1 - Math.Abs(position - center) / radius);
        return distance * distance * (3 - 2 * distance);
    }

    private static GeometryGroup CreateLedGeometry(double width)
    {
        var geometry = new GeometryGroup();
        for (var offset = 0d; offset + LedSegmentWidth <= width; offset += LedPitch)
        {
            var center = offset + LedSegmentWidth / 2;
            geometry.Children.Add(new LineGeometry
            {
                StartPoint = new Point(center, TrackCenter - 2.5),
                EndPoint = new Point(center, TrackCenter + 2.5),
            });
        }

        return geometry;
    }

    private static DependencyProperty RegisterBrush(string name) =>
        DependencyProperty.Register(name, typeof(Brush), typeof(VolumeTrackMeter),
            new PropertyMetadata(null, (sender, _) => ((VolumeTrackMeter)sender).UpdateBrushes()));

    private void UpdateBrushes()
    {
        if (_rail is null)
        {
            return;
        }

        _rail.Background = TrackBrush;
        _inactiveSegments!.Stroke = TrackBrush;
        _fill!.Background = FillBrush;
        _selectedSegments!.Stroke = FillBrush;
        _signalSegments!.Stroke = ActivityBrush;
    }

    private static double CompleteSegments(double extent)
    {
        var count = Math.Floor((extent + LedPitch - LedSegmentWidth) / LedPitch);
        return count > 0 ? (count - 1) * LedPitch + LedSegmentWidth : 0;
    }

    private static void SetClip(RectangleGeometry clip, double width, double height)
    {
        if (clip.Rect.Width != width || clip.Rect.Height != height)
        {
            clip.Rect = new Rect(0, 0, width, height);
        }
    }

    private static Path CreateSegmentPath(RectangleGeometry? clip = null) => new()
    {
        Height = 26,
        Stretch = Stretch.None,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        Clip = clip,
    };
}
