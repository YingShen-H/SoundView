using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Graphics;

namespace SoundView.App.Services;

internal sealed record BlurredDesktopFrame(int Width, int Height, byte[] Pixels);

/// <summary>Captures and blurs compatibility backgrounds without creating XAML objects.</summary>
internal static class DesktopSnapshotService
{
    private static readonly object SyncRoot = new();
    private static byte[]? _rawBytes;
    private static int _rawWidth;
    private static int _rawHeight;
    private static int _rawStride;
    private static RectInt32 _rawBounds;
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
                if (!TryCopyFromScreenBytes(region, out var rawBytes, out var stride))
                {
                    return null;
                }

                lock (SyncRoot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (captureVersion != Volatile.Read(ref _captureVersion))
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                    _rawBytes = rawBytes;
                    _rawWidth = region.Width;
                    _rawHeight = region.Height;
                    _rawStride = stride;
                    _rawBounds = region;
                }

                // Only the raw-frame replacement holds the cache lock. Slow blur/encoding
                // must not prevent a new capture, a cancellation or cache release.
                var blurredBytes = ApplyBoxBlurBytes(
                    rawBytes,
                    region.Width,
                    region.Height,
                    stride,
                    Math.Clamp(blurRadius, 0, 60),
                    cancellationToken);
                using var blurred = CreateBitmapFromBytes(region.Width, region.Height, stride, blurredBytes);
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
            byte[]? rawBytes;
            int width;
            int height;
            int stride;
            lock (SyncRoot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rawBytes = _rawBytes;
                width = _rawWidth;
                height = _rawHeight;
                stride = _rawStride;
            }
            if (rawBytes is null || width <= 0 || height <= 0) return null;

            string? path = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var blurredBytes = ApplyBoxBlurBytes(
                    rawBytes,
                    width,
                    height,
                    stride,
                    Math.Clamp(blurRadius, 0, 60),
                    cancellationToken);
                using var blurred = CreateBitmapFromBytes(width, height, stride, blurredBytes);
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
        });
    }

    internal static Task<BlurredDesktopFrame?> CaptureFrameAsync(
        RectInt32 region,
        int blurRadius,
        IntPtr excludeWindowHandle,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<BlurredDesktopFrame?>(cancellationToken);
        }
        if (region.Width <= 0 || region.Height <= 0)
        {
            return Task.FromResult<BlurredDesktopFrame?>(null);
        }

        var captureVersion = Interlocked.Increment(ref _captureVersion);
        return Task.Run(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[]? rawBytes = null;
                var stride = 0;

                if (excludeWindowHandle != IntPtr.Zero
                    && IsWindowVisible(excludeWindowHandle)
                    && !IsOffAllDisplays(excludeWindowHandle))
                {
                    if (!MagnifierCaptureWorker.TryCaptureBytes(
                            region,
                            excludeWindowHandle,
                            out rawBytes,
                            out stride)
                        || rawBytes is null)
                    {
                        return null;
                    }
                }
                else if (!TryCopyFromScreenBytes(region, out rawBytes, out stride))
                {
                    return null;
                }

                lock (SyncRoot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (captureVersion != Volatile.Read(ref _captureVersion))
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }

                    _rawBytes = rawBytes;
                    _rawWidth = region.Width;
                    _rawHeight = region.Height;
                    _rawStride = stride;
                    _rawBounds = region;
                }

                var blurredBytes = ApplyBoxBlurBytes(
                    rawBytes!,
                    region.Width,
                    region.Height,
                    stride,
                    Math.Clamp(blurRadius, 0, 60),
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return new BlurredDesktopFrame(region.Width, region.Height, blurredBytes);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is ExternalException or ArgumentException or IOException)
            {
                return null;
            }
        });
    }

    internal static Task<BlurredDesktopFrame?> CaptureLiveFrameAsync(
        int blurRadius,
        IntPtr excludeWindowHandle,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<BlurredDesktopFrame?>(cancellationToken);
        }
        if (excludeWindowHandle == IntPtr.Zero)
        {
            return Task.FromResult<BlurredDesktopFrame?>(null);
        }

        return Task.Run(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsWindowVisible(excludeWindowHandle) || IsOffAllDisplays(excludeWindowHandle))
                {
                    return null;
                }

                RectInt32 bounds;
                int width;
                int height;
                int stride;
                var expectedVersion = Volatile.Read(ref _captureVersion);
                lock (SyncRoot)
                {
                    if (_rawBytes is null || _rawWidth <= 0 || _rawHeight <= 0)
                    {
                        return null;
                    }

                    bounds = _rawBounds;
                    width = _rawWidth;
                    height = _rawHeight;
                    stride = _rawStride;
                }

                if (!MagnifierCaptureWorker.TryCaptureBytes(
                        bounds,
                        excludeWindowHandle,
                        out var capturedBytes,
                        out var capturedStride)
                    || capturedBytes is null
                    || capturedStride != stride
                    || capturedBytes.Length != stride * height)
                {
                    return null;
                }

                lock (SyncRoot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (expectedVersion != Volatile.Read(ref _captureVersion)
                        || _rawBytes is null
                        || _rawBytes.Length != capturedBytes.Length)
                    {
                        return null;
                    }

                    if (capturedBytes.AsSpan().SequenceEqual(_rawBytes.AsSpan()))
                    {
                        return null;
                    }

                    _rawBytes = capturedBytes;
                }

                var blurredBytes = ApplyBoxBlurBytes(
                    capturedBytes,
                    width,
                    height,
                    stride,
                    Math.Clamp(blurRadius, 0, 60),
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return new BlurredDesktopFrame(width, height, blurredBytes);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is ExternalException or ArgumentException or IOException)
            {
                return null;
            }
        });
    }

    internal static Task<BlurredDesktopFrame?> UpdateBlurFrameAsync(
        int blurRadius,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[]? rawBytes;
            int width;
            int height;
            int stride;
            lock (SyncRoot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rawBytes = _rawBytes;
                width = _rawWidth;
                height = _rawHeight;
                stride = _rawStride;
            }

            if (rawBytes is null || width <= 0 || height <= 0)
            {
                return null;
            }

            var blurredBytes = ApplyBoxBlurBytes(
                rawBytes,
                width,
                height,
                stride,
                Math.Clamp(blurRadius, 0, 60),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new BlurredDesktopFrame(width, height, blurredBytes);
        });
    }

    internal static bool TrySampleRawRegion(
        RectInt32 region,
        out byte[] buffer,
        out int stride)
    {
        buffer = [];
        stride = 0;
        if (region.Width <= 0 || region.Height <= 0)
        {
            return false;
        }

        lock (SyncRoot)
        {
            if (_rawBytes is null
                || _rawWidth <= 0
                || _rawHeight <= 0
                || !SnapshotViewportGeometry.Contains(_rawBounds, region))
            {
                return false;
            }

            stride = region.Width * 4;
            buffer = new byte[stride * region.Height];
            var startX = region.X - _rawBounds.X;
            var startY = region.Y - _rawBounds.Y;
            for (var y = 0; y < region.Height; y++)
            {
                var srcOffset = ((startY + y) * _rawStride) + (startX * 4);
                var dstOffset = y * stride;
                Buffer.BlockCopy(_rawBytes, srcOffset, buffer, dstOffset, stride);
            }

            return true;
        }
    }

    internal static void ReleaseSnapshot()
    {
        lock (SyncRoot)
        {
            Interlocked.Increment(ref _captureVersion);
            _rawBytes = null;
            _rawWidth = 0;
            _rawHeight = 0;
            _rawStride = 0;
            _rawBounds = default;
        }

        MagnifierCaptureWorker.Release();
    }

    internal static void DeleteImageFile(string? path) => DeleteFile(path);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr windowHandle);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr windowHandle, uint flags);

    private static bool IsOffAllDisplays(IntPtr windowHandle) =>
        MonitorFromWindow(windowHandle, 0) == IntPtr.Zero;

    private static bool TryCopyFromScreenBytes(
        RectInt32 region,
        out byte[] bytes,
        out int stride)
    {
        bytes = [];
        stride = 0;
        using var bitmap = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(
                region.X,
                region.Y,
                0,
                0,
                new Size(region.Width, region.Height),
                CopyPixelOperation.SourceCopy);
        }

        bytes = ReadPixels(bitmap, out stride);
        return bytes.Length > 0;
    }

    private static Bitmap CreateBitmapFromBytes(int width, int height, int stride, byte[] bytes)
    {
        var result = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        WritePixels(result, bytes, stride);
        return result;
    }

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
    internal static byte[] ApplyBoxBlurBytes(
        byte[] sourceBytes,
        int width,
        int height,
        int stride,
        int radius,
        CancellationToken cancellationToken = default)
    {
        if (radius <= 0)
        {
            var copy = new byte[sourceBytes.Length];
            Buffer.BlockCopy(sourceBytes, 0, copy, 0, sourceBytes.Length);
            return copy;
        }

        var current = sourceBytes;
        var temp = new byte[sourceBytes.Length];
        var passRadius = Math.Max(1, (radius + 1) / 3);
        var parallelOptions = new ParallelOptions { CancellationToken = cancellationToken };

        for (var pass = 0; pass < 3; pass++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BlurHorizontal(current, temp, width, height, stride, passRadius, parallelOptions);
            var vertical = pass == 0 && ReferenceEquals(current, sourceBytes)
                ? new byte[sourceBytes.Length]
                : current;
            cancellationToken.ThrowIfCancellationRequested();
            BlurVertical(temp, vertical, width, height, stride, passRadius, parallelOptions);
            current = vertical;
        }

        return current;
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
        int width, int height, int stride, int radius, ParallelOptions parallelOptions)
    {
        var window = (radius * 2) + 1;
        Parallel.For(0, height, parallelOptions, y =>
        {
            var row = y * stride;
            int sumB = 0, sumG = 0, sumR = 0, sumA = 0;
            for (var offset = -radius; offset <= radius; offset++)
            {
                var x = Math.Clamp(offset, 0, width - 1);
                var idx = row + (x * 4);
                sumB += source[idx];
                sumG += source[idx + 1];
                sumR += source[idx + 2];
                sumA += source[idx + 3];
            }

            for (var x = 0; x < width; x++)
            {
                var outIdx = row + (x * 4);
                destination[outIdx] = (byte)(sumB / window);
                destination[outIdx + 1] = (byte)(sumG / window);
                destination[outIdx + 2] = (byte)(sumR / window);
                destination[outIdx + 3] = (byte)(sumA / window);

                var removeX = Math.Clamp(x - radius, 0, width - 1);
                var addX = Math.Clamp(x + radius + 1, 0, width - 1);
                var remIdx = row + (removeX * 4);
                var addIdx = row + (addX * 4);
                sumB += source[addIdx] - source[remIdx];
                sumG += source[addIdx + 1] - source[remIdx + 1];
                sumR += source[addIdx + 2] - source[remIdx + 2];
                sumA += source[addIdx + 3] - source[remIdx + 3];
            }
        });
    }

    private static void BlurVertical(byte[] source, byte[] destination,
        int width, int height, int stride, int radius, ParallelOptions parallelOptions)
    {
        var window = (radius * 2) + 1;
        Parallel.For(0, width, parallelOptions, x =>
        {
            var colOffset = x * 4;
            int sumB = 0, sumG = 0, sumR = 0, sumA = 0;
            for (var offset = -radius; offset <= radius; offset++)
            {
                var y = Math.Clamp(offset, 0, height - 1);
                var idx = (y * stride) + colOffset;
                sumB += source[idx];
                sumG += source[idx + 1];
                sumR += source[idx + 2];
                sumA += source[idx + 3];
            }

            for (var y = 0; y < height; y++)
            {
                var outIdx = (y * stride) + colOffset;
                destination[outIdx] = (byte)(sumB / window);
                destination[outIdx + 1] = (byte)(sumG / window);
                destination[outIdx + 2] = (byte)(sumR / window);
                destination[outIdx + 3] = (byte)(sumA / window);

                var removeY = Math.Clamp(y - radius, 0, height - 1);
                var addY = Math.Clamp(y + radius + 1, 0, height - 1);
                var remIdx = (removeY * stride) + colOffset;
                var addIdx = (addY * stride) + colOffset;
                sumB += source[addIdx] - source[remIdx];
                sumG += source[addIdx + 1] - source[remIdx + 1];
                sumR += source[addIdx + 2] - source[remIdx + 2];
                sumA += source[addIdx + 3] - source[remIdx + 3];
            }
        });
    }

    /// <summary>
    /// Captures the live desktop behind SoundView using an alpha-zero Magnification child window
    /// on a dedicated STA worker thread. SoundView's own HWNDs are excluded via MagSetWindowFilterList
    /// so the window never needs to hide or set WDA_EXCLUDEFROMCAPTURE.
    /// </summary>
    private static class MagnifierCaptureWorker
    {
        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsVisible = 0x10000000;
        private const int WsChild = 0x40000000;
        private const int WsClipChildren = 0x02000000;
        private const int WsExLayered = 0x00080000;
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const int MwFilterModeExclude = 0;
        private const uint LwaAlpha = 0x00000002;
        private const uint PwRenderFullContent = 0x00000002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const string HostClassName = "SoundViewMagHost";

        private static readonly object WorkerLock = new();
        private static BlockingCollection<Action>? _queue;
        private static Thread? _thread;
        private static readonly WndProcDelegate HostWndProc = DefWindowProcW;
        private static bool _classRegistered;
        private static IntPtr _hostHwnd;
        private static IntPtr _magHwnd;
        private static RectInt32 _currentRegion;
        private static bool _warmedUp;
        private static readonly uint CurrentProcessId = (uint)Environment.ProcessId;

        internal static bool TryCaptureBytes(
            RectInt32 region,
            IntPtr excludeWindowHandle,
            out byte[]? bytes,
            out int stride)
        {
            byte[]? capturedBytes = null;
            var capturedStride = 0;
            var ok = false;
            using var done = new ManualResetEventSlim(false);

            EnsureWorker().Add(() =>
            {
                try
                {
                    ok = CaptureCore(region, excludeWindowHandle, out capturedBytes, out capturedStride);
                }
                catch
                {
                    ok = false;
                }
                finally
                {
                    done.Set();
                }
            });

            done.Wait();
            bytes = capturedBytes;
            stride = capturedStride;
            return ok;
        }

        internal static void Release()
        {
            BlockingCollection<Action>? queue;
            lock (WorkerLock)
            {
                queue = _queue;
            }

            if (queue is null)
            {
                return;
            }

            queue.Add(DestroyWindowsCore);
        }

        private static BlockingCollection<Action> EnsureWorker()
        {
            lock (WorkerLock)
            {
                if (_queue is not null && _thread is { IsAlive: true })
                {
                    return _queue;
                }

                _queue = new BlockingCollection<Action>();
                var queue = _queue;
                _thread = new Thread(() => RunWorkerLoop(queue))
                {
                    IsBackground = true,
                    Name = "SoundView.MagnifierBackdropWorker",
                };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
                return _queue;
            }
        }

        private static void RunWorkerLoop(BlockingCollection<Action> queue)
        {
            var magInitialized = MagInitialize();
            try
            {
                foreach (var work in queue.GetConsumingEnumerable())
                {
                    if (!magInitialized)
                    {
                        magInitialized = MagInitialize();
                    }

                    work();
                }
            }
            finally
            {
                DestroyWindowsCore();
                if (magInitialized)
                {
                    _ = MagUninitialize();
                }
            }
        }

        private static bool CaptureCore(
            RectInt32 region,
            IntPtr excludeWindowHandle,
            out byte[]? bytes,
            out int stride)
        {
            bytes = null;
            stride = 0;
            if (region.Width <= 0 || region.Height <= 0)
            {
                return false;
            }

            if (!EnsureHostAndMagnifier(region))
            {
                return false;
            }

            var filterList = BuildExcludeFilterList(excludeWindowHandle, _hostHwnd);
            if (!MagSetWindowFilterList(_magHwnd, MwFilterModeExclude, filterList.Length, filterList))
            {
                return false;
            }

            var srcRect = new RECT
            {
                left = region.X,
                top = region.Y,
                right = region.X + region.Width,
                bottom = region.Y + region.Height,
            };

            if (!_warmedUp)
            {
                for (var i = 0; i < 2; i++)
                {
                    _ = MagSetWindowSource(_magHwnd, srcRect);
                    PumpMessages();
                    _ = DwmFlush();
                }
                _warmedUp = true;
            }
            else
            {
                _ = MagSetWindowSource(_magHwnd, srcRect);
                PumpMessages();
            }

            using var bitmap = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppPArgb);
            if (!TryPrintHostToBitmap(_hostHwnd, bitmap))
            {
                return false;
            }

            bytes = ReadPixels(bitmap, out stride);
            var centerIndex = ((region.Height / 2) * stride) + ((region.Width / 2) * 4) + 3;
            if (centerIndex < bytes.Length && bytes[centerIndex] == 0)
            {
                _ = DwmFlush();
                _ = MagSetWindowSource(_magHwnd, srcRect);
                PumpMessages();
                if (!TryPrintHostToBitmap(_hostHwnd, bitmap))
                {
                    return false;
                }

                bytes = ReadPixels(bitmap, out stride);
            }

            return centerIndex < bytes.Length && bytes[centerIndex] != 0;
        }

        private static bool TryPrintHostToBitmap(IntPtr hostHwnd, Bitmap bitmap)
        {
            using var graphics = Graphics.FromImage(bitmap);
            var hdc = graphics.GetHdc();
            try
            {
                return PrintWindow(hostHwnd, hdc, PwRenderFullContent);
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }
        }

        private static bool EnsureHostAndMagnifier(RectInt32 region)
        {
            var hInstance = GetModuleHandleW(null);
            if (!_classRegistered)
            {
                var wcx = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = HostWndProc,
                    hInstance = hInstance,
                    hbrBackground = IntPtr.Zero,
                    lpszClassName = HostClassName,
                };
                _ = RegisterClassExW(ref wcx);
                _classRegistered = true;
            }

            if (_hostHwnd == IntPtr.Zero || !IsWindow(_hostHwnd)
                || _magHwnd == IntPtr.Zero || !IsWindow(_magHwnd))
            {
                DestroyWindowsCore();
                _hostHwnd = CreateWindowExW(
                    WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate,
                    HostClassName,
                    string.Empty,
                    WsPopup | WsVisible | WsClipChildren,
                    region.X,
                    region.Y,
                    region.Width,
                    region.Height,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    hInstance,
                    IntPtr.Zero);
                if (_hostHwnd == IntPtr.Zero)
                {
                    return false;
                }

                _ = SetLayeredWindowAttributes(_hostHwnd, 0, 0, LwaAlpha);
                _magHwnd = CreateWindowExW(
                    0,
                    "Magnifier",
                    string.Empty,
                    WsChild | WsVisible,
                    0,
                    0,
                    region.Width,
                    region.Height,
                    _hostHwnd,
                    IntPtr.Zero,
                    hInstance,
                    IntPtr.Zero);
                if (_magHwnd == IntPtr.Zero)
                {
                    DestroyWindowsCore();
                    return false;
                }

                _currentRegion = region;
                _warmedUp = false;
                return true;
            }

            if (_currentRegion.X != region.X
                || _currentRegion.Y != region.Y
                || _currentRegion.Width != region.Width
                || _currentRegion.Height != region.Height)
            {
                var sizeChanged = _currentRegion.Width != region.Width || _currentRegion.Height != region.Height;
                _ = SetWindowPos(
                    _hostHwnd,
                    IntPtr.Zero,
                    region.X,
                    region.Y,
                    region.Width,
                    region.Height,
                    SwpNoZOrder | SwpNoActivate);
                if (sizeChanged)
                {
                    _ = SetWindowPos(
                        _magHwnd,
                        IntPtr.Zero,
                        0,
                        0,
                        region.Width,
                        region.Height,
                        SwpNoZOrder | SwpNoActivate);
                    _warmedUp = false;
                }

                _currentRegion = region;
            }

            return true;
        }

        private static IntPtr[] BuildExcludeFilterList(IntPtr primaryExcludeHwnd, IntPtr hostHwnd)
        {
            var list = new List<IntPtr>(4);
            if (primaryExcludeHwnd != IntPtr.Zero)
            {
                list.Add(primaryExcludeHwnd);
            }
            if (hostHwnd != IntPtr.Zero && hostHwnd != primaryExcludeHwnd)
            {
                list.Add(hostHwnd);
            }

            _ = EnumWindows((hwnd, _) =>
            {
                if (hwnd != primaryExcludeHwnd
                    && hwnd != hostHwnd
                    && IsWindowVisible(hwnd)
                    && GetWindowThreadProcessId(hwnd, out var pid) != 0
                    && pid == CurrentProcessId)
                {
                    list.Add(hwnd);
                }
                return true;
            }, IntPtr.Zero);

            return list.ToArray();
        }

        private static void DestroyWindowsCore()
        {
            if (_magHwnd != IntPtr.Zero)
            {
                _ = DestroyWindow(_magHwnd);
                _magHwnd = IntPtr.Zero;
            }
            if (_hostHwnd != IntPtr.Zero)
            {
                _ = DestroyWindow(_hostHwnd);
                _hostHwnd = IntPtr.Zero;
            }
            _currentRegion = default;
            _warmedUp = false;
        }

        private static void PumpMessages()
        {
            while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1))
            {
                _ = TranslateMessage(ref msg);
                _ = DispatchMessageW(ref msg);
            }
        }

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int pt_x;
            public int pt_y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public WndProcDelegate lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagInitialize();

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagUninitialize();

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagSetWindowSource(IntPtr hwnd, RECT rect);

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagSetWindowFilterList(
            IntPtr hwnd,
            int dwFilterMode,
            int count,
            IntPtr[] pHWND);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            int dwExStyle,
            string lpClassName,
            string lpWindowName,
            int dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetLayeredWindowAttributes(
            IntPtr hwnd,
            uint crKey,
            byte bAlpha,
            uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PeekMessageW(
            out MSG lpMsg,
            IntPtr hWnd,
            uint wMsgFilterMin,
            uint wMsgFilterMax,
            uint wRemoveMsg);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string? lpModuleName);
    }
}
