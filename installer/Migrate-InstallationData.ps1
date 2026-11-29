# Windows PowerShell 5.1 compatible. Never remove an external migration source.
[CmdletBinding()]
param(
    [string]$SourceDirectory,
    [Parameter(Mandatory)][string]$TargetDirectory
)
$ErrorActionPreference = 'Stop'
$legacyDirectoryNames = @{
    'AudioRoute' = 'SoundView'
    'AFMediaBar' = 'AF Media'
}
function Assert-NoReparsePoint([string]$Path) {
    $candidate = [IO.Path]::GetFullPath($Path)
    while ($candidate) {
        $item = Get-Item -LiteralPath $candidate -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse point in migration path: $candidate" }
        $parent = [IO.Path]::GetDirectoryName($candidate)
        if (-not $parent -or $parent -eq $candidate) { break }
        $candidate = $parent
    }
}
function Assert-TreeHasNoReparsePoints([string]$Directory) {
    foreach ($entry in Get-ChildItem -LiteralPath $Directory -Force) {
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse point in personal data: $($entry.FullName)" }
        if ($entry.PSIsContainer) { Assert-TreeHasNoReparsePoints $entry.FullName }
    }
}
function Test-ReadableMigrationSource([string]$Path) {
    Assert-NoReparsePoint $Path
    if ([IO.File]::Exists($Path)) { throw "Migration source is not a directory: $Path" }
    try {
        # Directory.Exists hides drive and access errors. Enumerate before changing local data.
        [void][IO.Directory]::GetFileSystemEntries($Path)
        return $true
    } catch [IO.DirectoryNotFoundException] {
        if (-not [IO.Directory]::Exists([IO.Path]::GetPathRoot($Path))) {
            throw "Migration source drive or share is unavailable: $Path"
        }
        return $false
    }
}
function Copy-MissingFile([string]$Source, [string]$Target) {
    Assert-NoReparsePoint $Target
    if ([IO.File]::Exists($Target)) { return }
    if ([IO.Directory]::Exists($Target)) { throw "A directory conflicts with the migration file: $Target" }
    $temporaryName = '.soundview-migration-' + [guid]::NewGuid().ToString('N') + '.tmp'
    $temporaryFile = Join-Path ([IO.Path]::GetDirectoryName($Target)) $temporaryName
    try {
        # A retry must only find the final name after the copy is complete.
        [IO.File]::Copy($Source, $temporaryFile, $false)
        [IO.File]::Move($temporaryFile, $Target)
    } finally {
        if ([IO.File]::Exists($temporaryFile)) {
            Remove-Item -LiteralPath $temporaryFile -Force -ErrorAction SilentlyContinue
        }
    }
}
function Copy-MissingTree([string]$Source, [string]$Target, [switch]$MapProductDirectories) {
    Assert-NoReparsePoint $Source
    Assert-NoReparsePoint $Target
    if ([IO.File]::Exists($Target)) { throw "A file conflicts with the migration directory: $Target" }
    [void][IO.Directory]::CreateDirectory($Target)
    $entries = Get-ChildItem -LiteralPath $Source -Force
    if ($MapProductDirectories) {
        # Prefer branded configurations when the source itself has both names.
        $entries = $entries | Sort-Object { $_.PSIsContainer -and $legacyDirectoryNames.ContainsKey($_.Name) }
    }
    foreach ($entry in $entries) {
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse point in personal data: $($entry.FullName)" }
        $name = $entry.Name
        if ($MapProductDirectories -and $entry.PSIsContainer -and $legacyDirectoryNames.ContainsKey($name)) {
            $name = $legacyDirectoryNames[$name]
        }
        $destination = Join-Path $Target $name
        if ($entry.PSIsContainer) { Copy-MissingTree $entry.FullName $destination }
        else { Copy-MissingFile $entry.FullName $destination }
    }
}
function Update-LocalProductDirectories([string]$Directory) {
    foreach ($legacyName in $legacyDirectoryNames.Keys) {
        $oldDirectory = Join-Path $Directory $legacyName
        $newDirectory = Join-Path $Directory $legacyDirectoryNames[$legacyName]
        Assert-NoReparsePoint $oldDirectory
        if (-not [IO.Directory]::Exists($oldDirectory)) { continue }
        Assert-NoReparsePoint $newDirectory
        if ([IO.File]::Exists($newDirectory)) { throw "A file conflicts with the migration directory: $newDirectory" }
        if ([IO.Directory]::Exists($newDirectory)) {
            Copy-MissingTree $oldDirectory $newDirectory
        } else {
            Assert-TreeHasNoReparsePoints $oldDirectory
            [IO.Directory]::Move($oldDirectory, $newDirectory)
        }
    }
}
try {
    if (-not [IO.Path]::IsPathRooted($TargetDirectory)) { exit 2 }
    $target = [IO.Path]::GetFullPath($TargetDirectory).TrimEnd('\')
    $source = ''
    if ($SourceDirectory) {
        if (-not [IO.Path]::IsPathRooted($SourceDirectory)) { exit 2 }
        $source = [IO.Path]::GetFullPath($SourceDirectory)
        if ($source.TrimEnd('\') -eq $target) { $source = '' }
        if ($source -and ($target.StartsWith($source.TrimEnd('\')+'\', [StringComparison]::OrdinalIgnoreCase) -or $source.StartsWith($target+'\', [StringComparison]::OrdinalIgnoreCase))) { exit 3 }
        if ($source -and -not (Test-ReadableMigrationSource $source)) { $source = '' }
    }
    Assert-NoReparsePoint $target
    Update-LocalProductDirectories $target
    if ($source) { Copy-MissingTree $source $target -MapProductDirectories }
    exit 0
} catch { Write-Error $_ -ErrorAction Continue; exit 4 }
