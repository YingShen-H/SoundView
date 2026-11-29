[CmdletBinding()]
param([switch]$VerifyWindowsAppSdk)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$modulePath = Join-Path $PSScriptRoot 'Publish-Layout.ps1'
if (-not (Test-Path -LiteralPath $modulePath -PathType Leaf)) {
    throw 'Consolidated publish layout is not implemented.'
}
. $modulePath

$fixtureRoot = Join-Path $repositoryRoot ('artifacts/publish-layout-validation/' + [Guid]::NewGuid().ToString('N'))
$projectRoot = Join-Path $fixtureRoot 'probe source'
$payloadRoot = Join-Path $fixtureRoot '中文 发布 目录'
$outsideRoot = Join-Path $fixtureRoot '另一个 工作目录'
New-Item -ItemType Directory -Path $projectRoot, $outsideRoot -Force | Out-Null
$passed = 0

function Assert-Layout([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Assert-LayoutRejected([scriptblock]$Action, [string]$ExpectedMessage) {
    try { & $Action | Out-Null } catch {
        if ($_.Exception.Message -notlike "*$ExpectedMessage*") { throw }
        return
    }
    throw "Expected rejection containing '$ExpectedMessage'."
}

# Compare resource leaves rather than raw .rsrc bytes: resource RVAs may change.
function Get-LayoutPeSnapshot([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3c)
    $optionalOffset = $peOffset + 24
    $sectionCount = [BitConverter]::ToUInt16($bytes, $peOffset + 6)
    $optionalSize = [BitConverter]::ToUInt16($bytes, $peOffset + 20)
    $magic = [BitConverter]::ToUInt16($bytes, $optionalOffset)
    Assert-Layout ($magic -eq 0x20b) 'The fixture must use PE32+.'
    $sections = for ($index = 0; $index -lt $sectionCount; $index++) {
        $offset = $optionalOffset + $optionalSize + 40 * $index
        [pscustomobject]@{
            Rva = [BitConverter]::ToUInt32($bytes, $offset + 12)
            Size = [Math]::Max([BitConverter]::ToUInt32($bytes, $offset + 8), [BitConverter]::ToUInt32($bytes, $offset + 16))
            RawOffset = [BitConverter]::ToUInt32($bytes, $offset + 20)
        }
    }
    $rvaToOffset = {
        param([uint32]$Rva)
        foreach ($section in $sections) {
            if ($Rva -ge $section.Rva -and $Rva -lt ($section.Rva + $section.Size)) {
                return [int]($Rva - $section.Rva + $section.RawOffset)
            }
        }
        throw "Unmapped PE resource RVA: $Rva"
    }
    $resourceRva = [BitConverter]::ToUInt32($bytes, $optionalOffset + 112 + 16)
    $resources = [Collections.Generic.List[string]]::new()
    if ($resourceRva -ne 0) {
        $resourceOffset = & $rvaToOffset $resourceRva
        $readDirectory = {
            param([int]$RelativeOffset, [string]$ResourcePath)
            $directoryOffset = $resourceOffset + $RelativeOffset
            $count = [int][BitConverter]::ToUInt16($bytes, $directoryOffset + 12) + [int][BitConverter]::ToUInt16($bytes, $directoryOffset + 14)
            for ($entryIndex = 0; $entryIndex -lt $count; $entryIndex++) {
                $entryOffset = $directoryOffset + 16 + $entryIndex * 8
                $name = [BitConverter]::ToUInt32($bytes, $entryOffset)
                $target = [BitConverter]::ToUInt32($bytes, $entryOffset + 4)
                $entryName = if (($name -band 0x80000000L) -ne 0) {
                    $nameOffset = $resourceOffset + [int]($name -band 0x7fffffffL)
                    [Text.Encoding]::Unicode.GetString($bytes, $nameOffset + 2, [BitConverter]::ToUInt16($bytes, $nameOffset) * 2)
                } else { "#$name" }
                $entryPath = "$ResourcePath/$entryName"
                if (($target -band 0x80000000L) -ne 0) {
                    & $readDirectory ([int]($target -band 0x7fffffffL)) $entryPath
                } else {
                    $dataEntryOffset = $resourceOffset + [int]$target
                    $dataRva = [BitConverter]::ToUInt32($bytes, $dataEntryOffset)
                    $dataSize = [BitConverter]::ToUInt32($bytes, $dataEntryOffset + 4)
                    $dataOffset = & $rvaToOffset $dataRva
                    $data = [byte[]]::new($dataSize)
                    [Array]::Copy($bytes, $dataOffset, $data, 0, $dataSize)
                    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data))
                    $resources.Add("$entryPath=$hash")
                }
            }
        }
        & $readDirectory 0 ''
    }
    [pscustomobject]@{
        Machine = [BitConverter]::ToUInt16($bytes, $peOffset + 4)
        Subsystem = [BitConverter]::ToUInt16($bytes, $optionalOffset + 68)
        Resources = ($resources | Sort-Object) -join "`n"
    }
}

function Invoke-LayoutProbe([string]$ExecutablePath, [string]$WorkingDirectory, [int]$Run) {
    $probePath = Join-Path $fixtureRoot "probe-$Run.json"
    $gatePath = Join-Path $fixtureRoot "release-$Run.gate"
    $expectedArguments = @('中文参数', 'argument with spaces', '', 'quote"inside', 'trailing slash\')
    $startInfo = [Diagnostics.ProcessStartInfo]::new($ExecutablePath)
    $startInfo.UseShellExecute = $false
    $startInfo.WorkingDirectory = $WorkingDirectory
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.Environment['AF_LAYOUT_PROBE'] = $probePath
    $startInfo.Environment['AF_LAYOUT_GATE'] = $gatePath
    $startInfo.Environment['AF_LAYOUT_EXIT'] = '37'
    foreach ($argument in $expectedArguments) { $startInfo.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($startInfo)
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        while (-not (Test-Path -LiteralPath $probePath -PathType Leaf)) {
            if ($process.HasExited) {
                throw "Probe exited before reporting: $($process.StandardError.ReadToEnd())"
            }
            if ([DateTime]::UtcNow -gt $deadline) { throw 'Probe did not report within 20 seconds.' }
            Start-Sleep -Milliseconds 50
        }
        $probe = Get-Content -LiteralPath $probePath -Raw -Encoding UTF8 | ConvertFrom-Json
        Assert-Layout ($probe.ProcessId -eq $process.Id) 'The root entry delegated to another process.'
        Assert-Layout ($probe.ProcessPath -eq $ExecutablePath) 'Environment.ProcessPath must identify the root executable.'
        Assert-Layout ($probe.BaseDirectory.TrimEnd('\', '/') -eq (Join-Path (Split-Path -Parent $ExecutablePath) 'app')) 'AppContext.BaseDirectory must identify app.'
        Assert-Layout ($probe.WorkingDirectory -eq $WorkingDirectory) 'The root host unexpectedly changed the caller working directory.'
        Assert-Layout ($probe.Arguments.Count -eq $expectedArguments.Count) 'The root host lost arguments.'
        for ($index = 0; $index -lt $expectedArguments.Count; $index++) {
            Assert-Layout ($probe.Arguments[$index] -ceq $expectedArguments[$index]) "Argument $index was changed."
        }
        $publishPrefix = (Split-Path -Parent $ExecutablePath) + [IO.Path]::DirectorySeparatorChar
        $publishProcesses = @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($publishPrefix, [StringComparison]::OrdinalIgnoreCase) })
        Assert-Layout ($publishProcesses.Count -eq 1 -and $publishProcesses[0].ProcessId -eq $process.Id) 'The root entry created an extra publish-directory process.'
        $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($process.Id)")
        Assert-Layout ($children.Count -eq 0) 'The root entry created an extra child process.'
        [IO.File]::WriteAllText($gatePath, 'release')
        Assert-Layout ($process.WaitForExit(10000)) 'The probe did not exit after release.'
        Assert-Layout ($process.ExitCode -eq 37) 'The root entry did not preserve the application exit code.'
        Write-Host "PASS root host run $Run`: PID $($probe.ProcessId), no child process, exit 37, CWD $WorkingDirectory"
    } finally {
        if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }
}

try {
    $generatedIntermediateRoot = Join-Path $projectRoot 'obj/x64/Release/net8.0/win-x64'
    $generatedManifestRoot = Join-Path $generatedIntermediateRoot 'Manifests'
    New-Item -ItemType Directory -Path $generatedManifestRoot -Force | Out-Null
    $sourceManifestPath = Join-Path $projectRoot 'app.manifest'
    [IO.File]::WriteAllText($sourceManifestPath, 'source manifest must remain unchanged')
    foreach ($name in @('app.manifest', 'WindowsAppSDK.manifest', 'other.manifest')) {
        [IO.File]::WriteAllText((Join-Path $generatedManifestRoot $name), 'stale generated manifest')
    }
    Reset-WindowsAppSdkGeneratedManifests -IntermediateDirectory $generatedIntermediateRoot
    Assert-Layout (-not (Test-Path -LiteralPath (Join-Path $generatedManifestRoot 'app.manifest'))) 'The merged WinUI manifest cache was not cleared.'
    Assert-Layout (-not (Test-Path -LiteralPath (Join-Path $generatedManifestRoot 'WindowsAppSDK.manifest'))) 'The SDK WinUI manifest cache was not cleared.'
    Assert-Layout ((Get-Content -LiteralPath $sourceManifestPath -Raw) -ceq 'source manifest must remain unchanged') 'The source application manifest was changed.'
    Assert-Layout (Test-Path -LiteralPath (Join-Path $generatedManifestRoot 'other.manifest')) 'Reset removed an unrelated generated file.'
    $passed++

    $sdkManifestPath = Join-Path $generatedManifestRoot 'WindowsAppSDK.manifest'
    [IO.File]::WriteAllText($sdkManifestPath, '<assembly xmlns="urn:schemas-microsoft-com:asm.v1"><file name="Microsoft.ui.xaml.dll" /></assembly>')
    Assert-LayoutRejected { Assert-WindowsAppSdkManifestRedirect -ManifestPath $sdkManifestPath } 'SdkBaseDirectory'
    [IO.File]::WriteAllText($sdkManifestPath, '<assembly xmlns="urn:schemas-microsoft-com:asm.v1"><file name="Microsoft.ui.xaml.dll" loadFrom="%MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY%Microsoft.ui.xaml.dll" /></assembly>')
    Assert-WindowsAppSdkManifestRedirect -ManifestPath $sdkManifestPath
    [IO.File]::WriteAllText($sdkManifestPath, '<assembly xmlns="urn:schemas-microsoft-com:asm.v1"><file name="Microsoft.ui.xaml.dll" loadFrom="%MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY%Microsoft.ui.xaml.dll" /><file name="Microsoft.Windows.ApplicationModel.Resources.dll" /></assembly>')
    Assert-LayoutRejected { Assert-WindowsAppSdkManifestRedirect -ManifestPath $sdkManifestPath } 'SdkBaseDirectory'
    Assert-WindowsAppSdkManifestRedirect -ManifestPath (Join-Path $outsideRoot 'no-sdk.manifest')
    $passed++

    if ($VerifyWindowsAppSdk) {
        $redirectTargets = Join-Path $fixtureRoot 'WindowsAppSdk.Redirect.targets'
        Write-WindowsAppSdkRedirectTargets -TargetPath $redirectTargets
        $mainProject = Join-Path $repositoryRoot 'src/SoundView/SoundView.csproj'
        $actualIntermediate = & dotnet msbuild $mainProject -nologo -getProperty:SelfContainedIntermediateOutputPath -property:Configuration=Release -property:RuntimeIdentifier=win-x64 -property:Platform=x64 -property:SelfContained=true
        if ($LASTEXITCODE -ne 0) { throw 'Cannot discover the real WinUI intermediate directory.' }
        Reset-WindowsAppSdkGeneratedManifests -IntermediateDirectory $actualIntermediate
        & dotnet msbuild $mainProject -nologo -target:CreateWinRTRegistration -property:Configuration=Release -property:RuntimeIdentifier=win-x64 -property:Platform=x64 -property:SelfContained=true "-property:CustomAfterMicrosoftCommonTargets=$redirectTargets"
        if ($LASTEXITCODE -ne 0) { throw 'The real Windows App SDK registration target failed.' }
        Assert-WindowsAppSdkManifestRedirect -ManifestPath (Join-Path $actualIntermediate 'Manifests/WindowsAppSDK.manifest')
        Assert-WindowsAppSdkManifestRedirect -ManifestPath (Join-Path $actualIntermediate 'Manifests/app.manifest')
        Write-Host 'PASS real Windows App SDK registration: all SDK and merged manifest native DLLs redirect to SdkBaseDirectory.'
        $passed++
    }

    $project = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <AssemblyName>SoundView</AssemblyName>
    <ImplicitUsings>enable</ImplicitUsings>
    <ApplicationIcon>probe.ico</ApplicationIcon>
    <ApplicationManifest>probe.manifest</ApplicationManifest>
    <FileVersion>2.3.4.5</FileVersion>
    <Product>Consolidated publish probe</Product>
  </PropertyGroup>
</Project>
'@
    $source = @'
using System.Diagnostics;
using System.Text.Json;

var probePath = Environment.GetEnvironmentVariable("AF_LAYOUT_PROBE")!;
var gatePath = Environment.GetEnvironmentVariable("AF_LAYOUT_GATE")!;
File.WriteAllText(probePath + ".tmp", JsonSerializer.Serialize(new {
    ProcessId = Environment.ProcessId,
    ProcessPath = Environment.ProcessPath,
    BaseDirectory = AppContext.BaseDirectory,
    WorkingDirectory = Environment.CurrentDirectory,
    Arguments = args
}));
File.Move(probePath + ".tmp", probePath);
var deadline = DateTime.UtcNow.AddSeconds(30);
while (!File.Exists(gatePath) && DateTime.UtcNow < deadline) Thread.Sleep(25);
return int.Parse(Environment.GetEnvironmentVariable("AF_LAYOUT_EXIT")!);
'@
    $manifest = @'
<?xml version="1.0" encoding="utf-8"?>
<assembly manifestVersion="1.0" xmlns="urn:schemas-microsoft-com:asm.v1">
  <assemblyIdentity version="1.0.0.0" name="Consolidated.Publish.Probe" />
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3"><security><requestedPrivileges><requestedExecutionLevel level="asInvoker" uiAccess="false" /></requestedPrivileges></security></trustInfo>
</assembly>
'@
    [IO.File]::WriteAllText((Join-Path $projectRoot 'Probe.csproj'), $project)
    [IO.File]::WriteAllText((Join-Path $projectRoot 'Program.cs'), $source)
    [IO.File]::WriteAllText((Join-Path $projectRoot 'probe.manifest'), $manifest)
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'src/SoundView/icon.ico') -Destination (Join-Path $projectRoot 'probe.ico')
    & dotnet publish (Join-Path $projectRoot 'Probe.csproj') --configuration Release --runtime win-x64 --self-contained true --output $payloadRoot --nologo
    if ($LASTEXITCODE -ne 0) { throw 'The real self-contained layout probe did not publish.' }
    $originalPe = Get-LayoutPeSnapshot (Join-Path $payloadRoot 'SoundView.exe')
    Assert-Layout ($originalPe.Subsystem -eq 3) 'The primary fixture must be a console application.'
    Assert-Layout ($originalPe.Resources -match '/#24/' -and $originalPe.Resources -match '/#14/' -and $originalPe.Resources -match '/#16/') 'The probe must contain manifest, icon and version resources.'

    $mediaRoot = Join-Path $payloadRoot 'AF Media'
    New-Item -ItemType Directory -Path $mediaRoot -Force | Out-Null
    foreach ($name in @('SoundView.exe')) {
        [IO.File]::WriteAllText((Join-Path $mediaRoot $name), 'identical AF Media host bytes')
    }
    foreach ($role in @('Permission', 'Temperature', 'PresentMon')) {
        $helperDirectory = Join-Path $mediaRoot ('Helpers/' + $role)
        New-Item -ItemType Directory -Path $helperDirectory -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $helperDirectory 'SoundView.exe'), ('helper fixture ' + $role))
    }
    [IO.File]::WriteAllText((Join-Path $mediaRoot 'LICENSE-AF-Media.txt'), 'license fixture')
    [IO.File]::WriteAllText((Join-Path $payloadRoot '.soundview-publish.json'), 'metadata fixture')
    [IO.File]::WriteAllText((Join-Path $payloadRoot '.soundview-source.patch'), 'patch fixture')
    $rootOnlyFiles = @('SoundView.exe', '.soundview-publish.json', '.soundview-source.patch') | ForEach-Object { Join-Path $payloadRoot $_ }
    $originalFiles = @(Get-ChildItem -LiteralPath $payloadRoot -File -Recurse -Force | Where-Object { $_.FullName -notin $rootOnlyFiles } | ForEach-Object {
        [pscustomobject]@{ Path = [IO.Path]::GetRelativePath($payloadRoot, $_.FullName); Hash = (Get-FileHash -LiteralPath $_.FullName).Hash }
    })

    Assert-LayoutRejected { ConvertTo-ConsolidatedPublish -PublishDirectory 'relative-output' } 'absolute'
    Assert-LayoutRejected { ConvertTo-ConsolidatedPublish -PublishDirectory $outsideRoot } 'SoundView.exe'
    $passed++

    ConvertTo-ConsolidatedPublish -PublishDirectory $payloadRoot | Out-Null
    $rootItems = @(Get-ChildItem -LiteralPath $payloadRoot -Force | Select-Object -ExpandProperty Name | Sort-Object)
    Assert-Layout (($rootItems -join '|') -ceq '.soundview-publish.json|.soundview-source.patch|app|SoundView.exe') 'The publish root contains stray runtime files or lost metadata.'
    Assert-Layout (@(Get-ChildItem -LiteralPath $payloadRoot -File -Filter '*.dll').Count -eq 0) 'The publish root still contains DLLs.'
    Assert-Layout (-not (Test-Path -LiteralPath (Join-Path $payloadRoot 'app/SoundView.exe'))) 'The consolidated app directory exposes a duplicate main entry.'
    foreach ($entry in $originalFiles) {
        $movedPath = Join-Path $payloadRoot ('app/' + $entry.Path)
        Assert-Layout (Test-Path -LiteralPath $movedPath -PathType Leaf) "Runtime file was lost: $($entry.Path)"
        Assert-Layout ((Get-FileHash -LiteralPath $movedPath).Hash -ceq $entry.Hash) "Runtime file was changed: $($entry.Path)"
    }
    Assert-Layout (Test-Path -LiteralPath (Join-Path $payloadRoot 'app/AF Media/SoundView.exe')) 'The renamed AF Media host is missing.'
    Assert-Layout (-not (Test-Path -LiteralPath (Join-Path $payloadRoot 'app/AF Media/AF Media.exe'))) 'The AF directory contains a duplicate legacy host.'
    foreach ($role in @('Permission', 'Temperature', 'PresentMon')) {
        Assert-Layout (Test-Path -LiteralPath (Join-Path $payloadRoot ('app/AF Media/Helpers/' + $role + '/SoundView.exe'))) ('The helper host is missing: ' + $role)
    }
    Assert-Layout ((Get-Content -LiteralPath (Join-Path $payloadRoot '.soundview-publish.json') -Raw) -ceq 'metadata fixture') 'Publish metadata moved or changed.'
    Assert-Layout ((Get-Content -LiteralPath (Join-Path $payloadRoot '.soundview-source.patch') -Raw) -ceq 'patch fixture') 'Source metadata moved or changed.'
    $passed++

    $rootExecutable = Join-Path $payloadRoot 'SoundView.exe'
    $convertedPe = Get-LayoutPeSnapshot $rootExecutable
    Assert-Layout ($convertedPe.Machine -eq 0x8664 -and $convertedPe.Subsystem -eq 3) 'The root executable did not retain the win-x64 console subsystem.'
    Assert-Layout ($convertedPe.Resources -ceq $originalPe.Resources) 'The root executable lost or changed PE resources.'
    $passed++
    Invoke-LayoutProbe -ExecutablePath $rootExecutable -WorkingDirectory $payloadRoot -Run 1
    Invoke-LayoutProbe -ExecutablePath $rootExecutable -WorkingDirectory $outsideRoot -Run 2
    $passed += 2

    $beforeSecondConversion = (Get-FileHash -LiteralPath $rootExecutable).Hash
    Assert-LayoutRejected { ConvertTo-ConsolidatedPublish -PublishDirectory $payloadRoot } 'app'
    Assert-Layout ((Get-FileHash -LiteralPath $rootExecutable).Hash -ceq $beforeSecondConversion) 'Rejected repeated conversion changed the root host.'
    $passed++

    $guiRoot = Join-Path $fixtureRoot 'GUI 中文 目录'
    # A distinct configuration prevents the SDK's timestamp-based _CreateAppHost
    # target from reusing the console host when only OutputType changes.
    & dotnet publish (Join-Path $projectRoot 'Probe.csproj') --configuration GuiRelease --runtime win-x64 --self-contained true --property:OutputType=WinExe --output $guiRoot --nologo
    if ($LASTEXITCODE -ne 0) { throw 'The GUI subsystem fixture did not publish.' }
    $guiOriginalPe = Get-LayoutPeSnapshot (Join-Path $guiRoot 'SoundView.exe')
    Assert-Layout ($guiOriginalPe.Subsystem -eq 2) 'The secondary fixture must use the Windows GUI subsystem.'
    ConvertTo-ConsolidatedPublish -PublishDirectory $guiRoot | Out-Null
    $guiConvertedPe = Get-LayoutPeSnapshot (Join-Path $guiRoot 'SoundView.exe')
    Assert-Layout ($guiConvertedPe.Subsystem -eq 2 -and $guiConvertedPe.Resources -ceq $guiOriginalPe.Resources) 'The root host did not retain GUI mode and original PE resources.'
    Invoke-LayoutProbe -ExecutablePath (Join-Path $guiRoot 'SoundView.exe') -WorkingDirectory $outsideRoot -Run 3
    $passed++
    Write-Host "Publish layout checks passed: $passed/$(9 + [int]$VerifyWindowsAppSdk.IsPresent)"
} finally {
    $artifactPrefix = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'artifacts/publish-layout-validation')) + [IO.Path]::DirectorySeparatorChar
    $checkedFixtureRoot = [IO.Path]::GetFullPath($fixtureRoot)
    if (-not $checkedFixtureRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Refusing cleanup outside the publish layout artifact directory.' }
    if (Test-Path -LiteralPath $checkedFixtureRoot) { Remove-Item -LiteralPath $checkedFixtureRoot -Recurse -Force }
}
