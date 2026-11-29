[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$probePath = Join-Path $repositoryRoot 'installer/LegacyDataProbe.ps1'
if (-not (Test-Path -LiteralPath $probePath)) { throw 'Read-only legacy configuration probe is not implemented.' }
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')
$fixtureRoot = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path ('artifacts/installer-probe-validation/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $fixtureRoot 'AFMediaBar/profiles') -Force | Out-Null
$windowsPowerShell = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
$passed = 0
try {
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $probePath -LegacyRoot $fixtureRoot
    if ($LASTEXITCODE -ne 10) { throw 'An empty directory must use the distinct no-configuration code 10.' }
    $passed++
    $configuration = Join-Path $fixtureRoot 'AFMediaBar/profiles/custom-preview.json'
    [IO.File]::WriteAllText($configuration, '[]', [Text.UTF8Encoding]::new($false))
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $probePath -LegacyRoot $fixtureRoot
    if ($LASTEXITCODE -ne 0) { throw 'A valid custom profile JSON array must preserve the existing data directory.' }
    $passed++
    [IO.File]::WriteAllText($configuration, 'invalid JSON')
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $probePath -LegacyRoot $fixtureRoot
    if ($LASTEXITCODE -ne 10) { throw 'Malformed JSON must not count as valid configuration.' }
    $passed++
    [IO.File]::WriteAllText($configuration, 'true')
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $probePath -LegacyRoot $fixtureRoot
    if ($LASTEXITCODE -ne 10) { throw 'Scalar JSON must not count as existing configuration.' }
    $passed++
    [IO.File]::WriteAllText($configuration, '{"中文":"原配置"}', [Text.UTF8Encoding]::new($false))
    $hashBefore = (Get-FileHash -LiteralPath $configuration).Hash
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $probePath -LegacyRoot $fixtureRoot
    if ($LASTEXITCODE -ne 0) { throw 'A valid UTF-8 object must preserve the existing data directory.' }
    if ((Get-FileHash -LiteralPath $configuration).Hash -ne $hashBefore -or @(Get-ChildItem -LiteralPath $fixtureRoot -Recurse -File).Count -ne 1) { throw 'The probe must leave configuration content and file inventory unchanged.' }
    $passed++
    Write-Host "Legacy data probe checks passed: $passed/5"
} finally {
    $checkedFixture = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path $fixtureRoot
    Remove-Item -LiteralPath $checkedFixture -Recurse -Force
}
