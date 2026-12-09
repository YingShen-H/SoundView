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
    private const double MicroCenter = 20;
    private const double MicroSegmentWidth = 2.35;
    private const double MicroPitch = 3.35;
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
            SetClip(_signalClip!, signalEnd, 26);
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

        _signalSegments!.StrokeThickness = isLed ? LedSegmentWidth : 2;
        _signalSegments.Data = CreateSegmentGeometry(width, isLed);
        _signalSegments.Width = width;
        if (isLed)
        {
            _inactiveSegments.StrokeThickness = _selectedSegments.StrokeThickness = LedSegmentWidth;
            // WinUI tracks native realization independently for each Shape.
            _inactiveSegments.Data = CreateSegmentGeometry(width, isLed: true);
            _selectedSegments.Data = CreateSegmentGeometry(width, isLed: true);
            _inactiveSegments.Width = _selectedSegments.Width = width;
        }
    }

    private static GeometryGroup CreateSegmentGeometry(double width, bool isLed)
    {
        var widthPerSegment = isLed ? LedSegmentWidth : MicroSegmentWidth;
        var pitch = isLed ? LedPitch : MicroPitch;
        var geometry = new GeometryGroup();
        for (var offset = 0d; offset + widthPerSegment <= width; offset += pitch)
        {
            var center = offset + widthPerSegment / 2;
            var start = isLed ? new Point(center, TrackCenter - 2.5) : new Point(offset + 1, MicroCenter);
            var end = isLed ? new Point(center, TrackCenter + 2.5) : new Point(offset + widthPerSegment - 1, MicroCenter);
            geometry.Children.Add(new LineGeometry { StartPoint = start, EndPoint = end });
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
