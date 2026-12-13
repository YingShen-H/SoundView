using System.Runtime.InteropServices;

namespace SoundView.App.Services;
/// <summary>
/// WinUI 3 桌面端的滚轮输入存在间歇性丢失（microsoft-ui-xaml#5470/#10480）：
/// ScrollMode=Auto/Enabled、AddHandler 接管都拦不到事件。这里子类化 XAML 岛的
/// 输入子窗口（InputSiteWindowClass），在 Win32 层截获 WM_MOUSEWHEEL 并回调
/// 滚动逻辑，确定性绕开框架的输入管线。系统“悬停滚动非活动窗口”开启时滚轮
/// 投递到该子窗口；关闭时投递到焦点窗口后经 DefWindowProc 冒泡，同样会经过这里。
/// WinUI 3 desktop wheel input is intermittently dropped (#5470/#10480); neither
/// ScrollMode nor routed-event handlers see it reliably. Subclassing the XAML island's
/// input child HWND intercepts WM_MOUSEWHEEL at the Win32 layer and drives scrolling
/// deterministically, whichever routing mode the OS uses.
/// </summary>
internal static class PanelWheelInterceptor
{
    private const uint WmMouseWheel = 0x020A;
    private const nuint SubclassId = 2;

    private static readonly EnumChildProc ChildEnumerator = EnumChildCallback;
    private static readonly SubclassProc HookedProc = WindowProc;

    private static readonly HashSet<nint> _hookedWindows = [];
    private static Action<int>? _onWheel;

    internal static void Attach(nint topLevelHandle, Action<int> onWheel)
    {
        _onWheel = onWheel;
        _ = EnumChildWindows(topLevelHandle, ChildEnumerator, nint.Zero);
        Hook(topLevelHandle);
    }

    internal static void Detach()
    {
        foreach (var handle in _hookedWindows)
        {
            _ = RemoveWindowSubclass(handle, HookedProc, SubclassId);
        }

        _hookedWindows.Clear();
        _onWheel = null;
    }

    private static bool EnumChildCallback(nint handle, nint lParam)
    {
        Hook(handle);
        return true;
    }

    private static void Hook(nint handle)
    {
        if (handle == nint.Zero || _hookedWindows.Contains(handle))
        {
            return;
        }

        if (SetWindowSubclass(handle, HookedProc, SubclassId, 0))
        {
            _hookedWindows.Add(handle);
        }
    }

    private static nint WindowProc(
        nint handle,
        uint message,
        nint wParam,
        nint lParam,
        nuint subclassId,
        nuint refData)
    {
        if (message == WmMouseWheel)
        {
            var delta = (short)((long)wParam >> 16);
            if (delta != 0)
            {
                _onWheel?.Invoke(delta);
            }

            return nint.Zero;
        }

        return DefSubclassProc(handle, message, wParam, lParam);
    }

    private delegate bool EnumChildProc(nint handle, nint lParam);
    private delegate nint SubclassProc(
        nint handle,
        uint message,
        nint wParam,
        nint lParam,
        nuint subclassId,
        nuint refData);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumChildProc callback, nint lParam);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(
        nint handle,
        SubclassProc subclassProc,
        nuint subclassId,
        nuint refData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(
        nint handle,
        SubclassProc subclassProc,
        nuint subclassId);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern nint DefSubclassProc(
        nint handle,
        uint message,
        nint wParam,
        nint lParam);
}
