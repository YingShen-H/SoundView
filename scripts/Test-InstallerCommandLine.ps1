[CmdletBinding()]
param([string]$CompilerPath)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Installer-Payload.ps1')
$fixtureRoot = Get-InstallerArtifactPath -RepositoryRoot $repositoryRoot -Path 'artifacts/installer-validation/command-line-tests'
$compilerPath = if ($CompilerPath) { [IO.Path]::GetFullPath($CompilerPath) } else { Join-Path $repositoryRoot 'artifacts/tools/innosetup-7.1.1-x64/ISCC.exe' }
if (-not (Test-Path -LiteralPath $compilerPath -PathType Leaf)) { throw 'Build the installer once to bootstrap the pinned Inno Setup compiler.' }
$compilerHelp = (& $compilerPath '/?' 2>&1 | Out-String)
if ($LASTEXITCODE -notin @(0,1) -or $compilerHelp -notmatch 'Inno Setup [67] Command-Line Compiler') { throw 'Use a supported Inno Setup 6.4.1+ compiler.' }
if ((Get-AuthenticodeSignature -LiteralPath $compilerPath).Status -ne 'Valid') { throw 'Compiler signature is invalid.' }
New-Item -ItemType Directory -Path $fixtureRoot -Force | Out-Null
$installerSource = [IO.File]::ReadAllText((Join-Path $repositoryRoot 'installer/SoundView.iss'))
$functionMatch = [regex]::Match($installerSource, '(?s)function RunValuePointsTo\(.*?(?=\r?\nfunction HasExplicitTaskSelection)')
if (-not $functionMatch.Success) { throw 'Cannot find the production startup command parser.' }
$functionSource = $functionMatch.Value
$functionSource = $functionSource.Replace('  Result := (ExecutablePath <> '''')', '  Log(''Parser value: ['' + Value + ''] length='' + IntToStr(Length(Value)) + ''; target length='' + IntToStr(Length(ExecutablePath)));' + "`n" + '  Result := (ExecutablePath <> '''')')
$resultPath = Join-Path $fixtureRoot 'results.txt'
$scriptPath = Join-Path $fixtureRoot 'command-line-tests.iss'
$escapedResultPath = $resultPath.Replace("'", "''")
$testSource = @'
[Setup]
AppName=SoundView command parser tests
AppVersion=1
DefaultDirName={tmp}\SoundView-command-tests
PrivilegesRequired=lowest
Uninstallable=no
CreateAppDir=no
DisableDirPage=yes
SetupLogging=yes
OutputBaseFilename=command-line-tests
Compression=none

[Code]
__FUNCTION__

procedure CheckCommand(const Name, Command, ExecutablePath: String; Expected: Boolean);
var
  Actual: Boolean;
  Status: String;
begin
  Actual := RunValuePointsTo(Command, ExecutablePath);
  if Actual = Expected then Status := 'PASS' else Status := 'FAIL';
  Log(Name + ': ' + Status);
  SaveStringToFile('__RESULT_PATH__', Name + '=' + Status + #13#10, True);
end;

function InitializeSetup: Boolean;
var
  TestPath: String;
begin
  SaveStringToFile('__RESULT_PATH__', '', False);
  TestPath := 'F:\音频自动切换\程序 SoundView\SoundView.exe';
  CheckCommand('quoted-chinese-path', '"' + TestPath + '"', TestPath, True);
  CheckCommand('quoted-path-with-arguments', '"' + TestPath + '" --tray', TestPath, True);
  CheckCommand('quoted-path-with-tab-arguments', '"' + TestPath + '"' + #9 + '--tray', TestPath, True);
  CheckCommand('quoted-path-trailing-suffix', '"' + TestPath + '".other', TestPath, False);
  CheckCommand('quoted-path-unseparated-arguments', '"' + TestPath + '"--tray', TestPath, False);
  CheckCommand('unquoted-path', TestPath, TestPath, True);
  CheckCommand('case-insensitive-path', '"f:\音频自动切换\程序 SoundView\soundview.exe"', TestPath, True);
  CheckCommand('different-installation', '"F:\Other\SoundView.exe"', TestPath, False);
  CheckCommand('directory-prefix', '"' + TestPath + '.other"', TestPath, False);
  CheckCommand('unclosed-quote', '"' + TestPath, TestPath, False);
  CheckCommand('empty-command', '', TestPath, False);
  TestPath := 'F:\音频自动切换\程序 SoundView\AudioRoute.App.exe';
  CheckCommand('legacy-quoted-with-arguments', '"' + TestPath + '" --tray', TestPath, True);
  CheckCommand('legacy-new-host-is-different', '"F:\音频自动切换\程序 SoundView\SoundView.exe"', TestPath, False);
  Result := False;
end;
'@
$testSource = $testSource.Replace('__FUNCTION__', $functionSource).Replace('__RESULT_PATH__', $escapedResultPath)
[IO.File]::WriteAllText($scriptPath, $testSource, [Text.UTF8Encoding]::new($true))
$compileLog = Join-Path $fixtureRoot 'compile.log'
& $compilerPath "/O$fixtureRoot" $scriptPath *> $compileLog
if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $compileLog -Tail 15 | Write-Host; throw 'Command parser fixture compilation failed.' }
if (Test-Path -LiteralPath $resultPath) { Remove-Item -LiteralPath $resultPath -Force }
$setupPath = Join-Path $fixtureRoot 'command-line-tests.exe'
$setupLog = Join-Path $fixtureRoot 'setup.log'
$testProcess = Start-Process -FilePath $setupPath -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', ('/LOG="' + $setupLog + '"')) -WindowStyle Hidden -Wait -PassThru
if (-not (Test-Path -LiteralPath $resultPath)) { throw "The Inno runtime did not produce parser results. Exit=$($testProcess.ExitCode); log=$setupLog" }
$results = [IO.File]::ReadAllLines($resultPath)
$results | Write-Host
if ($results.Count -ne 13 -or @($results | Where-Object { $_ -notmatch '=PASS$' }).Count -gt 0) {
    throw "Installer startup command parser checks failed. See $setupLog"
}
Write-Host 'Installer startup command parser checks passed: 13/13'
