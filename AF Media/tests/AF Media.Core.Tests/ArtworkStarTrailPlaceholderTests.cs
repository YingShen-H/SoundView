using System.Windows;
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

        var placeholder = FindDescendant<StarTrailArtworkMark>(view);
        Assert.IsNotNull(placeholder);
        Assert.AreEqual(Visibility.Visible, placeholder.Visibility);

        var bitmap = new WriteableBitmap(16, 16, 96, 96, PixelFormats.Bgra32, null);
        bitmap.Freeze();
        viewModel.Artwork = bitmap;
        view.UpdateLayout();

        Assert.AreEqual(Visibility.Collapsed, placeholder.Visibility);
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

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}