#ifndef MyAppVersion
  #define MyAppVersion "4.8.476"
#endif
#ifndef MyNumericVersion
  #define MyNumericVersion "4.8.475"
#endif
#ifndef MySourceDir
  #define MySourceDir "..\..\windows\app\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64"
#endif
#ifndef MyOutputDir
  #define MyOutputDir "..\..\dist"
#endif
#ifndef MyIconFile
  #define MyIconFile "..\app\Assets\StreamHub.ico"
#endif

[Setup]
AppId={{8E9B3F4A-7F12-4A8D-9C65-3B2D1A8F9012}
AppName=StreamHub
AppVersion={#MyAppVersion}
AppVerName=StreamHub {#MyAppVersion}
VersionInfoVersion={#MyNumericVersion}.0
AppPublisher=WorkerOfArea51
AppPublisherURL=https://github.com/WorkerOfArea51/StreamHub
AppSupportURL=https://github.com/WorkerOfArea51/StreamHub/releases
DefaultDirName={autopf}\StreamHub
DefaultGroupName=StreamHub
AllowNoIcons=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#MyOutputDir}
OutputBaseFilename=StreamHub-Setup-x64
SetupIconFile={#MyIconFile}
UninstallDisplayIcon={app}\StreamHub.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\StreamHub"; Filename: "{app}\StreamHub.exe"
Name: "{group}\{cm:UninstallProgram,StreamHub}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\StreamHub"; Filename: "{app}\StreamHub.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\StreamHub.exe"; Description: "{cm:LaunchProgram,StreamHub}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\StreamHub.exe"; Flags: nowait; Check: ShouldRelaunchAfterUpdate

[Code]
function ShouldRelaunchAfterUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;

procedure CloseRunningStreamHub();
var
  ResultCode: Integer;
begin
  if Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM StreamHub.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    if ResultCode = 0 then
      Sleep(700);
  end;
  if Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM StreamHub.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    if ResultCode = 0 then
      Sleep(250);
  end;
end;

function InitializeSetup(): Boolean;
begin
  if WizardSilent then
    CloseRunningStreamHub();
  Result := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  if CurPageID = wpReady then
    CloseRunningStreamHub();
  Result := True;
end;
