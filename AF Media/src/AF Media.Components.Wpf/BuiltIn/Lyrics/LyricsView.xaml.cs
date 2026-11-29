using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using AFMedia.Components.BuiltIn.Media;

namespace AFMedia.Components.Wpf.BuiltIn.Lyrics;

public partial class LyricsView : UserControl
{
    // The planar arc keeps every glyph on one horizontal baseline.  Depth is
    // expressed through the center scale/opacity gradient rather than glyph
    // rotation or vertical displacement.
    private const double ArcPaddingDip = 3;
    private const double ArcEdgeScale = 0.68;
    private const double ArcCenterScale = 1.18;
    private const double ArcEdgeOpacity = 0.48;

    private sealed class ArcGlyph
    {
        public required TextBlock StandardTextBlock { get; init; }
        public required TextBlock FloatingTextBlock { get; init; }
        public double CenterX { get; init; }
    }

    private LyricsViewModel? _viewModel;
    private bool _rendering;
    private double _textWidth;
    private double _arcTextWidth;
    private bool _wasScrollable;
    private readonly List<ArcGlyph> _arcGlyphs = [];
    private BitmapSource? _pendingSnapshot;
    private int _transitionGeneration;
    private readonly LinearGradientBrush _edgeMask = new(
        new GradientStopCollection
        {
            new(Colors.White, 0), new(Colors.White, 0.1),
            new(Colors.White, 0.9), new(Colors.White, 1)
        }, new Point(0, 0), new Point(1, 0));
    private readonly LinearGradientBrush _highlightMask = new(
        new GradientStopCollection
        {
            new(Colors.White, 0), new(Colors.White, 0),
            new(Colors.Transparent, 1), new(Colors.Transparent, 1)
        }, new Point(0, 0), new Point(1, 0));

    internal static Size ResolveSnapshotDipSize(BitmapSource snapshot, DpiScale dpi)
    {
        var scaleX = Math.Max(dpi.DpiScaleX, 0.01);
        var scaleY = Math.Max(dpi.DpiScaleY, 0.01);
        return new Size(
            snapshot.PixelWidth / scaleX,
            snapshot.PixelHeight / scaleY);
    }

    public LyricsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => { ResetTransition(); RefreshTextLayout(); };
        PrimaryViewport.SizeChanged += (_, _) => RefreshTextLayout();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) ResetTransition();
            UpdateRendering();
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Detach(e.OldValue as LyricsViewModel);
        Attach(e.NewValue as LyricsViewModel);
    }

    private void Attach(LyricsViewModel? viewModel)
    {
        _viewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanging += OnViewModelPropertyChanging;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
        RefreshTextLayout();
    }

    private void Detach(LyricsViewModel? viewModel)
    {
        StopRendering();
        ResetTransition();
        if (viewModel is not null)
        {
            viewModel.PropertyChanging -= OnViewModelPropertyChanging;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }
        if (ReferenceEquals(_viewModel, viewModel))
        {
            _viewModel = null;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            Attach(DataContext as LyricsViewModel);
        }
        RefreshTextLayout();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Detach(_viewModel);

    private void OnViewModelPropertyChanging(object? sender, PropertyChangingEventArgs e)
    {
        if (_pendingSnapshot is not null || !IsLoaded || !IsVisible ||
            _viewModel is not { ScrollEnabled: true } ||
            e.PropertyName is not (nameof(LyricsViewModel.PreviousText) or
                nameof(LyricsViewModel.PrimaryText) or
                nameof(LyricsViewModel.SecondaryText) or nameof(LyricsViewModel.HasLyrics)))
        {
            return;
        }
        // 在绑定替换旧文字前保存当前画面；连续换句时也包含正在淡出的那一层。
        var dpi = VisualTreeHelper.GetDpi(this);
        var width = (int)Math.Ceiling(LyricsHost.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(LyricsHost.ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0) return;
        var snapshot = new RenderTargetBitmap(width, height,
            96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        snapshot.Render(LyricsHost);
        snapshot.Freeze();
        _pendingSnapshot = snapshot;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LyricsViewModel.PlaybackRevision))
        {
            if (_wasScrollable != _viewModel?.ScrollEnabled)
            {
                RefreshTextLayout();
            }
            UpdateScroll();
            UpdateRendering();
            return;
        }
        if (e.PropertyName != nameof(LyricsViewModel.ContentRevision) || _viewModel is null)
        {
            return;
        }
        RefreshTextLayout();
        var snapshot = _pendingSnapshot;
        ResetTransition();
        if (snapshot is null)
        {
            return;
        }

        var duration = TimeSpan.FromMilliseconds(220);
        OutgoingLyrics.Source = snapshot;
        var snapshotDipSize = ResolveSnapshotDipSize(snapshot, VisualTreeHelper.GetDpi(this));
        OutgoingLyrics.Width = snapshotDipSize.Width;
        OutgoingLyrics.Height = snapshotDipSize.Height;
        OutgoingLyrics.Visibility = Visibility.Visible;
        var generation = _transitionGeneration;
        var fadeOut = new DoubleAnimation(1, 0, duration)
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        fadeOut.Completed += (_, _) =>
        {
            if (generation == _transitionGeneration) ResetTransition();
        };
        OutgoingLyrics.BeginAnimation(OpacityProperty, fadeOut);
        LyricsContent.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0, 1, duration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
            });

        if (_viewModel.Settings.Transition != LyricsTransitionKind.SlideUp ||
            LyricsContent.RenderTransform is not TranslateTransform transform)
        {
            return;
        }

        transform.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(8, 0, duration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
    }

    private void ResetTransition()
    {
        _transitionGeneration++;
        _pendingSnapshot = null;
        OutgoingLyrics.BeginAnimation(OpacityProperty, null);
        OutgoingLyrics.Source = null;
        OutgoingLyrics.Visibility = Visibility.Collapsed;
        LyricsContent.BeginAnimation(OpacityProperty, null);
        LyricsContent.Opacity = 1;
        if (LyricsContent.RenderTransform is TranslateTransform transform)
        {
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            transform.Y = 0;
        }
    }

    private void RefreshTextLayout()
    {
        if (_viewModel is null)
        {
            return;
        }
        _wasScrollable = _viewModel.ScrollEnabled;
        var floating = _viewModel.IsFloatingThreeLine;
        var arc = _viewModel.Settings.EnableArcScroll;
        StandardLyricsContent.Visibility = floating ? Visibility.Collapsed : Visibility.Visible;
        FloatingLyricsContent.Visibility = floating ? Visibility.Visible : Visibility.Collapsed;
        PrimaryTextBlock.SetResourceReference(TextBlock.ForegroundProperty,
            _wasScrollable ? "TaskbarSecondaryTextBrush" : "TaskbarPrimaryTextBrush");
        FloatingPrimaryTextBlock.SetResourceReference(TextBlock.ForegroundProperty,
            _wasScrollable ? "TaskbarSecondaryTextBrush" : "TaskbarPrimaryTextBrush");
        var showHighlight = !arc && _wasScrollable;
        HighlightTextBlock.Visibility = showHighlight ? Visibility.Visible : Visibility.Collapsed;
        FloatingHighlightTextBlock.Visibility = showHighlight ? Visibility.Visible : Visibility.Collapsed;
        PrimaryTextBlock.Visibility = arc ? Visibility.Collapsed : Visibility.Visible;
        FloatingPrimaryTextBlock.Visibility = arc ? Visibility.Collapsed : Visibility.Visible;
        ArcPrimaryCanvas.Visibility = arc ? Visibility.Visible : Visibility.Collapsed;
        FloatingArcPrimaryCanvas.Visibility = arc ? Visibility.Visible : Visibility.Collapsed;
        if (arc)
        {
            HighlightTextBlock.OpacityMask = null;
            FloatingHighlightTextBlock.OpacityMask = null;
        }
        PrimaryTextBlock.TextTrimming = _wasScrollable ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        var measuredText = new TextBlock
        {
            Text = _viewModel.PrimaryText,
            FontFamily = PrimaryTextBlock.FontFamily,
            FontSize = _viewModel.FontSizeDip,
            FontWeight = PrimaryTextBlock.FontWeight,
            FontStyle = PrimaryTextBlock.FontStyle,
            FontStretch = PrimaryTextBlock.FontStretch,
            Language = PrimaryTextBlock.Language,
            FlowDirection = PrimaryTextBlock.FlowDirection
        };
        measuredText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _textWidth = Math.Ceiling(measuredText.DesiredSize.Width + 1);
        // Canvas 按文本自然宽度排列整句，只由固定视口裁切，避免 Grid 提前裁掉后续字形。
        var primaryHeight = Math.Ceiling(measuredText.DesiredSize.Height + (arc ? ArcPaddingDip * 2 : 0));
        PrimaryViewport.Height = primaryHeight;
        FloatingPrimaryViewport.Height = primaryHeight;
        FloatingLyricsContent.MinHeight = Math.Max(32, Math.Ceiling(measuredText.DesiredSize.Height * 2.5));
        var neighbourOffset = Math.Clamp(Math.Ceiling(_viewModel.FontSizeDip * 1.3), 14, 24);
        FloatingPreviousTextBlock.Margin = new Thickness(0, 0, 0, neighbourOffset);
        FloatingNextTextBlock.Margin = new Thickness(0, neighbourOffset, 0, 0);
        PrimaryTextBlock.Width = !_wasScrollable && PrimaryViewport.ActualWidth > 0
            ? Math.Min(_textWidth, PrimaryViewport.ActualWidth)
            : _textWidth;
        FloatingPrimaryTextBlock.Width = _textWidth;
        RebuildArcGlyphs();
        UpdateScroll();
        UpdateRendering();
    }

    private void RebuildArcGlyphs()
    {
        _arcGlyphs.Clear();
        ArcPrimaryCanvas.Children.Clear();
        FloatingArcPrimaryCanvas.Children.Clear();
        _arcTextWidth = 0;
        if (_viewModel is null || !_viewModel.Settings.EnableArcScroll || string.IsNullOrEmpty(_viewModel.PrimaryText))
        {
            return;
        }

        var cursor = 0d;
        foreach (var character in _viewModel.PrimaryText)
        {
            var text = character.ToString();
            var standard = CreateArcGlyph(text);
            var floating = CreateArcGlyph(text);
            ArcPrimaryCanvas.Children.Add(standard);
            FloatingArcPrimaryCanvas.Children.Add(floating);
            standard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            floating.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var width = Math.Max(1, standard.DesiredSize.Width);
            _arcGlyphs.Add(new ArcGlyph
            {
                StandardTextBlock = standard,
                FloatingTextBlock = floating,
                CenterX = cursor + width / 2
            });
            cursor += width;
        }

        _arcTextWidth = cursor;
    }

    private TextBlock CreateArcGlyph(string text)
    {
        var glyph = new TextBlock
        {
            Text = text,
            FontSize = _viewModel?.FontSizeDip ?? 14,
            FontFamily = PrimaryTextBlock.FontFamily,
            FontWeight = PrimaryTextBlock.FontWeight,
            FontStyle = PrimaryTextBlock.FontStyle,
            FontStretch = PrimaryTextBlock.FontStretch,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "TaskbarPrimaryTextBrush");
        glyph.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return glyph;
    }

    private void UpdateScroll()
    {
        if (_viewModel is not null)
        {
            var now = Environment.TickCount64;
            var viewport = _viewModel.IsFloatingThreeLine ? FloatingPrimaryViewport : PrimaryViewport;
            if (_viewModel.Settings.EnableArcScroll)
            {
                UpdateArcLayout(viewport, now);
                UpdateEdgeMask(0, viewport);
                return;
            }
            var transform = _viewModel.IsFloatingThreeLine
                ? FloatingPrimaryScrollTransform
                : PrimaryScrollTransform;
            transform.X = _viewModel.GetHorizontalOffset(viewport.ActualWidth, _textWidth, now);
            UpdateHighlight(_viewModel.GetLineProgress(now), _viewModel.IsFloatingThreeLine);
            UpdateEdgeMask(transform.X, viewport);
        }
    }

    private void UpdateArcLayout(Grid viewport, long nowTickCount)
    {
        var width = viewport.ActualWidth;
        if (width <= 0 || _arcGlyphs.Count == 0 || _viewModel is null)
        {
            return;
        }

        var floating = _viewModel.IsFloatingThreeLine;
        var offset = _arcTextWidth <= width
            ? (width - _arcTextWidth) / 2
            : _viewModel.GetHorizontalOffset(width, _arcTextWidth, nowTickCount);
        var center = width / 2;
        // A short centered lyric should still show the same center-focused
        // visual bias as a scrolling lyric.  For overflow, keep the focus
        // tied to the visible viewport rather than the full off-screen line.
        var halfSpan = _arcTextWidth <= width
            ? Math.Max(1, _arcTextWidth / 2)
            : Math.Max(1, width / 2);
        var canvasHeight = Math.Max(viewport.ActualHeight, _viewModel.FontSizeDip + ArcPaddingDip * 2);

        foreach (var glyph in _arcGlyphs)
        {
            var textBlock = floating ? glyph.FloatingTextBlock : glyph.StandardTextBlock;
            var x = offset + glyph.CenterX;
            var normalized = Math.Clamp((x - center) / halfSpan, -1, 1);
            var centerWeight = 1 - Math.Abs(normalized);
            var scale = ArcEdgeScale + centerWeight * (ArcCenterScale - ArcEdgeScale);
            var opacity = ArcEdgeOpacity + centerWeight * (1 - ArcEdgeOpacity);
            var y = canvasHeight / 2;
            textBlock.Opacity = opacity;
            textBlock.RenderTransform = new ScaleTransform(scale, scale);
            Canvas.SetLeft(textBlock, x - textBlock.DesiredSize.Width / 2);
            Canvas.SetTop(textBlock, y - textBlock.DesiredSize.Height / 2);
        }
    }

    private void UpdateHighlight(double progress, bool floating)
    {
        if (_viewModel?.Settings.EnableArcScroll == true)
        {
            return;
        }
        var highlight = floating ? FloatingHighlightTextBlock : HighlightTextBlock;
        if (!_wasScrollable || progress >= 1)
        {
            highlight.OpacityMask = null;
            highlight.Opacity = 1;
            return;
        }
        if (progress <= 0)
        {
            highlight.Opacity = 0;
            return;
        }
        highlight.Opacity = 1;
        var halfFade = Math.Min(4 / Math.Max(1, _textWidth), Math.Min(progress, 1 - progress));
        _highlightMask.GradientStops[1].Offset = progress - halfFade;
        _highlightMask.GradientStops[2].Offset = progress + halfFade;
        highlight.OpacityMask = _highlightMask;
    }

    private void UpdateEdgeMask(double offset, Grid viewport)
    {
        var width = viewport.ActualWidth;
        var overflow = _textWidth - width;
        if (_viewModel?.Settings.EnableArcScroll == true || !_wasScrollable || overflow <= 0 || width <= 0)
        {
            viewport.OpacityMask = null;
            return;
        }
        var fadeWidth = Math.Min(width / 4, Math.Clamp(_viewModel!.FontSizeDip * 0.8, 8, 16));
        _edgeMask.GradientStops[1].Offset = fadeWidth / width;
        _edgeMask.GradientStops[2].Offset = 1 - fadeWidth / width;
        // 首尾剩余距离减小时逐步取消对应渐隐，停留时首字、末字完全清晰。
        _edgeMask.GradientStops[0].Color = Color.FromArgb(
            (byte)Math.Round(255 * (1 - Math.Clamp(-offset / fadeWidth, 0, 1))), 255, 255, 255);
        _edgeMask.GradientStops[3].Color = Color.FromArgb(
            (byte)Math.Round(255 * (1 - Math.Clamp((overflow + offset) / fadeWidth, 0, 1))), 255, 255, 255);
        viewport.OpacityMask = _edgeMask;
    }

    private void UpdateRendering()
    {
        var shouldRender = IsLoaded && IsVisible && _viewModel is { ScrollEnabled: true, IsPlaying: true } &&
            PrimaryViewport.ActualWidth > 0;
        if (shouldRender)
        {
            var now = Environment.TickCount64;
            shouldRender = _viewModel!.GetLineProgress(now) < 1;
        }
        if (shouldRender && !_rendering)
        {
            CompositionTarget.Rendering += OnRendering;
            _rendering = true;
        }
        else if (!shouldRender)
        {
            StopRendering();
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        UpdateScroll();
        UpdateRendering();
    }

    private void StopRendering()
    {
        if (_rendering)
        {
            CompositionTarget.Rendering -= OnRendering;
            _rendering = false;
        }
    }
}
