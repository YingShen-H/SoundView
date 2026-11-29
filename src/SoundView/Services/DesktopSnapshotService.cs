using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace SoundView.App.Services;

/// <summary>Captures and blurs compatibility backgrounds without creating XAML objects.</summary>
internal static class DesktopSnapshotService
{
    private static readonly object SyncRoot = new();
    private static Bitmap? _snapshot;
    private static int _imageVersion;
    private static int _captureVersion;

    internal static Task<string?> CaptureFileAsync(
        RectInt32 region,
        int blurRadius,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string?>(cancellationToken);
        }
        if (region.Width <= 0 || region.Height <= 0)
        {
            return Task.FromResult<string?>(null);
        }

        var captureVersion = Interlocked.Increment(ref _captureVersion);
        return Task.Run(() =>
        {
            string? path = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // HWND parking/hiding is performed by the UI thread before this worker starts.
                // Wait for DWM here, never block the UI dispatcher with a sleep or GPU flush.
                _ = DwmFlush();
                cancellationToken.ThrowIfCancellationRequested();
                using var bitmap = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppPArgb);
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(region.X, region.Y, 0, 0,
                        new Size(region.Width, region.Height), CopyPixelOperation.SourceCopy);
                }

                lock (SyncRoot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (captureVersion != Volatile.Read(ref _captureVersion))
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                    _snapshot?.Dispose();
                    _snapshot = new Bitmap(bitmap);
                }

                // Only the raw-frame replacement holds the cache lock. Slow blur/encoding
                // must not prevent a new capture, a cancellation or cache release.
                using var blurred = ApplyBoxBlur(bitmap, Math.Clamp(blurRadius, 0, 60), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                path = SaveImage(blurred);
                cancellationToken.ThrowIfCancellationRequested();
                return (string?)path;
            }
            catch (OperationCanceledException)
            {
                DeleteFile(path);
                throw;
            }
            catch (Exception exception) when (exception is ExternalException or ArgumentException or IOException)
            {
                DeleteFile(path);
                return null;
            }
        });
    }

    internal static Task<string?> UpdateBlurFileAsync(int blurRadius, CancellationToken cancellationToken)
    {
        // Always enter the delegate, even if already canceled: any Bitmap acquired by
        // the worker is then disposed by its using scope rather than abandoned in a queue.
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Bitmap? snapshotCopy;
            lock (SyncRoot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                snapshotCopy = _snapshot is null ? null : new Bitmap(_snapshot);
            }
            if (snapshotCopy is null) return null;

            string? path = null;
            using (snapshotCopy)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var blurred = ApplyBoxBlur(snapshotCopy, Math.Clamp(blurRadius, 0, 60), cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    path = SaveImage(blurred);
                    cancellationToken.ThrowIfCancellationRequested();
                    return (string?)path;
                }
                catch
                {
                    DeleteFile(path);
                    throw;
                }
            }
        });
    }

    internal static void ReleaseSnapshot()
    {
        lock (SyncRoot)
        {
            Interlocked.Increment(ref _captureVersion);
            _snapshot?.Dispose();
            _snapshot = null;
        }
    }

    internal static void DeleteImageFile(string? path) => DeleteFile(path);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    private static string SaveImage(Bitmap image)
    {
        var path = Path.Combine(Path.GetTempPath(),
            $"soundview-desktop-{Environment.ProcessId}-{Interlocked.Increment(ref _imageVersion)}.png");
        try
        {
            image.Save(path, ImageFormat.Png);
            return path;
        }
        catch
        {
            DeleteFile(path);
            throw;
        }
    }

    private static void DeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // The decoder may still hold the file briefly; a later frame uses a new path.
        }
        catch (UnauthorizedAccessException)
        {
            // Cleanup must never break a visual update.
        }
    }

    // Three sliding-window box passes approximate a Gaussian blur while keeping slider
    // updates fast enough for a 520x640 popup. The effective radius tracks 5px..60px.
    private static Bitmap ApplyBoxBlur(Bitmap source, int radius, CancellationToken cancellationToken = default)
    {
        if (radius <= 0)
        {
            return new Bitmap(source);
        }

        var width = source.Width;
        var height = source.Height;
        var sourceBytes = ReadPixels(source, out var stride);
        var current = sourceBytes;
        var passRadius = Math.Max(1, (radius + 1) / 3);

        for (var pass = 0; pass < 3; pass++)
        {
            var horizontal = new byte[current.Length];
            BlurHorizontal(current, horizontal, width, height, stride, passRadius, cancellationToken);
            var vertical = new byte[current.Length];
            BlurVertical(horizontal, vertical, width, height, stride, passRadius, cancellationToken);
            current = vertical;
        }

        var result = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        WritePixels(result, current, stride);
        return result;
    }

    private static byte[] ReadPixels(Bitmap bitmap, out int stride)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            stride = Math.Abs(data.Stride);
            var bytes = new byte[stride * bitmap.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static void WritePixels(Bitmap bitmap, byte[] bytes, int stride)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static void BlurHorizontal(byte[] source, byte[] destination,
        int width, int height, int stride, int radius, CancellationToken cancellationToken)
    {
        var window = (radius * 2) + 1;
        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = y * stride;
            for (var channel = 0; channel < 4; channel++)
            {
                var sum = 0;
                for (var offset = -radius; offset <= radius; offset++)
                {
                    var x = Math.Clamp(offset, 0, width - 1);
                    sum += source[row + (x * 4) + channel];
                }

                for (var x = 0; x < width; x++)
                {
                    destination[row + (x * 4) + channel] = (byte)(sum / window);
                    var removeX = Math.Clamp(x - radius, 0, width - 1);
                    var addX = Math.Clamp(x + radius + 1, 0, width - 1);
                    sum += source[row + (addX * 4) + channel]
                        - source[row + (removeX * 4) + channel];
                }
            }
        }
    }

    private static void BlurVertical(byte[] source, byte[] destination,
        int width, int height, int stride, int radius, CancellationToken cancellationToken)
    {
        var window = (radius * 2) + 1;
        for (var x = 0; x < width; x++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var channel = 0; channel < 4; channel++)
            {
                var sum = 0;
                for (var offset = -radius; offset <= radius; offset++)
                {
                    var y = Math.Clamp(offset, 0, height - 1);
                    sum += source[(y * stride) + (x * 4) + channel];
                }

                for (var y = 0; y < height; y++)
                {
                    destination[(y * stride) + (x * 4) + channel] = (byte)(sum / window);
                    var removeY = Math.Clamp(y - radius, 0, height - 1);
                    var addY = Math.Clamp(y + radius + 1, 0, height - 1);
                    sum += source[(addY * stride) + (x * 4) + channel]
                        - source[(removeY * stride) + (x * 4) + channel];
                }
            }
        }
    }
}
