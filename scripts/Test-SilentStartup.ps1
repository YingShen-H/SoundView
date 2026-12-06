[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ExecutablePath
)

$ErrorActionPreference = 'Stop'
$executable = (Resolve-Path -LiteralPath $ExecutablePath).Path
if (Get-Process -ErrorAction SilentlyContinue | Where-Object Path -eq $executable) {
    throw 'The target application is already running. Exit it before running this check.'
}

if (-not ('SoundViewStartupProbe' -as [type])) {
    Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class SoundViewStartupProbe {
    [StructLayout(LayoutKind.Sequential)] struct IconIdentifier {
        public uint Size;
        public IntPtr Window;
        public uint Id;
        public Guid Guid;
    }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    public delegate bool EnumProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref IconIdentifier identifier, out Rect rect);
    public static bool HasTrayIcon(int processId) {
        var identifier = new IconIdentifier {
            Size = (uint)Marshal.SizeOf<IconIdentifier>(),
            Window = MainWindow(processId),
            Id = (uint)processId
        };
        return identifier.Window != IntPtr.Zero && Shell_NotifyIconGetRect(ref identifier, out _) >= 0;
    }
    public static IntPtr[] Windows(int processId) {
        var windows = new List<IntPtr>();
        EnumWindows((window, unused) => {
            uint owner; GetWindowThreadProcessId(window, out owner);
            if (owner == processId) windows.Add(window);
            return true;
        }, IntPtr.Zero);
        return windows.ToArray();
    }
    public static IntPtr MainWindow(int processId) {
        foreach (var window in Windows(processId)) {
            var name = new StringBuilder(128);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() == "WinUIDesktopWin32WindowClass") return window;
        }
        return IntPtr.Zero;
    }
}
'@
}

function Wait-For([scriptblock]$Condition, [string]$FailureMessage) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 50
    } while ([DateTime]::UtcNow -lt $deadline)
    throw $FailureMessage
}

function Assert-NoVisibleWindows([int]$ProcessId) {
    foreach ($window in [SoundViewStartupProbe]::Windows($ProcessId)) {
        if ([SoundViewStartupProbe]::IsWindowVisible($window)) {
            throw "Silent startup exposed a window. PID=$ProcessId; HWND=$window"
        }
    }
}

function Stop-ProbeProcess([Diagnostics.Process]$Process) {
    $Process.Refresh()
    if ($Process.HasExited) { return }
    $shutdown = Start-Process -FilePath $executable -ArgumentList '--shutdown-for-install' -WindowStyle Hidden -PassThru
    if (-not $shutdown.WaitForExit(25000)) { Stop-Process -Id $shutdown.Id -Force }
    if (-not $Process.WaitForExit(5000)) { Stop-Process -Id $Process.Id -Force }
}

$silent = $null
$duplicate = $null
$manual = $null
try {
    $silent = Start-Process -FilePath $executable -ArgumentList '--startup' -PassThru
    Wait-For {
        Assert-NoVisibleWindows $silent.Id
        [SoundViewStartupProbe]::MainWindow($silent.Id) -ne [IntPtr]::Zero
    } 'The silent instance did not initialize its main window.'
    $silentDeadline = [DateTime]::UtcNow.AddSeconds(3)
    do {
        Assert-NoVisibleWindows $silent.Id
        if ($silent.HasExited) { throw 'The silent instance exited instead of continuing in the background.' }
        Start-Sleep -Milliseconds 50
    } while ([DateTime]::UtcNow -lt $silentDeadline)
    Write-Host 'PASS: Startup initializes in the background without showing a window.'

    Wait-For {
        Assert-NoVisibleWindows $silent.Id
        [SoundViewStartupProbe]::HasTrayIcon($silent.Id)
    } 'The silent instance has no usable tray icon.'
    Write-Host 'PASS: Silent startup provides a usable tray icon.'

    $duplicate = Start-Process -FilePath $executable -ArgumentList '--startup' -PassThru
    Wait-For {
        Assert-NoVisibleWindows $duplicate.Id
        $duplicate.Refresh()
        $duplicate.HasExited
    } 'The duplicate startup did not exit silently.'
    if ($duplicate.ExitCode -ne 0) { throw "Duplicate startup returned $($duplicate.ExitCode)." }
    Write-Host 'PASS: Duplicate startup exits without showing an already-open dialog.'

    $window = [SoundViewStartupProbe]::MainWindow($silent.Id)
    if (-not [SoundViewStartupProbe]::PostMessage($window, 0x111, [IntPtr]1001, [IntPtr]::Zero)) {
        throw 'Could not send the tray open command.'
    }
    Wait-For { [SoundViewStartupProbe]::IsWindowVisible($window) } 'The tray command did not open the routing panel.'
    Write-Host 'PASS: Opening from the tray still shows the routing panel.'

    Stop-ProbeProcess $silent
    $manual = Start-Process -FilePath $executable -PassThru
    Wait-For {
        $manualWindow = [SoundViewStartupProbe]::MainWindow($manual.Id)
        $manualWindow -ne [IntPtr]::Zero -and [SoundViewStartupProbe]::IsWindowVisible($manualWindow)
    } 'Manual startup did not show the routing panel.'
    Write-Host 'PASS: Manual startup still shows the routing panel.'
}
finally {
    if ($duplicate -and -not $duplicate.HasExited) { Stop-Process -Id $duplicate.Id -Force }
    if ($manual) { Stop-ProbeProcess $manual }
    if ($silent) { Stop-ProbeProcess $silent }
}
