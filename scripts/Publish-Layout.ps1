# Rebind the SDK native apphost before moving the complete runtime into app/.
# Dot-source this file; it does not publish, install, or start the application.

function Write-WindowsAppSdkRedirectTargets {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$TargetPath)

    # The SDK resets WindowsAppSDKRedirectDlls inside its target, even when it
    # came from the command line. Invoke its own generator after that target,
    # before CoreCompile embeds the merged manifest. No incremental outputs:
    # this must also run when CreateWinRTRegistration itself is up to date.
    $targetText = @'
<Project>
  <Target Name="SoundViewRedirectWindowsAppSdkManifest"
          AfterTargets="CreateWinRTRegistration"
          Condition="'$(MSBuildProjectName)' == 'SoundView' and '$(WindowsAppSDKSelfContained)' == 'true'">
    <PropertyGroup>
      <_SoundViewSdkManifest>$(SelfContainedIntermediateOutputPath)Manifests\WindowsAppSDK.manifest</_SoundViewSdkManifest>
    </PropertyGroup>
    <GenerateAppManifestFromAppxFragments RedirectDlls="true"
        FrameworkDlls="@(MicrosoftWindowsAppSDKDllFiles)"
        AppxFragments="@(MicrosoftWindowsAppSDKAppxFragmentFiles)"
        OutAppManifest="$(_SoundViewSdkManifest)" />
    <ItemGroup>
      <_SoundViewRedirectManifestInput Include="$(_SoundViewSdkManifest)" />
      <_SoundViewRedirectManifestInput Include="$(UserApplicationManifest)" Condition="'$(UserApplicationManifest)' != ''" />
    </ItemGroup>
    <Exec Command="&quot;$(ManifestTool)&quot; -nologo -manifest @(_SoundViewRedirectManifestInput->'&quot;%(Identity)&quot;', ' ') -out:&quot;$(ApplicationManifest)&quot;"
          WorkingDirectory="$(MSBuildProjectDirectory)" />
    <Touch Files="$(ApplicationManifest)" />
  </Target>
</Project>
'@
    [IO.File]::WriteAllText($TargetPath, $targetText, [Text.UTF8Encoding]::new($false))
}

function Reset-WindowsAppSdkGeneratedManifests {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$IntermediateDirectory)

    if (-not [IO.Path]::IsPathFullyQualified($IntermediateDirectory)) {
        throw 'The generated manifest intermediate directory must be an absolute path.'
    }
    # dotnet clean does not include these SDK-generated files in its inventory.
    # Remove only the two known incremental outputs, never the source manifest.
    $manifestDirectory = Join-Path ([IO.Path]::GetFullPath($IntermediateDirectory)) 'Manifests'
    foreach ($name in @('app.manifest', 'WindowsAppSDK.manifest')) {
        $manifestPath = Join-Path $manifestDirectory $name
        if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
            Remove-Item -LiteralPath $manifestPath -Force -ErrorAction Stop
        }
    }
}

function Assert-WindowsAppSdkManifestRedirect {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$ManifestPath)

    # Ordinary .NET console fixtures do not have a Windows App SDK manifest.
    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) { return }
    [xml]$manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8
    $nativeFiles = @($manifest.SelectNodes("//*[local-name()='file']") | Where-Object {
        $_.GetAttribute('name').EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase)
    })
    if ($nativeFiles.Count -eq 0) { throw "Windows App SDK manifest has no native DLL declarations: $ManifestPath" }
    foreach ($file in $nativeFiles) {
        $name = $file.GetAttribute('name')
        if ($file.GetAttribute('loadFrom') -cne ('%MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY%' + $name)) {
            throw "Windows App SDK manifest must load native DLLs from SdkBaseDirectory (%MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY%): $ManifestPath ($name)"
        }
    }
}

function ConvertTo-ConsolidatedPublish {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$PublishDirectory)

    if (-not [IO.Path]::IsPathFullyQualified($PublishDirectory)) {
        throw 'PublishDirectory must be an absolute path.'
    }
    $publishPath = [IO.Path]::GetFullPath($PublishDirectory).TrimEnd('\', '/')
    if (-not (Test-Path -LiteralPath $publishPath -PathType Container)) {
        throw "Publish directory does not exist: $publishPath"
    }
    $applicationPath = Join-Path $publishPath 'app'
    if (Test-Path -LiteralPath $applicationPath) {
        throw 'The publish directory already contains app; convert a fresh flat publish instead.'
    }
    foreach ($entry in @((Get-Item -LiteralPath $publishPath -Force)) + @(Get-ChildItem -LiteralPath $publishPath -Recurse -Force)) {
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Reparse points are not allowed in publish layout conversion: $($entry.FullName)"
        }
    }
    $originalHost = Join-Path $publishPath 'SoundView.exe'
    foreach ($name in @('SoundView.exe', 'SoundView.dll', 'SoundView.runtimeconfig.json', 'hostfxr.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $publishPath $name) -PathType Leaf)) {
            throw "Required flat publish file is missing: $name"
        }
    }

    $runtimeConfig = Get-Content -LiteralPath (Join-Path $publishPath 'SoundView.runtimeconfig.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $coreRuntime = @($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App')
    if ($coreRuntime.Count -ne 1 -or $coreRuntime[0].version -notmatch '^8\.\d+\.\d+$') {
        throw 'A self-contained .NET 8 publish is required for the root apphost.'
    }
    $runtimeVersion = [string]$coreRuntime[0].version

    # Use the source executable's PE subsystem and all original resources,
    # including its WinUI manifest, icon and version metadata.
    $hostBytes = [IO.File]::ReadAllBytes($originalHost)
    if ($hostBytes.Length -lt 64 -or $hostBytes[0] -ne 0x4d -or $hostBytes[1] -ne 0x5a) {
        throw 'SoundView.exe is not a Windows PE apphost.'
    }
    $peOffset = [BitConverter]::ToInt32($hostBytes, 0x3c)
    if ($peOffset -lt 0 -or $peOffset + 94 -gt $hostBytes.Length -or
        [BitConverter]::ToUInt32($hostBytes, $peOffset) -ne 0x4550 -or
        [BitConverter]::ToUInt16($hostBytes, $peOffset + 4) -ne 0x8664 -or
        [BitConverter]::ToUInt16($hostBytes, $peOffset + 24) -ne 0x20b) {
        throw 'SoundView.exe must be a win-x64 PE32+ apphost.'
    }
    $subsystem = [BitConverter]::ToUInt16($hostBytes, $peOffset + 24 + 68)
    if ($subsystem -notin @(2, 3)) { throw 'SoundView.exe must use the Windows GUI or console subsystem.' }

    $sdkList = @(& dotnet --list-sdks)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot discover the .NET 8 SDK for apphost generation.' }
    $sdkCandidates = @(foreach ($sdkLine in $sdkList) {
        if ($sdkLine -match '^(8\.\d+\.\d+)\s+\[(.+)\]$') {
            [pscustomobject]@{ Version = [Version]$Matches[1]; Root = $Matches[2] }
        }
    }) | Sort-Object Version -Descending
    $hostModelPath = $null
    $appHostTemplate = $null
    foreach ($sdk in $sdkCandidates) {
        $modelCandidate = Join-Path (Join-Path $sdk.Root $sdk.Version.ToString()) 'Microsoft.NET.HostModel.dll'
        $dotnetRoot = Split-Path -Parent $sdk.Root
        $templateCandidate = Join-Path $dotnetRoot "packs/Microsoft.NETCore.App.Host.win-x64/$runtimeVersion/runtimes/win-x64/native/apphost.exe"
        if ((Test-Path -LiteralPath $modelCandidate -PathType Leaf) -and
            (Test-Path -LiteralPath $templateCandidate -PathType Leaf)) {
            $hostModelPath = $modelCandidate
            $appHostTemplate = $templateCandidate
            break
        }
    }
    if (-not $hostModelPath) {
        throw "The .NET 8 SDK and win-x64 apphost pack $runtimeVersion are required for layout conversion."
    }
    Add-Type -Path $hostModelPath

    $temporaryHost = Join-Path $publishPath ('.soundview-apphost-' + [Guid]::NewGuid().ToString('N') + '.exe')
    $movedNames = [Collections.Generic.List[string]]::new()
    $rootHostInstalled = $false
    try {
        [Microsoft.NET.HostModel.AppHost.HostWriter]::CreateAppHost(
            $appHostTemplate,
            $temporaryHost,
            'app/SoundView.dll',
            ($subsystem -eq 2),
            $originalHost,
            $false)

        # Build provenance describes the outer product root and is regenerated
        # after conversion. It must never become part of the runtime payload.
        $runtimeEntries = @(Get-ChildItem -LiteralPath $publishPath -Force | Where-Object {
            $_.FullName -ne $temporaryHost -and $_.Name -notin @('.soundview-publish.json', '.soundview-source.patch')
        })
        New-Item -ItemType Directory -Path $applicationPath -ErrorAction Stop | Out-Null
        foreach ($entry in $runtimeEntries) {
            Move-Item -LiteralPath $entry.FullName -Destination (Join-Path $applicationPath $entry.Name) -ErrorAction Stop
            $movedNames.Add($entry.Name)
        }
        Move-Item -LiteralPath $temporaryHost -Destination $originalHost -ErrorAction Stop
        $rootHostInstalled = $true
        Remove-Item -LiteralPath (Join-Path $applicationPath 'SoundView.exe') -Force -ErrorAction Stop
    } catch {
        $conversionError = $_
        if ($rootHostInstalled) { Remove-Item -LiteralPath $originalHost -Force -ErrorAction Stop }
        foreach ($name in $movedNames) {
            Move-Item -LiteralPath (Join-Path $applicationPath $name) -Destination (Join-Path $publishPath $name) -ErrorAction Stop
        }
        if (Test-Path -LiteralPath $applicationPath -PathType Container) {
            [IO.Directory]::Delete($applicationPath)
        }
        throw $conversionError
    } finally {
        if (Test-Path -LiteralPath $temporaryHost -PathType Leaf) {
            Remove-Item -LiteralPath $temporaryHost -Force -ErrorAction Stop
        }
    }
}
