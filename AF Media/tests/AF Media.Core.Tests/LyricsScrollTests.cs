using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.Wpf.BuiltIn.Lyrics;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LyricsScrollTests
{
    [TestMethod]
    public void ShortLyricsStayCenteredAndPreviewDoesNotAdvance()
    {
        var model = CreateModel();
        model.SetPlaybackProgress(4, 8, true, false);
        Assert.AreEqual(50d, model.GetHorizontalOffset(200, 100, long.MaxValue));
        Assert.AreEqual(0d, model.GetHorizontalOffset(100, 200, long.MaxValue));
    }

    [TestMethod]
    public void LongLyricsHoldAtStartThenReachTailBeforeNextLine()
    {
        var model = CreateModel();
        model.SetPlaybackProgress(0.4, 8, false, true);
        Assert.AreEqual(0d, model.GetHorizontalOffset(100, 200, Environment.TickCount64));
        model.SetPlaybackProgress(4.1, 8, false, true);
        Assert.AreEqual(-52.5d, model.GetHorizontalOffset(100, 200, Environment.TickCount64), 0.001);
        model.SetPlaybackProgress(7.8, 8, false, true);
        Assert.AreEqual(-100d, model.GetHorizontalOffset(100, 200, Environment.TickCount64));
    }

    [TestMethod]
    public void PauseFreezesScrollAndSeekingUsesNewPosition()
    {
        var model = CreateModel();
        model.SetPlaybackProgress(4.1, 8, false, true);
        var offset = model.GetHorizontalOffset(100, 200, Environment.TickCount64);
        Assert.AreEqual(offset, model.GetHorizontalOffset(100, 200, long.MaxValue));
        model.SetPlaybackProgress(0, 8, false, true);
        Assert.AreEqual(0d, model.GetHorizontalOffset(100, 200, long.MaxValue));
        model.SetPlaybackProgress(7.9, 8, false, true);
        Assert.AreEqual(-100d, model.GetHorizontalOffset(100, 200, long.MaxValue));
    }

    [TestMethod]
    public void PlayingInterpolatesBetweenSnapshotsWithoutRestartingContentAnimation()
    {
        var model = CreateModel();
        var revision = model.ContentRevision;
        model.SetPlaybackProgress(3, 8, true, true);
        var now = Environment.TickCount64;
        var first = model.GetHorizontalOffset(100, 200, now);
        var later = model.GetHorizontalOffset(100, 200, now + 1000);
        Assert.IsLessThan(first, later);
        Assert.AreEqual(revision, model.ContentRevision);
    }

    [TestMethod]
    public void VeryLongBriefLyricsKeepHighlightVisibleAndMissingEndUsesFallback()
    {
        var model = CreateModel();
        model.SetPlaybackProgress(1, 2, false, true);
        Assert.AreEqual(-950d, model.GetHorizontalOffset(100, 2000, 0), 0.001);
        model.SetPlaybackProgress(4.1, 0, false, true);
        Assert.AreEqual(-52.5d, model.GetHorizontalOffset(100, 200, 0), 0.001);
        model.SetContent("title", "artist", false);
        model.SetPlaybackProgress(4.1, 8, true, true);
        Assert.AreEqual(0d, model.GetHorizontalOffset(100, 200, long.MaxValue));
    }

    [STATestMethod]
    public void RealViewDisplaysFullLongTextMovesOnlyPrimaryAndCentersShortText()
    {
        var model = CreateModel();
        model.SetContent("这是一句超过组件宽度的完整歌词，用于验证横向滚动时没有省略号且下一句保持静止", "下一句", true);
        model.SetPlaybackProgress(4, 8, false, true);
        var view = new LyricsView { DataContext = model, Width = 160 };
        view.Measure(new Size(160, 100));
        view.Arrange(new Rect(0, 0, 160, 100));
        view.UpdateLayout();
        var primary = (TextBlock)view.FindName("PrimaryTextBlock");
        var scroll = (TranslateTransform)view.FindName("PrimaryScrollTransform");
        Assert.AreEqual(TextTrimming.None, primary.TextTrimming);
        Assert.AreEqual(model.PrimaryText, primary.Text, "Scrolling must retain the entire lyric string.");
        Assert.IsGreaterThan(160d, primary.ActualWidth);
        var measured = new TextBlock
        {
            Text = model.PrimaryText, FontSize = primary.FontSize, FontFamily = primary.FontFamily,
            FontWeight = primary.FontWeight
        };
        measured.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var fullTextWidth = measured.DesiredSize.Width;
        Assert.IsGreaterThanOrEqualTo(fullTextWidth, primary.Width,
            "The scrolling text element must be at least as wide as WPF measures the full rendered lyric.");
        Assert.IsLessThan(0d, scroll.X);

        model.SetContent("短句", "下一句", true);
        view.UpdateLayout();
        Assert.AreEqual((160 - primary.Width) / 2, scroll.X, 0.01);
        model.SetPlaybackProgress(4, 8, true, false);
        Assert.AreEqual(TextTrimming.CharacterEllipsis, primary.TextTrimming);
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
    }

    private static LyricsViewModel CreateModel()
    {
        var model = new LyricsViewModel("lyrics", new LyricsSettings());
        model.SetContent("current", "next", true);
        return model;
    }

    [STATestMethod]
    [DataRow(154d, 0d)]
    [DataRow(154d, 0.5d)]
    [DataRow(154d, 1d)]
    [DataRow(240d, 0d)]
    [DataRow(240d, 0.5d)]
    [DataRow(240d, 1d)]
    public void RenderedLineMatchesUnclippedTextAtStartMiddleAndTail(double viewportWidth, double progress)
    {
        var model = CreateModel();
        model.SetContent("句首的一段歌词之后还有很多需要继续显示的文字这里应当能够看见歌词的最后一句", "next", true);
        model.SetPlaybackProgress(0.6 + 29 * progress, 30, false, true);
        var view = new LyricsView { DataContext = model, Width = viewportWidth };
        view.Resources["TaskbarPrimaryTextBrush"] = Brushes.Black;
        view.Resources["TaskbarSecondaryTextBrush"] = Brushes.Gray;
        view.Measure(new Size(viewportWidth, 80));
        view.Arrange(new Rect(0, 0, viewportWidth, 80));
        view.UpdateLayout();
        var primary = (TextBlock)view.FindName("PrimaryTextBlock");
        var viewport = (Grid)view.FindName("PrimaryViewport");
        var scroll = (TranslateTransform)view.FindName("PrimaryScrollTransform");
        var actual = RenderPixels(viewport, $"lyrics-{viewportWidth}-{progress}.png");

        // Independent, unconstrained reference: the complete line is arranged on a Canvas.
        var referenceText = new TextBlock
        {
            Text = model.PrimaryText, FontFamily = primary.FontFamily, FontSize = primary.FontSize,
            FontWeight = primary.FontWeight, Foreground = Brushes.Gray,
            Width = primary.Width, TextAlignment = primary.TextAlignment,
            RenderTransform = new TranslateTransform(scroll.X, 0)
        };
        var reference = new Canvas
        {
            Width = viewportWidth, Height = viewport.ActualHeight, ClipToBounds = true,
            OpacityMask = viewport.OpacityMask?.CloneCurrentValue()
        };
        reference.Children.Add(referenceText);
        var highlight = (TextBlock)view.FindName("HighlightTextBlock");
        reference.Children.Add(new TextBlock
        {
            Text = model.PrimaryText, FontFamily = primary.FontFamily, FontSize = primary.FontSize,
            FontWeight = primary.FontWeight, Foreground = Brushes.Black,
            Width = primary.Width, TextAlignment = primary.TextAlignment,
            RenderTransform = new TranslateTransform(scroll.X, 0),
            Opacity = highlight.Opacity, OpacityMask = highlight.OpacityMask?.CloneCurrentValue()
        });
        reference.Measure(new Size(viewportWidth, viewport.ActualHeight));
        reference.Arrange(new Rect(0, 0, viewportWidth, viewport.ActualHeight));
        reference.UpdateLayout();
        var expected = RenderPixels(reference);
        var expectedInk = expected.Where((_, index) => index % 4 == 3).Sum(value => (long)value);
        var actualInk = actual.Where((_, index) => index % 4 == 3).Sum(value => (long)value);
        Assert.IsGreaterThan(1000L, expectedInk, "The independent tail reference must contain visible text.");
        Assert.IsGreaterThan(expectedInk * 0.95, (double)actualInk,
            "The actual lyric viewport must paint the later glyphs, not translate a clipped prefix into empty space.");
        var alphaDifference = actual.Where((_, index) => index % 4 == 3)
            .Zip(expected.Where((_, index) => index % 4 == 3), (a, b) => Math.Abs(a - b)).Sum();
        Assert.IsLessThanOrEqualTo(expectedInk * 0.01, (double)alphaDifference,
            "Actual visible glyphs must match the independently rendered segment of the full lyric.");
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
    }

    private static byte[] RenderPixels(FrameworkElement element, string? outputName = null)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),
            (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var outputDirectory = Environment.GetEnvironmentVariable("AF_LYRICS_RENDER_OUTPUT");
        if (outputName is not null && !string.IsNullOrEmpty(outputDirectory))
        {
            System.IO.Directory.CreateDirectory(outputDirectory);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = System.IO.File.Create(System.IO.Path.Combine(outputDirectory, outputName));
            encoder.Save(output);
        }
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    [STATestMethod]
    public void LoadedViewRendersSmoothlyPausesAndReleasesRenderingWhenHidden()
    {
        var model = CreateModel();
        model.SetContent("这一句非常长的歌词需要在窗口内平滑滚动，验证加载后的真实渲染事件", "静止的下一句", true);
        model.SetPlaybackProgress(3, 8, true, true);
        var view = new LyricsView { DataContext = model };
        var window = new Window
        {
            Content = view, Width = 180, Height = 100,
            Left = -10_000, Top = -10_000, ShowInTaskbar = false, WindowStyle = WindowStyle.None
        };
        try
        {
            window.Show();
            PumpFrames();
            var transform = (TranslateTransform)view.FindName("PrimaryScrollTransform");
            var first = transform.X;
            PumpFrames();
            Assert.IsLessThan(first, transform.X, "Rendering frames must move text between timeline updates.");
            model.SetPlaybackProgress(2, 8, false, true);
            var paused = transform.X;
            PumpFrames();
            Assert.AreEqual(paused, transform.X);

            model.SetPlaybackProgress(2, 8, true, true);
            window.Hide();
            var rendering = typeof(LyricsView).GetField("_rendering",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Assert.IsFalse((bool)rendering.GetValue(view)!, "Hidden views must detach the global rendering event.");
        }
        finally
        {
            window.Close();
        }
    }

    private static void PumpFrames()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
