# Shared release inventory checks. Dot-source this file; it does not build or install.

function Get-InstallerArtifactPath {
    param([Parameter(Mandatory)][string]$RepositoryRoot, [Parameter(Mandatory)][string]$Path)
    $artifactRoot = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot 'artifacts')).TrimEnd('\', '/')
    $candidatePath = if ([IO.Path]::IsPathRooted($Path)) { $Path } else { Join-Path $RepositoryRoot $Path }
    $fullPath = [IO.Path]::GetFullPath($candidatePath).TrimEnd('\', '/')
    if (-not $fullPath.StartsWith($artifactRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The path must be a child of the repository artifacts directory.'
    }
    $ancestor = $fullPath
    while ($ancestor.Length -ge $artifactRoot.Length) {
        if (Test-Path -LiteralPath $ancestor) {
            $item = Get-Item -LiteralPath $ancestor -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Reparse points are not allowed in installer staging: $ancestor"
            }
        }
        if ($ancestor -eq $artifactRoot) { break }
        $ancestor = Split-Path -Parent $ancestor
    }
    return $fullPath
}

function Get-InstallerRequiredFiles {
    @(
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
        'app/AF Media/LICENSE-Lyricify-Lyrics-Helper.txt', 'app/AF Media/NOTICE-Lyricify-Lyrics-Helper.txt'
    )
}

function Assert-InstallerPayloadRelativePath {
    param([Parameter(Mandatory)][string]$RelativePath)
    $normalized = $RelativePath.Replace('\', '/')
    if (($normalized -ne 'SoundView.exe' -and $normalized -notlike 'app/*') -or
        $normalized -eq 'app/SoundView.exe' -or
        $normalized -match '(^|/)AUTO FOLLOW(?:[./]|$)' -or
        $normalized -match '(^|/)(AudioRoute\.[^/]+|AFMedia[^/]*|MediaBar)(/|$)' -or
        $normalized -in @('app/AF Media/AF Media.exe', 'app/AF Media/AF Media.PermissionHelper.exe', 'app/AF Media/AF Media.TemperatureHelper.exe', 'app/AF Media/PresentMon.exe') -or
        [IO.Path]::IsPathRooted($RelativePath) -or $normalized -match '(^|/)\.\.(/|$)' -or
        $normalized -match '(^|/)(logs?|backups?|profiles|userdata|AUTO-FOLLOW-data|AudioRoute|AFMediaBar|\.git|bin|obj)(/|$)' -or
        $normalized -match '(?i)(\.pdb|\.log(?:\..*)?|\.bak|\.backup|\.zip|\.7z|\.dmp|\.user|\.suo)$' -or
        [IO.Path]::GetFileName($normalized) -match '^(?i)((?:soundview|autofollow)-install\.ini|settings\.json|config\.json|layout\.json|preview-configurations\.json|\.(?:soundview|autofollow)-.*)$') {
        throw "Forbidden payload path: $RelativePath"
    }
}

function Get-InstallerPayloadFiles {
    param([Parameter(Mandatory)][string]$PayloadDirectory)
    $root = $PayloadDirectory.TrimEnd('\', '/')
    foreach ($entry in (Get-ChildItem -LiteralPath $root -Recurse -Force)) {
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Reparse points are not allowed in installer payload: $($entry.FullName)"
        }
        if ($entry.PSIsContainer) { continue }
        $relativePath = $entry.FullName.Substring($root.Length + 1).Replace('\', '/')
        if ($relativePath -in @('.soundview-publish.json', '.soundview-source.patch')) { continue }
        Assert-InstallerPayloadRelativePath -RelativePath $relativePath
        [pscustomobject][ordered]@{
            Path = $relativePath
            Length = $entry.Length
            Sha256 = (Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
}

function Assert-InstallerRuntimeFiles {
    param([Parameter(Mandatory)][string]$PayloadDirectory)
    foreach ($relativePath in (Get-InstallerRequiredFiles)) {
        if (-not (Test-Path -LiteralPath (Join-Path $PayloadDirectory $relativePath) -PathType Leaf)) {
            throw "Required runtime file is missing: $relativePath"
        }
    }
}

function New-ReleasePayloadManifest {
    param([Parameter(Mandatory)][string]$PayloadDirectory, [Parameter(Mandatory)][string]$RepositoryRoot)
    $payloadPath = Get-InstallerArtifactPath -RepositoryRoot $RepositoryRoot -Path $PayloadDirectory
    Assert-InstallerRuntimeFiles -PayloadDirectory $payloadPath
    $files = @(Get-InstallerPayloadFiles -PayloadDirectory $payloadPath | Sort-Object Path)
    $sourceHead = & git -C $RepositoryRoot rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine source HEAD.' }
    $sourceDirty = @(& git -C $RepositoryRoot -c core.quotepath=false status --porcelain=v1 --untracked-files=normal)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine source dirty files.' }
    $sourcePatchPath = Join-Path $payloadPath '.soundview-source.patch'
    & git -C $RepositoryRoot diff --binary --no-ext-diff HEAD --output=$sourcePatchPath
    if ($LASTEXITCODE -ne 0) { throw 'Cannot save the tracked source diff.' }
    $manifest = [pscustomobject][ordered]@{
        SchemaVersion = 1
        Kind = 'SoundViewBuildRelease'
        RepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot).TrimEnd('\', '/')
        CreatedUtc = [DateTime]::UtcNow.ToString('o')
        SourceHead = "$sourceHead".Trim()
        SourceDirty = $sourceDirty
        SourcePatchSha256 = (Get-FileHash -LiteralPath $sourcePatchPath -Algorithm SHA256).Hash.ToLowerInvariant()
        FileCount = $files.Count
        Files = $files
    }
    $json = $manifest | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText((Join-Path $payloadPath '.soundview-publish.json'), $json + "`n", [Text.UTF8Encoding]::new($false))
    return $manifest
}

function Assert-ReleasePayload {
    param([Parameter(Mandatory)][string]$PayloadDirectory, [Parameter(Mandatory)][string]$RepositoryRoot)
    $payloadPath = Get-InstallerArtifactPath -RepositoryRoot $RepositoryRoot -Path $PayloadDirectory
    $manifestPath = Join-Path $payloadPath '.soundview-publish.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'A Build-Release payload manifest is required.' }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.SchemaVersion -ne 1 -or $manifest.Kind -ne 'SoundViewBuildRelease' -or
        $manifest.RepositoryRoot -ne [IO.Path]::GetFullPath($RepositoryRoot).TrimEnd('\', '/')) {
        throw 'Payload provenance does not match this repository and release schema.'
    }
    Assert-InstallerRuntimeFiles -PayloadDirectory $payloadPath
    $actualFiles = @(Get-InstallerPayloadFiles -PayloadDirectory $payloadPath)
    $expectedFiles = @{}
    foreach ($entry in $manifest.Files) {
        Assert-InstallerPayloadRelativePath -RelativePath $entry.Path
        if ($expectedFiles.ContainsKey($entry.Path)) { throw "Duplicate manifest entry: $($entry.Path)" }
        $expectedFiles[$entry.Path] = $entry
    }
    foreach ($entry in $actualFiles) {
        if (-not $expectedFiles.ContainsKey($entry.Path)) { throw "Payload contains an unlisted file: $($entry.Path)" }
        $expected = $expectedFiles[$entry.Path]
        if ($entry.Length -ne $expected.Length -or $entry.Sha256 -ne $expected.Sha256) { throw "Payload hash mismatch: $($entry.Path)" }
    }
    if ($actualFiles.Count -ne $expectedFiles.Count -or $manifest.FileCount -ne $actualFiles.Count) { throw 'Payload manifest contains missing files.' }
    $sourcePatchPath = Join-Path $payloadPath '.soundview-source.patch'
    if (-not (Test-Path -LiteralPath $sourcePatchPath -PathType Leaf) -or
        (Get-FileHash -LiteralPath $sourcePatchPath -Algorithm SHA256).Hash.ToLowerInvariant() -ne $manifest.SourcePatchSha256) {
        throw 'Payload source patch hash mismatch.'
    }
    return $manifest
}
