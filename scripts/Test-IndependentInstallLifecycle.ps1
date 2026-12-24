#requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$DefinitionOnly,
    [string]$InstallerPath,
    [switch]$VerifyRuntime,
    [string]$ValidationDirectory
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')
function Assert-Condition([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
$source = [IO.File]::ReadAllText((Join-Path $repo 'installer/SoundView.iss'))
if ($DefinitionOnly) {
    Assert-Condition ($source -match '(?m)^AppId=\{code:GetInstanceAppId\}\r?$') 'Installer must use directory-specific AppId.'
    Assert-Condition (-not $source.Contains('CreateInputDirPage')) 'Only the program directory may be selected.'
    Assert-Condition (-not $source.Contains('DirEdit.ReadOnly := True')) 'Program directory must remain selectable.'
    Assert-Condition ($source.Contains('SchemaVersion=2') -and $source.Contains('DataDirectory=data')) 'Installer must write local-data schema 2.'
    Assert-Condition ($source -match '\{userdesktop\}\\\{code:GetShortcutName\}') 'Shortcut must have per-instance identity.'
    Assert-Condition ($source.Contains('UninstallDisplayIcon={app}\SoundView.exe') -and $source.Contains('Filename: "{app}\SoundView.exe"')) 'Installer must use the new product entry.'
    Assert-Condition (-not $source.Contains('LegacyProductPayload.iss') -and -not $source.Contains('Migrate-InstallationData.ps1')) 'Current installer must not migrate previous product versions.'
    Assert-Condition (-not $source.Contains('MigrateOwnedStartupCommands')) 'Current installer must not migrate previous startup entries.'
    Assert-Condition ($source.Contains("InstanceRegistryRoot = 'Software\SoundView\Instances\';") -and -not $source.Contains('AUTO FOLLOW')) 'Installer must exclusively own current SoundView registration and startup entries.'
    Assert-Condition (-not $source.Contains('Migration')) 'Current installation marker must not carry removed migration parameters.'
    Write-Host 'PASS: independent installation definition (10 checks)'
    return
}
Assert-Condition ([bool]$InstallerPath) 'InstallerPath is required.'
$installer = (Resolve-Path -LiteralPath $InstallerPath).Path
$manifest = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($installer, '.manifest.json')) -Raw | ConvertFrom-Json
Assert-Condition ($manifest.ValidationBuild -and $manifest.InstallerSha256 -eq (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash) 'Use a hash-verified isolated validation installer.'
$namespace = ([guid]$manifest.AppId.Trim('{}')).ToString('D').ToUpperInvariant()
Assert-Condition ($namespace -ne '61EB686D-EA2B-49A6-984A-56C915B0F282') 'Never test the production identity.'
if (-not $ValidationDirectory) { $ValidationDirectory = Join-Path $repo ('artifacts/installer-validation/independent-' + [guid]::NewGuid().ToString('N')) }
$fixture = [IO.Path]::GetFullPath($ValidationDirectory)
$allowed = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts/installer-validation')) + '\'
Assert-Condition ($fixture.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase) -and -not (Test-Path -LiteralPath $fixture)) 'Use a fresh fixture under artifacts/installer-validation.'
New-Item -ItemType Directory -Path $fixture | Out-Null
$results = [Collections.Generic.List[object]]::new()
$registry = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, [Microsoft.Win32.RegistryView]::Registry64)
$run = $registry.CreateSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
$runSnapshot = @{}
foreach ($name in $run.GetValueNames() | Where-Object { $_ -eq 'SoundView' -or $_ -like 'SoundView *'  }) {
    $runSnapshot[$name] = @{ Value=$run.GetValue($name); Kind=$run.GetValueKind($name) }
}
$directories = @((Join-Path $fixture '安装 A 中文'), (Join-Path $fixture '安装 B 中文'))
$instances = @{}
function Passed([string]$Name) { $results.Add([pscustomobject]@{Name=$Name;Passed=$true}); Write-Host "PASS: $Name" }
function Run-Checked([string]$File, [string[]]$Arguments, [switch]$ExpectFailure) {
    $info = [Diagnostics.ProcessStartInfo]::new($File)
    $info.UseShellExecute = $false
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($info)
    try {
        if (-not $process.WaitForExit(180000)) { throw "Process timed out without forced termination: $File" }
        if ($ExpectFailure) { Assert-Condition ($process.ExitCode -ne 0) "Invalid installation unexpectedly succeeded: $File" }
        else { Assert-Condition ($process.ExitCode -eq 0) "Exit $($process.ExitCode): $File" }
    } finally { $process.Dispose() }
}
function Install([string]$Directory, [string]$Name, [string]$Tasks = 'Remember') {
    $arguments = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NORUN',('/DIR='+$Directory),('/LOG='+(Join-Path $fixture ($Name+'.log'))))
    if ($Tasks -eq 'None') { $arguments += '/TASKS=' }
    if ($Tasks -eq 'Desktop') { $arguments += '/TASKS=desktopicon' }
    Run-Checked $installer $arguments
}
function Read-Instance([string]$Directory) {
    $markerPath = Join-Path $Directory 'SoundView-install.ini'
    $marker = [IO.File]::ReadAllText($markerPath)
    Assert-Condition ($marker -match '(?m)^SchemaVersion=2\r?$' -and $marker -match '(?m)^DataDirectory=data\r?$') 'Expected schema 2 with local data.'
    $id = [regex]::Match($marker, '(?m)^InstanceId=([^\r\n]+)').Groups[1].Value
    $parsedId = [guid]::Empty
    Assert-Condition ([guid]::TryParse($id, [ref]$parsedId)) 'Instance GUID missing.'
    $key = $registry.OpenSubKey('Software\SoundView\Instances\'+$id)
    Assert-Condition ($null -ne $key) 'Instance registry missing.'
    try { $shortcut = $key.GetValue('ShortcutName') } finally { $key.Dispose() }
    $uninstall = $registry.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Uninstall\{'+$id+'}_is1')
    Assert-Condition ($null -ne $uninstall) 'Independent uninstall record missing.'
    $uninstall.Dispose()
    [pscustomobject]@{
        Id=$id;Shortcut=$shortcut;Directory=$Directory;Data=(Join-Path $Directory 'data');MarkerPath=$markerPath
        MainLogName='soundview.log'
        MainDataName='SoundView'
        MediaDataName='AF Media'
    }
}
function ShortcutPath($Instance, [bool]$Desktop) {
    $folder = if ($Desktop) { [Environment]::GetFolderPath('DesktopDirectory') } else { [Environment]::GetFolderPath('Programs') }
    Join-Path $folder ($Instance.Shortcut+'.lnk')
}
function Assert-Shortcut($Instance, [bool]$Desktop) {
    $path = ShortcutPath $Instance $Desktop
    Assert-Condition (Test-Path -LiteralPath $path) "Missing shortcut: $path"
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($path)
    try { Assert-Condition ($shortcut.TargetPath -eq (Join-Path $Instance.Directory 'SoundView.exe')) 'Shortcut targets another installation.' }
    finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut); [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
}
function Assert-LocalShortcut($Instance) {
    $path = Join-Path $Instance.Directory 'SoundView.lnk'
    Assert-Condition (Test-Path -LiteralPath $path) "Missing local shortcut: $path"
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($path)
    try {
        $entry = Join-Path $Instance.Directory 'SoundView.exe'
        Assert-Condition ($shortcut.TargetPath -eq $entry -and $shortcut.WorkingDirectory -eq $Instance.Directory -and $shortcut.IconLocation -eq ($entry+',0')) 'Local shortcut must use this installation executable, directory and icon.'
    } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut); [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
}
function Uninstall($Instance, [string]$Name) {
    $exe = Join-Path $Instance.Directory 'unins000.exe'
    Run-Checked $exe @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG='+(Join-Path $fixture ($Name+'.log'))))
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ((Test-Path -LiteralPath $exe) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 150 }
    Assert-Condition (-not (Test-Path -LiteralPath $exe)) "Uninstaller did not finish deleting itself: $exe"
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
function Verify-InstalledRuntime($Instance, [string]$Name) {
    $entry = Join-Path $Instance.Directory 'SoundView.exe'
    # A clean install intentionally disables AF MEDIA by default. Enable it only in
    # this isolated fixture so the actual managed child can verify shared paths.
    $settingsPath = Join-Path $Instance.Data ($Instance.MainDataName + '/settings.json')
    New-Item -ItemType Directory -Path (Split-Path -Parent $settingsPath) -Force | Out-Null
    @{defaultSwitchDelay='00:00:00.6500000';apps=@();monitorMappings=@();isMediaPlayerFeatureEnabled=$true;panelBlurRadius=28} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $settingsPath
    $afSettingsPath = Join-Path $Instance.Data ($Instance.MediaDataName + '/settings.json')
    New-Item -ItemType Directory -Path (Split-Path -Parent $afSettingsPath) -Force | Out-Null
    @{ SchemaVersion=1; Values=@{ NoMediaTitle=($Name+' independent runtime fixture') } } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $afSettingsPath
    Assert-LocalShortcut $Instance
    Assert-Condition (@(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -eq $entry }).Count -eq 0) 'Runtime fixture is already running.'
    Start-Process -FilePath (Join-Path $Instance.Directory 'SoundView.lnk') -WorkingDirectory $Instance.Directory -WindowStyle Hidden
    $startDeadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $mainCandidates = @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -eq $entry })
        if ($mainCandidates.Count -eq 1) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $startDeadline)
    Assert-Condition ($mainCandidates.Count -eq 1) 'Local shortcut did not launch exactly one main process from its own installation.'
    $process = Get-Process -Id $mainCandidates[0].ProcessId
    $mediaId = 0
    $runtimeFailure = $null
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(50)
        $mainLog = Join-Path $Instance.Data ('logs/' + $Instance.MainLogName)
        $mediaLog = Join-Path $Instance.Data 'logs/af-media.log'
        $readySince = $null
        $healthy = $false
        $lastLogs = $null
        do {
            $children = @(Get-CimInstance Win32_Process | Where-Object { $_.ParentProcessId -eq $process.Id -and $_.ExecutablePath -eq (Join-Path $Instance.Directory 'app/AF Media/SoundView.exe') })
            $currentMediaId = if ($children.Count -eq 1) { $children[0].ProcessId } else { 0 }
            $lastLogs = Assert-RuntimePidLogs $mainLog $mediaLog $process.Id $currentMediaId
            if ($children.Count -eq 1) {
                $mediaId = $children[0].ProcessId
                $healthy = $lastLogs.Main.Contains('Event=configuration-paths') -and $lastLogs.Main.Contains('Data='+$Instance.Data) -and
                    $lastLogs.Media.Contains('Event=startup') -and $lastLogs.Media.Contains('ParentPID='+$process.Id+';') -and
                    $lastLogs.Media.Contains('Data='+$Instance.Data) -and $lastLogs.Media.Contains('Event=audio-spectrum-monitor')
                if ($healthy) {
                    if ($null -eq $readySince) { $readySince = [DateTime]::UtcNow }
                    if (([DateTime]::UtcNow - $readySince).TotalSeconds -ge 1) { break }
                } else { $readySince = $null }
            } else { $healthy = $false; $readySince = $null }
            Assert-Condition (-not $process.HasExited) "Installed application exited before logging its paths: $Name"
            Start-Sleep -Milliseconds 250
        } while ([DateTime]::UtcNow -lt $deadline)
        Assert-Condition ($healthy -and $null -ne $readySince -and ([DateTime]::UtcNow-$readySince).TotalSeconds -ge 1) "$Name did not reach healthy initialization within 50 seconds. MainPID=$($process.Id); AF PID=$mediaId; main log=$mainLog; AF log=$mediaLog. Expected this AF PID startup and audio-spectrum-monitor without ERROR/FATAL. Last logs:`n$($lastLogs | ConvertTo-Json -Compress)"
        Assert-Condition ((Get-Content -LiteralPath $afSettingsPath -Raw | ConvertFrom-Json).Values.NoMediaTitle -eq ($Name+' independent runtime fixture')) "AF MEDIA replaced this installation's own settings: $Name"
        Passed "$Name runtime: local shortcut launches unique current main/AF PIDs healthily with own data and logs, no ERROR/FATAL"
    } catch {
        $runtimeFailure = $_
        throw
    } finally {
        try {
            Run-Checked $entry @('--shutdown-for-install')
            Assert-Condition ($process.WaitForExit(35000)) "Installed application did not exit: $Name"
            if ($mediaId -ne 0) { Assert-RuntimePidLogs $mainLog $mediaLog $process.Id $mediaId | Out-Null }
        } catch {
            if ($null -ne $runtimeFailure) { Write-Warning "Cleanup also failed; preserving original runtime error: $_" } else { throw }
        } finally { $process.Dispose() }
    }
}
try {
    Install $directories[0] 'install-a'
    $a = Read-Instance $directories[0]; $instances[$a.Id]=$a
    Assert-InstalledPluginFiles $a.Directory $manifest.Payload -Fresh
    Assert-Condition (-not (Test-Path -LiteralPath (Join-Path $a.Data ($a.MainDataName + '/settings.json')))) 'New installation inherited main configuration.'
    Assert-Shortcut $a $true; Assert-Shortcut $a $false
    Assert-LocalShortcut $a
    Passed 'A: fresh schema2, local empty configuration, working desktop/Start shortcuts'
    New-Item -ItemType Directory -Path (Join-Path $a.Data $a.MainDataName) -Force | Out-Null
    $sentinel = Join-Path $a.Data ($a.MainDataName + '/fixture.txt')
    [IO.File]::WriteAllText($sentinel, 'A independent settings')
    Install $directories[1] 'install-b' 'None'
    $b = Read-Instance $directories[1]; $instances[$b.Id]=$b
    Assert-InstalledPluginFiles $b.Directory $manifest.Payload -Fresh
    Assert-Condition ($a.Id -ne $b.Id -and $a.Shortcut -ne $b.Shortcut) 'A/B share an installation identity.'
    Assert-Condition (-not (Test-Path -LiteralPath (Join-Path $b.Data ($b.MainDataName + '/fixture.txt')))) 'B imported A configuration.'
    Assert-Condition (-not (Test-Path -LiteralPath (ShortcutPath $b $true))) 'B ignored desktop cancellation.'
    Assert-Shortcut $b $false
    Assert-LocalShortcut $b
    Passed 'B: independent identity/configuration/uninstall/shortcut and desktop opt-out'
    $nestedTarget = Join-Path $a.Directory 'child'
    Run-Checked $installer @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NORUN',('/DIR='+$nestedTarget),('/LOG='+(Join-Path $fixture 'reject-nested.log'))) -ExpectFailure
    Run-Checked $installer @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NORUN',('/DIR='+$fixture),('/LOG='+(Join-Path $fixture 'reject-ancestor.log'))) -ExpectFailure
    foreach ($unmanagedName in @('SoundView.exe')) {
        $unmanaged = Join-Path $fixture ('未登记程序 '+$unmanagedName)
        New-Item -ItemType Directory -Path $unmanaged | Out-Null
        [IO.File]::WriteAllText((Join-Path $unmanaged $unmanagedName), 'do not overwrite')
        Run-Checked $installer @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NORUN',('/DIR='+$unmanaged),('/LOG='+(Join-Path $unmanaged 'reject.log'))) -ExpectFailure
        Assert-Condition ([IO.File]::ReadAllText((Join-Path $unmanaged $unmanagedName)) -eq 'do not overwrite') 'Refused unmanaged program was overwritten.'
    }
    Passed 'Ancestor/descendant installation and unmanaged existing program are rejected without overwrite'
    if ($VerifyRuntime) { Verify-InstalledRuntime $a 'A'; Verify-InstalledRuntime $b 'B' }
    Install $directories[0] 'upgrade-a'
    $a2 = Read-Instance $directories[0]
    Assert-Condition ($a2.Id -eq $a.Id -and [IO.File]::ReadAllText($sentinel) -eq 'A independent settings') 'Same-directory upgrade lost identity/data.'
    Assert-Shortcut $a $true
    Assert-LocalShortcut $a
    Assert-InstalledPluginFiles $a2.Directory $manifest.Payload
    Passed 'A: same-directory upgrade retains identity, data and desktop choice'
    Install $directories[1] 'upgrade-b'
    Assert-Condition (-not (Test-Path -LiteralPath (ShortcutPath $b $true))) 'Upgrade forgot desktop opt-out.'
    Passed 'B: upgrade remembers desktop opt-out independently'
    $run.SetValue(('SoundView '+$b.Id), ('"'+(Join-Path $b.Directory 'SoundView.exe')+'"'))
    Uninstall $a 'uninstall-a'
    Assert-Condition (-not (Test-Path -LiteralPath $a.Data)) 'Uninstall left this installation personal data.'
    Assert-Condition (Test-Path -LiteralPath (Join-Path $b.Directory 'SoundView.exe')) 'Uninstall A affected B files.'
    Assert-Condition ($null -ne $run.GetValue('SoundView '+$b.Id)) 'Uninstall A removed B startup.'
    Assert-Shortcut $b $false
    Assert-Condition (-not (Test-Path -LiteralPath (ShortcutPath $a $true))) 'Uninstall left own desktop shortcut.'
    Assert-Condition (-not (Test-Path -LiteralPath (Join-Path $a.Directory 'SoundView.lnk'))) 'Uninstall left own local shortcut.'
    Passed 'Uninstall A: removes own data/shortcuts while preserving B files/startup/shortcut'
    Uninstall $b 'uninstall-b'
    Assert-Condition ($null -eq $run.GetValue('SoundView '+$b.Id)) 'Uninstall B left own startup.'
    Assert-Condition (-not (Test-Path -LiteralPath (ShortcutPath $b $false))) 'Uninstall B left own Start shortcut.'
    Assert-Condition (-not (Test-Path -LiteralPath $b.Data)) 'Uninstall B left own data.'
    Passed 'Uninstall B: removes own data, startup and Start shortcut'
    Install $directories[0] 'reinstall-a' 'None'
    $a3 = Read-Instance $directories[0]
    Assert-InstalledPluginFiles $a3.Directory $manifest.Payload -Fresh
    Assert-Condition ($a3.Id -eq $a.Id) '同目录重装必须保留目录身份。'
    Assert-LocalShortcut $a3
    Uninstall $a3 'uninstall-reinstalled-a'
    Passed 'Reinstall same directory starts with fresh configuration and its own local shortcut'

} finally {
    foreach ($instance in $instances.Values) {
        if (Test-Path -LiteralPath $instance.MarkerPath) {
            try { Uninstall $instance ('cleanup-'+$instance.Id) } catch { Write-Warning $_ }
        }
    }
    foreach ($instance in $instances.Values) {
        $name = 'SoundView '+$instance.Id
        if (-not $runSnapshot.ContainsKey($name)) { $run.DeleteValue($name, $false) }
    }
    foreach ($name in $runSnapshot.Keys) { $run.SetValue($name,$runSnapshot[$name].Value,$runSnapshot[$name].Kind) }
    $run.Dispose(); $registry.Dispose()
    $results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $fixture 'results.json') -Encoding utf8
}
Write-Host "Independent installation lifecycle passed: $($results.Count) checks; $fixture"
