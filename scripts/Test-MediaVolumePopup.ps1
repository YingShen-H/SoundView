[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ExecutablePath,
    [string]$SessionProbeDll,
    [string]$ApplicationProcessName,
    [switch]$ContinuityOnly,
    [string]$TracePath,
    [string]$DotnetPath = 'dotnet'
)

# Exercise real WPF input: invoking RangeValue alone does not reproduce parent
# preview handlers stealing the popup's mouse capture.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
if (-not ('MediaVolumeInputProbe' -as [type])) {
    Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class MediaVolumeInputProbe {
    public delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc c, IntPtr p);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc c, IntPtr p);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint x,uint y,uint d,UIntPtr e);
    public static IntPtr[] FindPopupWindows(uint pid) {
        var windows = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((h,p) => {
            uint owner; GetWindowThreadProcessId(h, out owner);
            if(owner == pid && IsWindowVisible(h)) windows.Add(h);
            return true;
        },IntPtr.Zero);
        return windows.ToArray();
    }
    public static IntPtr FindMediaWindow(uint pid) {
        IntPtr found = IntPtr.Zero;
        EnumProc inspect = (h,p) => {
            uint owner; GetWindowThreadProcessId(h, out owner);
            if(owner != pid || !IsWindowVisible(h)) return true;
            var title = new StringBuilder(128); GetWindowText(h, title, 128);
            if(title.ToString() != "AF Media") return true;
            found = h; return false;
        };
        EnumWindows((h,p) => {
            inspect(h,p);
            if(found == IntPtr.Zero) EnumChildWindows(h,inspect,p);
            return found == IntPtr.Zero;
        },IntPtr.Zero);
        return found;
    }
}
'@
}
$previousDpiContext = [MediaVolumeInputProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$originalVolume = $null
$slider = $null
$button = $null
$volumeRestored = $false
function Click-Point([int]$x, [int]$y) {
    [MediaVolumeInputProbe]::SetCursorPos($x,$y) | Out-Null
    [MediaVolumeInputProbe]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
    Start-Sleep -Milliseconds 60
    [MediaVolumeInputProbe]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
}
function Find-VolumeSlider {
    foreach($popupHandle in [MediaVolumeInputProbe]::FindPopupWindows($mediaProcess.Id)) {
        try {
            $window=[System.Windows.Automation.AutomationElement]::FromHandle($popupHandle)
            $candidate = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.PropertyCondition]::new(
                    [System.Windows.Automation.AutomationElement]::AutomationIdProperty,'CurrentMediaVolumeSlider'))
            if($candidate -and -not $candidate.Current.IsOffscreen) {
                $script:volumePopupBounds=$window.Current.BoundingRectangle
                return $candidate
            }
        }
        catch {
            # Hover tooltips can disappear between native enumeration and UIA.
            if([MediaVolumeInputProbe]::IsWindowVisible($popupHandle)) {throw}
        }
    }
    return $null
}
function Open-VolumeSlider {
    $rect=$button.Current.BoundingRectangle
    Click-Point ($rect.X+$rect.Width/2) ($rect.Y+$rect.Height/2)
    $deadline=[DateTime]::UtcNow.AddSeconds(3)
    do {
        $candidate=Find-VolumeSlider
        if($candidate) { return $candidate }
        Start-Sleep -Milliseconds 40
    } while([DateTime]::UtcNow -lt $deadline)
    throw 'Volume popup failed to open.'
}
function Get-VolumeValue($element) {
    return $element.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).Current.Value
}
function Restore-VolumeSlider($element, [double]$value) {
    $r=$element.Current.BoundingRectangle
    $dpiScale=$r.Width/28.0
    $thumbTop=14.5*$dpiScale
    $usable=$r.Height-29*$dpiScale
    # Real input invalidates pending media-volume reads, just like a user
    # adjustment. RangeValue.SetValue alone bypasses that gesture boundary.
    Click-Point ($r.X+$r.Width/2) ($r.Y+$thumbTop+$usable*(1-$value/100))
    Start-Sleep -Milliseconds 350
    $null=Confirm-ApplicationVolume $value 'restore'
}
function Close-VolumeSlider {
    Move-OutsideVolumeSlider -Click
}
function Move-OutsideVolumeSlider([switch]$Click) {
    $bounds=$script:volumePopupBounds
    $screen=[System.Windows.Forms.Screen]::FromPoint([Drawing.Point]::new(
        [int]($bounds.X+$bounds.Width/2),[int]($bounds.Y+$bounds.Height/2))).Bounds
    $outsideX=if($bounds.Right+20 -lt $screen.Right) {$bounds.Right+20} else {$bounds.Left-20}
    if($Click) { Click-Point $outsideX ($bounds.Top+40) }
    else { [MediaVolumeInputProbe]::SetCursorPos([int]$outsideX,[int]($bounds.Top+40)) | Out-Null }
}
function Confirm-ApplicationVolume([double]$expected, [string]$stage) {
    if(!$SessionProbeDll) { return $null }
    if(!$ApplicationProcessName) { throw 'ApplicationProcessName is required with SessionProbeDll.' }
    $deadline=[DateTime]::UtcNow.AddSeconds(3)
    do {
        $snapshot=(& $DotnetPath $SessionProbeDll $ApplicationProcessName) | ConvertFrom-Json
        if($LASTEXITCODE -eq 0 -and [Math]::Abs($snapshot.VolumePercent-[Math]::Round($expected)) -le 1) {
            return $snapshot.VolumePercent
        }
        Start-Sleep -Milliseconds 80
    } while([DateTime]::UtcNow -lt $deadline)
    throw "${stage}: Core Audio volume is $($snapshot.VolumePercent)%, expected $expected%."
}
function Test-DragContinuity($element, [double]$from, [double]$to, [int]$delayMilliseconds) {
    Restore-VolumeSlider $element $from
    $r=$element.Current.BoundingRectangle
    $scale=$r.Width/28.0
    $usable=$r.Height-29*$scale
    $x=[int]($r.X+$r.Width/2)
    $startValue=Get-VolumeValue $element
    $startY=[int]($r.Bottom-14.5*$scale-$usable*$startValue/100)
    $probe=$null
    if($SessionProbeDll) {
        # A separate process samples Core Audio while mouse movement continues.
        # Reading only after release would miss a writer that waits for idle.
        $info=[Diagnostics.ProcessStartInfo]::new($DotnetPath)
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $info.RedirectStandardOutput=$true
        $info.RedirectStandardError=$true
        foreach($argument in @($SessionProbeDll,$ApplicationProcessName,'--watch',([string][Math]::Max(2500,60*$delayMilliseconds+1500)))) {
            $info.ArgumentList.Add($argument)
        }
        $probe=[Diagnostics.Process]::Start($info)
        $probeErrors=$probe.StandardError.ReadToEndAsync()
        try {
            # Wait for a real first reading so cold startup cannot consume the
            # fast movement segment before the sampler is ready.
            $firstReading=$probe.StandardOutput.ReadLineAsync()
            if(!$firstReading.Wait(5000)) { throw 'Core Audio sampler did not become ready.' }
            $firstAudioLine=$firstReading.Result
            $firstAudio=$firstAudioLine | ConvertFrom-Json
            if($null -eq $firstAudio.VolumePercent) { throw 'Core Audio sampler found no media session.' }
            $probeOutput=$probe.StandardOutput.ReadToEndAsync()
        }
        catch {
            if(!$probe.HasExited) { $probe.Kill() }
            $probe.Dispose()
            throw
        }
    }
    [MediaVolumeInputProbe]::SetCursorPos($x,$startY) | Out-Null
    [MediaVolumeInputProbe]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
    $samples=[Collections.Generic.List[object]]::new()
    $startedAt=[DateTimeOffset]::UtcNow
    $watch=[Diagnostics.Stopwatch]::StartNew()
    try {
        for($i=0;$i -le 60;$i++) {
            $target=$from+($to-$from)*$i/60
            $y=[int]($r.Bottom-14.5*$scale-$usable*$target/100)
            [MediaVolumeInputProbe]::SetCursorPos($x,$y) | Out-Null
            Start-Sleep -Milliseconds $delayMilliseconds
            $value=Get-VolumeValue $element
            # Derive the expected change from physical pointer travel, retaining
            # the thumb's grab offset rather than assuming a perfect center hit.
            $expected=$startValue+($startY-$y)*100/$usable
            $samples.Add([pscustomobject]@{Ms=$watch.ElapsedMilliseconds;Expected=$expected;Value=$value})
        }
        $movementEndedAt=[DateTimeOffset]::UtcNow
        for($i=0;$i -lt 20;$i++) {
            Start-Sleep -Milliseconds 30
            $samples.Add([pscustomobject]@{Ms=$watch.ElapsedMilliseconds;Expected=$expected;Value=(Get-VolumeValue $element)})
        }
    }
    finally {
        $releasedAt=[DateTimeOffset]::UtcNow
        [MediaVolumeInputProbe]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
        if($probe) {
            try {
                if(!$probe.WaitForExit(10000)) { $probe.Kill(); throw 'Core Audio sampler timed out.' }
                $audioOutput=$firstAudioLine+"`n"+$probeOutput.GetAwaiter().GetResult()
                $audioErrors=$probeErrors.GetAwaiter().GetResult()
                if($probe.ExitCode -ne 0) { throw "Core Audio sampler failed: $audioErrors" }
            }
            finally { $probe.Dispose() }
        }
    }
    $maxError=($samples | ForEach-Object {[Math]::Abs($_.Expected-$_.Value)} | Measure-Object -Maximum).Maximum
    $backward=0.0
    for($i=1;$i -lt $samples.Count;$i++) {
        $step=($samples[$i].Value-$samples[$i-1].Value)*[Math]::Sign($to-$from)
        if($step -lt 0) {$backward=[Math]::Max($backward,-$step)}
    }
    $movingAudio=@()
    if($SessionProbeDll) {
        $audio=@($audioOutput -split '\r?\n' | Where-Object {$_} | ConvertFrom-Json)
        $movingAudio=@($audio | Where-Object {
            ([DateTimeOffset]$_.At) -ge $startedAt -and
            ([DateTimeOffset]$_.At) -lt $movementEndedAt -and $null -ne $_.VolumePercent
        })
    }
    $script:dragTraces.Add([pscustomobject]@{From=$from;To=$to;DelayMs=$delayMilliseconds;StartedUtc=$startedAt;ReleasedUtc=$releasedAt;MaxError=$maxError;MaxReverseStep=$backward;Samples=$samples;CoreAudioDuringMovement=$movingAudio})
    if($TracePath) {
        $script:dragTraces | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $TracePath -Encoding utf8
    }
    if($maxError -gt 2 -or $backward -gt 1) {
        throw "REGRESSION: continuous drag $from -> $to (delay ${delayMilliseconds}ms) jumps: pointer error $maxError%, reverse step $backward%."
    }
    if($SessionProbeDll) {
        $low=[Math]::Min($from,$to)+5
        $high=[Math]::Max($from,$to)-5
        $intermediate=@($movingAudio.VolumePercent | Where-Object {$_ -gt $low -and $_ -lt $high} | Sort-Object -Unique)
        if($intermediate.Count -lt 3) {
            throw 'REGRESSION: actual audio volume does not update through intermediate levels while the pointer is moving.'
        }
    }
    $null=Confirm-ApplicationVolume ($samples[-1].Value) 'continuous drag'
}
$script:dragTraces=[Collections.Generic.List[object]]::new()
try {
    $mediaProcess = Get-Process | Where-Object Path -eq (Resolve-Path -LiteralPath $ExecutablePath).Path | Select-Object -First 1
    if(!$mediaProcess) { throw 'The fixed test AF Media process is not running.' }
    $handle = [MediaVolumeInputProbe]::FindMediaWindow($mediaProcess.Id)
    if($handle -eq [IntPtr]::Zero) { throw 'AF Media taskbar/floating window not found.' }
    $window=[System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $button=$window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty,'VolumeButton'))
    if(!$button) { throw 'Add a visible volume component before running this regression check.' }
    $slider=Open-VolumeSlider
    # WPF disables popup hit testing during its opening Fade animation.
    Start-Sleep -Milliseconds 300
    if(!$slider.Current.IsEnabled) { throw 'No adjustable media audio session is available.' }
    $originalVolume=Get-VolumeValue $slider
    $null=Confirm-ApplicationVolume $originalVolume 'initial'
    Test-DragContinuity $slider 20 80 20
    Test-DragContinuity $slider 80 20 20
    Test-DragContinuity $slider 20 80 5
    Test-DragContinuity $slider 80 20 5
    if($ContinuityOnly) {
        Restore-VolumeSlider $slider $originalVolume
        $volumeRestored=$true
        Close-VolumeSlider
        [pscustomobject]@{Result='PASS';OriginalVolume=$originalVolume;ContinuousDrags=@($script:dragTraces | Select-Object From,To,DelayMs,MaxError,MaxReverseStep)} | ConvertTo-Json -Depth 4
        return
    }
    $popupBounds=$script:volumePopupBounds
    Click-Point ($popupBounds.X+$popupBounds.Width/2) ($popupBounds.Top+15)
    if(!(Find-VolumeSlider)) { throw 'REGRESSION: clicking the popup title starts a media-bar drag.' }
    $rect=$slider.Current.BoundingRectangle
    $x=[int]($rect.X+$rect.Width/2)
    $scale=$rect.Width/28.0
    $top=[int]($rect.Y+15*$scale)
    $bottom=[int]($rect.Bottom-15*$scale)
    $mid=[int](($top+$bottom)/2)
    [MediaVolumeInputProbe]::SetCursorPos($x,$mid) | Out-Null
    [MediaVolumeInputProbe]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
    Start-Sleep -Milliseconds 150
    if(!(Find-VolumeSlider)) { throw 'REGRESSION: pressing the volume track immediately closes the popup.' }
    $clickedVolume=Get-VolumeValue $slider
    if([Math]::Abs($clickedVolume-50) -gt 8) { throw "Track click did not adjust to its position: $clickedVolume" }
    Start-Sleep -Milliseconds 1300
    if(!(Find-VolumeSlider)) { throw 'REGRESSION: the popup closes while the mouse is still pressed.' }
    $clickedSessionVolume=Confirm-ApplicationVolume $clickedVolume 'track click'
    [MediaVolumeInputProbe]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
    # IsMoveToPointEnabled moves the thumb for a track click; a new press on
    # that thumb starts the native drag gesture.
    [MediaVolumeInputProbe]::SetCursorPos($x,$mid) | Out-Null
    [MediaVolumeInputProbe]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
    # Slow and fast moves must both work without the parent starting a bar drag.
    $values=@()
    foreach($fraction in @(0.65,0.8,0.3)) {
        $y=[int]($bottom-($bottom-$top)*$fraction)
        [MediaVolumeInputProbe]::SetCursorPos($x,$y) | Out-Null
        $deadline=[DateTime]::UtcNow.AddSeconds(2)
        do {
            Start-Sleep -Milliseconds 40
            $slider=Find-VolumeSlider
            if(!$slider) { throw 'REGRESSION: dragging closes the volume popup.' }
            $value=Get-VolumeValue $slider
            if([Math]::Abs($value-$fraction*100) -lt 8) { break }
        } while([DateTime]::UtcNow -lt $deadline)
        if([Math]::Abs($value-$fraction*100) -ge 8) {
            throw "Dragging failed to reach $($fraction*100)%: $value"
        }
        $values += $value
    }
    [MediaVolumeInputProbe]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
    if(!($values[1] -gt $values[0] -and $values[2] -lt $values[1])) {
        throw "Dragging did not follow the pointer: $($values -join ',')"
    }
    # Staying over the slider must not time it out; an outside click must dismiss it.
    Start-Sleep -Milliseconds 1300
    if(!(Find-VolumeSlider)) { throw 'REGRESSION: the popup closes while hovered.' }
    $draggedSessionVolume=Confirm-ApplicationVolume ($values[-1]) 'drag'
    # Grab the native Thumb itself, then drag beyond the popup's horizontal
    # bounds. Capture must keep the vertical slider working there, too.
    $thumbY=[int]($rect.Bottom-14.5*$scale-($rect.Height-29*$scale)*$values[-1]/100)
    [MediaVolumeInputProbe]::SetCursorPos($x,$thumbY) | Out-Null
    [MediaVolumeInputProbe]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
    Start-Sleep -Milliseconds 1300
    if(!(Find-VolumeSlider)) { throw 'REGRESSION: holding the native thumb closes the popup.' }
    [MediaVolumeInputProbe]::SetCursorPos([int]($script:volumePopupBounds.Right+25),[int]($bottom-($bottom-$top)*0.6)) | Out-Null
    $deadline=[DateTime]::UtcNow.AddSeconds(2)
    do {
        Start-Sleep -Milliseconds 40
        $slider=Find-VolumeSlider
        if(!$slider) { throw 'REGRESSION: dragging the captured thumb outside closes the popup.' }
        $nativeThumbValue=Get-VolumeValue $slider
        if([Math]::Abs($nativeThumbValue-60) -le 8) { break }
    } while([DateTime]::UtcNow -lt $deadline)
    if([Math]::Abs($nativeThumbValue-60) -gt 8) { throw "Native thumb dragging failed: $nativeThumbValue" }
    [MediaVolumeInputProbe]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
    $slider=Find-VolumeSlider
    if(!$slider) { $slider=Open-VolumeSlider; Start-Sleep -Milliseconds 300 }
    $rect=$slider.Current.BoundingRectangle
    [MediaVolumeInputProbe]::SetCursorPos([int]($rect.X+$rect.Width/2),[int]($rect.Y+$rect.Height/2)) | Out-Null
    $beforeWheel=Get-VolumeValue $slider
    [MediaVolumeInputProbe]::mouse_event(0x800,0,0,120,[UIntPtr]::Zero)
    Start-Sleep -Milliseconds 350
    $wheelValue=Get-VolumeValue (Find-VolumeSlider)
    if([Math]::Abs($wheelValue-($beforeWheel+2)) -gt 1) { throw "Wheel volume changed incorrectly: $beforeWheel -> $wheelValue" }
    $null=Confirm-ApplicationVolume $wheelValue 'wheel'
    Restore-VolumeSlider $slider $originalVolume
    $volumeRestored=$true
    Move-OutsideVolumeSlider
    Start-Sleep -Milliseconds 1400
    if(Find-VolumeSlider) { throw 'The popup failed to close after the pointer left.' }
    $slider=Open-VolumeSlider
    Start-Sleep -Milliseconds 300
    Close-VolumeSlider
    Start-Sleep -Milliseconds 150
    if(Find-VolumeSlider) { throw 'An outside click failed to close the volume popup.' }
    [pscustomobject]@{Result='PASS';PID=$mediaProcess.Id;OriginalVolume=$originalVolume;ContinuousDrags=@($script:dragTraces | Select-Object From,To,DelayMs,MaxError,MaxReverseStep);TrackClick=$clickedVolume;DragValues=$values;NativeThumbDrag=$nativeThumbValue;WheelValue=$wheelValue;CoreAudioClick=$clickedSessionVolume;CoreAudioDrag=$draggedSessionVolume;HoldMilliseconds=1300;HoverMilliseconds=1300;PointerLeaveCloses=$true;OutsideClickCloses=$true} | ConvertTo-Json -Depth 4 -Compress
}
catch {
    $primaryFailure=$_
    throw
}
finally {
    try {
        [MediaVolumeInputProbe]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
        if(!$volumeRestored -and $null -ne $originalVolume -and $button) {
            $restoreSlider=Find-VolumeSlider
            if(!$restoreSlider) { $restoreSlider=Open-VolumeSlider; Start-Sleep -Milliseconds 300 }
            try { Restore-VolumeSlider $restoreSlider $originalVolume }
            catch {
                if(!$primaryFailure) {throw}
                Write-Warning "The failure above also prevented volume restoration: $_"
            }
            finally { Close-VolumeSlider }
        }
    }
    finally {
        [MediaVolumeInputProbe]::SetThreadDpiAwarenessContext($previousDpiContext) | Out-Null
    }
}
