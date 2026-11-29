#requires -Version 7.0
[CmdletBinding(DefaultParameterSetName = 'Lifecycle')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Lifecycle')] [string]$InstallerPath,
    [Parameter(Mandatory, ParameterSetName = 'Lifecycle')] [string]$AppId,
    [Parameter(ParameterSetName = 'Lifecycle')] [string]$ValidationDirectory,
    [Parameter(ParameterSetName = 'Lifecycle')] [string]$LegacyInstallerPath,
    [Parameter(ParameterSetName = 'Lifecycle')] [string]$ProductDisplayName,
    [Parameter(Mandatory, ParameterSetName = 'ShortcutDefinition')] [switch]$ShortcutDefinitionOnly,
    [Parameter(ParameterSetName = 'ShortcutDefinition')] [string]$InstallerScriptPath
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
if ($ShortcutDefinitionOnly) {
    if (-not $InstallerScriptPath) { $InstallerScriptPath = Join-Path $repositoryRoot 'installer/SoundView.iss' }
    $source = Get-Content -LiteralPath $InstallerScriptPath -Raw -Encoding utf8
    $tasks = [regex]::Match($source, '(?ims)^\[Tasks\]\s*\r?\n(?<body>.*?)(?=^\[|\z)').Groups['body'].Value
    $desktopTask = [regex]::Match($tasks, '(?im)^\s*Name:\s*"desktopicon"\s*;[^\r\n]*\r?$').Value
    if (-not $desktopTask) { throw 'Desktop shortcut task "desktopicon" is missing.' }
    if ($desktopTask -match '(?i)\bFlags:\s*[^;\r\n]*\bunchecked\b') {
        throw 'Desktop shortcut task must be selected by default.'
    }
    if ($source -notmatch '(?im)^\s*UsePreviousTasks\s*=\s*yes\s*$') {
        throw 'UsePreviousTasks=yes must preserve the shortcut choice on upgrade.'
    }
    $icons = [regex]::Match($source, '(?ims)^\[Icons\]\s*\r?\n(?<body>.*?)(?=^\[|\z)').Groups['body'].Value
    $desktopIcon = [regex]::Match($icons, '(?im)^\s*Name:\s*"\{(?:auto|user)desktop\}\\\{(?:#ProductDisplayName|code:GetShortcutName)\}";[^\r\n]*\r?$').Value
    if (-not $desktopIcon -or $desktopIcon -notmatch '(?i)\bTasks:\s*desktopicon\s*(?:;|$)') {
        throw 'Desktop shortcut must use the isolated ProductDisplayName and desktopicon task.'
    }
    $startMenuIcon = [regex]::Match($icons, '(?im)^\s*Name:\s*"\{autoprograms\}\\\{(?:#ProductDisplayName|code:GetShortcutName)\}";[^\r\n]*\r?$').Value
    if (-not $startMenuIcon -or $startMenuIcon -match '(?i)\bTasks:') {
        throw 'The isolated Start menu shortcut must remain unconditional.'
    }
    Write-Host 'Shortcut definition checks passed: default selection, previous choice, isolated desktop and Start menu names.'
    return
}
$productionAppId = [Guid]'61EB686D-EA2B-49A6-984A-56C915B0F282'
$testAppId = [Guid]$AppId.Trim('{}')
if ($testAppId -eq $productionAppId) {
    throw 'Lifecycle validation requires an isolated AppId, never the production AppId.'
}
$testAppIdPrefix = $testAppId.ToString('D').Substring(0, 8).ToUpperInvariant()
if (-not $ProductDisplayName) { $ProductDisplayName = "AUTO FOLLOW (安装验证 $testAppIdPrefix)" }
if (-not $ProductDisplayName.Contains($testAppIdPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    $ProductDisplayName.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) {
    throw 'ProductDisplayName must be an isolated shortcut filename containing the validation AppId prefix.'
}
$installer = (Resolve-Path -LiteralPath $InstallerPath).Path
$packageManifestPath = [IO.Path]::ChangeExtension($installer, '.manifest.json')
if (-not (Test-Path -LiteralPath $packageManifestPath -PathType Leaf)) {
    throw 'Lifecycle validation requires the matching installer manifest.'
}
$packageManifest = Get-Content -LiteralPath $packageManifestPath -Raw -Encoding utf8 | ConvertFrom-Json
if ($packageManifest.PSObject.Properties.Name -contains 'InstallationMarkerSchema' -and $packageManifest.InstallationMarkerSchema -eq 2) {
    $parameters = @{ InstallerPath=$installer }
    if ($LegacyInstallerPath) { $parameters.LegacyInstallerPath=$LegacyInstallerPath }
    if ($ValidationDirectory) { $parameters.ValidationDirectory=$ValidationDirectory }
    & (Join-Path $PSScriptRoot 'Test-IndependentInstallLifecycle.ps1') @parameters
    return
}
if ($packageManifest.ValidationBuild -ne $true -or
    [Guid]$packageManifest.AppId.Trim('{}') -ne $testAppId -or
    $packageManifest.InstallerSha256 -ne (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash) {
    throw 'Refusing to run: this package is not a verified isolated validation installer with the requested AppId.'
}
if ('app/AudioRoute.App.dll' -notin $packageManifest.Payload.Files.Path -or
    'app/MediaBar/AudioRoute.App.exe' -notin $packageManifest.Payload.Files.Path) {
    throw 'Lifecycle validation requires a consolidated app/ payload.'
}
$legacyInstaller = $null
$legacyManifest = $null
if ($LegacyInstallerPath) {
    $legacyInstaller = (Resolve-Path -LiteralPath $LegacyInstallerPath).Path
    $legacyManifestPath = [IO.Path]::ChangeExtension($legacyInstaller, '.manifest.json')
    if (-not (Test-Path -LiteralPath $legacyManifestPath -PathType Leaf)) {
        throw 'Legacy upgrade validation requires the matching legacy installer manifest.'
    }
    $legacyManifest = Get-Content -LiteralPath $legacyManifestPath -Raw -Encoding utf8 | ConvertFrom-Json
    if ($legacyManifest.ValidationBuild -ne $true -or
        [Guid]$legacyManifest.AppId.Trim('{}') -ne $testAppId -or
        $legacyManifest.InstallerSha256 -ne (Get-FileHash -LiteralPath $legacyInstaller -Algorithm SHA256).Hash -or
        'AudioRoute.App.dll' -notin $legacyManifest.Payload.Files.Path -or
        @($legacyManifest.Payload.Files.Path | Where-Object { $_ -like 'app/*' }).Count -gt 0) {
        throw 'Legacy installer must be a verified flat-layout validation package with the same isolated AppId.'
    }
}
if (-not $ValidationDirectory) {
    $ValidationDirectory = Join-Path $repositoryRoot ('artifacts/installer-validation/lifecycle-' + [Guid]::NewGuid().ToString('N'))
}
$validationRoot = [IO.Path]::GetFullPath($ValidationDirectory)
$allowedRoot = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'artifacts/installer-validation'))
if (-not $validationRoot.StartsWith($allowedRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'ValidationDirectory must be a child of artifacts/installer-validation.'
}
if (Test-Path -LiteralPath $validationRoot) {
    throw 'Use a fresh lifecycle fixture directory. Existing validation files are preserved.'
}

$installDirectory = Join-Path $validationRoot '程序 AUTO FOLLOW'
$dataDirectory = Join-Path $validationRoot '个人数据 AUTO FOLLOW'
$ignoredDataDirectory = Join-Path $validationRoot '升级不应改用此目录'
$executable = Join-Path $installDirectory 'AudioRoute.App.exe'
$mediaExecutable = Join-Path $installDirectory 'app/MediaBar/AudioRoute.App.exe'
$markerPath = Join-Path $installDirectory 'autofollow-install.ini'
$desktopShortcut = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)) ($ProductDisplayName + '.lnk')
$startMenuShortcut = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)) ($ProductDisplayName + '.lnk')
foreach ($shortcutPath in @($desktopShortcut, $startMenuShortcut)) {
    if (Test-Path -LiteralPath $shortcutPath) {
        throw "An isolated shortcut already exists; use a fresh AppId or inspect it before testing: $shortcutPath"
    }
}
$uninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{' + $testAppId.ToString().ToUpperInvariant() + '}_is1'
$runKeyPath = 'Software\Microsoft\Windows\CurrentVersion\Run'
$runValueName = 'AUTO FOLLOW'
$results = [Collections.Generic.List[object]]::new()
$shortcutEvidence = [Collections.Generic.List[object]]::new()
$registry = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::CurrentUser, [Microsoft.Win32.RegistryView]::Registry64)
$runKey = $registry.CreateSubKey($runKeyPath)
$originalRunValue = $runKey.GetValue($runValueName, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
$originalRunKind = if ($null -ne $originalRunValue) { $runKey.GetValueKind($runValueName) } else { $null }
$oldInstallation = $registry.OpenSubKey($uninstallKey)
if ($null -ne $oldInstallation) {
    $oldInstallation.Dispose()
    $runKey.Dispose()
    $registry.Dispose()
    throw 'This isolated AppId already has an installation. Use a fresh AppId.'
}

function Assert-Condition([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Invoke-CheckedProcess([string]$FilePath, [string[]]$Arguments, [int]$TimeoutSeconds = 180, [switch]$ExpectFailure) {
    $startInfo = [Diagnostics.ProcessStartInfo]::new($FilePath)
    $startInfo.UseShellExecute = $false
    $startInfo.WorkingDirectory = Split-Path -Parent $FilePath
    foreach ($argument in $Arguments) { $startInfo.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($startInfo)
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        while (-not $process.WaitForExit(500)) {
            if ([DateTime]::UtcNow -gt $deadline) {
                throw "Process timed out without forced termination: $FilePath (PID $($process.Id))"
            }
        }
        if ($ExpectFailure) {
            Assert-Condition ($process.ExitCode -ne 0) "$FilePath unexpectedly accepted an invalid upgrade."
        } else {
            Assert-Condition ($process.ExitCode -eq 0) "$FilePath exited with $($process.ExitCode)."
        }
    } finally { $process.Dispose() }
}

function Get-ProductProcesses {
    @(Get-CimInstance Win32_Process | Where-Object {
        $_.ExecutablePath -and (
            ($_.Name -in @('AudioRoute.App.exe', 'AFMedia.exe', 'AFMediaTemperatureHelper.exe', 'AFMediaPermissionHelper.exe')) -or
            ($_.Name -eq 'PresentMon.exe' -and $_.ExecutablePath -in @(
                (Join-Path $installDirectory 'app/MediaBar/PresentMon.exe'),
                (Join-Path $installDirectory 'MediaBar/PresentMon.exe'))))
    })
}

function Wait-ForCondition([scriptblock]$Condition, [string]$Failure, [int]$TimeoutSeconds = 35) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw $Failure
}

function Add-Passed([string]$Name) {
    $results.Add([pscustomobject]@{ Name = $Name; Passed = $true; Time = [DateTimeOffset]::Now.ToString('O') })
    Write-Host "PASS: $Name"
}

function Invoke-Install(
    [string]$LogName,
    [string]$SelectedDataDirectory,
    [string]$InstallerFile = $installer,
    [ValidateSet('Remember', 'None', 'Desktop')] [string]$TaskSelection = 'Remember'
) {
    $arguments = @(
        '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NORUN',
        ('/DIR=' + $installDirectory), ('/DATADIR=' + $SelectedDataDirectory),
        ('/LOG=' + (Join-Path $validationRoot $LogName)),
        ('/SAVEINF=' + (Join-Path $validationRoot ([IO.Path]::ChangeExtension($LogName, '.inf')))))
    if ($TaskSelection -eq 'None') { $arguments += '/TASKS=' }
    elseif ($TaskSelection -eq 'Desktop') { $arguments += '/TASKS=desktopicon' }
    Invoke-CheckedProcess $InstallerFile $arguments
}

function Get-SavedTaskNames([string]$LogName) {
    $infPath = Join-Path $validationRoot ([IO.Path]::ChangeExtension($LogName, '.inf'))
    Assert-Condition (Test-Path -LiteralPath $infPath -PathType Leaf) "Installer did not save task selection: $infPath"
    $inf = Get-Content -LiteralPath $infPath -Raw
    $tasks = [regex]::Match($inf, '(?im)^Tasks=(?<names>[^\r\n]*)\r?$')
    Assert-Condition $tasks.Success "Installer did not save its Tasks entry: $infPath"
    @($tasks.Groups['names'].Value.Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}

function Assert-ProductShortcut([string]$ShortcutPath) {
    Assert-Condition (Test-Path -LiteralPath $ShortcutPath -PathType Leaf) "Product shortcut is missing: $ShortcutPath"
    $shell = $null
    $shortcut = $null
    try {
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($ShortcutPath)
        $details = [pscustomobject]@{
            Path = $ShortcutPath
            TargetPath = $shortcut.TargetPath
            WorkingDirectory = $shortcut.WorkingDirectory
            IconLocation = $shortcut.IconLocation
        }
        Assert-Condition ([string]::Equals($details.TargetPath, $executable, [StringComparison]::OrdinalIgnoreCase)) "Shortcut targets another entry point: $ShortcutPath"
        Assert-Condition ([string]::Equals($details.WorkingDirectory.TrimEnd('\'), $installDirectory.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) "Shortcut working directory is not the isolated installation root: $ShortcutPath"
        $iconPath = ($details.IconLocation -replace ',\s*-?\d+\s*$', '').Trim('"')
        Assert-Condition ([string]::Equals($iconPath, $executable, [StringComparison]::OrdinalIgnoreCase)) "Shortcut icon is not the isolated root executable: $ShortcutPath"
        $details
    } finally {
        if ($null -ne $shortcut) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) }
        if ($null -ne $shell) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    }
}

function Assert-InstalledShortcuts([string]$LogName) {
    $desktop = Assert-ProductShortcut $desktopShortcut
    $startMenu = Assert-ProductShortcut $startMenuShortcut
    $shortcutEvidence.Add([pscustomobject]@{
        Phase = $LogName
        SelectedTasks = @(Get-SavedTaskNames $LogName)
        Desktop = $desktop
        StartMenu = $startMenu
    })
}

function Assert-UninstalledShortcuts {
    Assert-Condition (-not (Test-Path -LiteralPath $desktopShortcut)) 'Uninstall left its isolated desktop shortcut.'
    Assert-Condition (-not (Test-Path -LiteralPath $startMenuShortcut)) 'Uninstall left its isolated Start menu shortcut.'
}

function Start-InstalledApplication {
    $startInfo = [Diagnostics.ProcessStartInfo]::new($executable)
    $startInfo.UseShellExecute = $false
    $startInfo.WorkingDirectory = $installDirectory
    $process = [Diagnostics.Process]::Start($startInfo)
    $mainProcessIdentifier = $process.Id
    $process.Dispose()
    Wait-ForCondition {
        $running = @(Get-ProductProcesses)
        ($running | Where-Object { $_.ExecutablePath -eq $executable -and $_.ProcessId -eq $mainProcessIdentifier }) -and
            ($running | Where-Object { $_.ExecutablePath -eq $mediaExecutable -and $_.ParentProcessId -eq $mainProcessIdentifier })
    } 'The installed AUTO FOLLOW and its managed AF MEDIA did not both start.'
    Wait-ForCondition {
        $mainLog = Join-Path $dataDirectory 'logs/auto-follow.log'
        $mediaLog = Join-Path $dataDirectory 'logs/af-media.log'
        $mediaProcess = Get-ProductProcesses | Where-Object {
            $_.ExecutablePath -eq $mediaExecutable -and $_.ParentProcessId -eq $mainProcessIdentifier
        } | Select-Object -First 1
        if (-not $mediaProcess -or -not (Test-Path -LiteralPath $mainLog) -or -not (Test-Path -LiteralPath $mediaLog)) { return $false }
        $dataPattern = [regex]::Escape($dataDirectory)
        $mainPattern = "(?m)^.*\bPID=$mainProcessIdentifier\s[^\r\n]*Event=configuration-paths\r?\nDetails: [^\r\n]*Data=$dataPattern(?:;|\r?$)"
        $mediaPattern = "(?m)^.*\bPID=$($mediaProcess.ProcessId)\s[^\r\n]*Event=startup\r?\nDetails: [^\r\n]*ParentPID=$mainProcessIdentifier;Data=$dataPattern\r?$"
        ([IO.File]::ReadAllText($mainLog) -match $mainPattern) -and
            ([IO.File]::ReadAllText($mediaLog) -match $mediaPattern)
    } 'Installed processes did not record the selected data directory in their shared log directory.'
}

function Assert-DataPreserved {
    Assert-Condition ((Get-Content -LiteralPath (Join-Path $dataDirectory 'preserve-user-data.txt') -Raw).Trim() -eq '保留此个人数据') 'Personal data sentinel changed.'
    $settings = Get-Content -LiteralPath (Join-Path $dataDirectory 'AudioRoute/settings.json') -Raw | ConvertFrom-Json
    Assert-Condition ($settings.panelBlurRadius -eq 37) 'Saved application setting was reset.'
    Assert-Condition ([IO.File]::ReadAllText($markerPath).Contains($dataDirectory)) 'Installation changed its saved data directory.'
    Assert-Condition (-not (Test-Path -LiteralPath $ignoredDataDirectory)) 'Upgrade created an unwanted new data directory.'
}

function Wait-UninstallCompleted([string]$LogName) {
    # Inno's original loader can exit before its temporary uninstaller finishes.
    $logPath = Join-Path $validationRoot $LogName
    Wait-ForCondition {
        $remainingKey = $registry.OpenSubKey($uninstallKey)
        $registrationRemoved = $null -eq $remainingKey
        if ($null -ne $remainingKey) { $remainingKey.Dispose() }
        $uninstallSucceeded = $false
        if (Test-Path -LiteralPath $logPath) {
            try { $uninstallSucceeded = [IO.File]::ReadAllText($logPath).Contains('Uninstallation process succeeded.') }
            catch [IO.IOException] { return $false } # The temporary uninstaller still owns the log.
        }
        $registrationRemoved -and
            (-not (Test-Path -LiteralPath $executable)) -and
            $uninstallSucceeded -and
            (@(Get-ProductProcesses).Count -eq 0)
    } 'The temporary uninstaller did not finish removing the isolated installation.'
}

try {
    $foreignProcesses = @(Get-ProductProcesses)
    Assert-Condition ($foreignProcesses.Count -eq 0) 'Exit running AUTO FOLLOW/AF MEDIA normally before lifecycle validation; this script will not stop another installation.'
    New-Item -ItemType Directory -Path $validationRoot -Force | Out-Null
    if ($legacyInstaller) {
        Invoke-Install 'legacy-install.log' $dataDirectory $legacyInstaller -TaskSelection None
        Assert-Condition (Test-Path -LiteralPath (Join-Path $installDirectory 'AudioRoute.App.dll')) 'Legacy fixture did not install its flat runtime.'
        $legacySentinels = @('custom-plugin.dll', 'settings.json', 'logs/legacy-user.log', 'MediaBar/user-notes.txt', 'zh-CN/custom.dll')
        $legacyHashes = @{}
        foreach ($relativePath in $legacySentinels) {
            $sentinelPath = Join-Path $installDirectory $relativePath
            New-Item -ItemType Directory -Path (Split-Path -Parent $sentinelPath) -Force | Out-Null
            [IO.File]::WriteAllText($sentinelPath, ('保留用户文件：' + $relativePath))
            $legacyHashes[$relativePath] = (Get-FileHash -LiteralPath $sentinelPath -Algorithm SHA256).Hash
        }
        $legacyDataSentinel = Join-Path $dataDirectory 'preserve-legacy-user-data.txt'
        [IO.File]::WriteAllText($legacyDataSentinel, '保留旧安装个人数据')
        $legacyDataHash = (Get-FileHash -LiteralPath $legacyDataSentinel -Algorithm SHA256).Hash
        $runKey.SetValue($runValueName, ('"' + $executable + '"'))
        Invoke-Install 'legacy-upgrade.log' $ignoredDataDirectory -TaskSelection None
        foreach ($entry in $legacyManifest.Payload.Files) {
            if ($entry.Path -eq 'AudioRoute.App.exe') { continue }
            Assert-Condition (-not (Test-Path -LiteralPath (Join-Path $installDirectory $entry.Path) -PathType Leaf)) "Legacy runtime survived the layout upgrade: $($entry.Path)"
        }
        foreach ($relativePath in $legacySentinels) {
            Assert-Condition ((Get-FileHash -LiteralPath (Join-Path $installDirectory $relativePath) -Algorithm SHA256).Hash -eq $legacyHashes[$relativePath]) "Upgrade changed an extra user file: $relativePath"
        }
        Assert-Condition ((Get-FileHash -LiteralPath $legacyDataSentinel -Algorithm SHA256).Hash -eq $legacyDataHash) 'Layout upgrade changed personal data.'
        Assert-Condition ([IO.File]::ReadAllText($markerPath).Contains($dataDirectory)) 'Layout upgrade changed its data directory.'
        Assert-Condition (-not (Test-Path -LiteralPath $ignoredDataDirectory)) 'Layout upgrade created an unwanted data directory.'
        Assert-Condition ($runKey.GetValue($runValueName) -eq ('"' + $executable + '"')) 'Layout upgrade changed startup.'
        Add-Passed 'Legacy flat upgrade removes known runtime and preserves extra files, data and startup'
    } else {
        Invoke-Install 'first-install.log' $dataDirectory -TaskSelection None
    }
    Assert-Condition (Test-Path -LiteralPath $executable) 'Main executable is missing after install.'
    Assert-Condition (Test-Path -LiteralPath (Join-Path $installDirectory 'app/AudioRoute.App.dll')) 'Consolidated application runtime is missing.'
    Assert-Condition (-not (Test-Path -LiteralPath (Join-Path $installDirectory 'app/AudioRoute.App.exe'))) 'An unintended second main entry point was installed.'
    Assert-Condition (Test-Path -LiteralPath $markerPath) 'Installation marker is missing.'
    Assert-Condition ([IO.File]::ReadAllText($markerPath).Contains($dataDirectory)) 'Custom data directory was not saved.'
    $installedKey = $registry.OpenSubKey($uninstallKey)
    Assert-Condition ($null -ne $installedKey) 'Isolated uninstall registration is missing.'
    $installedKey.Dispose()
    Assert-Condition ((Get-FileHash -LiteralPath $mediaExecutable).Hash -eq (Get-FileHash -LiteralPath (Join-Path $installDirectory 'app/MediaBar/AFMedia.exe')).Hash) 'AF MEDIA host aliases differ.'
    Add-Passed 'First per-user installation and Chinese paths'

    $firstInstallLog = if ($legacyInstaller) { 'legacy-upgrade.log' } else { 'first-install.log' }
    Assert-Condition (-not (Test-Path -LiteralPath $desktopShortcut)) 'Explicit desktop deselection still created a desktop shortcut.'
    Assert-Condition ('desktopicon' -notin @(Get-SavedTaskNames $firstInstallLog)) 'Installer did not record explicit desktop deselection.'
    $shortcutEvidence.Add([pscustomobject]@{
        Phase = $firstInstallLog
        SelectedTasks = @(Get-SavedTaskNames $firstInstallLog)
        Desktop = $null
        StartMenu = (Assert-ProductShortcut $startMenuShortcut)
    })
    Add-Passed 'Explicit desktop deselection omits desktop shortcut and keeps Start menu shortcut'

    Invoke-Install 'select-desktop-upgrade.log' $ignoredDataDirectory -TaskSelection Desktop
    Assert-Condition ('desktopicon' -in @(Get-SavedTaskNames 'select-desktop-upgrade.log')) 'Installer did not record explicit desktop selection.'
    Assert-InstalledShortcuts 'select-desktop-upgrade.log'
    Add-Passed 'Desktop selection creates shortcuts targeting the isolated installation root'

    $relocatedDirectory = Join-Path $validationRoot '不允许新增的第二套程序'
    $relocationLog = Join-Path $validationRoot 'reject-relocation.log'
    Invoke-CheckedProcess $installer @(
        '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NORUN',
        ('/DIR=' + $relocatedDirectory), ('/LOG=' + $relocationLog)) -ExpectFailure
    Assert-Condition (-not (Test-Path -LiteralPath $relocatedDirectory)) 'Rejected relocation created another product directory.'
    Assert-Condition ([IO.File]::ReadAllText($relocationLog).Contains('升级必须保留现有程序目录')) 'Relocation was rejected for an unrelated reason.'
    Add-Passed 'Upgrade rejects relocation before writing another program copy'

    New-Item -ItemType Directory -Path (Join-Path $dataDirectory 'AudioRoute') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $dataDirectory 'preserve-user-data.txt'), '保留此个人数据')
    [IO.File]::WriteAllText((Join-Path $dataDirectory 'AudioRoute/settings.json'), '{"defaultSwitchDelay":"00:00:00.650","apps":[],"monitorMappings":[],"isMediaPlayerFeatureEnabled":true,"isWindowBackdropEnabled":true,"panelBlurRadius":37}')
    $runKey.SetValue($runValueName, ('"' + $executable + '"'))
    Start-InstalledApplication
    Add-Passed 'Installed main and managed media use selected data and logs'

    Invoke-Install 'running-upgrade.log' $ignoredDataDirectory
    Assert-Condition (@(Get-ProductProcesses).Count -eq 0) 'Upgrade left a product process running or silently relaunched it.'
    Assert-DataPreserved
    Assert-Condition ($runKey.GetValue($runValueName) -eq ('"' + $executable + '"')) 'Upgrade did not preserve the enabled startup choice.'
    Add-Passed 'Running upgrade exits both processes and preserves data and startup'
    Assert-Condition ('desktopicon' -in @(Get-SavedTaskNames 'running-upgrade.log')) 'Upgrade without TASKS did not retain the selected desktop task.'
    Assert-InstalledShortcuts 'running-upgrade.log'
    Add-Passed 'Upgrade without TASKS remembers the selected desktop shortcut'

    Start-InstalledApplication
    $uninstaller = Join-Path $installDirectory 'unins000.exe'
    Invoke-CheckedProcess $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', ('/LOG=' + (Join-Path $validationRoot 'uninstall.log')))
    Wait-UninstallCompleted 'uninstall.log'
    Assert-Condition (-not (Test-Path -LiteralPath $executable)) 'Uninstall did not remove the product executable.'
    Assert-Condition (Test-Path -LiteralPath (Join-Path $dataDirectory 'preserve-user-data.txt')) 'Uninstall deleted personal data.'
    Assert-Condition ($null -eq $runKey.GetValue($runValueName)) 'Uninstall left its own startup registration.'
    Assert-Condition (@(Get-ProductProcesses).Count -eq 0) 'Uninstall left managed product processes running.'
    Add-Passed 'Running uninstall removes program and retains personal data'
    Assert-UninstalledShortcuts
    Add-Passed 'Uninstall removes desktop and Start menu shortcuts while preserving personal data'

    Invoke-Install 'reinstall.log' $dataDirectory
    Assert-DataPreserved
    Assert-Condition ($null -eq $runKey.GetValue($runValueName)) 'Reinstall unexpectedly enabled startup.'
    Start-InstalledApplication
    Invoke-CheckedProcess $executable @('--shutdown-for-install') 35
    Assert-Condition (@(Get-ProductProcesses).Count -eq 0) 'Maintenance command did not wait for managed processes to exit.'
    Add-Passed 'Reinstall retains settings and maintenance command closes the process tree'
    Assert-Condition ('desktopicon' -in @(Get-SavedTaskNames 'reinstall.log')) 'Fresh reinstall did not select the desktop task by default.'
    Assert-InstalledShortcuts 'reinstall.log'
    Add-Passed 'Fresh reinstall selects the desktop shortcut by default'

    Invoke-Install 'deselect-desktop-upgrade.log' $ignoredDataDirectory -TaskSelection None
    Assert-Condition ('desktopicon' -notin @(Get-SavedTaskNames 'deselect-desktop-upgrade.log')) 'Upgrade did not record explicit desktop deselection.'
    $desktopAfterDeselection = Test-Path -LiteralPath $desktopShortcut
    if ($desktopAfterDeselection) { $null = Assert-ProductShortcut $desktopShortcut }
    $null = Assert-ProductShortcut $startMenuShortcut
    Invoke-Install 'remember-deselected-desktop-upgrade.log' $ignoredDataDirectory
    Assert-Condition ('desktopicon' -notin @(Get-SavedTaskNames 'remember-deselected-desktop-upgrade.log')) 'Upgrade without TASKS forgot desktop deselection.'
    Assert-Condition ((Test-Path -LiteralPath $desktopShortcut) -eq $desktopAfterDeselection) 'Upgrade recreated or removed a desktop shortcut after retaining task deselection.'
    $null = Assert-ProductShortcut $startMenuShortcut
    Assert-DataPreserved
    $shortcutEvidence.Add([pscustomobject]@{
        Phase = 'remember-deselected-desktop-upgrade.log'
        SelectedTasks = @(Get-SavedTaskNames 'remember-deselected-desktop-upgrade.log')
        DesktopShortcutPresentAfterDeselection = $desktopAfterDeselection
        DesktopShortcutPresentAfterRememberedDeselection = (Test-Path -LiteralPath $desktopShortcut)
        StartMenu = (Assert-ProductShortcut $startMenuShortcut)
    })
    Add-Passed 'Upgrade records desktop deselection and remembers it without TASKS'

    $unrelatedCommand = '"' + (Join-Path $repositoryRoot 'AUTO-FOLLOW-test/AudioRoute.App.exe') + '"'
    $runKey.SetValue($runValueName, $unrelatedCommand)
    Invoke-CheckedProcess $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', ('/LOG=' + (Join-Path $validationRoot 'uninstall-unrelated-startup.log')))
    Wait-UninstallCompleted 'uninstall-unrelated-startup.log'
    Assert-Condition ($runKey.GetValue($runValueName) -eq $unrelatedCommand) 'Uninstall changed another directory startup registration.'
    Assert-UninstalledShortcuts
    Assert-Condition (Test-Path -LiteralPath (Join-Path $dataDirectory 'preserve-user-data.txt')) 'Final uninstall deleted personal data.'
    Add-Passed 'Uninstall preserves another installation startup entry'
} catch {
    $results.Add([pscustomobject]@{ Name = $_.Exception.Message; Passed = $false; Time = [DateTimeOffset]::Now.ToString('O') })
    throw
} finally {
    if (Test-Path -LiteralPath $validationRoot) {
        $results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $validationRoot 'results.json') -Encoding utf8
        [pscustomobject]@{
            ProductDisplayName = $ProductDisplayName
            ExpectedExecutable = $executable
            DesktopShortcut = $desktopShortcut
            StartMenuShortcut = $startMenuShortcut
            Phases = $shortcutEvidence
        } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $validationRoot 'shortcut-evidence.json') -Encoding utf8
    }
    if ($null -ne $originalRunValue) {
        $runKey.SetValue($runValueName, $originalRunValue, $originalRunKind)
    } else {
        $runKey.DeleteValue($runValueName, $false)
    }
    $runKey.Dispose()
    $registry.Dispose()
}

$expectedChecks = if ($legacyInstaller) { 14 } else { 13 }
Write-Host "Installer lifecycle checks passed: $($results.Count)/$expectedChecks. Evidence: $validationRoot"
