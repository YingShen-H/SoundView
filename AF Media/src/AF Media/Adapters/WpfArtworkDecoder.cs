using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using AFMedia.Abstractions;

namespace AFMedia.Adapters;

internal sealed class WpfArtworkDecoder : IArtworkDecoder
{
    private const int DecodeWidth = 96;
    private const int MaximumBytes = 16 * 1024 * 1024;

    public async Task<ArtworkDecodeResult> DecodeAsync(
        Stream source,
        long? sourceLength,
        CancellationToken cancellationToken)
    {
        if (sourceLength is < 1 or > MaximumBytes)
        {
            return default;
        }

        var initialCapacity = sourceLength is > 0 and <= MaximumBytes
            ? checked((int)sourceLength.Value)
            : 0;
        using var memoryStream = new MemoryStream(initialCapacity);
        if (!await CopyBoundedAsync(source, memoryStream, cancellationToken) ||
            memoryStream.Length == 0)
        {
            return default;
        }

        memoryStream.Position = 0;
        if (!memoryStream.TryGetBuffer(out var buffer))
        {
            return default;
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(
            buffer.AsSpan(0, checked((int)memoryStream.Length))));
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = DecodeWidth;
        bitmap.StreamSource = memoryStream;
        bitmap.EndInit();
        // 即使使用 OnLoad，BitmapImage 仍引用原图流。封面缓存只保留解码后的缩略图像素。
        var thumbnail = new WriteableBitmap(bitmap);
        thumbnail.Freeze();
        return new ArtworkDecodeResult(new WpfArtworkImage(thumbnail), fingerprint);
    }

    private static async Task<bool> CopyBoundedAsync(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            var totalBytes = 0;
            while (true)
            {
                var bytesToRead = Math.Min(buffer.Length, MaximumBytes - totalBytes + 1);
                var bytesRead = await source.ReadAsync(
                    buffer.AsMemory(0, bytesToRead),
                    cancellationToken);
                if (bytesRead == 0)
                {
                    return true;
                }

                totalBytes += bytesRead;
                if (totalBytes > MaximumBytes)
                {
                    return false;
                }

                await destination.WriteAsync(
                    buffer.AsMemory(0, bytesRead),
                    cancellationToken);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
