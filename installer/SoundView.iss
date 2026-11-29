; Compile through scripts/Build-Installer.ps1 so the payload is verified first.
#ifndef ProductAppId
  #define ProductAppId "61EB686D-EA2B-49A6-984A-56C915B0F282"
#endif
#ifndef ProductVersion
  #define ProductVersion "1.0.0"
#endif
#ifndef ProductDisplayName
  #define ProductDisplayName "SoundView"
#endif
#ifndef ProductDirectoryName
  #define ProductDirectoryName "SoundView"
#endif
#ifndef PayloadInclude
  #error PayloadInclude must point to a verified generated [Files] include.
#endif
#ifndef InstallerOutputDir
  #error InstallerOutputDir must be supplied by Build-Installer.ps1.
#endif
#ifndef InstallerOutputName
  #define InstallerOutputName "SoundView-" + ProductVersion + "-win-x64-setup"
#endif
#ifndef ChineseMessagesFile
  #define ChineseMessagesFile "compiler:Languages\ChineseSimplified.isl"
#endif
#define EscapedAppId "{{" + ProductAppId + "}"
#define InstallationMarkerName "SoundView-install.ini"
#define LegacyInstallationMarkerName "autofollow-install.ini"

[Setup]
AppId={code:GetInstanceAppId}
AppName={#ProductDisplayName}
AppVersion={#ProductVersion}
AppVerName={#ProductDisplayName} {#ProductVersion}
AppPublisher=SoundView
DefaultDirName={localappdata}\Programs\{#ProductDirectoryName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
UsePreviousAppDir=no
UsePreviousGroup=no
UsePreviousLanguage=no
UsePreviousTasks=yes
DisableDirPage=no
UninstallDisplayName={#ProductDisplayName} ({app})
UninstallDisplayIcon={app}\SoundView.exe
OutputDir={#InstallerOutputDir}
OutputBaseFilename={#InstallerOutputName}
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
RestartIfNeededByRun=no
SetupLogging=yes
VersionInfoVersion={#ProductVersion}.0
VersionInfoProductName=SoundView
VersionInfoProductVersion={#ProductVersion}
SignedUninstaller=no
Uninstallable=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "{#ChineseMessagesFile}"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
chinesesimplified.ConfirmUninstall=确定要完全卸载 %1？%n%n将删除本套配置、布局和日志。其他安装及安装目录内用户自行创建的无关文件会保留。
english.ConfirmUninstall=Are you sure you want to completely remove %1?%n%nThis deletes this installation's settings, layouts and logs. Other installations and unrelated files you created in the installation directory are preserved.

[Files]
Source: "Migrate-InstallationData.ps1"; Flags: dontcopy
#include PayloadInclude

[InstallDelete]
#include "LegacyFlatPayload.iss"
#include "LegacyProductPayload.iss"
#include "LegacyPreSoundViewPayload.iss"
Type: files; Name: "{app}\app\AF Media\AF Media.exe"; Check: ShouldCleanLegacyPreSoundViewPayload('app\AF Media\AF Media.exe')
Type: files; Name: "{app}\app\AF Media\AF Media.TemperatureHelper.exe"; Check: ShouldCleanLegacyPreSoundViewPayload('app\AF Media\AF Media.TemperatureHelper.exe')
Type: files; Name: "{app}\app\AF Media\AF Media.PermissionHelper.exe"; Check: ShouldCleanLegacyPreSoundViewPayload('app\AF Media\AF Media.PermissionHelper.exe')
Type: files; Name: "{app}\app\AF Media\PresentMon.exe"; Check: ShouldCleanLegacyPreSoundViewPayload('app\AF Media\PresentMon.exe')

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Icons]
Name: "{app}\SoundView"; Filename: "{app}\SoundView.exe"; WorkingDir: "{app}"; IconFilename: "{app}\SoundView.exe"
Name: "{autoprograms}\{code:GetShortcutName}"; Filename: "{app}\SoundView.exe"; WorkingDir: "{app}"; IconFilename: "{app}\SoundView.exe"
Name: "{userdesktop}\{code:GetShortcutName}"; Filename: "{app}\SoundView.exe"; WorkingDir: "{app}"; IconFilename: "{app}\SoundView.exe"; Tasks: desktopicon

[Registry]
Root: HKCU64; Subkey: "Software\AUTO FOLLOW\Instances\{code:GetInstanceId}"; ValueType: string; ValueName: "InstallDirectory"; ValueData: "{app}"; Flags: uninsdeletekey
Root: HKCU64; Subkey: "Software\AUTO FOLLOW\Instances\{code:GetInstanceId}"; ValueType: string; ValueName: "DataDirectory"; ValueData: "{app}\data"
Root: HKCU64; Subkey: "Software\AUTO FOLLOW\Instances\{code:GetInstanceId}"; ValueType: string; ValueName: "ShortcutName"; ValueData: "{code:GetShortcutName}"
Root: HKCU64; Subkey: "Software\AUTO FOLLOW\Instances\{code:GetInstanceId}"; ValueType: string; ValueName: "ProductNamespace"; ValueData: "{#ProductAppId}"

[Run]
Filename: "{app}\SoundView.exe"; Description: "启动 SoundView"; Flags: nowait postinstall skipifsilent; Check: ShouldRunApplication

[UninstallDelete]
Type: files; Name: "{app}\{#InstallationMarkerName}"
Type: files; Name: "{app}\{#LegacyInstallationMarkerName}"

[Code]
const
  LegacyInstallerRegistryKey = 'Software\AUTO FOLLOW\Installer\{#ProductAppId}';
  InstanceRegistryRoot = 'Software\AUTO FOLLOW\Instances\';
  RunRegistryKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  MoveFileReplaceExisting = $1;
  MoveFileWriteThrough = $8;
var
  WizardReady: Boolean;
  FrozenInstanceId: String;
  SelectedDataDirectory: String;
  ExistingDataDirectory: String;
  UpgradeExistingInstallation: Boolean;
  MigrateLegacySettings: Boolean;
  CleanLegacyFlatPayload: Boolean;
  CleanLegacyProductPayload: Boolean;
  CleanLegacyPreSoundViewPayload: Boolean;
  PreviousShortcutName: String;
  ShortcutChoiceInitialized: Boolean;

function IsAbsoluteDirectory(const Value: String): Boolean;
begin
  Result := False;
  if (Value = '') or (Pos(#13, Value) > 0) or (Pos(#10, Value) > 0) or
     (Pos('"', Value) > 0) or (Pos('*', Value) > 0) or (Pos('?', Value) > 0) then Exit;
  if Length(Value) >= 4 then begin
    if (Value[2] = ':') and (Value[3] = '\') and
       (((Value[1] >= 'A') and (Value[1] <= 'Z')) or
        ((Value[1] >= 'a') and (Value[1] <= 'z'))) then Result := True;
    if (Copy(Value, 1, 2) = '\\') and (Pos('\', Copy(Value, 3, Length(Value))) > 1) then Result := True;
  end;
end;

function NormalizeDirectory(const Value: String): String;
begin
  Result := RemoveBackslashUnlessRoot(ExpandFileName(Trim(Value)));
end;

function SameDirectory(const Left, Right: String): Boolean;
begin
  Result := (Left <> '') and (Right <> '') and
    (CompareText(NormalizeDirectory(Left), NormalizeDirectory(Right)) = 0);
end;

function HasLegacyFlatRuntime(const RegisteredDirectory, TargetDirectory: String): Boolean;
begin
  Result := (RegisteredDirectory <> '') and SameDirectory(RegisteredDirectory, TargetDirectory) and
    FileExists(AddBackslash(TargetDirectory) + 'AudioRoute.App.dll');
end;

function GetLegacyCleanupFileAttributes(const FileName: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function IsLegacyCleanupPathSafe(const RelativePath: String): Boolean;
var
  ProductDirectory, CandidatePath, ParentPath: String;
  Attributes: LongWord;
begin
  Result := False;
  ProductDirectory := NormalizeDirectory(ExpandConstant('{app}'));
  CandidatePath := AddBackslash(ProductDirectory) + RelativePath;
  while CandidatePath <> '' do begin
    Attributes := GetLegacyCleanupFileAttributes(CandidatePath);
    if (Attributes <> $FFFFFFFF) and ((Attributes and $400) <> 0) then begin
      Log('Preserving legacy cleanup path with a reparse point: ' + CandidatePath);
      Exit;
    end;
    ParentPath := RemoveBackslashUnlessRoot(ExtractFileDir(CandidatePath));
    if (ParentPath = '') or (CompareText(ParentPath, CandidatePath) = 0) then begin
      Result := True;
      Exit;
    end;
    CandidatePath := ParentPath;
  end;
end;

function ShouldCleanLegacyFlatPayload(const RelativePath: String): Boolean;
begin
  Result := CleanLegacyFlatPayload and IsLegacyCleanupPathSafe(RelativePath);
end;

function ShouldCleanLegacyProductPayload(const RelativePath: String): Boolean;
begin
  Result := CleanLegacyProductPayload and IsLegacyCleanupPathSafe(RelativePath);
end;

function ShouldCleanLegacyPreSoundViewPayload(const RelativePath: String): Boolean;
begin
  Result := CleanLegacyPreSoundViewPayload and IsLegacyCleanupPathSafe(RelativePath);
end;

function IsGuid(const Value: String): Boolean;
var
  Index: Integer;
  Character: Char;
begin
  Result := False;
  if Length(Value) <> 36 then Exit;
  if Value = '00000000-0000-0000-0000-000000000000' then Exit;
  for Index := 1 to 36 do begin
    Character := Value[Index];
    if (Index = 9) or (Index = 14) or (Index = 19) or (Index = 24) then begin
      if Character <> '-' then Exit;
    end else if not (((Character >= '0') and (Character <= '9')) or
      ((Character >= 'a') and (Character <= 'f')) or
      ((Character >= 'A') and (Character <= 'F'))) then Exit;
  end;
  Result := True;
end;

function FindInstallationMarker(const Directory: String): String;
begin
  Result := AddBackslash(Directory) + '{#InstallationMarkerName}';
  if FileExists(Result) then Exit;
  Result := AddBackslash(Directory) + '{#LegacyInstallationMarkerName}';
  if not FileExists(Result) then Result := '';
end;

function ReadMarker(const Directory: String; var Schema, DataDirectory, InstanceId, Migration: String): Boolean;
var
  Lines: TArrayOfString;
  Index, EqualsAt: Integer;
  MarkerPath, Line, Key, Value: String;
  InSection: Boolean;
begin
  Result := False;
  Schema := ''; DataDirectory := ''; InstanceId := ''; Migration := '';
  MarkerPath := FindInstallationMarker(Directory);
  if MarkerPath = '' then Exit;
  if not LoadStringsFromFile(MarkerPath, Lines) then Exit;
  InSection := False;
  for Index := 0 to GetArrayLength(Lines) - 1 do begin
    Line := Trim(Lines[Index]);
    if Line = '' then Continue;
    if (Line[1] = ';') or (Line[1] = '#') then Continue;
    if Line[1] = '[' then begin
      InSection := CompareText(Line, '[Installation]') = 0;
      Continue;
    end;
    if not InSection then Continue;
    EqualsAt := Pos('=', Line);
    if EqualsAt < 2 then Exit;
    Key := Trim(Copy(Line, 1, EqualsAt - 1));
    Value := Trim(Copy(Line, EqualsAt + 1, Length(Line)));
    if CompareText(Key, 'SchemaVersion') = 0 then begin
      if Schema <> '' then Exit;
      Schema := Value;
    end else if CompareText(Key, 'DataDirectory') = 0 then begin
      if DataDirectory <> '' then Exit;
      DataDirectory := Value;
    end else if CompareText(Key, 'InstanceId') = 0 then begin
      if InstanceId <> '' then Exit;
      InstanceId := Value;
    end else if CompareText(Key, 'MigrateLegacySettings') = 0 then begin
      if Migration <> '' then Exit;
      Migration := Value;
    end;
  end;
  if Schema = '1' then begin
    Result := IsAbsoluteDirectory(DataDirectory);
    if Result then DataDirectory := NormalizeDirectory(DataDirectory);
  end else if Schema = '2' then begin
    Result := IsGuid(InstanceId) and (CompareText(DataDirectory, 'data') = 0) and
      ((Migration = '') or (Migration = '0') or (Migration = '1'));
    if Result then begin
      DataDirectory := AddBackslash(NormalizeDirectory(Directory)) + 'data';
      InstanceId := Uppercase(InstanceId);
    end;
  end;
end;

function ReadInstallationMarker(const Directory: String; var DataDirectory: String): Boolean;
var
  Schema, InstanceId, Migration: String;
begin
  Result := ReadMarker(Directory, Schema, DataDirectory, InstanceId, Migration);
end;

function PathInstanceId(const Directory: String): String;
var
  Hash: String;
begin
  Hash := Uppercase(Copy(GetSHA256OfString('{#ProductAppId}|' + Lowercase(NormalizeDirectory(Directory))), 1, 32));
  Result := Copy(Hash, 1, 8) + '-' + Copy(Hash, 9, 4) + '-' + Copy(Hash, 13, 4) + '-' +
    Copy(Hash, 17, 4) + '-' + Copy(Hash, 21, 12);
end;

function ResolveInstanceId(const Directory: String): String;
var
  Schema, DataDirectory, InstanceId, Migration, RegisteredDirectory, ProductNamespace: String;
begin
  if FindInstallationMarker(Directory) <> '' then begin
    if not ReadMarker(Directory, Schema, DataDirectory, InstanceId, Migration) then
      RaiseException('现有安装标记无效，已停止以保护配置：' + Directory);
    if Schema = '2' then begin
      if not RegQueryStringValue(HKCU64, InstanceRegistryRoot + InstanceId, 'ProductNamespace', ProductNamespace) then
        RaiseException('此目录缺少安装身份登记。请选择新的空目录，保留原目录中的数据。');
      if CompareText(ProductNamespace, '{#ProductAppId}') <> 0 then
        RaiseException('此目录属于其他产品安装身份，不能覆盖。请选择独立目录。');
      if RegQueryStringValue(HKCU64, InstanceRegistryRoot + InstanceId, 'InstallDirectory', RegisteredDirectory) then
        if not SameDirectory(RegisteredDirectory, Directory) then
          RaiseException('此安装身份属于另一目录，请勿复制已安装程序作为新安装。请选择空目录。');
      Result := InstanceId;
      Exit;
    end;
    RegisteredDirectory := '';
    RegQueryStringValue(HKCU64, LegacyInstallerRegistryKey, 'InstallDirectory', RegisteredDirectory);
    if not SameDirectory(RegisteredDirectory, Directory) then
      RaiseException('旧安装目录未登记，不能确定卸载身份。请选择新的空目录。');
    Result := '{#ProductAppId}';
    Exit;
  end;
  Result := PathInstanceId(Directory);
end;

function GetInstanceId(Param: String): String;
begin
  if FrozenInstanceId <> '' then Result := FrozenInstanceId
  else Result := ResolveInstanceId(ExpandConstant('{app}'));
end;

function GetInstanceAppId(Param: String): String;
begin
  Result := '';
  if not WizardReady then Exit;
  if FrozenInstanceId <> '' then Result := '{' + FrozenInstanceId + '}'
  else Result := '{' + ResolveInstanceId(WizardDirValue) + '}';
end;

function GetShortcutName(Param: String): String;
var
  Id, LabelText: String;
begin
  Id := GetInstanceId('');
  LabelText := ExtractFileName(RemoveBackslashUnlessRoot(ExpandConstant('{app}')));
  if Length(LabelText) > 32 then LabelText := Copy(LabelText, 1, 32);
  Result := '{#ProductDisplayName} (' + LabelText + ' ' + Copy(Id, 1, 8) + ')';
end;

function RunValuePointsTo(const Command, ExecutablePath: String): Boolean;
var
  Value: String;
  QuoteAt: Integer;
begin
  Value := Trim(Command);
  if (Value <> '') and (Value[1] = '"') then begin
    QuoteAt := 2;
    while QuoteAt <= Length(Value) do begin
      if Value[QuoteAt] = '"' then Break;
      QuoteAt := QuoteAt + 1;
    end;
    if QuoteAt > Length(Value) then begin Result := False; Exit; end;
    if QuoteAt < Length(Value) then
      if Trim(Copy(Value, QuoteAt + 1, 1)) <> '' then begin Result := False; Exit; end;
    Value := Copy(Value, 2, QuoteAt - 2);
  end;
  Result := (ExecutablePath <> '') and (CompareText(Value, ExecutablePath) = 0);
end;

function HasExplicitTaskSelection: Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
    if (CompareText(Copy(ParamStr(Index), 1, 7), '/TASKS=') = 0) or
       (CompareText(Copy(ParamStr(Index), 1, 12), '/MERGETASKS=') = 0) or
       (CompareText(Copy(ParamStr(Index), 1, 9), '/LOADINF=') = 0) then Result := True;
end;

procedure RestoreShortcutChoice;
var
  Choice, InstanceId: String;
begin
  if HasExplicitTaskSelection then Exit;
  InstanceId := ResolveInstanceId(WizardDirValue);
  if RegQueryStringValue(HKCU64, InstanceRegistryRoot + InstanceId, 'DesktopShortcut', Choice) then begin
    if Choice = '1' then WizardSelectTasks('desktopicon') else WizardSelectTasks('!desktopicon');
  end else WizardSelectTasks('desktopicon');
end;

procedure InitializeWizard;
begin
  WizardReady := True;
  WizardForm.SelectDirLabel.Caption := '选择程序安装目录。配置和日志将保存在该目录的 data 子文件夹中。新目录使用全新配置；原目录更新会保留本套配置。';
  RestoreShortcutChoice;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpSelectDir then begin
    ShortcutChoiceInitialized := False;
    RestoreShortcutChoice;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then begin
    RestoreShortcutChoice;
    ShortcutChoiceInitialized := True;
  end;
end;

function CloseInstalledApplication(const Directory: String): String;
var
  DataDirectory, ExecutablePath: String;
  Index, ResultCode: Integer;
begin
  Result := '';
  if not ReadInstallationMarker(Directory, DataDirectory) then Exit;
  for Index := 0 to 2 do begin
    if Index = 0 then ExecutablePath := AddBackslash(Directory) + 'SoundView.exe'
    else if Index = 1 then ExecutablePath := AddBackslash(Directory) + 'AUTO FOLLOW.exe'
    else ExecutablePath := AddBackslash(Directory) + 'AudioRoute.App.exe';
    if not FileExists(ExecutablePath) then Continue;
    if not Exec(ExecutablePath, '--shutdown-for-install', Directory, SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      Result := '无法请求退出此安装的 SoundView：' + ExecutablePath
    else if ResultCode <> 0 then
      Result := '此安装的 SoundView 未能完整退出。请正常退出后重试。退出码：' + IntToStr(ResultCode);
    if Result <> '' then Exit;
  end;
end;

procedure MigrateOwnedStartupCommands;
var
  Names: TArrayOfString;
  Index, QuoteAt: Integer;
  Command, Value, Arguments, NewExecutable, NewValueName: String;
begin
  NewExecutable := ExpandConstant('{app}\SoundView.exe');
  NewValueName := 'SoundView ' + FrozenInstanceId;
  if not RegGetValueNames(HKCU64, RunRegistryKey, Names) then Exit;
  for Index := 0 to GetArrayLength(Names) - 1 do begin
    if (CompareText(Names[Index], 'AUTO FOLLOW') <> 0) and
       (CompareText(Names[Index], 'AUTO FOLLOW ' + FrozenInstanceId) <> 0) and
       (CompareText(Names[Index], 'SoundView') <> 0) and
       (CompareText(Names[Index], NewValueName) <> 0) then Continue;
    if not RegQueryStringValue(HKCU64, RunRegistryKey, Names[Index], Command) then Continue;
    if not (RunValuePointsTo(Command, ExpandConstant('{app}\AudioRoute.App.exe')) or
      RunValuePointsTo(Command, ExpandConstant('{app}\AUTO FOLLOW.exe')) or
      RunValuePointsTo(Command, NewExecutable)) then Continue;
    Value := Trim(Command);
    Arguments := '';
    if (Value <> '') and (Value[1] = '"') then begin
      QuoteAt := 2;
      while (QuoteAt <= Length(Value)) and (Value[QuoteAt] <> '"') do QuoteAt := QuoteAt + 1;
      Arguments := Copy(Value, QuoteAt + 1, Length(Value));
    end;
    if not RegWriteStringValue(HKCU64, RunRegistryKey, NewValueName, '"' + NewExecutable + '"' + Arguments) then
      RaiseException('无法更新本套开机启动项。');
    if CompareText(Names[Index], NewValueName) <> 0 then
      if not RegDeleteValue(HKCU64, RunRegistryKey, Names[Index]) then
        RaiseException('无法移除本套旧名称开机启动项。');
  end;
end;

procedure RemovePreviousBrandShortcuts;
var
  FolderIndex: Integer;
  ShortcutPath, TargetPath: String;
  Shell, Shortcut: Variant;
begin
  if (PreviousShortcutName = '') or (CompareText(PreviousShortcutName, GetShortcutName('')) = 0) then Exit;
  if (Pos('\', PreviousShortcutName) > 0) or (Pos('/', PreviousShortcutName) > 0) or
     (Pos(':', PreviousShortcutName) > 0) then Exit;
  if (CompareText(PreviousShortcutName, 'AUTO FOLLOW') <> 0) and
     (CompareText(Copy(PreviousShortcutName, 1, 12), 'AUTO FOLLOW ') <> 0) then Exit;
  Shell := CreateOleObject('WScript.Shell');
  for FolderIndex := 0 to 1 do begin
    if FolderIndex = 0 then ShortcutPath := ExpandConstant('{userdesktop}\')
    else ShortcutPath := ExpandConstant('{autoprograms}\');
    ShortcutPath := ShortcutPath + PreviousShortcutName + '.lnk';
    if not FileExists(ShortcutPath) then Continue;
    Shortcut := Shell.CreateShortcut(ShortcutPath);
    TargetPath := Shortcut.TargetPath;
    if RunValuePointsTo(TargetPath, ExpandConstant('{app}\AUTO FOLLOW.exe')) or
       RunValuePointsTo(TargetPath, ExpandConstant('{app}\AudioRoute.App.exe')) then
      if not DeleteFile(ShortcutPath) then RaiseException('无法清理本套旧名称快捷方式：' + ShortcutPath);
  end;
end;

function ExistingTreeHasLinks(const Directory: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if not FindFirst(AddBackslash(Directory) + '*', FindRec) then Exit;
  try
    repeat
      if (FindRec.Name = '.') or (FindRec.Name = '..') then Continue;
      if (FindRec.Attributes and $400) <> 0 then begin Result := True; Exit; end;
      if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        if ExistingTreeHasLinks(AddBackslash(Directory) + FindRec.Name) then begin Result := True; Exit; end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

function ValidateTargetDirectory(const Directory: String): String;
var
  Ancestor, Parent, ProbeFile, RegisteredDirectory: String;
  FindRec: TFindRec;
  RegisteredIds: TArrayOfString;
  Index: Integer;
begin
  Result := '';
  if not IsAbsoluteDirectory(Directory) then begin Result := '请选择有效的绝对安装路径。'; Exit; end;
  if RegGetSubkeyNames(HKCU64, InstanceRegistryRoot, RegisteredIds) then
    for Index := 0 to GetArrayLength(RegisteredIds) - 1 do begin
      if RegQueryStringValue(HKCU64, InstanceRegistryRoot + RegisteredIds[Index], 'InstallDirectory', RegisteredDirectory) then begin
        RegisteredDirectory := NormalizeDirectory(RegisteredDirectory);
        if not SameDirectory(RegisteredDirectory, Directory) and
          ((CompareText(Copy(AddBackslash(RegisteredDirectory), 1, Length(AddBackslash(Directory))), AddBackslash(Directory)) = 0) or
           (CompareText(Copy(AddBackslash(Directory), 1, Length(AddBackslash(RegisteredDirectory))), AddBackslash(RegisteredDirectory)) = 0)) then begin
          Result := '独立安装目录不能互相包含。已有安装：' + RegisteredDirectory; Exit;
        end;
      end;
    end;
  if RegQueryStringValue(HKCU64, LegacyInstallerRegistryKey, 'InstallDirectory', RegisteredDirectory) then begin
    RegisteredDirectory := NormalizeDirectory(RegisteredDirectory);
    if not SameDirectory(RegisteredDirectory, Directory) and
      ((CompareText(Copy(AddBackslash(RegisteredDirectory), 1, Length(AddBackslash(Directory))), AddBackslash(Directory)) = 0) or
       (CompareText(Copy(AddBackslash(Directory), 1, Length(AddBackslash(RegisteredDirectory))), AddBackslash(RegisteredDirectory)) = 0)) then begin
      Result := '安装目录不能与旧版目录互相包含：' + RegisteredDirectory; Exit;
    end;
  end;
  if FindInstallationMarker(Directory) = '' then begin
    if FileExists(AddBackslash(Directory) + 'SoundView.exe') or
       FileExists(AddBackslash(Directory) + 'app\SoundView.dll') or
       FileExists(AddBackslash(Directory) + 'AUTO FOLLOW.exe') or
       FileExists(AddBackslash(Directory) + 'app\AUTO FOLLOW.dll') or
       FileExists(AddBackslash(Directory) + 'AudioRoute.App.exe') or
       FileExists(AddBackslash(Directory) + 'app\AudioRoute.App.dll') then begin
      Result := '此目录已有未登记的程序文件。请选择新的空目录以免覆盖其他版本。'; Exit;
    end;
    if FindFirst(AddBackslash(Directory) + 'unins*.dat', FindRec) then begin
      FindClose(FindRec);
      Result := '此目录已由另一个卸载程序管理。请选择独立目录。'; Exit;
    end;
  end;
  Ancestor := Directory;
  while Ancestor <> '' do begin
    if (GetLegacyCleanupFileAttributes(Ancestor) <> $FFFFFFFF) and
       ((GetLegacyCleanupFileAttributes(Ancestor) and $400) <> 0) then begin
      Result := '安装路径不能经过符号链接或目录联接：' + Ancestor; Exit;
    end;
    Parent := RemoveBackslashUnlessRoot(ExtractFileDir(Ancestor));
    if SameDirectory(Parent, Ancestor) then Break;
    if (Parent <> '') and (FindInstallationMarker(Parent) <> '') then begin
      Result := '新安装不能放在另一套 SoundView 的内部。请选择独立目录。'; Exit;
    end;
    Ancestor := Parent;
  end;
  if ExistingTreeHasLinks(Directory) then begin
    Result := '现有安装目录内包含链接。请移除链接或选择独立目录，避免覆盖目录外的文件。'; Exit;
  end;
  SelectedDataDirectory := AddBackslash(Directory) + 'data';
  if not ForceDirectories(SelectedDataDirectory) then begin Result := '无法创建数据目录：' + SelectedDataDirectory; Exit; end;
  if (GetLegacyCleanupFileAttributes(SelectedDataDirectory) and $400) <> 0 then begin Result := 'data 不能是目录联接或符号链接。'; Exit; end;
  ProbeFile := GenerateUniqueName(SelectedDataDirectory, '.tmp');
  if not SaveStringToFile(ProbeFile, '', False) then begin Result := '安装数据目录不可写：' + SelectedDataDirectory; Exit; end;
  if not DeleteFile(ProbeFile) then Result := '无法清理目录写入检测文件：' + ProbeFile;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  TargetDirectory, Schema, OldData, OldId, Migration, RegisteredDirectory: String;
begin
  TargetDirectory := NormalizeDirectory(ExpandConstant('{app}'));
  Result := ValidateTargetDirectory(TargetDirectory);
  if Result <> '' then Exit;
  { Silent mode initializes tasks after InitializeWizard and skips the task page. }
  if not ShortcutChoiceInitialized then RestoreShortcutChoice;
  FrozenInstanceId := ResolveInstanceId(TargetDirectory);
  PreviousShortcutName := '';
  RegQueryStringValue(HKCU64, InstanceRegistryRoot + FrozenInstanceId, 'ShortcutName', PreviousShortcutName);
  UpgradeExistingInstallation := False;
  MigrateLegacySettings := False;
  ExistingDataDirectory := '';
  if FindInstallationMarker(TargetDirectory) <> '' then begin
    if not ReadMarker(TargetDirectory, Schema, OldData, OldId, Migration) then begin
      Result := '现有安装标记损坏。'; Exit;
    end;
    UpgradeExistingInstallation := True;
    MigrateLegacySettings := (Schema = '1') or (Migration = '1');
    if Schema = '1' then ExistingDataDirectory := OldData;
  end;
  Result := CloseInstalledApplication(TargetDirectory);
  if Result <> '' then Exit;
  RegisteredDirectory := '';
  RegQueryStringValue(HKCU64, LegacyInstallerRegistryKey, 'InstallDirectory', RegisteredDirectory);
  CleanLegacyFlatPayload := HasLegacyFlatRuntime(RegisteredDirectory, TargetDirectory);
  { ResolveInstanceId has verified the marker, namespace and exact registered directory. }
  CleanLegacyProductPayload := FileExists(AddBackslash(TargetDirectory) + 'AudioRoute.App.exe') or
    FileExists(AddBackslash(TargetDirectory) + 'app\AudioRoute.App.dll');
  CleanLegacyPreSoundViewPayload := FileExists(AddBackslash(TargetDirectory) + 'AUTO FOLLOW.exe') or
    FileExists(AddBackslash(TargetDirectory) + 'app\AUTO FOLLOW.dll') or
    FileExists(AddBackslash(TargetDirectory) + 'AUTO FOLLOW.lnk') or
    FileExists(AddBackslash(TargetDirectory) + 'SoundView.exe') or
    FileExists(AddBackslash(TargetDirectory) + 'app\SoundView.dll');
end;

procedure MigrateInstallationData;
var
  MigrationArguments: String;
  ResultCode: Integer;
begin
  ExtractTemporaryFile('Migrate-InstallationData.ps1');
  MigrationArguments := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ExpandConstant('{tmp}\Migrate-InstallationData.ps1') + '" -TargetDirectory "' + SelectedDataDirectory + '"';
  if (ExistingDataDirectory <> '') and not SameDirectory(ExistingDataDirectory, SelectedDataDirectory) then
    MigrationArguments := MigrationArguments + ' -SourceDirectory "' + ExistingDataDirectory + '"';
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), MigrationArguments,
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    RaiseException('无法启动安装数据迁移。');
  if ResultCode <> 0 then
    RaiseException('安装数据迁移失败。退出码：' + IntToStr(ResultCode));
end;

function MoveInstallationMarker(const ExistingFileName, NewFileName: String; Flags: LongWord): Integer;
  external 'MoveFileExW@kernel32.dll stdcall';

procedure SaveInstallationMarker(const Lines: TArrayOfString);
var
  TempPath, NewPath, OldPath: String;
begin
  TempPath := GenerateUniqueName(ExpandConstant('{app}'), '.tmp');
  NewPath := ExpandConstant('{app}\{#InstallationMarkerName}');
  OldPath := ExpandConstant('{app}\{#LegacyInstallationMarkerName}');
  try
    if not SaveStringsToUTF8File(TempPath, Lines, False) then
      RaiseException('无法写入安装标记：' + TempPath);
    if MoveInstallationMarker(TempPath, NewPath, MoveFileReplaceExisting or MoveFileWriteThrough) = 0 then
      RaiseException('无法保存安装标记。Windows 错误 ' + IntToStr(DLLGetLastError));
  finally
    DeleteFile(TempPath);
  end;
  if FileExists(OldPath) and not DeleteFile(OldPath) then
    Log('Could not remove the old installation marker: ' + OldPath);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Lines: TArrayOfString;
  Choice: String;
begin
  if CurStep = ssPostInstall then begin
    { Move data after the new binaries are available to read either directory name. }
    if UpgradeExistingInstallation then MigrateInstallationData;
    SetArrayLength(Lines, 5);
    Lines[0] := '[Installation]';
    Lines[1] := 'SchemaVersion=2';
    Lines[2] := 'DataDirectory=data';
    Lines[3] := 'InstanceId=' + FrozenInstanceId;
    if MigrateLegacySettings then Lines[4] := 'MigrateLegacySettings=1' else Lines[4] := 'MigrateLegacySettings=0';
    SaveInstallationMarker(Lines);
    RemovePreviousBrandShortcuts;
    MigrateOwnedStartupCommands;
    if WizardIsTaskSelected('desktopicon') then Choice := '1' else Choice := '0';
    if not RegWriteStringValue(HKCU64, InstanceRegistryRoot + FrozenInstanceId, 'DesktopShortcut', Choice) then
      RaiseException('无法保存本套快捷方式设置。');
  end;
end;

function ShouldRunApplication: Boolean;
var
  Index: Integer;
begin
  Result := True;
  for Index := 1 to ParamCount do
    if CompareText(ParamStr(Index), '/NORUN') = 0 then Result := False;
end;

function InitializeUninstall: Boolean;
var
  ErrorMessage, Schema, DataDirectory, Migration: String;
begin
  { Cache before Inno starts removing registry entries and marker files. }
  ReadMarker(ExpandConstant('{app}'), Schema, DataDirectory, FrozenInstanceId, Migration);
  ErrorMessage := CloseInstalledApplication(ExpandConstant('{app}'));
  Result := ErrorMessage = '';
  if not Result then SuppressibleMsgBox(ErrorMessage, mbError, MB_OK, IDOK);
end;

procedure DeleteOwnedDataTree(const RelativePath: String);
var
  TargetPath, ParentPath, NextParent: String;
  Attributes, ErrorCode: LongWord;
begin
  TargetPath := AddBackslash(NormalizeDirectory(ExpandConstant('{app}'))) + RelativePath;
  { DelTree removes reparse points themselves without following their targets.
    Check every parent as well: a replaced ancestor must never redirect cleanup. }
  ParentPath := RemoveBackslashUnlessRoot(ExtractFileDir(TargetPath));
  while ParentPath <> '' do begin
    Attributes := GetLegacyCleanupFileAttributes(ParentPath);
    ErrorCode := DLLGetLastError;
    if (Attributes = $FFFFFFFF) and (ErrorCode <> 2) and (ErrorCode <> 3) then begin
      Log('ERROR: Could not inspect installation cleanup parent: ' + ParentPath + '; Win32Error=' + IntToStr(ErrorCode));
      RaiseException('无法检查卸载目录权限，已停止以保护数据。Windows 错误 ' + IntToStr(ErrorCode) + '：' + ParentPath);
    end;
    if (Attributes <> $FFFFFFFF) and ((Attributes and $400) <> 0) then begin
      Log('Refusing uninstall data cleanup through a reparse-point parent: ' + ParentPath);
      RaiseException('卸载路径包含目录链接，已停止以保护目录外的数据：' + ParentPath);
    end;
    NextParent := RemoveBackslashUnlessRoot(ExtractFileDir(ParentPath));
    if (NextParent = '') or (CompareText(NextParent, ParentPath) = 0) then Break;
    ParentPath := NextParent;
  end;
  Attributes := GetLegacyCleanupFileAttributes(TargetPath);
  ErrorCode := DLLGetLastError;
  if Attributes = $FFFFFFFF then begin
    if (ErrorCode = 2) or (ErrorCode = 3) then Exit;
    Log('ERROR: Could not inspect installation data/log path: ' + TargetPath + '; Win32Error=' + IntToStr(ErrorCode));
    RaiseException('无法检查本套配置或日志，卸载已停止。Windows 错误 ' + IntToStr(ErrorCode) + '：' + TargetPath);
  end;
  Log('Removing this installation data/log path: ' + TargetPath);
  if not DelTree(TargetPath, (Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0, True, True) then begin
    Log('ERROR: Could not completely remove installation data/log path: ' + TargetPath);
    RaiseException('无法完整删除本套配置、布局或日志。请关闭占用这些文件的程序后重试：' + TargetPath);
  end;
end;

procedure RemoveOwnedStartupEntries;
var
  Names: TArrayOfString;
  Index: Integer;
  Command, ExecutablePath: String;
begin
  ExecutablePath := ExpandConstant('{app}\AudioRoute.App.exe');
  if not RegGetValueNames(HKCU64, RunRegistryKey, Names) then Exit;
  for Index := 0 to GetArrayLength(Names) - 1 do begin
    if RegQueryStringValue(HKCU64, RunRegistryKey, Names[Index], Command) then
      if RunValuePointsTo(Command, ExecutablePath) or
         RunValuePointsTo(Command, ExpandConstant('{app}\AUTO FOLLOW.exe')) or
         RunValuePointsTo(Command, ExpandConstant('{app}\SoundView.exe')) then
        if not RegDeleteValue(HKCU64, RunRegistryKey, Names[Index]) then
          RaiseException('无法删除本套开机启动项。');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RegisteredDirectory: String;
begin
  if CurUninstallStep = usUninstall then begin
    DeleteOwnedDataTree('data');
    DeleteOwnedDataTree('logs');
    DeleteOwnedDataTree('app\AF Media\logs');
    RemoveOwnedStartupEntries;
    if RegQueryStringValue(HKCU64, LegacyInstallerRegistryKey, 'InstallDirectory', RegisteredDirectory) then
      if SameDirectory(RegisteredDirectory, ExpandConstant('{app}')) then
        if not RegDeleteKeyIncludingSubkeys(HKCU64, LegacyInstallerRegistryKey) then
          RaiseException('无法删除本套旧安装登记。');
  end else if CurUninstallStep = usPostUninstall then begin
    RegDeleteKeyIfEmpty(HKCU64, 'Software\AUTO FOLLOW\Instances');
    RegDeleteKeyIfEmpty(HKCU64, 'Software\AUTO FOLLOW\Installer');
    RegDeleteKeyIfEmpty(HKCU64, 'Software\AUTO FOLLOW');
  end;
end;
