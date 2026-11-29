#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')
$fixture = Get-InstallerArtifactPath -RepositoryRoot $repo -Path ('artifacts/installer-validation/soundview-rename-cleanup-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture | Out-Null
function Assert-Condition([bool]$Value, [string]$Message) { if (-not $Value) { throw $Message } }
$compiler = (Resolve-Path -LiteralPath $CompilerPath).Path
Assert-Condition ((Get-AuthenticodeSignature -LiteralPath $compiler).Status -eq 'Valid') 'Compiler signature invalid.'
$source = [IO.File]::ReadAllText((Join-Path $repo 'installer/SoundView.iss'))
$helpers = [regex]::Match($source,'(?s)function NormalizeDirectory\(.*?(?=\r?\nfunction IsGuid)').Value
$cleanup = [regex]::Match($source,'(?ms)^\[InstallDelete\]\r?\n(.*?)(?=^\[)').Groups[1].Value
$cleanup = [regex]::Replace($cleanup,'(?m)^#include "([^"]+)"', { param($match) '#include "' + (Join-Path $repo ('installer/' + $match.Groups[1].Value)) + '"' })
$mediaObsolete = @('app/AF Media/AF Media.exe','app/AF Media/AF Media.TemperatureHelper.exe','app/AF Media/AF Media.PermissionHelper.exe','app/AF Media/PresentMon.exe')
$obsolete = $mediaObsolete + @('AUTO FOLLOW.exe','AUTO FOLLOW.lnk','app/AUTO FOLLOW.dll','app/AUTO FOLLOW.pri','app/AUTO FOLLOW.deps.json','app/AUTO FOLLOW.runtimeconfig.json','app/AUTO FOLLOW.Core.dll','app/AUTO FOLLOW.Contracts.dll','app/AUTO FOLLOW.Platform.dll')
$legacyDetection = [regex]::Match($source, '(?s)CleanLegacyPreSoundViewPayload := .*?;').Value
Assert-Condition ([bool]$legacyDetection) 'Production upgrade detection is missing.'
$testSource = @'
[Setup]
AppName=SoundView product rename cleanup tests
AppVersion=1
DefaultDirName={tmp}\SoundView-rename-cleanup
PrivilegesRequired=lowest
Uninstallable=no
DisableDirPage=yes
OutputBaseFilename=soundview-rename-cleanup-tests
Compression=none
[InstallDelete]
__CLEANUP__
[Code]
var
  CleanLegacyFlatPayload, CleanLegacyProductPayload, CleanLegacyPreSoundViewPayload: Boolean;
__HELPERS__
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  TargetDirectory: String;
begin
  TargetDirectory := NormalizeDirectory(ExpandConstant('{app}'));
  CleanLegacyProductPayload := ExpandConstant('{param:TRUSTED|0}') = '1';
  CleanLegacyPreSoundViewPayload := False;
  if CleanLegacyProductPayload then begin
    __LEGACY_DETECTION__
  end;
  Result := '';
end;
'@
$testSource = $testSource.Replace('__CLEANUP__',$cleanup).Replace('__HELPERS__',$helpers).Replace('__LEGACY_DETECTION__',$legacyDetection)
$testFile = Join-Path $fixture 'soundview-rename-cleanup-tests.iss'
[IO.File]::WriteAllText($testFile,$testSource,[Text.UTF8Encoding]::new($true))
& $compiler "/O$fixture" $testFile *> (Join-Path $fixture 'compile.log')
Assert-Condition ($LASTEXITCODE -eq 0) "Fixture compilation failed: $fixture"
$results = [Collections.Generic.List[object]]::new()
foreach ($scenario in @('trusted-upgrade','current-soundview-upgrade','untrusted-directory','app-junction','media-junction','parent-junction')) {
    $target = Join-Path $fixture ($scenario+'/程序 SoundView')
    if ($scenario -eq 'parent-junction') {
        $external = Join-Path $fixture 'external-parent'
        New-Item -ItemType Directory -Path $external | Out-Null
        New-Item -ItemType Junction -Path (Split-Path -Parent $target) -Target $external | Out-Null
    }
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    if ($scenario -eq 'app-junction') {
        $external = Join-Path $fixture 'external-app'
        New-Item -ItemType Directory -Path $external | Out-Null
        New-Item -ItemType Junction -Path (Join-Path $target 'app') -Target $external | Out-Null
    }
    if ($scenario -eq 'media-junction') {
        $external = Join-Path $fixture 'external-media'
        New-Item -ItemType Directory -Path $external | Out-Null
        New-Item -ItemType Directory -Path (Join-Path $target 'app') -Force | Out-Null
        New-Item -ItemType Junction -Path (Join-Path $target 'app/AF Media') -Target $external | Out-Null
    }
    $sentinels = @('SoundView.exe','SoundView.lnk','app/SoundView.dll','app/AF Media/SoundView.exe','app/AF Media/AF Media.dll','app/AF Media/Helpers/Temperature/SoundView.exe','app/AF Media/Helpers/Permission/SoundView.exe','app/AF Media/Helpers/PresentMon/SoundView.exe','data/AudioRoute/settings.json','data/AFMediaBar/profiles/日常.json','app/user-plugin.dll','AUTO FOLLOW-user-notes.txt')
    $scenarioObsolete = if ($scenario -eq 'current-soundview-upgrade') { $mediaObsolete } else { $obsolete }
    foreach ($path in $scenarioObsolete + $sentinels) {
        $absolute = Join-Path $target $path
        New-Item -ItemType Directory -Path (Split-Path -Parent $absolute) -Force | Out-Null
        [IO.File]::WriteAllText($absolute,'preserve:'+ $path)
    }
    $trusted = if ($scenario -eq 'untrusted-directory') { '0' } else { '1' }
    $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $fixture 'soundview-rename-cleanup-tests.exe'))
    $info.UseShellExecute = $false
    foreach ($arg in @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR='+$target),('/TRUSTED='+$trusted),('/LOG='+(Join-Path $fixture ($scenario+'.log'))))) { $info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($info)
    try {
        Assert-Condition ($process.WaitForExit(60000)) 'Cleanup fixture timed out.'
        if ($process.ExitCode -ne 0) {
            # Inno Setup 7 with RedirectionGuard rejects an untrusted parent
            # junction before cleanup. The preservation checks below must still pass.
            $scenarioLog = [IO.File]::ReadAllText((Join-Path $fixture ($scenario+'.log')))
            Assert-Condition ($scenario -eq 'parent-junction' -and $process.ExitCode -eq 4 -and
                $scenarioLog.Contains('RedirectionGuard status for current process: Enabled in enforcing mode') -and
                $scenarioLog.Contains('Error 448:')) 'Cleanup fixture failed for an unexpected reason.'
            Write-Host 'PASS: compiler rejected the untrusted parent junction before cleanup.'
        }
    } finally { $process.Dispose() }
    foreach ($path in $scenarioObsolete) {
        $keep = $scenario -in @('untrusted-directory','parent-junction') -or ($scenario -eq 'app-junction' -and $path.StartsWith('app/')) -or ($scenario -eq 'media-junction' -and $path.StartsWith('app/AF Media/'))
        Assert-Condition ((Test-Path -LiteralPath (Join-Path $target $path)) -eq $keep) "Unexpected cleanup: $scenario/$path"
    }
    foreach ($path in $sentinels) { Assert-Condition ([IO.File]::ReadAllText((Join-Path $target $path)) -eq ('preserve:'+$path)) "User/new file changed: $scenario/$path" }
    $results.Add([pscustomobject]@{Name=$scenario;Passed=$true})
    Write-Host "PASS: exact prior-brand cleanup $scenario"
}
$results | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixture 'results.json')
Write-Host "SoundView rename cleanup passed: $($results.Count)/6; $fixture"
