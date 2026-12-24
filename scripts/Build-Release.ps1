[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$OutputDirectory,
    [string]$BatteryHubRepository
)

$ErrorActionPreference = "Stop"
$repositoryRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')
. (Join-Path $PSScriptRoot 'Publish-Layout.ps1')
$outputPath = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path $OutputDirectory

# 已有上游仓库可离线复用。没有时只下载 Git 对象，插件脚本始终从固定提交导出源码。
if ([string]::IsNullOrWhiteSpace($BatteryHubRepository)) {
    $BatteryHubRepository = Join-Path (Split-Path -Parent $repositoryRoot) 'BatteryHub'
    if (-not (Test-Path -LiteralPath (Join-Path $BatteryHubRepository '.git'))) {
        $BatteryHubRepository = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path 'artifacts/upstream/BatteryHub'
        if (-not (Test-Path -LiteralPath $BatteryHubRepository)) {
            & git clone --no-checkout --quiet 'https://github.com/ferloom/Wireless-Device-Battery-Monitor.git' $BatteryHubRepository
            if ($LASTEXITCODE) { throw '获取 BatteryHub 源码失败，可通过 -BatteryHubRepository 指定本地 Git 仓库。' }
        }
    }
}
$BatteryHubRepository = (Resolve-Path -LiteralPath $BatteryHubRepository).Path
if ($BatteryHubRepository -eq $outputPath -or $BatteryHubRepository.StartsWith($outputPath + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw '发布目录不能包含 BatteryHub 源码仓库。'
}
if (-not (Test-Path -LiteralPath (Join-Path $BatteryHubRepository '.git')) -and
    -not (Test-Path -LiteralPath (Join-Path $BatteryHubRepository 'HEAD') -PathType Leaf)) {
    throw 'BatteryHubRepository 应指向完整的上游 Git 仓库，不能使用源码 ZIP 的解压目录。'
}

$mediaOutputPath = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path (Join-Path $outputPath "AF Media")
$permissionHelperOutputPath = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path (Join-Path $outputPath ".permission-helper")
$temperatureHelperOutputPath = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path (Join-Path $outputPath ".temperature-helper")
$permissionHostDirectory = Join-Path $mediaOutputPath "Helpers/Permission"
$temperatureHostDirectory = Join-Path $mediaOutputPath "Helpers/Temperature"
$presentMonHostDirectory = Join-Path $mediaOutputPath "Helpers/PresentMon"
$localDotnet = Join-Path $env:LOCALAPPDATA "SoundView/dotnet/dotnet.exe"
$mediaDotnet = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { "dotnet" }
$appDotnet = "dotnet"
$appProjectPath = Join-Path $repositoryRoot "src/SoundView/SoundView.csproj"

$mediaSdkVersion = & $mediaDotnet --version
if ($LASTEXITCODE -ne 0 -or [int]($mediaSdkVersion.Split('.')[0]) -lt 10) {
    throw ".NET 10 SDK is required to build the bundled AF Media."
}
$mediaSdkInstallations = @(& $mediaDotnet --list-sdks)
if ($LASTEXITCODE -ne 0) { throw 'Cannot locate the AF Media SDK HostModel.' }
$mediaSdkLocation = @($mediaSdkInstallations | ForEach-Object {
    if ($_ -match ('^' + [regex]::Escape($mediaSdkVersion.Trim()) + ' \[(.+)\]$')) { $Matches[1] }
})
if ($mediaSdkLocation.Count -ne 1) { throw 'The selected AF Media SDK location is ambiguous or absent.' }
$mediaHostModel = Join-Path (Join-Path $mediaSdkLocation[0] $mediaSdkVersion.Trim()) 'Microsoft.NET.HostModel.dll'
if (-not (Test-Path -LiteralPath $mediaHostModel -PathType Leaf)) { throw 'The selected AF Media SDK HostModel is absent.' }

$appSdkList = & $appDotnet --list-sdks
if ($LASTEXITCODE -ne 0 -or -not ($appSdkList | Select-String -Pattern '^8\.')) {
    throw ".NET 8 SDK is required to build SoundView."
}

if (Test-Path -LiteralPath $outputPath) {
    Remove-Item -LiteralPath $outputPath -Recurse -Force
}

New-Item -ItemType Directory -Path $outputPath -Force | Out-Null

# WinRT registration's incremental inputs omit the redirect property. Remove
# stale generated manifests before requesting the SDK's app-relative DLL paths.
& $appDotnet clean `
    $appProjectPath `
    --configuration Release `
    --runtime win-x64 `
    --property:Platform=x64 `
    --nologo
if ($LASTEXITCODE -ne 0) {
    throw "SoundView clean failed."
}

# Assembly names can change without invalidating NuGet's cached project graph.
# Restore explicitly after clean so published deps never retain the old names.
& $appDotnet restore `
    $appProjectPath `
    --runtime win-x64 `
    --property:Platform=x64 `
    --property:Configuration=Release `
    --property:SelfContained=true `
    --force
if ($LASTEXITCODE -ne 0) {
    throw "SoundView restore failed."
}

# The Windows App SDK owns two additional incremental manifests that clean
# leaves behind. Ask MSBuild for this exact configuration's generated path.
$appBuildPropertyLines = @(& $appDotnet msbuild $appProjectPath `
    -nologo `
    -getProperty:SelfContainedIntermediateOutputPath,ManifestTool `
    -property:Configuration=Release `
    -property:RuntimeIdentifier=win-x64 `
    -property:Platform=x64 `
    -property:SelfContained=true)
if ($LASTEXITCODE -ne 0) {
    throw 'Cannot determine the Windows App SDK generated manifest directory.'
}
$appBuildProperties = ($appBuildPropertyLines -join "`n") | ConvertFrom-Json
if (-not [IO.Path]::IsPathFullyQualified($appBuildProperties.Properties.SelfContainedIntermediateOutputPath) -or
    -not (Test-Path -LiteralPath $appBuildProperties.Properties.ManifestTool -PathType Leaf)) {
    throw 'Cannot determine the Windows App SDK generated manifest directory and manifest tool.'
}
$appIntermediateOutputPath = [IO.Path]::GetFullPath($appBuildProperties.Properties.SelfContainedIntermediateOutputPath)
$appManifestTool = $appBuildProperties.Properties.ManifestTool
$appObjectPrefix = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $appProjectPath) 'obj')) + [IO.Path]::DirectorySeparatorChar
if (-not $appIntermediateOutputPath.StartsWith($appObjectPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Refusing to clear generated manifests outside the main project obj directory.'
}
Reset-WindowsAppSdkGeneratedManifests -IntermediateDirectory $appIntermediateOutputPath
$appRedirectTargets = Join-Path $appIntermediateOutputPath 'SoundView.PublishLayout.targets'
Write-WindowsAppSdkRedirectTargets -TargetPath $appRedirectTargets

& $appDotnet publish `
    $appProjectPath `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --property:Platform=x64 `
    "--property:CustomAfterMicrosoftCommonTargets=$appRedirectTargets" `
    --output $outputPath
if ($LASTEXITCODE -ne 0) {
    throw "SoundView publish failed."
}

$sdkManifestPath = Join-Path $appIntermediateOutputPath 'Manifests/WindowsAppSDK.manifest'
if (-not (Test-Path -LiteralPath $sdkManifestPath -PathType Leaf)) {
    throw 'The published WinUI app has no generated Windows App SDK manifest.'
}
Assert-WindowsAppSdkManifestRedirect -ManifestPath $sdkManifestPath
Assert-WindowsAppSdkManifestRedirect -ManifestPath (Join-Path $appIntermediateOutputPath 'Manifests/app.manifest')
$publishedPeManifest = Join-Path $appIntermediateOutputPath 'Manifests/SoundView.published.manifest'
& $appManifestTool -nologo "-inputresource:$(Join-Path $outputPath 'SoundView.exe');#1" "-out:$publishedPeManifest"
if ($LASTEXITCODE -ne 0) { throw 'Cannot extract the published executable manifest.' }
Assert-WindowsAppSdkManifestRedirect -ManifestPath $publishedPeManifest

Copy-Item `
    -LiteralPath (Join-Path $repositoryRoot "src/SoundView.Platform/ThirdParty/NOTICE-Twinkle-Tray-DDC.txt") `
    -Destination (Join-Path $outputPath "NOTICE-Twinkle-Tray-DDC.txt") `
    -Force

if (Test-Path -LiteralPath $mediaOutputPath) {
    Remove-Item -LiteralPath $mediaOutputPath -Recurse -Force
}

& $mediaDotnet publish `
    (Join-Path $repositoryRoot "AF Media/src/AF Media/AF Media.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $mediaOutputPath
if ($LASTEXITCODE -ne 0) {
    throw "AF Media publish failed."
}
& pwsh -NoProfile -File (Join-Path $repositoryRoot 'AF Media/tests/Test-PublishedDependencies.ps1') `
    -ExecutablePath (Join-Path $mediaOutputPath 'AF Media.exe') `
    -HostModelPath $mediaHostModel
if ($LASTEXITCODE -ne 0) { throw 'AF Media published dependency verification failed.' }

# Keep the AF Media bundle and assembly identity intact; the integrated host
# shares the main executable name so Task Manager can group the child process.
Move-Item -LiteralPath (Join-Path $mediaOutputPath 'AF Media.exe') `
    -Destination (Join-Path $mediaOutputPath 'SoundView.exe')

New-Item -ItemType Directory -Path $permissionHostDirectory, $temperatureHostDirectory, $presentMonHostDirectory -Force | Out-Null
Move-Item -LiteralPath (Join-Path $mediaOutputPath 'PresentMon.exe') `
    -Destination (Join-Path $presentMonHostDirectory 'SoundView.exe')

& $mediaDotnet publish `
    (Join-Path $repositoryRoot "AF Media/src/AF Media.PermissionHelper/AF Media.PermissionHelper.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $permissionHelperOutputPath
if ($LASTEXITCODE -ne 0) {
    throw "AF Media permission helper publish failed."
}

& $mediaDotnet publish `
    (Join-Path $repositoryRoot "AF Media/src/AF Media.TemperatureHelper/AF Media.TemperatureHelper.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $temperatureHelperOutputPath
if ($LASTEXITCODE -ne 0) {
    throw "AF Media temperature helper publish failed."
}

Copy-Item `
    -LiteralPath (Join-Path $permissionHelperOutputPath "AF Media.PermissionHelper.exe") `
    -Destination (Join-Path $permissionHostDirectory "SoundView.exe") `
    -Force
Remove-Item -LiteralPath $permissionHelperOutputPath -Recurse -Force

Copy-Item `
    -LiteralPath (Join-Path $temperatureHelperOutputPath "AF Media.TemperatureHelper.exe") `
    -Destination (Join-Path $temperatureHostDirectory "SoundView.exe") `
    -Force
Remove-Item -LiteralPath $temperatureHelperOutputPath -Recurse -Force

Copy-Item `
    -LiteralPath (Join-Path $repositoryRoot "AF Media/LICENSE") `
    -Destination (Join-Path $mediaOutputPath "LICENSE-AF-Media.txt") `
    -Force

Copy-Item `
    -LiteralPath (Join-Path $repositoryRoot "AF Media/src/AF Media/ThirdParty/NOTICE-LibreHardwareMonitorLib.txt") `
    -Destination (Join-Path $mediaOutputPath "NOTICE-LibreHardwareMonitorLib.txt") `
    -Force

Copy-Item -LiteralPath (Join-Path $repositoryRoot 'third_party/Lyricify.Lyrics.Helper/LICENSE') `
    -Destination (Join-Path $mediaOutputPath 'LICENSE-Lyricify-Lyrics-Helper.txt') -Force
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'AF Media/src/AF Media/ThirdParty/NOTICE-Lyricify-Lyrics-Helper.txt') `
    -Destination (Join-Path $mediaOutputPath 'NOTICE-Lyricify-Lyrics-Helper.txt') -Force

# Symbols stay in development builds; a distributable payload contains no PDBs.
Get-ChildItem -LiteralPath $outputPath -Recurse -File -Filter '*.pdb' |
    Remove-Item -Force
ConvertTo-ConsolidatedPublish -PublishDirectory $outputPath

# 合并主程序目录后再放置插件，避免被一起移入 app/。只复制清单中的运行文件。
$pluginScript = Join-Path $repositoryRoot 'plugins/wireless-device-battery/Build-Plugin.ps1'
$pluginPackage = & $pluginScript -BatteryHubRepository $BatteryHubRepository -PackageOnly
foreach ($relativePath in (Get-BundledPluginFiles)) {
    $target = Join-Path $outputPath $relativePath
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
    Copy-Item -LiteralPath (Join-Path $pluginPackage ([IO.Path]::GetFileName($target))) -Destination $target
}

& $appManifestTool -nologo "-inputresource:$(Join-Path $outputPath 'SoundView.exe');#1" "-out:$publishedPeManifest"
if ($LASTEXITCODE -ne 0) { throw 'Cannot extract the consolidated root executable manifest.' }
Assert-WindowsAppSdkManifestRedirect -ManifestPath $publishedPeManifest
$manifest = New-ReleasePayloadManifest -PayloadDirectory $outputPath -RepositoryRoot $repositoryRoot
Write-Host "Release inventory: $($manifest.FileCount) files; source $($manifest.SourceHead)."
Write-Host "SoundView release created at: $outputPath"
