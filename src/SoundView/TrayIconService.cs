using System.ComponentModel;
using System.Runtime.InteropServices;
using SoundView.App.Services;
using SoundView.Platform.Windows;
using SoundView.Shared;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using Windows.Graphics;

namespace SoundView.App;

internal sealed class TrayIconService : IDisposable
{
    private const int GwlWndProc = -4;
    private const int WmApp = 0x8000;
    private const int WmClose = 0x0010;
    private const int WmCommand = 0x0111;
    private const int WmDisplayChange = 0x007E;
    private const int WmSettingChange = 0x001A;
    private const int WmThemeChanged = 0x031A;
    private const int WmDpiChanged = 0x02E0;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const int WmTrayIcon = WmApp + 1;
    private const int ScClose = 0xF060;
    private const uint MenuOpen = 1001;
    private const uint MenuExit = 1002;
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmNoNotify = 0x0080;
    private const uint TpmReturnCmd = 0x0100;
    private const uint IdiApplication = 32512;

    private readonly DispatcherQueue _dispatcherQueue;
    private readonly IntPtr _windowHandle;
    private readonly WndProc _windowProcedure;
    private readonly MonitorInterfaceWatcher _monitorWatcher;
    private readonly uint _iconId = (uint)Environment.ProcessId;
    private IntPtr _previousWindowProcedure;
    private IntPtr _iconHandle;
    private bool _lightTaskbar;
    private int _iconSize;
    private bool _disposed;
    private bool _allowWindowClose;
    private bool _leftButtonDown;
    private bool _toggleDispatchPending;
    private DateTimeOffset _clickProtectionUntil;

    public TrayIconService(IntPtr windowHandle, DispatcherQueue dispatcherQueue)
    {
        _windowHandle = windowHandle;
        _dispatcherQueue = dispatcherQueue;
        _windowProcedure = WindowProcedure;
        _previousWindowProcedure = NativeMethods.SetWindowLongPtr(
            _windowHandle,
            GwlWndProc,
            Marshal.GetFunctionPointerForDelegate(_windowProcedure));

        if (_previousWindowProcedure == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to install the tray window hook.");
        }

        try
        {
            _lightTaskbar = ReadTaskbarLightTheme();
            _iconSize = GetTrayIconSize();
            _iconHandle = LoadApplicationIcon(_lightTaskbar, _iconSize);
            var data = CreateIconData(_iconHandle);
            if (!NativeMethods.Shell_NotifyIcon(NimAdd, ref data))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to create the tray icon.");
            }
            _monitorWatcher = new MonitorInterfaceWatcher(
                MonitorEnumerator.InvalidateHardwareIdentityCache, DiagnosticsLogService.Write);
        }
        catch
        {
            RestoreWindowProcedure();
            DestroyIcon();
            throw;
        }
    }

    public event EventHandler? OpenRequested;

    public event EventHandler? ToggleRequested;

    public event EventHandler? ExitRequested;

    public event EventHandler? HideToTrayRequested;

    public bool IsLeftClickInProgress => _leftButtonDown || _toggleDispatchPending;

    public bool IsClickProtectionActive =>
        IsLeftClickInProgress || DateTimeOffset.UtcNow < _clickProtectionUntil;

    public bool TryGetIconBounds(out RectInt32 bounds)
    {
        var identifier = new NOTIFYICONIDENTIFIER
        {
            Size = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            WindowHandle = _windowHandle,
            IconId = _iconId,
        };

        if (NativeMethods.Shell_NotifyIconGetRect(ref identifier, out var iconRectangle) >= 0)
        {
            var width = iconRectangle.Right - iconRectangle.Left;
            var height = iconRectangle.Bottom - iconRectangle.Top;
            if (width > 0 && height > 0)
            {
                bounds = new RectInt32(
                    iconRectangle.Left,
                    iconRectangle.Top,
                    width,
                    height);
                return true;
            }
        }

        bounds = default;
        return false;
    }

    public void AllowWindowClose()
    {
        _allowWindowClose = true;
    }

    public void ShowContextMenu()
    {
        var menu = NativeMethods.CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            NativeMethods.AppendMenu(menu, MfString, MenuOpen, "打开 SoundView");
            NativeMethods.AppendMenu(menu, MfSeparator, 0, string.Empty);
            NativeMethods.AppendMenu(menu, MfString, MenuExit, "退出");

            NativeMethods.GetCursorPos(out var cursorPosition);
            NativeMethods.SetForegroundWindow(_windowHandle);
            var command = NativeMethods.TrackPopupMenuEx(
                menu,
                TpmRightButton | TpmNoNotify | TpmReturnCmd,
                cursorPosition.X,
                cursorPosition.Y,
                _windowHandle,
                IntPtr.Zero);
            NativeMethods.PostMessage(_windowHandle, 0, IntPtr.Zero, IntPtr.Zero);

            if (command == MenuOpen)
            {
                OpenRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (command == MenuExit)
            {
                ExitRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            NativeMethods.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _monitorWatcher.Dispose();
        var data = CreateIconData(_iconHandle);
        NativeMethods.Shell_NotifyIcon(NimDelete, ref data);
        RestoreWindowProcedure();
        DestroyIcon();
        GC.SuppressFinalize(this);
    }

    private IntPtr WindowProcedure(IntPtr windowHandle, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message is WmSettingChange or WmThemeChanged or WmDpiChanged or WmDisplayChange)
        {
            _dispatcherQueue.TryEnqueue(RefreshTrayArtwork);
        }
        if (message == WmDisplayChange)
        {
            MonitorEnumerator.InvalidateHardwareIdentityCache();
        }

        if (message == WmTrayIcon && lParam.ToInt32() == WmLButtonDown)
        {
            _leftButtonDown = true;
            _clickProtectionUntil = DateTimeOffset.UtcNow.AddMilliseconds(450);
            return IntPtr.Zero;
        }

        if (message == WmTrayIcon && lParam.ToInt32() == WmLButtonUp)
        {
            _leftButtonDown = false;
            _clickProtectionUntil = DateTimeOffset.UtcNow.AddMilliseconds(450);
            _toggleDispatchPending = true;
            if (!_dispatcherQueue.TryEnqueue(DispatchToggleRequested))
            {
                DispatchToggleRequested();
            }

            return IntPtr.Zero;
        }

        if (message == WmTrayIcon && lParam.ToInt32() == WmRButtonUp)
        {
            _dispatcherQueue.TryEnqueue(ShowContextMenu);
            return IntPtr.Zero;
        }

        if (message == WmCommand)
        {
            var command = unchecked((uint)wParam.ToInt64()) & 0xFFFF;
            if (command == MenuOpen)
            {
                OpenRequested?.Invoke(this, EventArgs.Empty);
                return IntPtr.Zero;
            }

            if (command == MenuExit)
            {
                ExitRequested?.Invoke(this, EventArgs.Empty);
                return IntPtr.Zero;
            }
        }

        if (message == WmClose || (message == 0x0112 && ((wParam.ToInt64() & 0xFFF0) == ScClose)))
        {
            if (!_allowWindowClose)
            {
                HideToTrayRequested?.Invoke(this, EventArgs.Empty);
                return IntPtr.Zero;
            }
        }

        return NativeMethods.CallWindowProc(_previousWindowProcedure, windowHandle, message, wParam, lParam);
    }

    private void DispatchToggleRequested()
    {
        _toggleDispatchPending = false;
        ToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    private NOTIFYICONDATA CreateIconData(IntPtr iconHandle)
    {
        return new NOTIFYICONDATA
        {
            Size = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            WindowHandle = _windowHandle,
            IconId = _iconId,
            Flags = NifMessage | NifIcon | NifTip,
            CallbackMessage = WmTrayIcon,
            IconHandle = iconHandle,
            Tip = "SoundView",
            Info = string.Empty,
            InfoTitle = string.Empty,
        };
    }

    internal static System.Drawing.Icon LoadPackagedTrayIcon(bool lightTaskbar, int size)
    {
        var name = lightTaskbar ? "SoundView.Assets.Tray.Light.ico" : "SoundView.Assets.Tray.Dark.ico";
        using var stream = typeof(TrayIconService).Assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException("SoundView tray artwork is missing.", name);
        return new System.Drawing.Icon(stream, new System.Drawing.Size(size, size));
    }

    private static bool ReadTaskbarLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            // Follow the taskbar when Windows and application themes differ.
            var light = key?.GetValue("SystemUsesLightTheme") as int?
                ?? key?.GetValue("AppsUseLightTheme") as int? ?? 0;
            return light != 0;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            DiagnosticsLogService.Write("tray-theme-read", exception);
            return false;
        }
    }

    private int GetTrayIconSize()
    {
        var taskbar = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (TryGetIconBounds(out var bounds))
        {
            var monitor = NativeMethods.MonitorFromPoint(
                new POINT { X = bounds.X + bounds.Width / 2, Y = bounds.Y + bounds.Height / 2 }, 2);
            if (taskbar == IntPtr.Zero || NativeMethods.MonitorFromWindow(taskbar, 2) != monitor)
            {
                var secondary = IntPtr.Zero;
                while ((secondary = NativeMethods.FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                {
                    if (NativeMethods.MonitorFromWindow(secondary, 2) != monitor) continue;
                    taskbar = secondary;
                    break;
                }
            }
        }
        var taskbarDpi = taskbar == IntPtr.Zero ? 0 : NativeMethods.GetDpiForWindow(taskbar);
        return ResolveTrayIconSize(taskbarDpi, NativeMethods.GetDpiForWindow(_windowHandle));
    }

    internal static int ResolveTrayIconSize(uint taskbarDpi, uint windowDpi) =>
        Math.Clamp((int)Math.Round(16 * Math.Max(96u, taskbarDpi != 0 ? taskbarDpi : windowDpi) / 96d), 16, 32);

    private void RefreshTrayArtwork()
    {
        if (_disposed) return;
        var light = ReadTaskbarLightTheme();
        var size = GetTrayIconSize();
        if (light == _lightTaskbar && size == _iconSize) return;
        var replacement = LoadApplicationIcon(light, size);
        var data = CreateIconData(replacement);
        if (NativeMethods.Shell_NotifyIcon(NimModify, ref data))
        {
            DestroyIcon();
            _iconHandle = replacement;
            _lightTaskbar = light;
            _iconSize = size;
        }
        else if (replacement != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(replacement);
        }
    }

    private static IntPtr LoadApplicationIcon(bool lightTaskbar, int size)
    {
        try
        {
            using var icon = LoadPackagedTrayIcon(lightTaskbar, size);
            var ownedHandle = NativeMethods.CopyIcon(icon.Handle);
            if (ownedHandle != IntPtr.Zero) return ownedHandle;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or ExternalException)
        {
            DiagnosticsLogService.Write("tray-artwork-load", exception);
        }

        // Keep the existing executable/system fallback if artwork cannot be loaded.
        var executablePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            var extracted = NativeMethods.ExtractIcon(IntPtr.Zero, executablePath, 0);
            if (extracted != IntPtr.Zero)
            {
                return extracted;
            }
        }

        var systemVolumeIcon = LoadSystemVolumeIcon();
        if (systemVolumeIcon != IntPtr.Zero)
        {
            return systemVolumeIcon;
        }

        return NativeMethods.LoadIcon(IntPtr.Zero, new IntPtr(IdiApplication));
    }

    private static IntPtr LoadSystemVolumeIcon()
    {
        var windowsVolumeIcon = CreateSegoeVolumeIcon();
        if (windowsVolumeIcon != IntPtr.Zero)
        {
            return windowsVolumeIcon;
        }

        var systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (string.IsNullOrWhiteSpace(systemDirectory))
        {
            return IntPtr.Zero;
        }

        var soundVolumePath = Path.Combine(systemDirectory, "SndVol.exe");
        return File.Exists(soundVolumePath)
            ? NativeMethods.ExtractIcon(IntPtr.Zero, soundVolumePath, 0)
            : IntPtr.Zero;
    }

    private static IntPtr CreateSegoeVolumeIcon()
    {
        const int size = 32;
        var pixels = new byte[size * size * 4];
        Array.Fill(pixels, byte.MaxValue);

        var bitmapInfo = new BITMAPINFO
        {
            Header = new BITMAPINFOHEADER
            {
                Size = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                Width = size,
                Height = -size,
                Planes = 1,
                BitCount = 32,
                Compression = 0,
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
            return IntPtr.Zero;
        }

        Marshal.Copy(pixels, 0, pixelPointer, pixels.Length);
        var deviceContext = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
        if (deviceContext == IntPtr.Zero)
        {
            NativeMethods.DeleteObject(colorBitmap);
            return IntPtr.Zero;
        }

        var previousBitmap = NativeMethods.SelectObject(deviceContext, colorBitmap);
        var font = NativeMethods.CreateFont(
            -26,
            0,
            0,
            0,
            400,
            false,
            false,
            false,
            1,
            0,
            0,
            4,
            0,
            "Segoe MDL2 Assets");
        var textRectangle = new RECT { Right = size, Bottom = size };
        if (font != IntPtr.Zero)
        {
            var previousFont = NativeMethods.SelectObject(deviceContext, font);
            NativeMethods.SetBkMode(deviceContext, 1);
            NativeMethods.SetTextColor(deviceContext, 0);
            NativeMethods.DrawText(
                deviceContext,
                "\uE767",
                -1,
                ref textRectangle,
                0x0001 | 0x0004 | 0x0020 | 0x0800);
            NativeMethods.SelectObject(deviceContext, previousFont);
            NativeMethods.DeleteObject(font);
        }

        NativeMethods.SelectObject(deviceContext, previousBitmap);
        NativeMethods.DeleteDC(deviceContext);

        Marshal.Copy(pixelPointer, pixels, 0, pixels.Length);
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            var alpha = (byte)(255 - (pixels[offset] + pixels[offset + 1] + pixels[offset + 2]) / 3);
            pixels[offset] = 0;
            pixels[offset + 1] = 0;
            pixels[offset + 2] = 0;
            pixels[offset + 3] = alpha;
        }
        Marshal.Copy(pixels, 0, pixelPointer, pixels.Length);

        var maskBitmap = NativeMethods.CreateBitmap(size, size, 1, 1, new byte[size * size / 8]);
        if (maskBitmap == IntPtr.Zero)
        {
            NativeMethods.DeleteObject(colorBitmap);
            return IntPtr.Zero;
        }

        var iconInfo = new ICONINFO
        {
            IsIcon = true,
            MaskBitmap = maskBitmap,
            ColorBitmap = colorBitmap,
        };
        var icon = NativeMethods.CreateIconIndirect(ref iconInfo);
        NativeMethods.DeleteObject(maskBitmap);
        NativeMethods.DeleteObject(colorBitmap);
        return icon;
    }

    private void RestoreWindowProcedure()
    {
        if (_previousWindowProcedure != IntPtr.Zero)
        {
            NativeMethods.SetWindowLongPtr(_windowHandle, GwlWndProc, _previousWindowProcedure);
            _previousWindowProcedure = IntPtr.Zero;
        }
    }

    private void DestroyIcon()
    {
        if (_iconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint Size;
        public IntPtr WindowHandle;
        public uint IconId;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr IconHandle;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;

        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;

        public uint TimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;
        public uint InfoFlags;
        public Guid ItemGuid;
        public IntPtr BalloonIconHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public uint Size;
        public IntPtr WindowHandle;
        public uint IconId;
        public Guid ItemGuid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool IsIcon;
        public uint HotspotX;
        public uint HotspotY;
        public IntPtr MaskBitmap;
        public IntPtr ColorBitmap;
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

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProc(IntPtr windowHandle, uint message, IntPtr wParam, IntPtr lParam);

    private static class NativeMethods
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr FindWindow(string className, string? windowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? windowName);

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromPoint(POINT point, uint flags);

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

        [DllImport("user32.dll")]
        internal static extern uint GetDpiForWindow(IntPtr windowHandle);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr CopyIcon(IntPtr icon);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        internal static extern IntPtr SetWindowLongPtr(IntPtr windowHandle, int index, IntPtr newLong);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr CallWindowProc(
            IntPtr previousWindowProcedure,
            IntPtr windowHandle,
            uint message,
            IntPtr wParam,
            IntPtr lParam);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

        [DllImport("shell32.dll", SetLastError = true)]
        internal static extern int Shell_NotifyIconGetRect(
            ref NOTIFYICONIDENTIFIER identifier,
            out RECT iconRectangle);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr ExtractIcon(IntPtr instance, string fileName, uint iconIndex);

        [DllImport("user32.dll")]
        internal static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr CreateIconIndirect(ref ICONINFO iconInfo);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateDIBSection(
            IntPtr hdc,
            ref BITMAPINFO bitmapInfo,
            uint usage,
            out IntPtr bits,
            IntPtr section,
            uint offset);

        [DllImport("gdi32.dll")]
        internal static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

        [DllImport("gdi32.dll")]
        internal static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr graphicsObject);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr CreateFont(
            int height,
            int width,
            int escapement,
            int orientation,
            int weight,
            [MarshalAs(UnmanagedType.Bool)] bool italic,
            [MarshalAs(UnmanagedType.Bool)] bool underline,
            [MarshalAs(UnmanagedType.Bool)] bool strikeOut,
            byte characterSet,
            byte outputPrecision,
            byte clipPrecision,
            byte quality,
            byte pitchAndFamily,
            string faceName);

        [DllImport("gdi32.dll")]
        internal static extern int SetBkMode(IntPtr deviceContext, int backgroundMode);

        [DllImport("gdi32.dll")]
        internal static extern uint SetTextColor(IntPtr deviceContext, uint color);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int DrawText(
            IntPtr deviceContext,
            string text,
            int characterCount,
            ref RECT rectangle,
            uint format);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DeleteDC(IntPtr deviceContext);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateBitmap(
            int width,
            int height,
            uint planes,
            uint bitsPerPixel,
            byte[] bits);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DeleteObject(IntPtr objectHandle);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyIcon(IntPtr iconHandle);

        [DllImport("user32.dll")]
        internal static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool AppendMenu(IntPtr menu, uint flags, uint id, string text);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyMenu(IntPtr menu);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(IntPtr windowHandle);

        [DllImport("user32.dll")]
        internal static extern uint TrackPopupMenuEx(
            IntPtr menu,
            uint flags,
            int x,
            int y,
            IntPtr owner,
            IntPtr parameters);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PostMessage(IntPtr windowHandle, uint message, IntPtr wParam, IntPtr lParam);
    }
}
