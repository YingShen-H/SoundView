#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][string]$PreviousInstallerPath,
    [switch]$VerifyRuntime
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')
function Assert-Condition([bool]$Value, [string]$Message) { if (-not $Value) { throw $Message } }
function Read-VerifiedPackage([string]$Path) {
    $resolved = (Resolve-Path -LiteralPath $Path).Path
    $manifest = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($resolved,'.manifest.json')) -Raw | ConvertFrom-Json
    Assert-Condition ($manifest.ValidationBuild -and $manifest.InstallerSha256 -eq (Get-FileHash -LiteralPath $resolved).Hash -and $manifest.AppId -ne '{61EB686D-EA2B-49A6-984A-56C915B0F282}') 'Use only hash-verified isolated validation packages.'
    [pscustomobject]@{Path=$resolved;Manifest=$manifest}
}
$current = Read-VerifiedPackage $InstallerPath
$previous = Read-VerifiedPackage $PreviousInstallerPath
Assert-Condition ($previous.Manifest.Version -in @('1.0.2','1.0.4') -and $previous.Manifest.AppId -eq $current.Manifest.AppId) 'The previous fixture must be isolated 1.0.2 or 1.0.4 with the same namespace.'
Assert-Condition ('SoundView.exe' -in $current.Manifest.Payload.Files.Path -and 'app/AF Media/SoundView.exe' -in $current.Manifest.Payload.Files.Path) 'SoundView and AF Media entries are absent from the package.'
$previousMain = if ($previous.Manifest.Version -eq '1.0.2') { 'AudioRoute.App.exe' } else { 'AUTO FOLLOW.exe' }
$previousMedia = if ($previous.Manifest.Version -eq '1.0.2') { 'app/MediaBar/AudioRoute.App.exe' } else { 'app/AF Media/AF Media.exe' }
Assert-Condition ($previousMain -in $previous.Manifest.Payload.Files.Path -and $previousMedia -in $previous.Manifest.Payload.Files.Path) 'Previous product entries do not match the declared version.'
$cleanupInventory = if ($previous.Manifest.Version -eq '1.0.2') { 'installer/LegacyProductPayload.iss' } else { 'installer/LegacyPreSoundViewPayload.iss' }
$fixture = Get-InstallerArtifactPath -RepositoryRoot $repo -Path ('artifacts/installer-validation/product-rename-upgrade-'+[guid]::NewGuid().ToString('N'))
$directory = Join-Path $fixture '中文 原位升级 SoundView'
New-Item -ItemType Directory -Path $fixture | Out-Null
$results = [Collections.Generic.List[object]]::new()
function Passed([string]$Name) { $results.Add([pscustomobject]@{Name=$Name;Passed=$true}); Write-Host "PASS: $Name" }
function Run-Checked([string]$File,[string[]]$Arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new($File); $info.UseShellExecute=$false; $info.CreateNoWindow=$true
    foreach($argument in $Arguments){$info.ArgumentList.Add($argument)}
    $process=[Diagnostics.Process]::Start($info)
    try { Assert-Condition ($process.WaitForExit(180000) -and $process.ExitCode -eq 0) "Installer/maintenance failed: $File" } finally {$process.Dispose()}
}
function Install([string]$Package,[string]$Name) {
    Run-Checked $Package @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NORUN','/TASKS=desktopicon',('/DIR='+$directory),('/LOG='+(Join-Path $fixture ($Name+'.log'))))
}
function Uninstall-Fixture {
    $uninstaller = Join-Path $directory 'unins000.exe'
    if (-not (Test-Path -LiteralPath $uninstaller)) { return }
    Run-Checked $uninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG='+(Join-Path $fixture 'uninstall.log')))
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while ((Test-Path -LiteralPath $uninstaller) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 150 }
    Assert-Condition (-not (Test-Path -LiteralPath $uninstaller)) 'Fixture uninstaller has not finished.'
}
function Get-PidLogText([string]$Path, [int]$ProcessId) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return '' }
    $text = [IO.File]::ReadAllText($Path)
    $entries = [regex]::Split($text, '(?m)(?=^\[\d{4}-\d{2}-\d{2} )')
    return ($entries | Where-Object { $_ -match ('\A\[[^\r\n]+\bPID=' + $ProcessId + '\b') }) -join "`n"
}
function Assert-RuntimePidLogs([string]$MainLog, [string]$MediaLog, [int]$MainId, [int]$MediaId) {
    $mainText = Get-PidLogText $MainLog $MainId
    $mediaText = Get-PidLogText $MediaLog $MediaId
    foreach ($entry in @(@{Path=$MainLog;Text=$mainText},@{Path=$MediaLog;Text=$mediaText})) {
        $failure = [regex]::Match($entry.Text, '(?ms)^\[[^\r\n]+Level=(?:ERROR|FATAL)\b.*?(?=^\[|\z)')
        if ($failure.Success) { throw "Runtime initialization failed. Log=$($entry.Path)`n$($failure.Value)" }
    }
    [pscustomobject]@{Main=$mainText;Media=$mediaText}
}
function Start-VerifiedRuntime([string]$Main,[string]$Media,[string]$Name) {
    $process=Start-Process -FilePath (Join-Path $directory $Main) -WorkingDirectory $directory -WindowStyle Hidden -PassThru
    $deadline=[DateTime]::UtcNow.AddSeconds(50)
    $mainLogName = if (Test-Path -LiteralPath (Join-Path $directory 'SoundView-install.ini')) { 'soundview.log' } else { 'auto-follow.log' }
    $mainLog = Join-Path $directory ('data/logs/' + $mainLogName)
    $mediaLog = Join-Path $directory 'data/logs/af-media.log'
    $readySince = $null
    $healthy = $false
    $lastLogs = $null
    do {
        $children=@(Get-CimInstance Win32_Process | Where-Object {$_.ParentProcessId -eq $process.Id -and $_.ExecutablePath -eq (Join-Path $directory $Media)})
        $currentMediaId = if ($children.Count -eq 1) { $children[0].ProcessId } else { 0 }
        $lastLogs = Assert-RuntimePidLogs $mainLog $mediaLog $process.Id $currentMediaId
        if ($children.Count -eq 1) {
            $healthy = $lastLogs.Main.Contains('Event=configuration-paths') -and
                $lastLogs.Main.Contains('Data='+(Join-Path $directory 'data')) -and
                $lastLogs.Media.Contains('Event=startup') -and
                $lastLogs.Media.Contains('ParentPID='+$process.Id+';') -and
                $lastLogs.Media.Contains('Event=audio-spectrum-monitor')
            if ($healthy) {
                if ($null -eq $readySince) { $readySince = [DateTime]::UtcNow }
                if (([DateTime]::UtcNow - $readySince).TotalSeconds -ge 1) { break }
            } else { $readySince = $null }
        } else { $healthy = $false; $readySince = $null }
        Assert-Condition (-not $process.HasExited) "$Name exited before launching its AF child."
        Start-Sleep -Milliseconds 250
    }while([DateTime]::UtcNow -lt $deadline)
    Assert-Condition ($healthy -and $null -ne $readySince -and ([DateTime]::UtcNow-$readySince).TotalSeconds -ge 1) "$Name did not reach healthy initialization within 50 seconds. MainPID=$($process.Id); AF count=$($children.Count); main log=$mainLog; AF log=$mediaLog. Expected this AF PID startup and audio-spectrum-monitor without ERROR/FATAL. Last logs:`n$($lastLogs | ConvertTo-Json -Compress)"
    [pscustomobject]@{Main=$process;MediaId=$children[0].ProcessId;MediaPath=$children[0].ExecutablePath}
}
$registry=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser,[Microsoft.Win32.RegistryView]::Registry64)
$run=$registry.CreateSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
$snapshot=@{}
foreach($name in $run.GetValueNames() | Where-Object {$_ -eq 'AUTO FOLLOW' -or $_ -like 'AUTO FOLLOW *' -or $_ -eq 'SoundView' -or $_ -like 'SoundView *'}){$snapshot[$name]=@{Value=$run.GetValue($name);Kind=$run.GetValueKind($name)}}
$oldRuntime=$null; $newRuntime=$null; $id=''; $ownRun=''; $newRun=''; $foreignRun='AUTO FOLLOW rename-fixture-other-'+[guid]::NewGuid().ToString('N')
try {
    Install $previous.Path ('install-'+$previous.Manifest.Version)
    $markerPath=Join-Path $directory 'autofollow-install.ini'
    $id=[regex]::Match([IO.File]::ReadAllText($markerPath),'(?m)^InstanceId=([^\r\n]+)').Groups[1].Value
    Assert-Condition ([guid]::Parse($id) -ne [guid]::Empty) 'Previous instance identity missing.'
    $instance=$registry.OpenSubKey('Software\AUTO FOLLOW\Instances\'+$id)
    try{$previousShortcutName=$instance.GetValue('ShortcutName')}finally{$instance.Dispose()}
    $data=Join-Path $directory 'data'
    $settings=Join-Path $data 'AudioRoute/settings.json'
    New-Item -ItemType Directory -Path (Split-Path -Parent $settings) -Force | Out-Null
    @{defaultSwitchDelay='00:00:00.6500000';apps=@();monitorMappings=@();isMediaPlayerFeatureEnabled=$true;panelBlurRadius=28}|ConvertTo-Json -Depth 5|Set-Content -LiteralPath $settings
    $afSettings=Join-Path $data 'AFMediaBar/settings.json'
    New-Item -ItemType Directory -Path (Split-Path -Parent $afSettings) -Force | Out-Null
    @{SchemaVersion=1;Values=@{NoMediaTitle='rename upgrade preserved'}}|ConvertTo-Json -Depth 5|Set-Content -LiteralPath $afSettings
    $sentinels=@('data/keep.txt','app/MediaBar/user-notes.txt','app/AF Media/user-notes.txt','app/user-plugin.dll')
    foreach($path in $sentinels){
        $sentinelPath=Join-Path $directory $path
        New-Item -ItemType Directory -Path (Split-Path -Parent $sentinelPath) -Force | Out-Null
        [IO.File]::WriteAllText($sentinelPath,'preserve:'+ $path)
    }
    $ownRun='AUTO FOLLOW '+$id
    $newRun='SoundView '+$id
    $run.SetValue($ownRun,'"'+(Join-Path $directory $previousMain)+'" --tray')
    $foreignCommand='"F:\Other\AudioRoute.App.exe" --tray'
    $run.SetValue($foreignRun,$foreignCommand)
    if($VerifyRuntime){$oldRuntime=Start-VerifiedRuntime $previousMain $previousMedia $previous.Manifest.Version;Passed 'Previous real main and AF Media run from the isolated installation'}
    Install $current.Path 'upgrade-new-names'
    if($oldRuntime){
        Assert-Condition ($oldRuntime.Main.WaitForExit(35000)) 'Old main was left running during upgrade.'
        Assert-Condition (@(Get-CimInstance Win32_Process|Where-Object{$_.ProcessId -eq $oldRuntime.MediaId -and $_.ExecutablePath -eq $oldRuntime.MediaPath}).Count -eq 0) 'Old AF Media was left running during upgrade.'
        Assert-RuntimePidLogs (Join-Path $data 'logs/auto-follow.log') (Join-Path $data 'logs/af-media.log') $oldRuntime.Main.Id $oldRuntime.MediaId | Out-Null
        Passed ('Running '+$previous.Manifest.Version+' main and AF Media exit through maintenance before replacement')
    }
    $newMarkerPath=Join-Path $directory 'SoundView-install.ini'
    if(Test-Path -LiteralPath $newMarkerPath -PathType Leaf){
        Assert-Condition (-not(Test-Path -LiteralPath $markerPath)) 'Upgrade left the obsolete installation marker.'
        Assert-Condition (-not(Test-Path -LiteralPath (Join-Path $data 'AudioRoute')) -and -not(Test-Path -LiteralPath (Join-Path $data 'AFMediaBar'))) 'Upgrade left obsolete data directories.'
        $markerPath=$newMarkerPath
        $settings=Join-Path $data 'SoundView/settings.json'
        $afSettings=Join-Path $data 'AF Media/settings.json'
    }
    Assert-Condition ([IO.File]::ReadAllText($markerPath).Contains('InstanceId='+$id)) 'Upgrade changed the instance identity.'
    Assert-Condition ((Get-Content -LiteralPath $settings -Raw|ConvertFrom-Json).panelBlurRadius -eq 28) 'Upgrade lost SoundView settings.'
    Assert-Condition ((Get-ChildItem -LiteralPath $directory -Filter 'unins*.dat').Count -eq 1) 'Upgrade created another uninstaller.'
    foreach($path in $sentinels){Assert-Condition ([IO.File]::ReadAllText((Join-Path $directory $path)) -eq ('preserve:'+$path)) "User file changed: $path"}
    Assert-Condition ((Get-Content -LiteralPath $afSettings -Raw|ConvertFrom-Json).Values.NoMediaTitle -eq 'rename upgrade preserved') 'Upgrade lost AF settings.'
    Passed 'Same identity/uninstaller, local configuration and user files survive'
    $obsoleteCount=0
    foreach($line in [IO.File]::ReadAllLines((Join-Path $repo $cleanupInventory))){
        $match=[regex]::Match($line,'^Type: files; Name: "\{app\}\\([^";]+)";')
        if($match.Success){$obsoleteCount++;Assert-Condition (-not(Test-Path -LiteralPath (Join-Path $directory $match.Groups[1].Value))) "Old product entry remains: $($match.Groups[1].Value)"}
    }
    Passed ("All $obsoleteCount obsolete product files removed while media user files are retained")
    Assert-Condition ($null -eq $run.GetValue($ownRun) -and $run.GetValue($newRun) -eq ('"'+(Join-Path $directory 'SoundView.exe')+'" --tray')) 'Owned startup name/command was not migrated with arguments.'
    Assert-Condition ($run.GetValue($foreignRun) -eq $foreignCommand) 'Another installation startup command changed.'
    Passed 'Startup command migrates its owned executable and preserves arguments/other installations'
    $instance=$registry.OpenSubKey('Software\AUTO FOLLOW\Instances\'+$id)
    try{$shortcutName=$instance.GetValue('ShortcutName')}finally{$instance.Dispose()}
    Assert-Condition ($shortcutName.StartsWith('SoundView ') -and $shortcutName -ne $previousShortcutName) 'Shortcut display name was not renamed to SoundView.'
    $shell=New-Object -ComObject WScript.Shell
    try {
        foreach($folder in @([Environment]::GetFolderPath('DesktopDirectory'),[Environment]::GetFolderPath('Programs'))){
            $shortcutPath=Join-Path $folder ($shortcutName+'.lnk')
            Assert-Condition (Test-Path -LiteralPath $shortcutPath) 'Renamed shortcut was not created.'
            Assert-Condition (-not(Test-Path -LiteralPath (Join-Path $folder ($previousShortcutName+'.lnk')))) 'Previous brand shortcut remains.'
            $shortcut=$shell.CreateShortcut($shortcutPath)
            try{Assert-Condition ($shortcut.TargetPath -eq (Join-Path $directory 'SoundView.exe') -and $shortcut.WorkingDirectory -eq $directory) 'Shortcut did not switch to the new entry.'}finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)}
        }
    }finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)}
    Passed 'Existing desktop and Start shortcuts now target the new root executable'
    $localShortcut=Join-Path $directory 'SoundView.lnk'
    Assert-Condition (Test-Path -LiteralPath $localShortcut) 'Upgrade did not create the local installation shortcut.'
    $shell=New-Object -ComObject WScript.Shell
    try{
        $shortcut=$shell.CreateShortcut($localShortcut)
        try{Assert-Condition ($shortcut.TargetPath -eq (Join-Path $directory 'SoundView.exe') -and $shortcut.WorkingDirectory -eq $directory -and $shortcut.IconLocation -eq ((Join-Path $directory 'SoundView.exe')+',0')) 'Local shortcut uses another installation.'}finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)}
    }finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)}
    if($VerifyRuntime){
        $newRuntime=Start-VerifiedRuntime 'SoundView.exe' 'app/AF Media/SoundView.exe' 'Renamed build'
        Run-Checked (Join-Path $directory 'SoundView.exe') @('--shutdown-for-install')
        Assert-Condition ($newRuntime.Main.WaitForExit(35000)) 'New main did not exit through maintenance.'
        $mainLogName = if ($markerPath -eq $newMarkerPath) { 'soundview.log' } else { 'auto-follow.log' }
        Assert-RuntimePidLogs (Join-Path $data ('logs/' + $mainLogName)) (Join-Path $data 'logs/af-media.log') $newRuntime.Main.Id $newRuntime.MediaId | Out-Null
        Passed 'New real main launches the unique new AF Media and exits through maintenance'
    }
    Uninstall-Fixture
    Assert-Condition ($null -eq $run.GetValue($ownRun) -and $null -eq $run.GetValue($newRun) -and $run.GetValue($foreignRun) -eq $foreignCommand) 'Uninstall startup ownership failed.'
    Assert-Condition (-not(Test-Path -LiteralPath $data) -and -not(Test-Path -LiteralPath $localShortcut)) 'Uninstall left own data or local shortcut.'
    foreach($path in $sentinels | Where-Object {-not $_.StartsWith('data/')}){Assert-Condition (Test-Path -LiteralPath (Join-Path $directory $path)) "Uninstall removed unrelated user file: $path"}
    Passed 'Uninstall removes own data/local shortcut and preserves unrelated files/other installation startup'
} finally {
    if((Test-Path -LiteralPath (Join-Path $directory 'SoundView-install.ini')) -or (Test-Path -LiteralPath (Join-Path $directory 'autofollow-install.ini'))){
        try{Uninstall-Fixture}catch{Write-Warning $_}
    }
    if($oldRuntime){$oldRuntime.Main.Dispose()};if($newRuntime){$newRuntime.Main.Dispose()}
    foreach($name in @($ownRun,$newRun,$foreignRun)){if($name -and -not $snapshot.ContainsKey($name)){$run.DeleteValue($name,$false)}}
    foreach($name in $snapshot.Keys){$run.SetValue($name,$snapshot[$name].Value,$snapshot[$name].Kind)}
    $run.Dispose();$registry.Dispose()
    $results|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $fixture 'results.json')
}
Write-Host "Product rename upgrade passed: $($results.Count) checks; $fixture"
