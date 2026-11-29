#requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $repo ('artifacts/installer-validation/data-migration-'+[guid]::NewGuid().ToString('N'))
$source = Join-Path $fixture 'source'
$target = Join-Path $fixture 'target'
$helper = Join-Path $repo 'installer/Migrate-InstallationData.ps1'
$powershell = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
function Write-FixtureFile([string]$Directory, [string]$RelativePath, [string]$Value) {
    $path = Join-Path $Directory $RelativePath
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
    [IO.File]::WriteAllText($path, $Value)
}
function Assert-FixtureFile([string]$Directory, [string]$RelativePath, [string]$Value) {
    $path = Join-Path $Directory $RelativePath
    if (-not [IO.File]::Exists($path) -or [IO.File]::ReadAllText($path) -ne $Value) {
        throw "Missing or unexpected content: $path"
    }
}
function Invoke-Migration([string]$From, [string]$To, [bool]$ExpectSuccess) {
    $migrationArguments = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $helper, '-TargetDirectory', $To)
    if ($From) { $migrationArguments += @('-SourceDirectory', $From) }
    $output = & $powershell @migrationArguments 2>&1
    if (($LASTEXITCODE -eq 0) -ne $ExpectSuccess) { throw "Unexpected migration result ($LASTEXITCODE) from '$From' to '$To': $output" }
}

Write-FixtureFile $source 'AudioRoute/settings.json' 'external settings'
Write-FixtureFile $source 'AudioRoute/keep.json' 'external conflict'
Write-FixtureFile $source 'AFMediaBar/layouts/default.json' 'external layout'
Write-FixtureFile $source 'AF Media/settings.json' 'branded external settings'
Write-FixtureFile $source 'AFMediaBar/settings.json' 'old external settings'
Write-FixtureFile $source 'backups/personal.txt' 'external backup'
Write-FixtureFile $target 'AudioRoute/keep.json' 'local wins'
Invoke-Migration $source $target $true
Assert-FixtureFile $target 'SoundView/settings.json' 'external settings'
Assert-FixtureFile $target 'SoundView/keep.json' 'local wins'
Assert-FixtureFile $target 'AF Media/layouts/default.json' 'external layout'
Assert-FixtureFile $target 'AF Media/settings.json' 'branded external settings'
Assert-FixtureFile $target 'backups/personal.txt' 'external backup'
Assert-FixtureFile $source 'AudioRoute/settings.json' 'external settings'
Assert-FixtureFile $source 'AFMediaBar/settings.json' 'old external settings'
foreach ($legacyName in @('AudioRoute', 'AFMediaBar')) {
    if (Test-Path -LiteralPath (Join-Path $target $legacyName)) { throw "Imported an old directory name: $legacyName" }
}
Invoke-Migration $source $target $true
Assert-FixtureFile $target 'SoundView/keep.json' 'local wins'

$local = Join-Path $fixture 'local'
Write-FixtureFile $local 'AudioRoute/settings.json' 'existing settings'
Write-FixtureFile $local 'AFMediaBar/layouts/saved.json' 'existing layout'
Write-FixtureFile $local 'personal.txt' 'unrelated file'
Invoke-Migration '' $local $true
Assert-FixtureFile $local 'SoundView/settings.json' 'existing settings'
Assert-FixtureFile $local 'AF Media/layouts/saved.json' 'existing layout'
Assert-FixtureFile $local 'personal.txt' 'unrelated file'
foreach ($legacyName in @('AudioRoute', 'AFMediaBar')) {
    if (Test-Path -LiteralPath (Join-Path $local $legacyName)) { throw "Local rename left the old directory: $legacyName" }
}
Write-FixtureFile $local 'AudioRoute/settings.json' 'old settings to preserve'
Write-FixtureFile $local 'AudioRoute/profiles/saved.json' 'legacy-only profile'
Invoke-Migration '' $local $true
Assert-FixtureFile $local 'SoundView/settings.json' 'existing settings'
Assert-FixtureFile $local 'SoundView/profiles/saved.json' 'legacy-only profile'
Assert-FixtureFile $local 'AudioRoute/settings.json' 'old settings to preserve'

$lockedSource = Join-Path $fixture 'locked-source'
$retryTarget = Join-Path $fixture 'retry-target'
Write-FixtureFile $lockedSource 'AFMediaBar/profiles/layout.json' 'locked layout'
Write-FixtureFile $lockedSource 'AFMediaBar/settings.json' 'old settings'
Write-FixtureFile $retryTarget 'AF Media/settings.json' 'current settings'
$lockedFile = Join-Path $lockedSource 'AFMediaBar/profiles/layout.json'
$lock = [IO.File]::Open($lockedFile, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
try {
    Invoke-Migration $lockedSource $retryTarget $false
} finally {
    $lock.Dispose()
}
if (Test-Path -LiteralPath (Join-Path $retryTarget 'AF Media/profiles/layout.json')) { throw 'A failed copy created a final layout file.' }
Assert-FixtureFile $lockedSource 'AFMediaBar/profiles/layout.json' 'locked layout'
Invoke-Migration $lockedSource $retryTarget $true
Assert-FixtureFile $retryTarget 'AF Media/profiles/layout.json' 'locked layout'
Assert-FixtureFile $retryTarget 'AF Media/settings.json' 'current settings'
if (Get-ChildItem -LiteralPath $retryTarget -Recurse -Force -Filter '.soundview-migration-*.tmp') { throw 'Migration left a temporary file behind.' }

Invoke-Migration (Join-Path $fixture 'legacy-without-data') (Join-Path $fixture 'legacy-empty-target') $true
$mountedDrives = [IO.DriveInfo]::GetDrives().Name
$offlineDrive = [char]'Z'..[char]'D' | ForEach-Object { "$($_):\" } | Where-Object { $_ -notin $mountedDrives } | Select-Object -First 1
if (-not $offlineDrive) { throw 'No unavailable drive letter for the legacy migration test.' }
$offlineTarget = Join-Path $fixture 'offline-target'
Write-FixtureFile $offlineTarget 'AudioRoute/settings.json' 'untouched settings'
Invoke-Migration ($offlineDrive + 'SoundView-unavailable-legacy-data') $offlineTarget $false
Assert-FixtureFile $offlineTarget 'AudioRoute/settings.json' 'untouched settings'
if (Test-Path -LiteralPath (Join-Path $offlineTarget 'SoundView')) { throw 'Migration changed local data while the external source was offline.' }

Invoke-Migration $source (Join-Path $source 'nested') $false
$outside = Join-Path $fixture 'outside'
New-Item -ItemType Directory -Path $outside | Out-Null
$link = Join-Path $fixture 'target-link'
New-Item -ItemType Junction -Path $link -Target $outside | Out-Null
Invoke-Migration $source (Join-Path $link 'nonexistent-child') $false
if (Test-Path -LiteralPath (Join-Path $outside 'nonexistent-child')) { throw 'Migration followed target ancestor link.' }
$sourceLink = Join-Path $source 'linked-directory'
New-Item -ItemType Junction -Path $sourceLink -Target $outside | Out-Null
Invoke-Migration $source $target $false
$linkedLocal = Join-Path $fixture 'linked-local'
Write-FixtureFile $linkedLocal 'AudioRoute/settings.json' 'kept in place'
$localLink = Join-Path $linkedLocal 'AudioRoute/linked-directory'
New-Item -ItemType Junction -Path $localLink -Target $outside | Out-Null
Invoke-Migration '' $linkedLocal $false
Assert-FixtureFile $linkedLocal 'AudioRoute/settings.json' 'kept in place'
if (Test-Path -LiteralPath (Join-Path $linkedLocal 'SoundView')) { throw 'Local migration moved a directory containing a reparse point.' }
$cases = @('copy to branded directories', 'preserve source and target conflicts', 'repeat safe', 'rename local data', 'merge both names safely', 'locked source retries without replacing target', 'legacy directory without saved data accepted', 'offline source preserves local data', 'overlap refused', 'external reparse points refused', 'local reparse point refused')
@{ Passed=$cases.Count; Cases=$cases } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixture 'results.json')
Write-Host "Data migration checks passed: $($cases.Count)/$($cases.Count); $fixture"
