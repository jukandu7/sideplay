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
DisableReadyPage=yes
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

; Windows remembers the shortcut choices for the next setup. Start with Windows is only asked
; the first time. After that the checkbox in Sideplay decides.
[Tasks]
Name: "desktop"; Description: "Add a desktop shortcut"
Name: "startmenu"; Description: "Add to the Start menu"
Name: "startup"; Description: "Start with Windows"; Check: IsFirstInstall

[InstallDelete]
Type: files; Name: "{autodesktop}\Sideplay.lnk"; Tasks: not desktop
Type: files; Name: "{autoprograms}\Sideplay.lnk"; Tasks: not startmenu

[Files]
Source: "bin\Sideplay.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autodesktop}\Sideplay"; Filename: "{app}\Sideplay.exe"; Tasks: desktop
Name: "{autoprograms}\Sideplay"; Filename: "{app}\Sideplay.exe"; Tasks: startmenu

[Run]
Filename: "{app}\Sideplay.exe"; Description: "Open Sideplay"; Flags: nowait postinstall

[Code]
const
  ShowName = 'Local\Sideplay.Show.209C7FF8';
  ExitName = 'Local\Sideplay.Exit.209C7FF8';

var
  FirstInstall: Boolean;

function InitializeSetup(): Boolean;
begin
  // Noted before anything is copied. The folder is the same as DefaultDirName.
  FirstInstall := not FileExists(ExpandConstant('{localappdata}\Programs\Sideplay\Sideplay.exe'));
  Result := True;
end;

function IsFirstInstall(): Boolean;
begin
  Result := FirstInstall;
end;

function OpenEvent(Access: Cardinal; Inherit: Integer; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Integer;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall';

// A running Sideplay holds the first event and exits on the second. The names are the same in Program.cs and Installed.cs.
function IsRunning(): Boolean;
var
  Handle: THandle;
begin
  Handle := OpenEvent($100000, 0, ShowName);
  Result := Handle <> 0;
  if Result then CloseHandle(Handle);
end;

// Closes a running Sideplay so its file can be replaced. Versions before 1.5.0 can't be asked.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Handle: THandle;
  Looks: Integer;
begin
  Result := '';
  if not IsRunning() then exit;
  Handle := OpenEvent($0002, 0, ExitName);
  if Handle <> 0 then
  begin
    SetEvent(Handle);
    CloseHandle(Handle);
    Looks := 0;
    while IsRunning() and (Looks < 120) do
    begin
      Sleep(100);
      Looks := Looks + 1;
    end;
  end;
  if IsRunning() then
    Result := 'Sideplay is still open. Right-click its icon near the clock, choose Exit Sideplay, then run this setup again.';
end;

// First time: sets Start with Windows as chosen. Later: keeps what Sideplay's own checkbox says.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Startup: String;
begin
  if CurStep <> ssPostInstall then exit;
  Startup := 'keep';
  if FirstInstall then
    if WizardIsTaskSelected('startup') then Startup := 'on' else Startup := 'off';
  Exec(ExpandConstant('{app}\Sideplay.exe'), '--installed ' + Startup, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// After the user confirmed and before any file is deleted: closes Sideplay and removes its call setup and settings.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
begin
  if (CurUninstallStep <> usUninstall) or not FileExists(ExpandConstant('{app}\Sideplay.exe')) then exit;
  if not Exec(ExpandConstant('{app}\Sideplay.exe'), '--uninstall', '', SW_HIDE, ewWaitUntilTerminated, Code) then Code := 2;
  if Code = 1 then
  begin
    SuppressibleMsgBox('Sideplay is still open. Right-click its icon near the clock, choose Exit Sideplay, then uninstall again.',
      mbError, MB_OK, IDOK);
    Abort;
  end;
  if Code <> 0 then
    SuppressibleMsgBox('Sideplay couldn''t remove everything. Some settings or the call setup may still be on this PC.',
      mbInformation, MB_OK, IDOK);
end;
