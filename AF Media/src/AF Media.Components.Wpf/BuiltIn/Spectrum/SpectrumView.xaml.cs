using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Components.BuiltIn.Audio;

namespace AFMedia.Components.Wpf.BuiltIn.Spectrum;

public partial class SpectrumView : UserControl
{
    public SpectrumView() => InitializeComponent();
}

public sealed class SpectrumBars : FrameworkElement
{
    private readonly float[] _values = new float[SpectrumSettings.MaximumBandCount];
    private readonly float[] _pendingValues = new float[SpectrumSettings.MaximumBandCount];
    private readonly DispatcherTimer _pendingRenderTimer;
    private long _lastRenderTick;
    private bool _hasPendingValues;

    public SpectrumBars()
    {
        _pendingRenderTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher);
        _pendingRenderTimer.Tick += OnPendingRenderTimerTick;
        Unloaded += OnUnloaded;
    }

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<float>), typeof(SpectrumBars),
        new FrameworkPropertyMetadata(Array.Empty<float>(), OnValuesChanged));
    public static readonly DependencyProperty ValuesRevisionProperty = DependencyProperty.Register(
        nameof(ValuesRevision), typeof(int), typeof(SpectrumBars),
        new FrameworkPropertyMetadata(0, OnValuesRevisionChanged));
    public static readonly DependencyProperty BandCountProperty = DependencyProperty.Register(
        nameof(BandCount), typeof(int), typeof(SpectrumBars), new FrameworkPropertyMetadata(SpectrumSettings.DefaultBandCount, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RefreshRateHzProperty = DependencyProperty.Register(
        nameof(RefreshRateHz), typeof(int), typeof(SpectrumBars), new PropertyMetadata(20));
    public static readonly DependencyProperty SensitivityPercentProperty = DependencyProperty.Register(
        nameof(SensitivityPercent), typeof(int), typeof(SpectrumBars), new FrameworkPropertyMetadata(100, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BarBrushProperty = DependencyProperty.Register(
        nameof(BarBrush), typeof(Brush), typeof(SpectrumBars), new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<float> Values { get => (IReadOnlyList<float>)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public int ValuesRevision { get => (int)GetValue(ValuesRevisionProperty); set => SetValue(ValuesRevisionProperty, value); }
    public int BandCount { get => (int)GetValue(BandCountProperty); set => SetValue(BandCountProperty, value); }
    public int RefreshRateHz { get => (int)GetValue(RefreshRateHzProperty); set => SetValue(RefreshRateHzProperty, value); }
    public int SensitivityPercent { get => (int)GetValue(SensitivityPercentProperty); set => SetValue(SensitivityPercentProperty, value); }
    public Brush BarBrush { get => (Brush)GetValue(BarBrushProperty); set => SetValue(BarBrushProperty, value); }

    private static void OnValuesChanged(DependencyObject target, DependencyPropertyChangedEventArgs args) =>
        ((SpectrumBars)target).UpdateValues(args.NewValue as IReadOnlyList<float> ?? Array.Empty<float>());

    private static void OnValuesRevisionChanged(DependencyObject target, DependencyPropertyChangedEventArgs args) =>
        ((SpectrumBars)target).UpdateValues(((SpectrumBars)target).Values);

    private void UpdateValues(IReadOnlyList<float> values)
    {
        var refreshRate = Math.Clamp(RefreshRateHz, 5, 30);
        var now = Environment.TickCount64;
        var count = Math.Min(values.Count, _pendingValues.Length);
        var hasSignal = false;
        for (var index = 0; index < _pendingValues.Length; index++)
        {
            var value = index < count
                ? Math.Clamp(values[index] * SensitivityPercent / 100f, 0, 1)
                : 0;
            _pendingValues[index] = value;
            hasSignal |= value > 0;
        }

        // 静音清屏不受节流限制；连续静音则跳过冗余绘制。
        if (!hasSignal)
        {
            _pendingRenderTimer.Stop();
            _hasPendingValues = false;
            if (Array.Exists(_values, value => value > 0))
            {
                Array.Clear(_values);
                _lastRenderTick = now;
                InvalidateVisual();
            }

            return;
        }

        _hasPendingValues = true;
        var interval = 1_000 / refreshRate;
        var elapsed = now - _lastRenderTick;
        if (elapsed >= interval)
        {
            ApplyPendingValues(now);
            return;
        }

        _pendingRenderTimer.Stop();
        _pendingRenderTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, interval - elapsed));
        _pendingRenderTimer.Start();
    }

    private void OnPendingRenderTimerTick(object? sender, EventArgs args)
    {
        _pendingRenderTimer.Stop();
        if (!_hasPendingValues)
        {
            return;
        }

        var now = Environment.TickCount64;
        var interval = 1_000 / Math.Clamp(RefreshRateHz, 5, 30);
        var elapsed = now - _lastRenderTick;
        if (elapsed < interval)
        {
            _pendingRenderTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, interval - elapsed));
            _pendingRenderTimer.Start();
            return;
        }

        ApplyPendingValues(now);
    }

    private void ApplyPendingValues(long now)
    {
        Array.Copy(_pendingValues, _values, _values.Length);
        _hasPendingValues = false;
        _lastRenderTick = now;
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _pendingRenderTimer.Stop();
        _hasPendingValues = false;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var count = Math.Clamp(BandCount, 1, _values.Length);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;

        var horizontalPadding = Math.Min(4.0, Math.Max(0.0, (width - count * 1.2) / 2.0));
        var usableWidth = Math.Max(1.0, width - horizontalPadding * 2.0);
        var gap = count > 1 ? Math.Min(3.0, usableWidth / (2.2 * count)) : 0.0;
        var barWidth = Math.Min(3.2, Math.Max(0.5, (usableWidth - gap * (count - 1)) / count));
        if (count > 1 && barWidth * count + gap * (count - 1) < usableWidth)
        {
            gap = Math.Min(3.6, (usableWidth - barWidth * count) / (count - 1));
        }

        var totalWidth = barWidth * count + gap * Math.Max(0, count - 1);
        var startX = Math.Max(0.0, (width - totalWidth) / 2.0);
        var verticalPadding = Math.Clamp(Math.Round(height * 0.2), 3.0, 8.0);
        var minimumBarHeight = Math.Min(3.0, height);
        var maxBarHeight = Math.Max(minimumBarHeight, Math.Min(height - verticalPadding * 2.0, 22.0));
        var radius = barWidth / 2.0;
        for (var index = 0; index < count; index++)
        {
            var barHeight = minimumBarHeight + Math.Sqrt(_values[index]) * (maxBarHeight - minimumBarHeight);
            var bounds = new Rect(startX + index * (barWidth + gap), (height - barHeight) / 2.0, barWidth, barHeight);
            drawingContext.DrawRoundedRectangle(BarBrush, null, bounds, radius, radius);
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(Math.Min(88, availableSize.Width), 24);
}
