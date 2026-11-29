#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')
$fixture = Get-InstallerArtifactPath -RepositoryRoot $repo -Path ('artifacts/installer-validation/product-rename-cleanup-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture | Out-Null
function Assert-Condition([bool]$Value, [string]$Message) { if (-not $Value) { throw $Message } }
$include = Join-Path $repo 'installer/LegacyProductPayload.iss'
$files = @()
foreach ($line in [IO.File]::ReadAllLines($include)) {
    if ([string]::IsNullOrWhiteSpace($line) -or $line.StartsWith(';')) { continue }
    $match = [regex]::Match($line, '^Type: (files|dirifempty); Name: "\{app\}\\([^";]+)"; Check: ShouldCleanLegacyProductPayload\(''([^'']*)''\)$')
    Assert-Condition $match.Success "Unrestricted cleanup: $line"
    $path = $match.Groups[2].Value.Replace('\','/')
    Assert-Condition ($match.Groups[2].Value -ceq $match.Groups[3].Value -and $path -notmatch '[:*?]|(^|/)\.\.(/|$)|(^|/)(data|logs?|profiles|userdata)(/|$)') "Unsafe cleanup: $line"
    if ($match.Groups[1].Value -eq 'files') { $files += $path }
}
$required = @('AudioRoute.App.exe','app/AudioRoute.App.dll','app/AudioRoute.App.pri','app/AudioRoute.App.deps.json','app/AudioRoute.App.runtimeconfig.json','app/AudioRoute.Core.dll','app/AudioRoute.Contracts.dll','app/AudioRoute.Platform.dll','app/MediaBar/AFMedia.exe','app/MediaBar/AudioRoute.App.exe','app/MediaBar/AFMediaPermissionHelper.exe','app/MediaBar/AFMediaTemperatureHelper.exe','app/MediaBar/PresentMon.exe','app/MediaBar/LICENSE-AF-Media.txt','app/MediaBar/LICENSE-PresentMon.txt','app/MediaBar/NOTICE-LibreHardwareMonitorLib.txt')
Assert-Condition ($files.Count -eq 16 -and @(Compare-Object $files $required).Count -eq 0) 'Cleanup must exactly match the obsolete 1.0.2 product files.'
$compiler = (Resolve-Path -LiteralPath $CompilerPath).Path
Assert-Condition ((Get-AuthenticodeSignature -LiteralPath $compiler).Status -eq 'Valid') 'Compiler signature invalid.'
$source = [IO.File]::ReadAllText((Join-Path $repo 'installer/SoundView.iss'))
$helpers = [regex]::Match($source,'(?s)function NormalizeDirectory\(.*?(?=\r?\nfunction IsGuid)').Value
Assert-Condition ($helpers.Contains('ShouldCleanLegacyProductPayload')) 'Production cleanup helper missing.'
$testSource = @'
[Setup]
AppName=SoundView product rename cleanup tests
AppVersion=1
DefaultDirName={tmp}\SoundView-rename-cleanup
PrivilegesRequired=lowest
Uninstallable=no
DisableDirPage=yes
OutputBaseFilename=rename-cleanup-tests
Compression=none
[InstallDelete]
#include "__INCLUDE__"
[Code]
var
  CleanLegacyFlatPayload, CleanLegacyProductPayload, CleanLegacyPreSoundViewPayload: Boolean;
__HELPERS__
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CleanLegacyProductPayload := ExpandConstant('{param:TRUSTED|0}') = '1';
  Result := '';
end;
'@
$testSource = $testSource.Replace('__INCLUDE__',$include).Replace('__HELPERS__',$helpers)
$testFile = Join-Path $fixture 'rename-cleanup-tests.iss'
[IO.File]::WriteAllText($testFile,$testSource,[Text.UTF8Encoding]::new($true))
& $compiler "/O$fixture" $testFile *> (Join-Path $fixture 'compile.log')
Assert-Condition ($LASTEXITCODE -eq 0) "Fixture compilation failed: $fixture"
$results = [Collections.Generic.List[object]]::new()
foreach ($scenario in @('trusted-upgrade','untrusted-directory','media-junction','parent-junction')) {
    $target = Join-Path $fixture ($scenario+'/程序 AUTO FOLLOW')
    if ($scenario -eq 'parent-junction') {
        $external = Join-Path $fixture 'external-parent'
        New-Item -ItemType Directory -Path $external | Out-Null
        New-Item -ItemType Junction -Path (Split-Path -Parent $target) -Target $external | Out-Null
    }
    New-Item -ItemType Directory -Path (Join-Path $target 'app') -Force | Out-Null
    if ($scenario -eq 'media-junction') {
        $external = Join-Path $fixture 'external-media'
        New-Item -ItemType Directory -Path $external | Out-Null
        New-Item -ItemType Junction -Path (Join-Path $target 'app/MediaBar') -Target $external | Out-Null
    }
    $sentinels = @('AUTO FOLLOW.exe','app/AUTO FOLLOW.dll','app/AF Media/AF Media.exe','data/AudioRoute/settings.json','app/MediaBar/user-notes.txt','app/user-plugin.dll')
    foreach ($path in $files + $sentinels) {
        $absolute = Join-Path $target $path
        New-Item -ItemType Directory -Path (Split-Path -Parent $absolute) -Force | Out-Null
        [IO.File]::WriteAllText($absolute,'preserve:'+ $path)
    }
    $trusted = if ($scenario -eq 'untrusted-directory') { '0' } else { '1' }
    $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $fixture 'rename-cleanup-tests.exe'))
    $info.UseShellExecute = $false
    foreach ($arg in @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR='+$target),('/TRUSTED='+$trusted),('/LOG='+(Join-Path $fixture ($scenario+'.log'))))) { $info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($info)
    try { Assert-Condition ($process.WaitForExit(60000) -and $process.ExitCode -eq 0) 'Cleanup fixture failed.' } finally { $process.Dispose() }
    foreach ($path in $files) {
        $keep = $scenario -in @('untrusted-directory','parent-junction') -or ($scenario -eq 'media-junction' -and $path.StartsWith('app/MediaBar/'))
        Assert-Condition ((Test-Path -LiteralPath (Join-Path $target $path)) -eq $keep) "Unexpected cleanup: $scenario/$path"
    }
    foreach ($path in $sentinels) { Assert-Condition ([IO.File]::ReadAllText((Join-Path $target $path)) -eq ('preserve:'+$path)) "User/new file changed: $scenario/$path" }
    $results.Add([pscustomobject]@{Name=$scenario;Passed=$true})
    Write-Host "PASS: exact obsolete product cleanup $scenario"
}
$results | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixture 'results.json')
Write-Host "Product rename cleanup passed: $($results.Count)/4; $fixture"
