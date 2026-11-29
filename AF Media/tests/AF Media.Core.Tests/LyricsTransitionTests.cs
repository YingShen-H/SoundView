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
public sealed class LyricsTransitionTests
{
    [STATestMethod]
    public void EdgeFadePreservesStartAndTailAndDoesNotDimShortLyricsOrPreview()
    {
        var model = CreateModel();
        var view = new LyricsView { DataContext = model, Width = 160 };
        view.Measure(new Size(160, 80));
        view.Arrange(new Rect(0, 0, 160, 80));
        view.UpdateLayout();
        var viewport = (Grid)view.FindName("PrimaryViewport");
        var mask = (LinearGradientBrush)viewport.OpacityMask;
        Assert.AreEqual((byte)255, mask.GradientStops[0].Color.A);
        Assert.AreEqual((byte)0, mask.GradientStops[3].Color.A);
        model.SetPlaybackProgress(15, 30, false, true);
        Assert.AreEqual((byte)0, mask.GradientStops[0].Color.A);
        Assert.AreEqual((byte)0, mask.GradientStops[3].Color.A);
        Assert.AreEqual((byte)255, mask.GradientStops[1].Color.A);
        model.SetPlaybackProgress(29.8, 30, false, true);
        Assert.AreEqual((byte)255, mask.GradientStops[3].Color.A);
        model.SetContent("短句", "next", true);
        Assert.IsNull(viewport.OpacityMask);
        model.SetContent("这是非常长的组件库示例歌词但预览应该静止且清晰显示", "next", true);
        model.SetPlaybackProgress(15, 30, true, false);
        Assert.IsNull(viewport.OpacityMask);
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
    }

    [STATestMethod]
    public void CrossfadePreservesOldRenderedPositionAndFadesBothLinesTogether()
    {
        var model = CreateModel();
        model.SetPlaybackProgress(15, 30, false, true);
        var view = CreateView(model);
        var window = CreateWindow(view);
        try
        {
            window.Show();
            Pump(30);
            var host = (Grid)view.FindName("LyricsHost");
            var oldFrame = Render(host);
            var oldPixels = Pixels(oldFrame);
            model.SetContent("新的一句当前歌词", "新的下一句预告", true);
            var outgoing = (Image)view.FindName("OutgoingLyrics");
            var incoming = (StackPanel)view.FindName("LyricsContent");
            Assert.IsNotNull(outgoing.Source, "The outgoing lyric must remain visible during replacement.");
            CollectionAssert.AreEqual(oldPixels, Pixels((BitmapSource)outgoing.Source),
                "Snapshot must preserve old text at its exact scrolled position, including the next-line preview.");
            Pump(80);
            Assert.IsGreaterThan(0d, outgoing.Opacity);
            Assert.IsLessThan(1d, outgoing.Opacity);
            Assert.IsGreaterThan(0d, incoming.Opacity);
            Assert.IsLessThan(1d, incoming.Opacity);
            var transitionFrame = Render(host);
            Pump(220);
            Assert.IsNull(outgoing.Source, "Completed transitions must release the snapshot.");
            Assert.AreEqual(Visibility.Collapsed, outgoing.Visibility);
            Assert.AreEqual(1d, incoming.Opacity);
            SaveFrame(oldFrame, "crossfade-before.png");
            SaveFrame(transitionFrame, "crossfade-during.png");
            SaveFrame(Render(host), "crossfade-after.png");
        }
        finally { window.Close(); }
    }

    [STATestMethod]
    public void RapidReplacementHideAndReopenDoNotRetainAnOldFrameOrLeaveTextTransparent()
    {
        var model = CreateModel();
        var view = CreateView(model);
        var window = CreateWindow(view);
        try
        {
            window.Show();
            Pump(30);
            var outgoing = (Image)view.FindName("OutgoingLyrics");
            var incoming = (StackPanel)view.FindName("LyricsContent");
            for (var i = 0; i < 6; i++)
            {
                model.SetContent($"快速跳转的歌词 {i}", $"下一句 {i}", true);
                model.SetPlaybackProgress(i, 30, false, true);
                Pump(25);
            }
            Pump(250);
            Assert.IsNull(outgoing.Source);
            Assert.AreEqual("快速跳转的歌词 5", ((TextBlock)view.FindName("PrimaryTextBlock")).Text);
            Assert.AreEqual(1d, incoming.Opacity);
            model.SetContent("关闭前的新歌词", "next", true);
            Assert.IsNotNull(outgoing.Source);
            window.Hide();
            Assert.IsNull(outgoing.Source);
            Assert.AreEqual(1d, incoming.Opacity);
            window.Show();
            Pump(30);
            Assert.AreEqual(1d, incoming.Opacity);
            Assert.IsNull(outgoing.Source);
        }
        finally { window.Close(); }
    }

    [STATestMethod]
    public void FrozenEditorPreviewDoesNotStartCrossfadeWhenItsSampleChanges()
    {
        var model = CreateModel();
        model.SetPlaybackProgress(0, 30, true, false);
        var view = CreateView(model);
        var window = CreateWindow(view);
        try
        {
            window.Show();
            Pump(30);
            model.SetContent("新的静态示例", "next", true);
            Assert.IsNull(((Image)view.FindName("OutgoingLyrics")).Source);
            Assert.AreEqual(1d, ((StackPanel)view.FindName("LyricsContent")).Opacity);
        }
        finally { window.Close(); }
    }

    [TestMethod]
    public void SnapshotDimensionsAreConvertedFromPixelsToDip()
    {
        var snapshot = new RenderTargetBitmap(
            200,
            100,
            192,
            192,
            PixelFormats.Pbgra32);

        var dipSize = LyricsView.ResolveSnapshotDipSize(
            snapshot,
            new DpiScale(2, 2));

        Assert.AreEqual(100, dipSize.Width, 0.0001);
        Assert.AreEqual(50, dipSize.Height, 0.0001);
    }

    private static LyricsViewModel CreateModel()
    {
        var model = new LyricsViewModel("lyrics", new LyricsSettings());
        model.SetContent("这是当前播放的一句长歌词，用于检查换句时保留正确的滚动位置以及字形", "静止的下一句歌词", true);
        model.SetPlaybackProgress(0, 30, false, true);
        return model;
    }

    private static LyricsView CreateView(LyricsViewModel model)
    {
        var view = new LyricsView { DataContext = model };
        view.Resources["TaskbarPrimaryTextBrush"] = Brushes.Black;
        view.Resources["TaskbarSecondaryTextBrush"] = Brushes.Gray;
        return view;
    }

    private static Window CreateWindow(LyricsView view) => new()
    {
        Content = view, Width = 180, Height = 100,
        Left = -10_000, Top = -10_000, ShowInTaskbar = false, WindowStyle = WindowStyle.None
    };

    private static RenderTargetBitmap Render(FrameworkElement element)
    {
        var dpi = VisualTreeHelper.GetDpi(element);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY),
            96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(element);
        return bitmap;
    }

    private static byte[] Pixels(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    private static void SaveFrame(BitmapSource frame, string name)
    {
        var directory = Environment.GetEnvironmentVariable("AF_LYRICS_RENDER_OUTPUT");
        if (string.IsNullOrEmpty(directory)) return;
        System.IO.Directory.CreateDirectory(directory);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using var output = System.IO.File.Create(System.IO.Path.Combine(directory, name));
        encoder.Save(output);
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(milliseconds)
        };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
