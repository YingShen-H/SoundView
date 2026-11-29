#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$CompilerPath,
    [switch]$AllowCompatibleCompiler,
    [string]$LegacyManifestPath
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')
$fixtureRoot = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path (
    'artifacts/installer-validation/legacy-cleanup-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixtureRoot -Force | Out-Null
$results = [Collections.Generic.List[object]]::new()

function Assert-Condition([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Add-Passed([string]$Name) {
    $results.Add([pscustomobject]@{ Name = $Name; Passed = $true })
    Write-Host "PASS: $Name"
}

try {
    $installerSource = [IO.File]::ReadAllText((Join-Path $repositoryRoot 'installer/SoundView.iss'))
    $deleteSection = [regex]::Match($installerSource, '(?ms)^\[InstallDelete\]\r?\n(?<Entries>.*?)(?=^\[|\z)')
    Assert-Condition $deleteSection.Success 'Legacy flat upgrade cleanup is not implemented.'
    $includePath = Join-Path $repositoryRoot 'installer/LegacyFlatPayload.iss'
    Assert-Condition (Test-Path -LiteralPath $includePath -PathType Leaf) 'Legacy flat upgrade inventory is missing.'
    Assert-Condition ($deleteSection.Groups['Entries'].Value.Trim() -eq ('#include "LegacyFlatPayload.iss"' + "`n" + '#include "LegacyProductPayload.iss"' + "`n" + '#include "LegacyPreSoundViewPayload.iss"') -or
        $deleteSection.Groups['Entries'].Value.Trim() -eq ('#include "LegacyFlatPayload.iss"' + "`r`n" + '#include "LegacyProductPayload.iss"' + "`r`n" + '#include "LegacyPreSoundViewPayload.iss"')) 'Unexpected cleanup outside the restricted historical inventories.'
    $files = [Collections.Generic.List[string]]::new()
    $directories = [Collections.Generic.List[string]]::new()
    foreach ($line in [IO.File]::ReadAllLines($includePath)) {
        if ([string]::IsNullOrWhiteSpace($line) -or $line.TrimStart().StartsWith(';')) { continue }
        $entry = [regex]::Match($line, '^Type: (files|dirifempty); Name: "\{app\}\\([^";]+)"; Check: ShouldCleanLegacyFlatPayload\(''([^'']*)''\)$')
        Assert-Condition $entry.Success "Unrestricted legacy cleanup entry: $line"
        if ($entry.Groups[3].Success) {
            Assert-Condition ($entry.Groups[2].Value -ceq $entry.Groups[3].Value) 'Cleanup safety check does not describe the target file.'
        }
        $relativePath = $entry.Groups[2].Value.Replace('\', '/')
        Assert-Condition ($relativePath -notmatch '(^|/)\.\.(/|$)|[:*?]|^(?i:app)(/|$)|(^|/)(?i:logs?|profiles|userdata|AUTO-FOLLOW-data|AudioRoute|AFMediaBar)(/|$)' -and
            $relativePath -notmatch '(^|/)(?i:settings|config|layout)\.json$|(?i:\.log|\.bak|\.pdb)$' -and
            $relativePath -ne 'AudioRoute.App.exe') "Unsafe legacy cleanup path: $relativePath"
        if ($entry.Groups[1].Value -eq 'files') { $files.Add($relativePath) }
        else { $directories.Add($relativePath) }
    }
    Assert-Condition ($files.Count -eq 808 -and @($files | Sort-Object -Unique).Count -eq 808) 'Historical release must contain exactly 808 distinct obsolete runtime files.'
    foreach ($required in @('AudioRoute.App.dll', 'coreclr.dll', 'zh-CN/Microsoft.ui.xaml.dll.mui', 'MediaBar/AudioRoute.App.exe', 'MediaBar/AFMedia.exe')) {
        Assert-Condition ($required -in $files) "Historical runtime is not covered: $required"
    }
    foreach ($directory in $directories) {
        Assert-Condition (@($files | Where-Object { $_.StartsWith($directory + '/', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0) "Cleanup directory has no historical runtime file: $directory"
    }
    if ($LegacyManifestPath) {
        $oldManifest = Get-Content -LiteralPath $LegacyManifestPath -Raw -Encoding utf8 | ConvertFrom-Json
        Assert-Condition ((Get-FileHash -LiteralPath $LegacyManifestPath -Algorithm SHA256).Hash -eq 'A0AE14A46409BB7DD770CBDAE32DAC6D4B01CA4B3B784F7B1678431F5D355D65') 'Historical manifest identity changed.'
        $historicalFiles = @($oldManifest.Payload.Files.Path | Where-Object { $_ -ne 'AudioRoute.App.exe' })
        Assert-Condition (@(Compare-Object $historicalFiles $files.ToArray()).Count -eq 0) 'Cleanup differs from the historical installation payload.'
    }
    Add-Passed 'Cleanup inventory only contains historical runtime files and empty known directories'

    $compilerPath = if ($CompilerPath) { [IO.Path]::GetFullPath($CompilerPath) } else { Join-Path $repositoryRoot 'artifacts/tools/innosetup-7.1.1-x64/ISCC.exe' }
    Assert-Condition (Test-Path -LiteralPath $compilerPath -PathType Leaf) 'Build the installer once to bootstrap the pinned Inno Setup compiler.'
    $compilerVersion = (& $compilerPath '--version' 2>&1 | Out-String).Trim()
    $isPinnedCompiler = $LASTEXITCODE -eq 0 -and $compilerVersion -eq '7.1.1'
    if (-not $isPinnedCompiler) {
        Assert-Condition $AllowCompatibleCompiler.IsPresent 'These runtime checks require Inno Setup 7.1.1; use -AllowCompatibleCompiler only for explicitly authorized supplementary checks.'
        $compilerBanner = (& $compilerPath '/?' 2>&1 | Out-String)
        Assert-Condition ($compilerBanner -match 'Inno Setup 6 Command-Line Compiler') 'Unsupported supplementary compiler.'
        $compilerVersion = 'Inno Setup 6 (supplementary runtime validation only)'
        Write-Warning $compilerVersion
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $compilerPath
    Assert-Condition ($signature.Status -eq 'Valid') 'Compiler signature is invalid.'
    $compilerMetadata = [ordered]@{
        Version = $compilerVersion
        Sha256 = (Get-FileHash -LiteralPath $compilerPath -Algorithm SHA256).Hash
        Signer = $signature.SignerCertificate.Subject
        PinnedReleaseCompiler = $isPinnedCompiler
    }
    $compilerMetadata | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixtureRoot 'compiler.json') -Encoding utf8

    $helpers = [regex]::Match($installerSource, '(?s)function IsAbsoluteDirectory\(.*?(?=\r?\nfunction ReadInstallationMarker)')
    Assert-Condition ($helpers.Success -and $helpers.Value.Contains('function HasLegacyFlatRuntime')) 'Cannot find production legacy upgrade predicate.'
    $testSource = @'
[Setup]
AppName=SoundView legacy cleanup runtime tests
AppVersion=1
DefaultDirName={tmp}\SoundView-legacy-cleanup-tests
PrivilegesRequired=lowest
Uninstallable=no
CreateAppDir=yes
DisableDirPage=yes
SetupLogging=yes
OutputBaseFilename=legacy-cleanup-tests
Compression=none

[InstallDelete]
#include "__INCLUDE_PATH__"

[Code]
var
  CleanLegacyFlatPayload: Boolean;
  CleanLegacyProductPayload: Boolean;
  CleanLegacyPreSoundViewPayload: Boolean;

__HELPERS__

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CleanLegacyFlatPayload := HasLegacyFlatRuntime(ExpandConstant('{param:REGISTERED|}'), ExpandConstant('{app}'));
  Log('Legacy cleanup fixture registered=' + ExpandConstant('{param:REGISTERED|}') + '; target=' + ExpandConstant('{app}'));
  if CleanLegacyFlatPayload then Log('Legacy cleanup fixture enabled') else Log('Legacy cleanup fixture disabled');
  Result := '';
end;
'@
    $testSource = $testSource.Replace('__INCLUDE_PATH__', $includePath).Replace('__HELPERS__', $helpers.Value)
    $scriptPath = Join-Path $fixtureRoot 'legacy-cleanup-tests.iss'
    [IO.File]::WriteAllText($scriptPath, $testSource, [Text.UTF8Encoding]::new($true))
    $compileLog = Join-Path $fixtureRoot 'compile.log'
    & $compilerPath "/O$fixtureRoot" $scriptPath *> $compileLog
    if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $compileLog -Tail 15 | Write-Host; throw 'Legacy cleanup fixture compilation failed.' }
    $engineVersion = [regex]::Match([IO.File]::ReadAllText($compileLog), 'Compiler engine version: Inno Setup ([\d.]+)')
    if ($engineVersion.Success) { $compilerMetadata['EngineVersion'] = $engineVersion.Groups[1].Value }
    $compilerMetadata | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixtureRoot 'compiler.json') -Encoding utf8

    foreach ($scenario in @('same-installation', 'different-installation', 'unregistered-directory', 'new-layout', 'reparse-directory', 'reparse-parent')) {
        $target = Join-Path $fixtureRoot ($scenario + '/程序 AUTO FOLLOW')
        if ($scenario -eq 'reparse-parent') {
            $externalParent = Join-Path $fixtureRoot 'external-installation-parent'
            New-Item -ItemType Directory -Path $externalParent -Force | Out-Null
            New-Item -ItemType Junction -Path (Split-Path -Parent $target) -Target $externalParent | Out-Null
        }
        if ($scenario -eq 'reparse-directory') {
            $externalDirectory = Join-Path $fixtureRoot 'external-user-files'
            New-Item -ItemType Directory -Path $target, $externalDirectory -Force | Out-Null
            New-Item -ItemType Junction -Path (Join-Path $target 'MediaBar') -Target $externalDirectory | Out-Null
        }
        $sentinels = @('AudioRoute.App.exe', 'app/AudioRoute.App.dll', 'custom-plugin.dll', 'settings.json', 'logs/user.log', 'MediaBar/user-notes.txt', 'zh-CN/custom.dll')
        foreach ($relativePath in @($files.ToArray()) + $sentinels) {
            if ($scenario -eq 'new-layout' -and $relativePath -eq 'AudioRoute.App.dll') { continue }
            $filePath = Join-Path $target $relativePath
            New-Item -ItemType Directory -Path (Split-Path -Parent $filePath) -Force | Out-Null
            [IO.File]::WriteAllText($filePath, "preserve:$relativePath", [Text.UTF8Encoding]::new($false))
        }
        $registered = switch ($scenario) {
            'different-installation' { Join-Path $fixtureRoot 'other-installation' }
            'unregistered-directory' { '' }
            default { $target }
        }
        $setupLog = Join-Path $fixtureRoot ($scenario + '.log')
        $startInfo = [Diagnostics.ProcessStartInfo]::new((Join-Path $fixtureRoot 'legacy-cleanup-tests.exe'))
        $startInfo.UseShellExecute = $false
        $startInfo.CreateNoWindow = $true
        foreach ($argument in @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', ('/DIR=' + $target), ('/REGISTERED=' + $registered), ('/LOG=' + $setupLog))) {
            $startInfo.ArgumentList.Add($argument)
        }
        $process = [Diagnostics.Process]::Start($startInfo)
        try {
            Assert-Condition ($process.WaitForExit(60000)) 'Cleanup runtime fixture timed out.'
            Assert-Condition ($process.ExitCode -eq 0) "Cleanup runtime fixture failed: $scenario; exit $($process.ExitCode)"
        } finally { $process.Dispose() }
        foreach ($relativePath in $files) {
            $shouldExist = ($scenario -notin @('same-installation', 'reparse-directory') -and -not ($scenario -eq 'new-layout' -and $relativePath -eq 'AudioRoute.App.dll')) -or
                ($scenario -eq 'reparse-directory' -and $relativePath -like 'MediaBar/*')
            Assert-Condition ((Test-Path -LiteralPath (Join-Path $target $relativePath) -PathType Leaf) -eq $shouldExist) "Unexpected legacy runtime preservation: $scenario/$relativePath"
        }
        foreach ($relativePath in $sentinels) {
            Assert-Condition ([IO.File]::ReadAllText((Join-Path $target $relativePath)) -eq "preserve:$relativePath") "User or new-layout file changed: $scenario/$relativePath"
        }
        if ($scenario -eq 'same-installation') {
            Assert-Condition (-not (Test-Path -LiteralPath (Join-Path $target 'af-ZA'))) 'Empty historical resource directory was retained.'
        }
        Add-Passed "Restricted cleanup: $scenario"
    }
    Write-Host "Installer legacy cleanup checks passed: $($results.Count)/7. Evidence: $fixtureRoot"
} catch {
    $results.Add([pscustomobject]@{ Name = $_.Exception.Message; Passed = $false })
    throw
} finally {
    $results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $fixtureRoot 'results.json') -Encoding utf8
}
