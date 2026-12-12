using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.Wpf.BuiltIn.Artwork;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class ArtworkStarTrailPlaceholderTests
{
    [STATestMethod]
    public void ArtworkViewUsesMonochromeStarTrailWhenNoArtworkAndHidesItWhenArtworkArrives()
    {
        var viewModel = new ArtworkViewModel("artwork", new ArtworkSettings());
        var view = new ArtworkView { DataContext = viewModel };
        view.Measure(new Size(40, 40));
        view.Arrange(new Rect(0, 0, 40, 40));
        view.UpdateLayout();

        var starTrail = FindDescendant<StarTrailArtworkMark>(view, "PART_ArtworkPlaceholder");
        var musicNote = FindDescendant<TextBlock>(view, "PART_MusicNotePlaceholder");
        Assert.IsNotNull(starTrail);
        Assert.IsNotNull(musicNote);
        Assert.AreEqual(Visibility.Visible, starTrail.Visibility);
        Assert.AreEqual(Visibility.Collapsed, musicNote.Visibility);

        var bitmap = new WriteableBitmap(16, 16, 96, 96, PixelFormats.Bgra32, null);
        bitmap.Freeze();
        viewModel.Artwork = bitmap;
        view.UpdateLayout();

        Assert.AreEqual(Visibility.Collapsed, starTrail.Visibility);
        Assert.AreEqual(Visibility.Collapsed, musicNote.Visibility);
    }

    [STATestMethod]
    public void ArtworkViewUsesClassicMusicNoteWhenConfiguredAndHidesItWhenArtworkArrives()
    {
        var viewModel = new ArtworkViewModel(
            "artwork",
            new ArtworkSettings(NoMediaIconStyle: ArtworkPlaceholderIconStyle.MusicNote));
        var view = new ArtworkView { DataContext = viewModel };
        view.Measure(new Size(40, 40));
        view.Arrange(new Rect(0, 0, 40, 40));
        view.UpdateLayout();

        var starTrail = FindDescendant<StarTrailArtworkMark>(view, "PART_ArtworkPlaceholder");
        var musicNote = FindDescendant<TextBlock>(view, "PART_MusicNotePlaceholder");
        Assert.IsNotNull(starTrail);
        Assert.IsNotNull(musicNote);
        Assert.AreEqual(Visibility.Collapsed, starTrail.Visibility);
        Assert.AreEqual(Visibility.Visible, musicNote.Visibility);
        Assert.AreEqual("\uE8D6", musicNote.Text);

        var bitmap = new WriteableBitmap(16, 16, 96, 96, PixelFormats.Bgra32, null);
        bitmap.Freeze();
        viewModel.Artwork = bitmap;
        view.UpdateLayout();

        Assert.AreEqual(Visibility.Collapsed, starTrail.Visibility);
        Assert.AreEqual(Visibility.Collapsed, musicNote.Visibility);
    }

    [STATestMethod]
    [DataRow((byte)15, (byte)15, (byte)15)]
    [DataRow((byte)255, (byte)255, (byte)255)]
    public void StarTrailArtworkMarkRendersVisiblePixelsAt40x40(byte r, byte g, byte b)
    {
        var mark = new StarTrailArtworkMark
        {
            Width = 40,
            Height = 40,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB8, r, g, b))
        };
        mark.Measure(new Size(40, 40));
        mark.Arrange(new Rect(0, 0, 40, 40));
        mark.UpdateLayout();

        var target = new RenderTargetBitmap(40, 40, 96, 96, PixelFormats.Pbgra32);
        target.Render(mark);

        var pixels = new byte[40 * 40 * 4];
        target.CopyPixels(pixels, 40 * 4, 0);

        var nonTransparentCount = 0;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] > 0)
            {
                nonTransparentCount++;
            }
        }

        Assert.IsGreaterThan(80, nonTransparentCount,
            $"Expected visible monochrome star-trail rendering at 40x40, got {nonTransparentCount} pixels.");
    }

    private static T? FindDescendant<T>(DependencyObject root, string? name = null) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && (name is null || match.Name == name))
            {
                return match;
            }

            var nested = FindDescendant<T>(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
