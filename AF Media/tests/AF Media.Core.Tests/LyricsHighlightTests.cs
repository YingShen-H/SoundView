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
public sealed class LyricsHighlightTests
{
    [TestMethod]
    public void ProgressFreezesWhenPausedSeeksBackwardAndStaysFullInPreview()
    {
        var model = CreateModel();
        model.SetPlaybackProgress(5, 10, false, true);
        Assert.AreEqual(0.5, model.GetLineProgress(long.MaxValue));
        model.SetPlaybackProgress(1, 10, false, true);
        Assert.AreEqual(0.1, model.GetLineProgress(long.MaxValue));
        model.SetPlaybackProgress(12, 10, false, true);
        Assert.AreEqual(1d, model.GetLineProgress(0));
        model.SetPlaybackProgress(1, 10, true, false);
        Assert.AreEqual(1d, model.GetLineProgress(long.MaxValue));
    }

    [TestMethod]
    [DataRow(0d)]
    [DataRow(0.1d)]
    [DataRow(0.5d)]
    [DataRow(0.9d)]
    [DataRow(1d)]
    public void LongLineHighlightBoundaryStaysInsideViewport(double progress)
    {
        var model = CreateModel();
        model.SetPlaybackProgress(progress * 10, 10, false, true);
        var x = model.GetHorizontalOffset(160, 800, 0) + progress * 800;
        Assert.IsGreaterThanOrEqualTo(0d, x);
        Assert.IsLessThanOrEqualTo(160d, x);
        if (progress is > 0.1 and < 0.9) Assert.AreEqual(80d, x);
    }

    [STATestMethod]
    public void ActualPixelsBrightenFromLeftToRightAndPreviewKeepsNormalText()
    {
        var model = CreateModel();
        var view = new LyricsView { DataContext = model, Width = 240 };
        view.Resources["TaskbarPrimaryTextBrush"] = Brushes.White;
        view.Resources["TaskbarSecondaryTextBrush"] = Brushes.Gray;
        view.Measure(new Size(240, 80));
        view.Arrange(new Rect(0, 0, 240, 80));
        view.UpdateLayout();
        var viewport = (Grid)view.FindName("PrimaryViewport");
        viewport.Background = Brushes.Black;
        var start = Render(viewport, "highlight-start.png");
        model.SetPlaybackProgress(5, 10, false, true);
        var middle = Render(viewport, "highlight-middle.png");
        model.SetPlaybackProgress(10, 10, false, true);
        var end = Render(viewport, "highlight-end.png");
        Assert.IsGreaterThan(Brightness(start, 0, 120), Brightness(middle, 0, 120));
        Assert.AreEqual(Brightness(start, 140, 240), Brightness(middle, 140, 240), 1d,
            "Unsung words on the right must remain gray.");
        Assert.IsGreaterThan(Brightness(middle, 120, 240), Brightness(end, 120, 240));
        var highlighted = (TextBlock)view.FindName("HighlightTextBlock");
        model.SetPlaybackProgress(0, 10, true, false);
        Assert.AreEqual(Visibility.Collapsed, highlighted.Visibility);
        Assert.AreSame(Brushes.White, ((TextBlock)view.FindName("PrimaryTextBlock")).Foreground);
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
    }

    [STATestMethod]
    public void ShortLineProgressAnimatesWithoutScrollingAndPausesWithoutChangingNextLine()
    {
        var model = CreateModel();
        model.SetPlaybackProgress(2, 10, true, true);
        var view = new LyricsView { DataContext = model };
        var window = new Window
        {
            Content = view, Width = 260, Height = 100,
            Left = -10_000, Top = -10_000, ShowInTaskbar = false, WindowStyle = WindowStyle.None
        };
        try
        {
            window.Show();
            Pump();
            var highlight = (TextBlock)view.FindName("HighlightTextBlock");
            var mask = (LinearGradientBrush)highlight.OpacityMask;
            var first = mask.GradientStops[1].Offset;
            var scroll = ((TranslateTransform)view.FindName("PrimaryScrollTransform")).X;
            Pump();
            Assert.IsGreaterThan(first, mask.GradientStops[1].Offset);
            Assert.AreEqual(scroll, ((TranslateTransform)view.FindName("PrimaryScrollTransform")).X);
            Assert.AreEqual("下一句预告", model.SecondaryText);
            model.SetPlaybackProgress(3, 10, false, true);
            var paused = mask.GradientStops[1].Offset;
            Pump();
            Assert.AreEqual(paused, mask.GradientStops[1].Offset);
            model.SetPlaybackProgress(1, 10, false, true);
            Assert.IsLessThan(paused, mask.GradientStops[1].Offset);
        }
        finally { window.Close(); }
    }

    [STATestMethod]
    public void FloatingThreeLineModeRendersPreviousCurrentAndNextAroundActiveLine()
    {
        var model = new LyricsViewModel(
            "lyrics",
            new LyricsSettings(AFMedia.Components.BuiltIn.Media.LyricsDisplayMode.FloatingThreeLine));
        model.SetContent("上一句歌词", "当前播放歌词", "下一句歌词", true);
        model.SetPlaybackProgress(5, 10, false, true);
        var view = new LyricsView { DataContext = model, Width = 240 };
        view.Resources["TaskbarPrimaryTextBrush"] = Brushes.White;
        view.Resources["TaskbarSecondaryTextBrush"] = Brushes.Gray;
        var window = new Window
        {
            Content = view,
            Width = 260,
            Height = 80,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None
        };
        try
        {
            window.Show();
            Pump();
            Assert.AreEqual(Visibility.Collapsed,
                ((StackPanel)view.FindName("StandardLyricsContent")).Visibility);
            Assert.AreEqual(Visibility.Visible,
                ((Grid)view.FindName("FloatingLyricsContent")).Visibility);
            Assert.AreEqual("上一句歌词",
                ((TextBlock)view.FindName("FloatingPreviousTextBlock")).Text);
            Assert.AreEqual("当前播放歌词",
                ((TextBlock)view.FindName("FloatingPrimaryTextBlock")).Text);
            Assert.AreEqual("下一句歌词",
                ((TextBlock)view.FindName("FloatingNextTextBlock")).Text);
            Assert.AreEqual(0.72d,
                ((TextBlock)view.FindName("FloatingPreviousTextBlock")).Opacity,
                0.001d);
            Assert.AreEqual(0.72d,
                ((TextBlock)view.FindName("FloatingNextTextBlock")).Opacity,
                0.001d);
            var frame = Render((Grid)view.FindName("LyricsHost"), "floating-three-line.png");
            Assert.IsGreaterThan(0d, Brightness(frame, 0, frame.PixelWidth));
        }
        finally
        {
            window.Close();
        }
    }

    [STATestMethod]
    public void ArcScrollUsesCurvedGlyphsForStandardLyrics()
    {
        var model = new LyricsViewModel(
            "lyrics",
            new LyricsSettings(EnableArcScroll: true));
        model.SetContent("这是当前正在播放的一句较长歌词", "下一句预告", true);
        model.SetPlaybackProgress(5, 10, false, true);
        var view = new LyricsView { DataContext = model, Width = 420 };
        view.Resources["TaskbarPrimaryTextBrush"] = Brushes.White;
        view.Resources["TaskbarSecondaryTextBrush"] = Brushes.Gray;
        var window = new Window
        {
            Content = view, Width = 440, Height = 100,
            Left = -10_000, Top = -10_000, ShowInTaskbar = false, WindowStyle = WindowStyle.None
        };
        try
        {
            window.Show();
            Pump();
            var canvas = (Canvas)view.FindName("ArcPrimaryCanvas");
            Assert.AreEqual(Visibility.Visible, canvas.Visibility);
            Assert.AreEqual(Visibility.Collapsed,
                ((TextBlock)view.FindName("PrimaryTextBlock")).Visibility);
            Assert.AreEqual(model.PrimaryText.Length, canvas.Children.Count);
            var scales = canvas.Children.Cast<TextBlock>()
                .Select(child => ((ScaleTransform)child.RenderTransform).ScaleX)
                .ToArray();
            Assert.IsGreaterThan(0.25d, scales.Max() - scales.Min());
            var topOffsets = canvas.Children.Cast<TextBlock>()
                .Select(Canvas.GetTop)
                .ToArray();
            Assert.IsLessThan(0.01d, topOffsets.Max() - topOffsets.Min());
            var frame = Render((Grid)view.FindName("LyricsHost"), "arc-scroll-standard.png");
            Assert.IsGreaterThan(0d, Brightness(frame, 0, frame.PixelWidth));
        }
        finally { window.Close(); }
    }

    [STATestMethod]
    public void ArcScrollUsesCurvedGlyphsInsideFloatingThreeLineLyrics()
    {
        var model = new LyricsViewModel(
            "lyrics",
            new LyricsSettings(
                AFMedia.Components.BuiltIn.Media.LyricsDisplayMode.FloatingThreeLine,
                EnableArcScroll: true));
        model.SetContent("上一句歌词", "这是当前正在播放的歌词", "下一句歌词", true);
        model.SetPlaybackProgress(5, 10, false, true);
        var view = new LyricsView { DataContext = model, Width = 260 };
        view.Resources["TaskbarPrimaryTextBrush"] = Brushes.White;
        view.Resources["TaskbarSecondaryTextBrush"] = Brushes.Gray;
        var window = new Window
        {
            Content = view, Width = 280, Height = 100,
            Left = -10_000, Top = -10_000, ShowInTaskbar = false, WindowStyle = WindowStyle.None
        };
        try
        {
            window.Show();
            Pump();
            var canvas = (Canvas)view.FindName("FloatingArcPrimaryCanvas");
            Assert.AreEqual(Visibility.Visible, canvas.Visibility);
            Assert.AreEqual(model.PrimaryText.Length, canvas.Children.Count);
            Assert.AreEqual(Visibility.Collapsed,
                ((TextBlock)view.FindName("FloatingPrimaryTextBlock")).Visibility);
        }
        finally { window.Close(); }
    }

    private static LyricsViewModel CreateModel()
    {
        var model = new LyricsViewModel("lyrics", new LyricsSettings());
        model.SetContent("歌词随播放进度逐渐显现", "下一句预告", true);
        model.SetPlaybackProgress(0, 10, false, true);
        return model;
    }

    private static RenderTargetBitmap Render(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),
            (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var directory = Environment.GetEnvironmentVariable("AF_LYRICS_RENDER_OUTPUT");
        if (!string.IsNullOrEmpty(directory))
        {
            System.IO.Directory.CreateDirectory(directory);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = System.IO.File.Create(System.IO.Path.Combine(directory, name));
            encoder.Save(output);
        }
        return bitmap;
    }

    private static double Brightness(BitmapSource bitmap, int left, int right)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        long total = 0;
        for (var y = 0; y < bitmap.PixelHeight; y++)
        for (var x = left; x < right; x++) total += pixels[(y * bitmap.PixelWidth + x) * 4];
        return total;
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
