#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [ValidateSet('Basic','All')][string]$Scenario = 'All',
    [string]$ValidationDirectory
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
function Require([bool]$Value, [string]$Message) { if (-not $Value) { throw $Message } }
$installer = (Resolve-Path -LiteralPath $InstallerPath).Path
$manifest = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($installer,'.manifest.json')) -Raw | ConvertFrom-Json
Require ($manifest.ValidationBuild -and $manifest.InstallerSha256 -eq (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash) 'Use a hash-verified isolated validation installer.'
Require ($manifest.AppId -ne '{61EB686D-EA2B-49A6-984A-56C915B0F282}') 'Never test the production identity.'
if (-not $ValidationDirectory) { $ValidationDirectory = Join-Path $repo ('artifacts/installer-validation/uninstall-cleanup-'+[guid]::NewGuid().ToString('N')) }
$fixture = [IO.Path]::GetFullPath($ValidationDirectory)
$allowed = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts/installer-validation'))+'\'
Require ($fixture.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase) -and -not (Test-Path -LiteralPath $fixture)) 'Use a fresh fixture under artifacts/installer-validation.'
New-Item -ItemType Directory -Path $fixture | Out-Null
$results = [Collections.Generic.List[object]]::new()
$instances = [Collections.Generic.List[object]]::new()
$registry = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser,[Microsoft.Win32.RegistryView]::Registry64)
$run = $registry.CreateSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
$testRunNames = [Collections.Generic.List[string]]::new()
$runSnapshot = @{}
foreach ($name in $run.GetValueNames()) { $runSnapshot[$name]=@{Value=$run.GetValue($name);Kind=$run.GetValueKind($name)} }
$legacyKeyPath='Software\AUTO FOLLOW\Installer\'+$manifest.AppId.Trim('{}')
$legacySnapshot=@{}
$legacyBefore=$registry.OpenSubKey($legacyKeyPath)
$legacyExisted=$null -ne $legacyBefore
if($legacyBefore){try{Require ($legacyBefore.SubKeyCount -eq 0) 'The isolated legacy fixture key has unexpected children; refusing to replace it.';foreach($name in $legacyBefore.GetValueNames()){$legacySnapshot[$name]=@{Value=$legacyBefore.GetValue($name);Kind=$legacyBefore.GetValueKind($name)}}}finally{$legacyBefore.Dispose()}}
function Check([bool]$Value,[string]$Name) {
    $results.Add([pscustomobject]@{Name=$Name;Passed=$Value})
    if ($Value) { Write-Host "PASS: $Name" } else { Write-Host "FAIL: $Name" }
}
function Run-WithExitCode([string]$File,[string[]]$Arguments) {
    $info=[Diagnostics.ProcessStartInfo]::new($File); $info.UseShellExecute=$false; $info.CreateNoWindow=$true
    foreach($argument in $Arguments){$info.ArgumentList.Add($argument)}
    $process=[Diagnostics.Process]::Start($info)
    try { Require ($process.WaitForExit(180000)) "Installer/maintenance timed out: $File"; return $process.ExitCode } finally {$process.Dispose()}
}
function Run-Checked([string]$File,[string[]]$Arguments) {
    $code=Run-WithExitCode $File $Arguments
    Require ($code -eq 0) "Installer/maintenance failed with exit code ${code}: $File"
}
function Install([string]$Directory,[string]$Name,[bool]$Desktop) {
    $task=if($Desktop){'/TASKS=desktopicon'}else{'/TASKS='}
    Run-Checked $installer @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NORUN',$task,('/DIR='+$Directory),('/LOG='+(Join-Path $fixture ($Name+'.log'))))
    $markerPath=Join-Path $Directory 'SoundView-install.ini'
    $usesSoundViewNames=Test-Path -LiteralPath $markerPath -PathType Leaf
    if(-not $usesSoundViewNames){$markerPath=Join-Path $Directory 'autofollow-install.ini'}
    $marker=Get-Content -LiteralPath $markerPath -Raw
    $id=[regex]::Match($marker,'(?m)^InstanceId=([^\r\n]+)').Groups[1].Value
    Require ([guid]::Parse($id) -ne [guid]::Empty) 'Missing fixture identity.'
    $key=$registry.OpenSubKey('Software\AUTO FOLLOW\Instances\'+$id)
    try {$shortcut=$key.GetValue('ShortcutName')} finally {$key.Dispose()}
    $instance=[pscustomobject]@{Id=$id;Directory=$Directory;Data=(Join-Path $Directory 'data');Shortcut=$shortcut
        MainDataName=$(if($usesSoundViewNames){'SoundView'}else{'AudioRoute'})
        MainLogName=$(if($usesSoundViewNames){'soundview.log'}else{'auto-follow.log'})
        ExportLogName=$(if($usesSoundViewNames){'soundview-diagnostics.log'}else{'autofollow-diagnostics.log'})
        MediaDataName=$(if($usesSoundViewNames){'AF Media'}else{'AFMediaBar'})}
    $instances.Add($instance)
    return $instance
}
function Uninstall($Instance,[string]$Name) {
    $uninstaller=Join-Path $Instance.Directory 'unins000.exe'
    if(-not(Test-Path -LiteralPath $uninstaller)){return}
    Run-Checked $uninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG='+(Join-Path $fixture ($Name+'.log'))))
    $deadline=[DateTime]::UtcNow.AddSeconds(20)
    while((Test-Path -LiteralPath $uninstaller)-and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 150}
    Require (-not(Test-Path -LiteralPath $uninstaller)) 'Fixture uninstaller has not finished.'
}
function Shortcut-Path($Instance,[bool]$Desktop) {
    $folder=if($Desktop){[Environment]::GetFolderPath('DesktopDirectory')}else{[Environment]::GetFolderPath('Programs')}
    return Join-Path $folder ($Instance.Shortcut+'.lnk')
}
function Check-LocalShortcut($Instance,[string]$Name) {
    $path=Join-Path $Instance.Directory 'SoundView.lnk'
    $valid=$false
    if(Test-Path -LiteralPath $path){
        $shell=New-Object -ComObject WScript.Shell
        try {
            $link=$shell.CreateShortcut($path)
            try {$valid=$link.TargetPath -eq (Join-Path $Instance.Directory 'SoundView.exe') -and $link.WorkingDirectory -eq $Instance.Directory -and $link.IconLocation -eq ((Join-Path $Instance.Directory 'SoundView.exe')+',0')}
            finally {[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link)}
        }finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)}
    }
    Check $valid "${Name}: local shortcut targets this installation with its own icon and working directory"
}
function Write-FixtureFile([string]$Path,[string]$Text) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    [IO.File]::WriteAllText($Path,$Text)
}
function Has-Key([string]$Path) {
    $key=$registry.OpenSubKey($Path)
    if($null -eq $key){return $false}
    $key.Dispose();return $true
}
function Check-Uninstalled($Instance,[string]$Name) {
    Check (-not(Test-Path -LiteralPath $Instance.Data)) "${Name}: removes local configuration, layouts, logs, backups and exports"
    Check (-not(Test-Path -LiteralPath (Join-Path $Instance.Directory 'logs')) -and -not(Test-Path -LiteralPath (Join-Path $Instance.Directory 'app/AF Media/logs'))) "${Name}: removes known local fallback log directories"
    Check (-not(Test-Path -LiteralPath (Join-Path $Instance.Directory 'SoundView.lnk')) -and -not(Test-Path -LiteralPath (Join-Path $Instance.Directory 'SoundView-install.ini')) -and -not(Test-Path -LiteralPath (Join-Path $Instance.Directory 'autofollow-install.ini'))) "${Name}: removes local shortcut and installation marker"
    Check (-not(Has-Key ('Software\AUTO FOLLOW\Instances\'+$Instance.Id)) -and -not(Has-Key ('Software\Microsoft\Windows\CurrentVersion\Uninstall\{'+$Instance.Id+'}_is1'))) "${Name}: removes its instance and uninstall registration"
    Check (-not(Test-Path -LiteralPath (Shortcut-Path $Instance $true)) -and -not(Test-Path -LiteralPath (Shortcut-Path $Instance $false))) "${Name}: removes only its desktop and Start shortcuts"
}
try {
    $a=Install (Join-Path $fixture '安装 A 中文') 'install-a' $true
    $b=Install (Join-Path $fixture '安装 B 中文') 'install-b' $false
    Check-LocalShortcut $a 'A desktop enabled'
    Check-LocalShortcut $b 'B desktop disabled'
    Check (-not(Test-Path -LiteralPath (Shortcut-Path $b $true))) 'Desktop remains optional independently of local shortcut'
    $files=@(($a.MainDataName+'/settings.json'),($a.MediaDataName+'/settings.json'),($a.MediaDataName+'/layouts/日常.json'),'backups/config.bak',('logs/'+$a.MainLogName),'logs/af-media.log',('logs/exports/'+$a.ExportLogName),'exported-logs/latest.zip')
    foreach($relative in $files){Write-FixtureFile (Join-Path $a.Data $relative) ('A:'+ $relative)}
    $readOnly=Join-Path $a.Data 'backups/config.bak'
    [IO.File]::SetAttributes($readOnly,([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::ReadOnly))
    $userFile=Join-Path $a.Directory '用户自己的说明.txt'
    Write-FixtureFile $userFile 'unrelated user file'
    Write-FixtureFile (Join-Path $a.Directory 'logs/fallback-main.log') 'main fallback log'
    Write-FixtureFile (Join-Path $a.Directory 'app/AF Media/logs/fallback-af.log') 'media fallback log'
    $sourceFile=Join-Path $fixture '外部迁移源/AFMediaBar/settings.json'
    Write-FixtureFile $sourceFile 'external migration source'
    $bFile=Join-Path $b.Data ($b.MediaDataName+'/settings.json')
    Write-FixtureFile $bFile 'independent B data'
    $aUpgrade=Install $a.Directory 'upgrade-a' $true
    Check ($aUpgrade.Id -eq $a.Id -and @($files | Where-Object{[IO.File]::ReadAllText((Join-Path $a.Data $_)) -ne ('A:'+$_)}).Count -eq 0) 'Same-directory upgrade preserves identity and all local personal data'
    Check-LocalShortcut $aUpgrade 'A upgrade'
    $ownRun='SoundView '+$a.Id
    $customRun='Cleanup fixture custom '+[guid]::NewGuid().ToString('N')
    $bRun='SoundView '+$b.Id
    $argumentRun='AUTO FOLLOW external argument '+[guid]::NewGuid().ToString('N')
    $testRunNames.AddRange([string[]]@($ownRun,$customRun,$bRun,$argumentRun))
    $run.SetValue($ownRun,('"'+(Join-Path $a.Directory 'SoundView.exe')+'" --tray'))
    $run.SetValue($customRun,('"'+(Join-Path $a.Directory 'AudioRoute.App.exe')+'" --legacy'))
    $bCommand='"'+(Join-Path $b.Directory 'SoundView.exe')+'" --tray'
    $run.SetValue($bRun,$bCommand)
    $argumentCommand='"'+[Environment]::SystemDirectory+'\notepad.exe" "'+(Join-Path $a.Directory 'SoundView.exe')+'"'
    $run.SetValue($argumentRun,$argumentCommand)
    $legacy=$registry.CreateSubKey($legacyKeyPath)
    try{$legacy.SetValue('InstallDirectory',$a.Directory);$legacy.SetValue('DataDirectory',(Split-Path -Parent $sourceFile))}finally{$legacy.Dispose()}
    Uninstall $a 'uninstall-a'
    Check-Uninstalled $a 'A uninstall'
    Check ($null -eq $run.GetValue($ownRun) -and $null -eq $run.GetValue($customRun)) 'Removes exact owned startup commands including arguments and custom names'
    Check ($run.GetValue($bRun) -eq $bCommand -and $run.GetValue($argumentRun) -eq $argumentCommand) 'Preserves other installation startup and paths mentioned only as another program argument'
    Check ([IO.File]::ReadAllText($userFile) -eq 'unrelated user file' -and [IO.File]::ReadAllText($sourceFile) -eq 'external migration source') 'Preserves unrelated installation files and external migration source'
    Check ([IO.File]::ReadAllText($bFile) -eq 'independent B data' -and (Test-Path -LiteralPath (Join-Path $b.Directory 'SoundView.exe')) -and (Has-Key ('Software\AUTO FOLLOW\Instances\'+$b.Id)) -and (Test-Path -LiteralPath (Shortcut-Path $b $false))) 'Uninstall A preserves B files, configuration, registration and shortcut'
    Check (-not(Has-Key $legacyKeyPath)) 'Removes legacy installer registration only when it belongs to this exact installation'
    $legacy=$registry.CreateSubKey($legacyKeyPath)
    try{$legacy.SetValue('InstallDirectory',(Join-Path $fixture 'another legacy installation'));$legacy.SetValue('FixtureSentinel','keep foreign legacy registration')}finally{$legacy.Dispose()}
    $aNew=Install $a.Directory 'reinstall-a' $false
    Check (@(Get-ChildItem -LiteralPath $aNew.Data -Force).Count -eq 0) 'Reinstall after uninstall starts with completely fresh configuration'
    Check-LocalShortcut $aNew 'A reinstall without desktop'
    if($Scenario -eq 'All'){
        # Directory.Delete without recursion removes only this empty local directory.
        # Link targets and sentinels are outside the installation but inside the fixture.
        Require (@(Get-ChildItem -LiteralPath $aNew.Data -Force).Count -eq 0) 'Root-link fixture requires an empty local data directory.'
        [IO.Directory]::Delete($aNew.Data)
        $rootExternal=Join-Path $fixture '外部 root junction target'
        $rootSentinel=Join-Path $rootExternal 'root-sentinel.txt'
        Write-FixtureFile $rootSentinel 'outside root data'
        New-Item -ItemType Junction -Path $aNew.Data -Target $rootExternal | Out-Null
        Uninstall $aNew 'uninstall-root-junction'
        Check (-not(Test-Path -LiteralPath $aNew.Data) -and [IO.File]::ReadAllText($rootSentinel) -eq 'outside root data') 'Data root replaced by junction: removes link without touching external target'
        $nestedExternal=Join-Path $fixture '外部 nested junction target'
        $nestedSentinel=Join-Path $nestedExternal 'nested-sentinel.txt'
        Write-FixtureFile $nestedSentinel 'outside nested data'
        New-Item -ItemType Junction -Path (Join-Path $b.Data 'linked-backups') -Target $nestedExternal | Out-Null
        $symlinkSentinel=Join-Path $fixture 'external-file-sentinel.txt'
        Write-FixtureFile $symlinkSentinel 'outside file link'
        $symlinkCreated=$false
        try {
            New-Item -ItemType SymbolicLink -Path (Join-Path $b.Data 'linked-settings.json') -Target $symlinkSentinel | Out-Null
            $symlinkCreated=$true
        } catch {
            if($_.FullyQualifiedErrorId -notlike 'NewItemSymbolicLinkElevationRequired*'){throw}
            $results.Add([pscustomobject]@{Name='Nested file symlink target remains unchanged';Passed=$false;Skipped=$true;Reason='Current Windows account lacks symbolic-link creation privilege.'})
            Write-Host 'SKIP: file symbolic-link fixture requires a Windows privilege unavailable to the current account'
        }
        Uninstall $b 'uninstall-nested-links'
        Check-Uninstalled $b 'B nested links uninstall'
        Check ([IO.File]::ReadAllText($nestedSentinel) -eq 'outside nested data') 'Nested directory junction target remains unchanged'
        if($symlinkCreated){Check ([IO.File]::ReadAllText($symlinkSentinel) -eq 'outside file link') 'Nested file symlink target remains unchanged'}
        $lockedInstance=Install $a.Directory 'install-locked-data' $false
        $lockedFile=Join-Path $lockedInstance.Data 'logs/locked.log'
        Write-FixtureFile $lockedFile 'temporarily locked fixture log'
        $handle=[IO.File]::Open($lockedFile,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        try {
            $lockedLog=Join-Path $fixture 'uninstall-locked-data.log'
            $lockedUninstaller=Join-Path $lockedInstance.Directory 'unins000.exe'
            $exitCode=Run-WithExitCode $lockedUninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG='+$lockedLog))
            $failureLog=Get-Content -LiteralPath $lockedLog -Raw
            Check ($exitCode -ne 0 -and $failureLog.Contains('ERROR: Could not completely remove installation data/log path:') -and (Test-Path -LiteralPath $lockedFile)) 'Locked data produces an explicit failure exit/log instead of claiming complete cleanup'
            Check (Test-Path -LiteralPath $lockedUninstaller) 'Failed cleanup retains the uninstaller for a later retry'
        } finally {$handle.Dispose()}
        Uninstall $lockedInstance 'uninstall-locked-data-retry'
        Check-Uninstalled $lockedInstance 'Retry after releasing locked data'
        $aclInstance=Install $a.Directory 'install-denied-data' $false
        $aclPath=[IO.Path]::GetFullPath($aclInstance.Data)
        Require ($aclPath.StartsWith($fixture+'\',[StringComparison]::OrdinalIgnoreCase)) 'ACL fixture must remain inside this isolated validation directory.'
        $aclFile=Join-Path $aclPath 'logs/acl-sentinel.log'
        Write-FixtureFile $aclFile 'temporarily denied fixture log'
        $aclInfo=[IO.DirectoryInfo]::new($aclPath)
        $originalAcl=[IO.FileSystemAclExtensions]::GetAccessControl($aclInfo)
        $dacl=$originalAcl.GetSecurityDescriptorSddlForm([Security.AccessControl.AccessControlSections]::Access)
        $deniedAcl=[Security.AccessControl.DirectorySecurity]::new()
        $deniedAcl.SetSecurityDescriptorSddlForm($dacl,[Security.AccessControl.AccessControlSections]::Access)
        $identity=[Security.Principal.WindowsIdentity]::GetCurrent().User
        $deniedAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity,[Security.AccessControl.FileSystemRights]::FullControl,[Security.AccessControl.AccessControlType]::Deny))
        try {
            [IO.FileSystemAclExtensions]::SetAccessControl($aclInfo,$deniedAcl)
            $aclLog=Join-Path $fixture 'uninstall-denied-data.log'
            $aclUninstaller=Join-Path $aclInstance.Directory 'unins000.exe'
            $exitCode=Run-WithExitCode $aclUninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG='+$aclLog))
            $failureLog=Get-Content -LiteralPath $aclLog -Raw
            Check ($exitCode -ne 0 -and ($failureLog.Contains('ERROR: Could not inspect installation') -or $failureLog.Contains('ERROR: Could not completely remove installation data/log path:'))) 'Denied local data permissions produce an explicit uninstall failure'
            Check (Test-Path -LiteralPath $aclUninstaller) 'Denied-data failure retains the uninstaller for a retry'
        } finally {
            $restoreAcl=[Security.AccessControl.DirectorySecurity]::new()
            $restoreAcl.SetSecurityDescriptorSddlForm($dacl,[Security.AccessControl.AccessControlSections]::Access)
            [IO.FileSystemAclExtensions]::SetAccessControl($aclInfo,$restoreAcl)
        }
        Check ((Get-Acl -LiteralPath $aclPath).GetSecurityDescriptorSddlForm([Security.AccessControl.AccessControlSections]::Access) -eq $dacl) 'ACL fixture restores its original permissions exactly'
        Uninstall $aclInstance 'uninstall-denied-data-retry'
        Check-Uninstalled $aclInstance 'Retry after restoring denied data permissions'
    } else {
        Uninstall $aNew 'uninstall-reinstalled-a'
        Uninstall $b 'uninstall-b'
    }
    Check ($null -eq $run.GetValue($bRun)) 'Uninstall B removes its own startup command'
    $legacy=$registry.OpenSubKey($legacyKeyPath)
    try{Check ($null -ne $legacy -and $legacy.GetValue('FixtureSentinel') -eq 'keep foreign legacy registration') 'Preserves another installation legacy registry key'}finally{if($legacy){$legacy.Dispose()}}
} finally {
    foreach($instance in $instances){
        if(Test-Path -LiteralPath (Join-Path $instance.Directory 'unins000.exe')){
            try{Uninstall $instance ('cleanup-'+$instance.Id)}catch{Write-Warning $_}
        }
    }
    foreach($name in $testRunNames){if(-not $runSnapshot.ContainsKey($name)){$run.DeleteValue($name,$false)}}
    foreach($name in $runSnapshot.Keys){$run.SetValue($name,$runSnapshot[$name].Value,$runSnapshot[$name].Kind)}
    $registry.DeleteSubKeyTree($legacyKeyPath,$false)
    if($legacyExisted){$legacy=$registry.CreateSubKey($legacyKeyPath);try{foreach($name in $legacySnapshot.Keys){$legacy.SetValue($name,$legacySnapshot[$name].Value,$legacySnapshot[$name].Kind)}}finally{$legacy.Dispose()}}
    $run.Dispose();$registry.Dispose()
    $results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $fixture 'results.json') -Encoding utf8
}
$failed=@($results | Where-Object{-not $_.Passed -and -not $_.Skipped})
$skipped=@($results | Where-Object{$_.Skipped})
Write-Host "Uninstall cleanup results: $($results.Count-$failed.Count-$skipped.Count) passed, $($failed.Count) failed, $($skipped.Count) skipped; $fixture"
if($failed.Count -ne 0){throw ('Uninstall cleanup failed: '+(($failed | Select-Object -ExpandProperty Name)-join '; '))}
