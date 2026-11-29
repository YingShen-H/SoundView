using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using SoundView.App.Services;

namespace SoundView.App.Controls;

/// <summary>
/// Slider whose value controls the actual volume and whose activity properties
/// drive the decorative audio activity meter in the template. The meter is driven
/// only by the current peak value; there is no independent always-running sweep.
/// </summary>
public sealed class AudioLevelSlider : Slider
{
    public static readonly DependencyProperty PeakLevelProperty = DependencyProperty.Register(
        nameof(PeakLevel), typeof(double), typeof(AudioLevelSlider),
        new PropertyMetadata(0d, OnActivityInputChanged));

    public static readonly DependencyProperty ActivityLevelProperty = DependencyProperty.Register(
        nameof(ActivityLevel), typeof(double), typeof(AudioLevelSlider),
        new PropertyMetadata(0d));

    public static readonly DependencyProperty ActivityOpacityProperty = DependencyProperty.Register(
        nameof(ActivityOpacity), typeof(double), typeof(AudioLevelSlider),
        new PropertyMetadata(0d));

    public static readonly DependencyProperty ActivityHaloOpacityProperty = DependencyProperty.Register(
        nameof(ActivityHaloOpacity), typeof(double), typeof(AudioLevelSlider),
        new PropertyMetadata(0d));

    public static readonly DependencyProperty ActivityWidthProperty = DependencyProperty.Register(
        nameof(ActivityWidth), typeof(double), typeof(AudioLevelSlider),
        new PropertyMetadata(0d));

    private bool _isLoaded;
    private double _lastLevel = -1;
    private Border? _activityTrack;
    private Border? _activityHalo;
    private bool _activityDiagnosticLogged;

    public AudioLevelSlider()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ValueChanged += OnValueChanged;
        SizeChanged += OnSizeChanged;
    }

    public double PeakLevel
    {
        get => (double)GetValue(PeakLevelProperty);
        set => SetValue(PeakLevelProperty, value);
    }

    public double ActivityLevel
    {
        get => (double)GetValue(ActivityLevelProperty);
        private set => SetValue(ActivityLevelProperty, value);
    }

    public double ActivityOpacity
    {
        get => (double)GetValue(ActivityOpacityProperty);
        private set => SetValue(ActivityOpacityProperty, value);
    }

    public double ActivityHaloOpacity
    {
        get => (double)GetValue(ActivityHaloOpacityProperty);
        private set => SetValue(ActivityHaloOpacityProperty, value);
    }

    public double ActivityWidth
    {
        get => (double)GetValue(ActivityWidthProperty);
        private set => SetValue(ActivityWidthProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        _activityTrack = null;
        _activityHalo = null;
        base.OnApplyTemplate();
        CaptureActivityTemplateParts();
        _lastLevel = -1;
        _activityDiagnosticLogged = false;
        UpdateActivityVisuals();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _isLoaded = true;
        _lastLevel = -1;
        _activityDiagnosticLogged = false;
        CaptureActivityTemplateParts();
        UpdateActivityVisuals();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _isLoaded = false;
        _lastLevel = -1;
        ActivityLevel = 0;
        ActivityOpacity = 0;
        ActivityHaloOpacity = 0;
        _activityTrack = null;
        _activityHalo = null;
        ActivityWidth = 0;
    }

    private void OnValueChanged(object sender, RangeBaseValueChangedEventArgs args) =>
        UpdateActivityVisuals();

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) =>
        UpdateActivityWidth();

    private static void OnActivityInputChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args) =>
        ((AudioLevelSlider)sender).UpdateActivityVisuals();

    private void UpdateActivityVisuals()
    {
        if (!_isLoaded)
        {
            return;
        }

        var peak = double.IsFinite(PeakLevel) ? Math.Clamp(PeakLevel, 0, 1) : 0;
        var volume = Maximum > Minimum ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1) : 0;
        // A session's raw meter precedes its volume control. Keep activity inside
        // the selected volume range, as in EarTrumpet, including while dragging.
        var level = peak * volume;
        if (level == _lastLevel || (level != 0 && Math.Abs(level - _lastLevel) < 0.001))
        {
            return;
        }

        _lastLevel = level;
        ActivityLevel = level;
        ActivityOpacity = level > 0 ? 0.62 + level * 0.38 : 0;
        ActivityHaloOpacity = level > 0 ? 0.16 + level * 0.22 : 0;
        ApplyActivityTemplateValues(level);
    }

    private void UpdateActivityWidth()
    {
        if (!_isLoaded)
        {
            return;
        }

        var level = double.IsFinite(ActivityLevel) ? Math.Clamp(ActivityLevel, 0, 1) : 0;
        ActivityWidth = CalculateActivityWidth(level);
    }

    private double CalculateActivityWidth(double level)
    {
        var availableWidth = Math.Max(0, ActualWidth - Padding.Left - Padding.Right);
        return availableWidth * level;
    }

    private void ApplyActivityTemplateValues(double level)
    {
        try
        {
            CaptureActivityTemplateParts();
            ActivityWidth = CalculateActivityWidth(level);
            if (_activityTrack is not null)
            {
                _activityTrack.Opacity = ActivityOpacity;
            }

            if (_activityHalo is not null)
            {
                _activityHalo.Opacity = ActivityHaloOpacity;
            }

            if (!_activityDiagnosticLogged && level > 0.02d)
            {
                _activityDiagnosticLogged = true;
                DiagnosticsLogService.Write(
                    "audio-activity-slider",
                    details: $"Width={ActualWidth:F1};ActivityWidth={ActivityWidth:F1};Level={level:F3};Track={_activityTrack is not null};Halo={_activityHalo is not null}");
            }

        }
        catch (Exception)
        {
            // A recycled template can invalidate its WinUI wrappers. Clear the
            // references and let the next template application reacquire them.
            _activityTrack = null;
            _activityHalo = null;
        }
    }

    private void CaptureActivityTemplateParts()
    {
        _activityTrack ??= GetTemplateChild("AudioActivityTrack") as Border;
        _activityHalo ??= GetTemplateChild("AudioActivityHalo") as Border;
    }
}
