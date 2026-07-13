#ifndef AppVersion
  #define AppVersion "0.1.0-beta.2"
#endif
#ifndef AppNumericVersion
  #define AppNumericVersion "0.1.0.2"
#endif

#define AppName "Input Completer"
#define AppPublisher "Input Completer contributors"
#define SourceRoot "..\artifacts\publish\win-x64"
#define ReleaseRoot "..\artifacts\release"

[Setup]
AppId={{8C325970-F956-4E5F-81ED-1FD216B0868D}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\InputCompleter
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#ReleaseRoot}
OutputBaseFilename=InputCompleter-{#AppVersion}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\icon.ico
WizardSmallImageFile=..\icon-256.png
UninstallDisplayIcon={app}\InputCompleter.App.exe
VersionInfoVersion={#AppNumericVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} per-user installer
VersionInfoProductName={#AppName}

[Languages]
Name: "chinesesimp"; MessagesFile: "languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
english.PurgeUserDataPrompt=Also delete downloaded models, settings, logs, and all Input Completer provider credentials for this Windows user?
chinesesimp.PurgeUserDataPrompt=是否同时删除此 Windows 用户的已下载模型、设置、日志和全部 Input Completer provider 凭据？

[Files]
Source: "{#SourceRoot}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\InputCompleter.App.exe"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\InputCompleter.App.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "InputCompleter"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\InputCompleter.App.exe"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
var PurgeUserData: Boolean;

function PurgeRequestedOnCommandLine(): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
  begin
    if CompareText(ParamStr(Index), '/PURGEUSERDATA') = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

procedure InitializeUninstallProgressForm();
begin
  if PurgeRequestedOnCommandLine() then
    PurgeUserData := True
  else if UninstallSilent then
    PurgeUserData := False
  else
    PurgeUserData := MsgBox(ExpandConstant('{cm:PurgeUserDataPrompt}'),
      mbConfirmation, MB_YESNO) = IDYES;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  AppExecutable: String;
begin
  if CurUninstallStep <> usUninstall then
    Exit;

  AppExecutable := ExpandConstant('{app}\InputCompleter.App.exe');
  if not FileExists(AppExecutable) then
    Exit;

  Exec(AppExecutable, '--shutdown', '', SW_HIDE,
    ewWaitUntilTerminated, ResultCode);
  if PurgeUserData then
    Exec(AppExecutable, '--purge-user-data', '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode);
end;
