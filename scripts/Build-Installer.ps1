#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = '1.0.2',
    [Alias('InstallerAppId')]
    [string]$AppId = '61EB686D-EA2B-49A6-984A-56C915B0F282',
    [string]$OutputBaseName,
    [string]$PublishDirectory,
    [string]$CompilerPath,
    [string]$BatteryHubRepository,
    [switch]$SkipPublish,
    [switch]$ValidateOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repositoryRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')
$productionAppId = '61EB686D-EA2B-49A6-984A-56C915B0F282'
$parsedAppId = [Guid]::Empty
if (-not [Guid]::TryParse($AppId, [ref]$parsedAppId)) { throw 'AppId must be a GUID so test uninstall records remain unambiguous.' }
$AppId = $parsedAppId.ToString('D').ToUpperInvariant()
$validationBuild = $AppId -ne $productionAppId
if (-not $OutputBaseName) {
    $OutputBaseName = if ($validationBuild) { "SoundView-$Version-validation-$($AppId.Substring(0, 8))" } else { "SoundView-$Version-win-x64-setup" }
}
if ($OutputBaseName -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') { throw 'OutputBaseName may contain only letters, digits, dots, underscores, and hyphens.' }
if ($validationBuild -and $OutputBaseName -eq "SoundView-$Version-win-x64-setup") { throw 'A validation build cannot overwrite the production installer name.' }
if (-not $PublishDirectory) { $PublishDirectory = "artifacts/installer-staging/$Version/publish" }
$publishPath = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path $PublishDirectory
$workPath = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path "artifacts/installer-staging/$Version/$OutputBaseName"
$stagePath = Join-Path $workPath 'app'
$outputPath = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path 'artifacts/installer'
if ($publishPath -eq $workPath -or $publishPath.StartsWith($workPath + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'PublishDirectory must be outside the installer staging destination.'
}
if ($workPath.StartsWith($publishPath + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'PublishDirectory cannot contain the installer staging destination.'
}
if (-not $SkipPublish) {
    & (Join-Path $PSScriptRoot 'Build-Release.ps1') -OutputDirectory $publishPath -BatteryHubRepository $BatteryHubRepository
}
$payloadManifest = Assert-ReleasePayload -PayloadDirectory $publishPath -RepositoryRoot $repositoryRoot
if ($ValidateOnly) {
    Write-Host "Verified installer payload: $($payloadManifest.FileCount) files from $($payloadManifest.SourceHead)."
    return
}

function Get-InnoCompiler {
    if ($CompilerPath) {
        $candidate = [IO.Path]::GetFullPath($CompilerPath)
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { throw "CompilerPath does not exist: $candidate" }
        $signature = Get-AuthenticodeSignature -LiteralPath $candidate
        $signerName = if ($signature.SignerCertificate) {
            $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
        } else { '' }
        # Explicit offline compilers may use Inno's former official maintainer certificate.
        # Automatic acquisition below remains pinned to the current release/publisher.
        if ($signature.Status -ne 'Valid' -or $signerName -notin @('Pyrsys B.V.', 'Open Source Developer, Martijn Laan')) {
            throw 'The supplied Inno Setup compiler does not have a valid official Authenticode signature.'
        }
        return $candidate
    }
    $innoVersion = '7.1.1'
    $toolsPath = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path 'artifacts/tools'
    $toolPath = Join-Path $toolsPath "innosetup-$innoVersion-x64"
    $iscc = Join-Path $toolPath 'ISCC.exe'
    if (-not (Test-Path -LiteralPath $iscc -PathType Leaf)) {
        New-Item -ItemType Directory -Path $toolsPath -Force | Out-Null
        $download = Join-Path $toolsPath "innosetup-$innoVersion-x64.exe"
        $downloadUrl = "https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-$innoVersion-x64.exe"
        if (-not (Test-Path -LiteralPath $download -PathType Leaf)) {
            Write-Host "Downloading the pinned official Inno Setup compiler: $downloadUrl"
            Invoke-WebRequest -Uri $downloadUrl -OutFile $download -MaximumRetryCount 3 -RetryIntervalSec 2
        }
        $downloadSignature = Get-AuthenticodeSignature -LiteralPath $download
        if ($downloadSignature.Status -ne 'Valid' -or $downloadSignature.SignerCertificate.Subject -notmatch '(^|, )CN=Pyrsys B\.V\.(,|$)') {
            throw 'The downloaded Inno Setup installer does not have a valid official Authenticode signature. Remove it and retry.'
        }
        $toolLog = Join-Path $toolsPath 'innosetup-portable-setup.log'
        $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', '/PORTABLE=1', '/NOICONS', "/DIR=`"$toolPath`"", "/LOG=`"$toolLog`"")
        $bootstrap = Start-Process -FilePath $download -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
        if ($bootstrap.ExitCode -ne 0) { throw "Portable Inno Setup extraction failed: $($bootstrap.ExitCode). See $toolLog" }
        if (-not (Test-Path -LiteralPath $iscc -PathType Leaf)) { throw 'Portable Inno Setup did not create ISCC.exe.' }
        [ordered]@{
            Version = $innoVersion
            Source = $downloadUrl
            DownloadSha256 = (Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash.ToLowerInvariant()
            Signer = $downloadSignature.SignerCertificate.Subject
            SignerThumbprint = $downloadSignature.SignerCertificate.Thumbprint
            Portable = $true
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $toolsPath 'innosetup-provenance.json') -Encoding utf8
    }
    $compilerSignature = Get-AuthenticodeSignature -LiteralPath $iscc
    if ($compilerSignature.Status -ne 'Valid' -or $compilerSignature.SignerCertificate.Subject -notmatch '(^|, )CN=Pyrsys B\.V\.(,|$)') {
        throw 'The cached Inno Setup compiler does not have a valid official Authenticode signature.'
    }
    $cachedDownload = Join-Path $toolsPath "innosetup-$innoVersion-x64.exe"
    [ordered]@{
        Version = $innoVersion
        Source = "https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-$innoVersion-x64.exe"
        DownloadSha256 = if (Test-Path -LiteralPath $cachedDownload) { (Get-FileHash -LiteralPath $cachedDownload -Algorithm SHA256).Hash.ToLowerInvariant() } else { $null }
        CompilerSha256 = (Get-FileHash -LiteralPath $iscc -Algorithm SHA256).Hash.ToLowerInvariant()
        Signer = $compilerSignature.SignerCertificate.Subject
        SignerThumbprint = $compilerSignature.SignerCertificate.Thumbprint
        Portable = $true
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $toolsPath 'innosetup-provenance.json') -Encoding utf8
    return $iscc
}

$iscc = Get-InnoCompiler
$compilerHelp = (& $iscc '/?' 2>&1 | Out-String)
# ISCC 6 returns 1 for help even though the official usage output is valid.
if ($LASTEXITCODE -notin @(0, 1) -or $compilerHelp -notmatch 'Inno Setup [67] Command-Line Compiler') {
    throw 'Cannot identify a supported official Inno Setup compiler.'
}
$chineseMessagesPath = Join-Path (Split-Path -Parent $iscc) 'Languages/ChineseSimplified.isl'
if (-not (Test-Path -LiteralPath $chineseMessagesPath -PathType Leaf)) {
    if ($compilerHelp -notmatch 'Inno Setup 6 Command-Line Compiler') {
        throw 'The selected compiler is missing its matching Simplified Chinese translation.'
    }
    $chineseMessagesPath = Join-Path $repositoryRoot 'installer/Languages/ChineseSimplified.isl'
}
if (-not (Test-Path -LiteralPath $chineseMessagesPath -PathType Leaf)) { throw 'Simplified Chinese installer messages are missing.' }
if (Test-Path -LiteralPath $workPath) { Remove-Item -LiteralPath $workPath -Recurse -Force }
New-Item -ItemType Directory -Path $stagePath -Force | Out-Null
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
$includeLines = [Collections.Generic.List[string]]::new()
foreach ($entry in $payloadManifest.Files) {
    $sourceFile = Join-Path $publishPath $entry.Path
    $stageFile = Join-Path $stagePath $entry.Path
    New-Item -ItemType Directory -Path (Split-Path -Parent $stageFile) -Force | Out-Null
    Copy-Item -LiteralPath $sourceFile -Destination $stageFile -Force
    if ((Get-FileHash -LiteralPath $stageFile -Algorithm SHA256).Hash.ToLowerInvariant() -ne $entry.Sha256) { throw "Staged file hash mismatch: $($entry.Path)" }
    $relativeParent = [IO.Path]::GetDirectoryName($entry.Path.Replace('/', '\'))
    $destination = if ($relativeParent) { '{app}\' + $relativeParent } else { '{app}' }
    $escapedStageFile = $stageFile.Replace('"', '""')
    $includeLines.Add("Source: `"$escapedStageFile`"; DestDir: `"$destination`"; Flags: ignoreversion")
}
$includePath = Join-Path $workPath 'payload-files.iss'
[IO.File]::WriteAllLines($includePath, $includeLines, [Text.UTF8Encoding]::new($true))
$displayName = if ($validationBuild) { "SoundView (安装验证 $($AppId.Substring(0, 8)))" } else { 'SoundView' }
$directoryName = if ($validationBuild) { "SoundView-Validation-$($AppId.Substring(0, 8))" } else { 'SoundView' }
$compilerArguments = @(
    "/DProductAppId=$AppId", "/DProductVersion=$Version", "/DProductDisplayName=$displayName", "/DProductDirectoryName=$directoryName",
    "/DPayloadInclude=$includePath", "/DInstallerOutputDir=$outputPath", "/DInstallerOutputName=$OutputBaseName",
    "/DChineseMessagesFile=$chineseMessagesPath",
    (Join-Path $repositoryRoot 'installer/SoundView.iss')
)
$buildLog = Join-Path $outputPath "$OutputBaseName-build.log"
& $iscc @compilerArguments *> $buildLog
if ($LASTEXITCODE -ne 0) {
    Get-Content -LiteralPath $buildLog -Tail 15 | Write-Host
    throw "Inno Setup compilation failed. See $buildLog"
}
$engineMatch = [regex]::Match([IO.File]::ReadAllText($buildLog), 'Compiler engine version: Inno Setup ([0-9]+\.[0-9]+\.[0-9]+)')
if (-not $engineMatch.Success) { throw 'The build log did not identify the compiler engine version.' }
$compilerVersion = $engineMatch.Groups[1].Value
if ([version]$compilerVersion -lt [version]'6.4.1') { throw 'Inno Setup 6.4.1 or newer is required.' }
$installerPath = Join-Path $outputPath "$OutputBaseName.exe"
if (-not (Test-Path -LiteralPath $installerPath -PathType Leaf)) { throw 'The compiler succeeded without producing the expected installer.' }
$installerSha256 = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $outputPath "$OutputBaseName.sha256"), "$installerSha256  $OutputBaseName.exe`n", [Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath (Join-Path $publishPath '.soundview-source.patch') -Destination (Join-Path $outputPath "$OutputBaseName-source-changes.patch") -Force
$outputManifest = [ordered]@{
    SchemaVersion = 2
    Product = 'SoundView'
    Version = $Version
    AppId = '{' + $AppId + '}'
    AppIdMode = 'DirectoryScoped; AppId is the namespace, not the installed instance ID'
    InstallationMarkerSchema = 2
    DataDirectory = '<installation>/data'
    ValidationBuild = $validationBuild
    DisplayName = $displayName
    Installer = "$OutputBaseName.exe"
    InstallerSha256 = $installerSha256
    SigningStatus = 'Unsigned; no product signing certificate was supplied'
    Platform = 'Windows 11 build 22000+, x64, current user'
    CompilerVersion = $compilerVersion
    CompilerFileVersion = (Get-Item -LiteralPath $iscc).VersionInfo.FileVersion
    CompilerSha256 = (Get-FileHash -LiteralPath $iscc -Algorithm SHA256).Hash.ToLowerInvariant()
    CompilerSigner = (Get-AuthenticodeSignature -LiteralPath $iscc).SignerCertificate.Subject
    InstallerScriptSha256 = (Get-FileHash -LiteralPath (Join-Path $repositoryRoot 'installer/SoundView.iss') -Algorithm SHA256).Hash.ToLowerInvariant()
    ChineseMessagesSha256 = (Get-FileHash -LiteralPath $chineseMessagesPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Payload = $payloadManifest
}
$manifestPath = Join-Path $outputPath "$OutputBaseName.manifest.json"
[IO.File]::WriteAllText($manifestPath, ($outputManifest | ConvertTo-Json -Depth 12) + "`n", [Text.UTF8Encoding]::new($false))
Write-Host "Installer created: $installerPath"
Write-Host "SHA256: $installerSha256"
Write-Host "Manifest: $manifestPath"
Write-Host 'Uninstall key: HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\{instance-guid}_is1 (directory-specific)'
