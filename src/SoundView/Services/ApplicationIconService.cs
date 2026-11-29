using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace SoundView.App.Services;

internal static class ApplicationIconService
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        string,
        Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Task<ImageSource?> LoadAsync(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return Task.FromResult<ImageSource?>(null);
        }

        return Cache.GetOrAdd(executablePath, LoadCoreAsync);
    }

    private static async Task<ImageSource?> LoadCoreAsync(string executablePath)
    {
        var shellIcon = TryLoadShellIcon(executablePath);
        if (shellIcon is not null)
        {
            return shellIcon;
        }

        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(executablePath);
            using var thumbnail = await file.GetThumbnailAsync(
                Windows.Storage.FileProperties.ThumbnailMode.SingleItem,
                48,
                Windows.Storage.FileProperties.ThumbnailOptions.ResizeThumbnail);
            if (thumbnail is null)
            {
                return null;
            }

            var image = new BitmapImage();
            await image.SetSourceAsync(thumbnail);
            return image;
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or UnauthorizedAccessException
                or FileNotFoundException
                or COMException
                or InvalidOperationException)
        {
            return null;
        }
    }

    private static ImageSource? TryLoadShellIcon(string executablePath)
    {
        const int size = 32;
        // Some shell icons (notably CloudMusic) draw their glyph right up to the
        // HICON bounds. Leave a two-pixel safety margin so the glyph is not
        // clipped when the icon is converted to a XAML bitmap.
        const int iconSize = 28;
        const int iconOffset = (size - iconSize) / 2;
        const uint shgfiIcon = 0x000000100;
        const uint diNormal = 0x00000003;
        const uint dibRgb = 0;

        try
        {
            var shellFileInfo = new SHFILEINFO();
            if (NativeMethods.SHGetFileInfo(
                    executablePath,
                    0,
                    ref shellFileInfo,
                    (uint)Marshal.SizeOf<SHFILEINFO>(),
                    shgfiIcon) == IntPtr.Zero
                || shellFileInfo.IconHandle == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var bitmapInfo = new BITMAPINFO
                {
                    Header = new BITMAPINFOHEADER
                    {
                        Size = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        Width = size,
                        Height = -size,
                        Planes = 1,
                        BitCount = 32,
                        Compression = dibRgb,
                    },
                };
                var colorBitmap = NativeMethods.CreateDIBSection(
                    IntPtr.Zero,
                    ref bitmapInfo,
                    0,
                    out var pixelPointer,
                    IntPtr.Zero,
                    0);
                if (colorBitmap == IntPtr.Zero || pixelPointer == IntPtr.Zero)
                {
                    return null;
                }

                try
                {
                    var deviceContext = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
                    if (deviceContext == IntPtr.Zero)
                    {
                        return null;
                    }

                    try
                    {
                        var previousBitmap = NativeMethods.SelectObject(deviceContext, colorBitmap);
                        try
                        {
                            NativeMethods.DrawIconEx(
                                deviceContext,
                                iconOffset,
                                iconOffset,
                                shellFileInfo.IconHandle,
                                iconSize,
                                iconSize,
                                0,
                                IntPtr.Zero,
                                diNormal);
                            var pixels = new byte[size * size * 4];
                            Marshal.Copy(pixelPointer, pixels, 0, pixels.Length);
                            var bitmap = new WriteableBitmap(size, size);
                            using var pixelStream = bitmap.PixelBuffer.AsStream();
                            pixelStream.Write(pixels, 0, pixels.Length);
                            bitmap.Invalidate();
                            return bitmap;
                        }
                        finally
                        {
                            NativeMethods.SelectObject(deviceContext, previousBitmap);
                        }
                    }
                    finally
                    {
                        NativeMethods.DeleteDC(deviceContext);
                    }
                }
                finally
                {
                    NativeMethods.DeleteObject(colorBitmap);
                }
            }
            finally
            {
                NativeMethods.DestroyIcon(shellFileInfo.IconHandle);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr IconHandle;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER Header;
        public RGBQUAD Colors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint ImageSize;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RGBQUAD
    {
        public byte Blue;
        public byte Green;
        public byte Red;
        public byte Reserved;
    }

    private static class NativeMethods
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr SHGetFileInfo(
            string path,
            uint fileAttributes,
            ref SHFILEINFO fileInfo,
            uint fileInfoSize,
            uint flags);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateDIBSection(
            IntPtr deviceContext,
            ref BITMAPINFO bitmapInfo,
            uint usage,
            out IntPtr bits,
            IntPtr section,
            uint offset);

        [DllImport("gdi32.dll")]
        internal static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

        [DllImport("gdi32.dll")]
        internal static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr graphicsObject);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DrawIconEx(
            IntPtr deviceContext,
            int x,
            int y,
            IntPtr iconHandle,
            int width,
            int height,
            uint step,
            IntPtr brush,
            uint flags);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DeleteDC(IntPtr deviceContext);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DeleteObject(IntPtr objectHandle);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyIcon(IntPtr iconHandle);
    }
}
