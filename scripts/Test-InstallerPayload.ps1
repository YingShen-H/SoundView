[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$modulePath = Join-Path $PSScriptRoot 'Installer-Payload.ps1'
if (-not (Test-Path -LiteralPath $modulePath)) {
    throw 'Installer payload validation is not implemented.'
}
. $modulePath

$fixtureRoot = Join-Path $repositoryRoot ('artifacts/installer-validation/' + [Guid]::NewGuid().ToString('N'))
$payloadRoot = Join-Path $fixtureRoot 'payload'
New-Item -ItemType Directory -Path $payloadRoot -Force | Out-Null
$passed = 0

function Assert-Rejected([scriptblock]$Action, [string]$ExpectedMessage) {
    try { & $Action } catch {
        if ($_.Exception.Message -notlike "*$ExpectedMessage*") { throw }
        return
    }
    throw "Expected rejection containing '$ExpectedMessage'."
}

try {
    # Literal fixture layout: do not derive the expected contract from the validator.
    $runtimeFiles = @(
        'SoundView.exe', 'app/SoundView.dll', 'app/SoundView.pri',
        'app/SoundView.deps.json', 'app/SoundView.runtimeconfig.json',
        'app/SoundView.Core.dll', 'app/SoundView.Contracts.dll', 'app/SoundView.Platform.dll',
        'app/coreclr.dll', 'app/hostfxr.dll', 'app/hostpolicy.dll', 'app/Microsoft.ui.xaml.dll',
        'app/Microsoft.WindowsAppRuntime.dll', 'app/Microsoft.WindowsAppRuntime.Bootstrap.dll',
        'app/Microsoft.WindowsAppRuntime.Bootstrap.Net.dll', 'app/Microsoft.Windows.SDK.NET.dll',
        'app/vcruntime140_cor3.dll', 'app/NOTICE-Twinkle-Tray-DDC.txt',
        'app/AF Media/SoundView.exe',
        'app/AF Media/Helpers/Permission/SoundView.exe', 'app/AF Media/Helpers/Temperature/SoundView.exe',
        'app/AF Media/Helpers/PresentMon/SoundView.exe', 'app/AF Media/LICENSE-AF-Media.txt',
        'app/AF Media/LICENSE-PresentMon.txt', 'app/AF Media/NOTICE-LibreHardwareMonitorLib.txt',
        'app/AF Media/LICENSE-Lyricify-Lyrics-Helper.txt', 'app/AF Media/NOTICE-Lyricify-Lyrics-Helper.txt',
        'app/zh-CN/Microsoft.ui.xaml.dll.mui', 'app/Views/MainWindow.xbf'
    )
    foreach ($relativePath in $runtimeFiles) {
        $filePath = Join-Path $payloadRoot $relativePath
        New-Item -ItemType Directory -Path (Split-Path -Parent $filePath) -Force | Out-Null
        [IO.File]::WriteAllText($filePath, 'fixture-content', [Text.UTF8Encoding]::new($false))
    }
    New-ReleasePayloadManifest -PayloadDirectory $payloadRoot -RepositoryRoot $repositoryRoot | Out-Null
    $manifest = Assert-ReleasePayload -PayloadDirectory $payloadRoot -RepositoryRoot $repositoryRoot
    if ($manifest.Files.Count -lt 10) { throw 'Validated payload lost its file inventory.' }
    $passed++

    $privateFile = Join-Path $payloadRoot 'app/AudioRoute/settings.json'
    New-Item -ItemType Directory -Path (Split-Path -Parent $privateFile) -Force | Out-Null
    [IO.File]::WriteAllText($privateFile, '{"personal":"must not ship"}')
    Assert-Rejected { New-ReleasePayloadManifest -PayloadDirectory $payloadRoot -RepositoryRoot $repositoryRoot } 'Forbidden payload'
    Remove-Item -LiteralPath (Split-Path -Parent $privateFile) -Recurse -Force
    $passed++

    $mainExecutable = Join-Path $payloadRoot 'SoundView.exe'
    [IO.File]::AppendAllText($mainExecutable, '-tampered')
    Assert-Rejected { Assert-ReleasePayload -PayloadDirectory $payloadRoot -RepositoryRoot $repositoryRoot } 'hash mismatch'
    [IO.File]::WriteAllText($mainExecutable, 'fixture-content', [Text.UTF8Encoding]::new($false))
    $passed++

    [IO.File]::WriteAllText((Join-Path $payloadRoot 'app/untracked.dll'), 'stale output')
    Assert-Rejected { Assert-ReleasePayload -PayloadDirectory $payloadRoot -RepositoryRoot $repositoryRoot } 'unlisted'
    Remove-Item -LiteralPath (Join-Path $payloadRoot 'app/untracked.dll') -Force
    $passed++

    Assert-Rejected { Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path (Join-Path $repositoryRoot 'AUTO-FOLLOW-test') } 'artifacts'
    Assert-Rejected { Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path (Join-Path $repositoryRoot 'artifacts') } 'artifacts'
    $passed++

    foreach ($relativePath in @('AUTO FOLLOW.exe', 'app/AUTO FOLLOW.dll', 'app/AUTO FOLLOW.Core.dll', 'app/SoundView.exe', 'app/AF Media/AF Media.exe', 'app/AF Media/AF Media.PermissionHelper.exe', 'app/AF Media/AF Media.TemperatureHelper.exe', 'app/AF Media/PresentMon.exe', 'AudioRoute.App.exe', 'AudioRoute.App.dll', 'AUTO FOLLOW.dll', 'coreclr.dll', 'zh-CN/Microsoft.ui.xaml.dll.mui', 'MediaBar/AFMedia.exe', 'app/AUTO FOLLOW.exe', 'app/AudioRoute.App.dll', 'app/MediaBar/AFMedia.exe', 'app/AF Media/AudioRoute.App.exe', 'app/AF Media/AUTO FOLLOW.exe', 'readme.txt')) {
        $staleFile = Join-Path $payloadRoot $relativePath
        New-Item -ItemType Directory -Path (Split-Path -Parent $staleFile) -Force | Out-Null
        [IO.File]::WriteAllText($staleFile, 'old-layout-or-extra-entry')
        Assert-Rejected { New-ReleasePayloadManifest -PayloadDirectory $payloadRoot -RepositoryRoot $repositoryRoot } 'Forbidden payload'
        Remove-Item -LiteralPath $staleFile -Force
    }
    $passed++

    $mediaHost = Join-Path $payloadRoot 'app/AF Media/SoundView.exe'
    [IO.File]::AppendAllText($mediaHost, '-renamed-single-file-host')
    New-ReleasePayloadManifest -PayloadDirectory $payloadRoot -RepositoryRoot $repositoryRoot | Out-Null
    Assert-ReleasePayload -PayloadDirectory $payloadRoot -RepositoryRoot $repositoryRoot | Out-Null
    $passed++

    $missingDependency = Join-Path $payloadRoot 'app/AF Media/Helpers/PresentMon/SoundView.exe'
    Remove-Item -LiteralPath $missingDependency -Force
    Assert-Rejected { New-ReleasePayloadManifest -PayloadDirectory $payloadRoot -RepositoryRoot $repositoryRoot } 'Required runtime file'
    $passed++

    foreach ($relativePath in @('logs/autofollow.log', 'app/AF Media/AF Media.pdb', 'app/AF Media/profiles/layout.json', 'autofollow-install.ini', 'app/SoundView-install.ini', 'app/backup/source.zip')) {
        Assert-Rejected { Assert-InstallerPayloadRelativePath -RelativePath $relativePath } 'Forbidden payload'
    }
    $passed++

    Write-Host "Installer payload checks passed: $passed/9"
} finally {
    $checkedFixtureRoot = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path $fixtureRoot
    if (Test-Path -LiteralPath $checkedFixtureRoot) {
        Remove-Item -LiteralPath $checkedFixtureRoot -Recurse -Force
    }
}
