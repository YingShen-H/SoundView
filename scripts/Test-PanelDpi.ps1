[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ExecutablePath,
    [ValidateRange(0, 20)][int]$ReopenCount = 3
)

# Run against the deployed app: unit conversion tests cannot detect a stale or
# rounded native DPI source. ReopenCount=0 checks the currently displayed monitor.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
if (-not ('PanelDpiProbe' -as [type])) {
    Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class PanelDpiProbe {
    public delegate bool EnumProc(IntPtr window, IntPtr parameter);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MonitorInfo {
        public int Size; public Rect Monitor, Work; public uint Flags;
    }
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect bounds);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    public static IntPtr FindRoot(uint pid) {
        IntPtr result = IntPtr.Zero;
        EnumWindows((window, unused) => {
            uint owner; GetWindowThreadProcessId(window, out owner);
            if (owner != pid) return true;
            var name = new StringBuilder(128); GetClassName(window, name, name.Capacity);
            if (name.ToString() != "WinUIDesktopWin32WindowClass") return true;
            result = window; return false;
        }, IntPtr.Zero);
        return result;
    }
}
'@
}

$oldContext = [PanelDpiProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
try {
    $resolvedPath = (Resolve-Path -LiteralPath $ExecutablePath).Path
    $app = Get-Process | Where-Object Path -eq $resolvedPath | Select-Object -First 1
    if (-not $app) { throw "Test app is not running: $resolvedPath" }
    $windowHandle = [PanelDpiProbe]::FindRoot($app.Id)
    if ($windowHandle -eq [IntPtr]::Zero) { throw 'SoundView window not found.' }

    $cycles = [Math]::Max(1, $ReopenCount)
    for ($cycle = 1; $cycle -le $cycles; $cycle++) {
        if ($ReopenCount -gt 0) {
            [PanelDpiProbe]::PostMessage($windowHandle, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
            Start-Sleep -Milliseconds 650
            [PanelDpiProbe]::PostMessage($windowHandle, 0x111, [IntPtr]1001, [IntPtr]::Zero) | Out-Null
            # Wait for the queued open command instead of clicking a parked HWND
            # when a busy UI thread takes longer than an arbitrary delay.
            $openDeadline = [DateTime]::UtcNow.AddSeconds(3)
            $rect = [PanelDpiProbe+Rect]::new()
            do {
                [PanelDpiProbe]::GetWindowRect($windowHandle, [ref]$rect) | Out-Null
                $shown = [PanelDpiProbe]::MonitorFromWindow($windowHandle, 0) -ne [IntPtr]::Zero
                if ($shown) { break }
                Start-Sleep -Milliseconds 25
            } while ([DateTime]::UtcNow -lt $openDeadline)
            if (-not $shown) { throw 'Timed out waiting for the panel to open.' }
            # The title itself opens settings. Focus the empty outer padding.
            [PanelDpiProbe]::SetCursorPos($rect.Right - 10, $rect.Top + 60) | Out-Null
            [PanelDpiProbe]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
            [PanelDpiProbe]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
        }

        # Let opening, XAML layout and a refreshed application list settle.
        Start-Sleep -Milliseconds 1200
        $rect = [PanelDpiProbe+Rect]::new()
        [PanelDpiProbe]::GetWindowRect($windowHandle, [ref]$rect) | Out-Null
        $monitor = [PanelDpiProbe]::MonitorFromWindow($windowHandle, 0)
        if ($monitor -eq [IntPtr]::Zero) { throw 'Panel remained parked off screen.' }
        $info = [PanelDpiProbe+MonitorInfo]::new()
        $info.Size = [Runtime.InteropServices.Marshal]::SizeOf($info)
        if (-not [PanelDpiProbe]::GetMonitorInfo($monitor, [ref]$info)) { throw 'Cannot read panel work area.' }
        $dpi = [PanelDpiProbe]::GetDpiForWindow($windowHandle)
        $scale = $dpi / 96.0
        $margin = [Math]::Ceiling(8 * $scale)
        $expectedWidth = [Math]::Min([Math]::Ceiling(520 * $scale), $info.Work.Right - $info.Work.Left - 2 * $margin)
        $actualWidth = $rect.Right - $rect.Left
        if ($actualWidth -ne $expectedWidth) {
            throw "Cycle ${cycle}: actual DPI=$dpi, panel width=$actualWidth, expected=$expectedWidth. Native DPI and XAML sizing disagree."
        }

        $window = [System.Windows.Automation.AutomationElement]::FromHandle($windowHandle)
        $icons = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'AppIconButton'))
        $maxHeight = $info.Work.Bottom - $info.Work.Top - 2 * $margin
        # A screen-height-clamped panel intentionally scrolls. With spare room,
        # every application icon must be fully visible (28 DIP in RoutePanelView).
        if (($rect.Bottom - $rect.Top) -lt $maxHeight - 1) {
            foreach ($icon in $icons) {
                $bounds = $icon.Current.BoundingRectangle
                if ($icon.Current.IsOffscreen -or $bounds.Height -lt 28 * $scale - 1) {
                    throw "Cycle ${cycle}: application row clipped: $bounds, expected icon height=$([Math]::Round(28 * $scale, 2))."
                }
            }
        }

        [pscustomobject]@{
            Cycle=$cycle; PID=$app.Id; Dpi=$dpi; Width=$actualWidth
            Height=($rect.Bottom - $rect.Top); ApplicationRows=$icons.Count
        } | ConvertTo-Json -Compress
    }
}
finally {
    [PanelDpiProbe]::SetThreadDpiAwarenessContext($oldContext) | Out-Null
}
