# Windows PowerShell 5.1 compatible, intentionally ASCII-only. Reads configuration only.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$LegacyRoot)
$ErrorActionPreference = 'Stop'

function Test-ConfigurationJson([string]$Path) {
    if (-not [IO.File]::Exists($Path)) { return $false }
    $text = [IO.File]::ReadAllText($Path, [Text.UTF8Encoding]::new($false, $true)).Trim()
    if ($text.Length -eq 0 -or ($text[0] -ne '{' -and $text[0] -ne '[')) { return $false }
    try { $null = ConvertFrom-Json -InputObject $text -ErrorAction Stop }
    catch { return $false }
    return $true
}

try {
    if (-not [IO.Path]::IsPathRooted($LegacyRoot)) { exit 2 }
    if (Test-ConfigurationJson (Join-Path $LegacyRoot 'AudioRoute/settings.json')) { exit 0 }
    $profiles = Join-Path $LegacyRoot 'AFMediaBar/profiles'
    if ([IO.Directory]::Exists($profiles)) {
        foreach ($configuration in [IO.Directory]::EnumerateFiles($profiles, '*.json')) {
            if (Test-ConfigurationJson $configuration) { exit 0 }
        }
    }
    exit 10
} catch {
    exit 2
}
