using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMedia.Adapters;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class ArtworkMemoryTests
{
    [TestMethod]
    public async Task CachedThumbnailPreservesPixelsWithoutRetainingEncodedCover()
    {
        const int width = 192;
        const int height = 96;
        var pixels = new byte[width * height * 4];
        new Random(42).NextBytes(pixels);
        using var source = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        encoder.Save(source);
        var bytes = source.ToArray();
        source.Position = 0;
        var result = await new WpfArtworkDecoder().DecodeAsync(source, source.Length, CancellationToken.None);
        var thumbnail = result.Artwork.AsImageSource() as BitmapSource;
        Assert.IsNotNull(thumbnail);
        Assert.IsTrue(thumbnail.IsFrozen);
        Assert.AreEqual(96, thumbnail.PixelWidth);
        Assert.AreEqual(48, thumbnail.PixelHeight);
        Assert.AreEqual(Convert.ToHexString(SHA256.HashData(bytes)), result.Fingerprint);

        // 对照 WPF 直接缩放结果，确保解除源流引用不改变透明通道或采样方式。
        var reference = new BitmapImage();
        reference.BeginInit();
        reference.CacheOption = BitmapCacheOption.OnLoad;
        reference.DecodePixelWidth = 96;
        reference.StreamSource = new MemoryStream(bytes, writable: false);
        reference.EndInit();
        Assert.AreEqual(reference.Format, thumbnail.Format);
        var expected = new byte[96 * 48 * 4];
        var actual = new byte[expected.Length];
        reference.CopyPixels(expected, 96 * 4, 0);
        thumbnail.CopyPixels(actual, 96 * 4, 0);
        CollectionAssert.AreEqual(expected, actual);

        if (thumbnail is BitmapImage { StreamSource: MemoryStream retained } && retained.TryGetBuffer(out var segment))
        {
            Assert.IsLessThan(bytes.Length, segment.Array?.Length ?? 0, "缩略图仍引用已关闭流中的整张原图。");
        }
    }
}
