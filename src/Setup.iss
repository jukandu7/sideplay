; The setup file for Sideplay, made by build.ps1 -Setup with Inno Setup 6.
#ifndef Version
  #error Run build.ps1 -Setup
#endif

[Setup]
; Never change AppId. Windows uses it to find the installed copy for updates.
AppId={{C2EEF201-7EB2-4980-BD20-E082AE290797}
AppName=Sideplay
AppVersion={#Version}
AppPublisher=Sideplay
AppPublisherURL=https://github.com/jukandu7/sideplay
VersionInfoVersion={#Version}
; For this Windows user only, so no administrator prompt.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Sideplay
DisableDirPage=yes
DisableProgramGroupPage=yes
MinVersion=10.0.19041
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Sideplay closes itself when asked, see PrepareToInstall.
CloseApplications=no
SourceDir=..
OutputDir=bin
OutputBaseFilename=Sideplay-Setup
SetupIconFile=src\Sideplay.ico
UninstallDisplayIcon={app}\Sideplay.exe
WizardStyle=modern

[Files]
Source: "bin\Sideplay.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Sideplay"; Filename: "{app}\Sideplay.exe"

[Run]
Filename: "{app}\Sideplay.exe"; Description: "Open Sideplay"; Flags: nowait postinstall

[Code]
// Closes a running Sideplay so its file can be replaced. Versions before 1.5.0 can't be asked.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  ExtractTemporaryFile('Sideplay.exe');
  if not Exec(ExpandConstant('{tmp}\Sideplay.exe'), '--close', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    Result := 'Sideplay is still open. Right-click its icon near the clock, choose Exit Sideplay, then run this setup again.';
end;

// After the user confirmed and before the program file is deleted: closes Sideplay
// and removes call setup, settings and the log.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
begin
  if (CurUninstallStep <> usUninstall) or not FileExists(ExpandConstant('{app}\Sideplay.exe')) then exit;
  if not Exec(ExpandConstant('{app}\Sideplay.exe'), '--uninstall', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    SuppressibleMsgBox('Sideplay couldn''t remove everything. Some settings or the call setup may still be on this PC.',
      mbInformation, MB_OK, IDOK);
end;
