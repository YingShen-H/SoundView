#requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tracked = @(& git -C $root -c core.quotepath=false ls-files)
if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate repository files.' }
$oldPathPattern = '(?i)(AUTO[ -]?FOLLOW|AudioRoute|AF[ -]?Media[ -]?Bar)'
$oldPaths = @($tracked | Where-Object { (Test-Path -LiteralPath (Join-Path $root $_)) -and $_ -match $oldPathPattern })
if ($oldPaths.Count) { throw ('Obsolete product file paths: ' + ($oldPaths -join ', ')) }
$checked = 0
foreach ($relative in ($tracked | Where-Object { $_ -like '*.csproj' -and $_ -notlike 'third_party/*' })) {
    $projectPath = Join-Path $root $relative
    [xml]$xml = [IO.File]::ReadAllText($projectPath)
    foreach ($node in $xml.SelectNodes('//AssemblyName|//AssemblyTitle|//Product|//PackageId|//RootNamespace|//InternalsVisibleTo')) {
        $value = if ($node.HasAttribute('Include')) { $node.GetAttribute('Include') } else { $node.InnerText }
        if ($value -match '(?i)(AUTO[ .-]?FOLLOW|AudioRoute|AFMediaBar)') { throw "Obsolete project identity in ${relative}: $value" }
        $checked++
    }
    foreach ($node in $xml.SelectNodes('//ProjectReference|//Compile')) {
        $value = $node.GetAttribute('Include')
        if (-not $value -or $value -match '[$*;]') { continue }
        if (-not (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $projectPath) $value))) { throw "Broken project source reference in ${relative}: $value" }
        $checked++
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $root 'SoundView.sln'))) { throw 'SoundView.sln is missing.' }
$release = [IO.File]::ReadAllText((Join-Path $root 'scripts/Build-Release.ps1'))
if (-not $release.Contains('src/SoundView/SoundView.csproj')) { throw 'Release build does not point to the SoundView project.' }
$redirect = [IO.File]::ReadAllText((Join-Path $root 'scripts/Publish-Layout.ps1'))
if (-not $redirect.Contains("== 'SoundView'")) { throw 'WinUI manifest redirect does not select the renamed SoundView project.' }
$mainProject = [IO.File]::ReadAllText((Join-Path $root 'src/SoundView/SoundView.csproj'))
if ($mainProject.Contains('AfMediaBar') -or -not $mainProject.Contains('@(AfMediaFiles)') -or -not $mainProject.Contains('$(AfMediaOutput)')) { throw 'The AF Media build-copy item/property names are inconsistent.' }
Write-Host "PASS: product naming, project identities, source references and WinUI publish selection ($checked checks)."
