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
WizardStyle=modern dark hidebevels
WizardSizePercent=100

[Messages]
SetupWindowTitle=Sideplay setup
WizardSelectTasks=Install Sideplay
WizardPreparing=Sideplay is still open
CannotContinue=Then click Back and try again.
WizardInstalling=Installing Sideplay
FinishedHeadingLabel=Sideplay is installed

; Windows remembers the shortcut choices for the next setup. Start with Windows is only asked
; the first time. After that the checkbox in Sideplay decides.
[Tasks]
Name: "desktop"; Description: "Add a desktop shortcut"
Name: "startmenu"; Description: "Add to the Start menu"
Name: "startup"; Description: "Start with Windows"; Check: IsFirstInstall
Name: "oldcopy"; Description: "{code:OldCopyText}"; Check: HasOldCopy; Flags: unchecked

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
  CallName = 'Local\Sideplay.Call.209C7FF8';

var
  FirstInstall, OldPin, OldLeft: Boolean;
  OldCopies: TStringList;

// Short names too, because Windows can spell one path in two ways.
function IsInstalledCopy(Path: String): Boolean;
var
  Installed: String;
begin
  Installed := ExpandConstant('{localappdata}\Programs\Sideplay\Sideplay.exe');
  Result := (CompareText(Path, Installed) = 0) or (CompareText(GetShortName(Path), GetShortName(Installed)) = 0);
end;

// Notes a loose copy from before the setup existed. Only a Sideplay.exe that Windows starts or that is pinned counts.
function AddOldCopy(Path: String): Boolean;
begin
  Result := (CompareText(ExtractFileName(Path), 'Sideplay.exe') = 0) and
    FileExists(Path) and not IsInstalledCopy(Path);
  if Result and (OldCopies.IndexOf(Path) < 0) then OldCopies.Add(Path);
end;

procedure FindOldCopies();
var
  Entry, Pins, Target: String;
  Found: TFindRec;
  Shell, Link: Variant;
begin
  OldCopies := TStringList.Create;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Sideplay', Entry) and (Copy(Entry, 1, 1) = '"') then
  begin
    Delete(Entry, 1, 1);
    AddOldCopy(Copy(Entry, 1, Pos('"', Entry) - 1));
  end;
  Pins := ExpandConstant('{userappdata}\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\');
  if not FindFirst(Pins + '*.lnk', Found) then exit;
  try
    repeat
      // A pin that can't be read is skipped.
      try
        Shell := CreateOleObject('WScript.Shell');
        Link := Shell.CreateShortcut(Pins + Found.Name);
        Target := Link.TargetPath;
        if AddOldCopy(Target) then OldPin := True;
      except
        Log('A pin was not read. ' + GetExceptionMessage);
      end;
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

function HasOldCopy(): Boolean;
begin
  Result := OldCopies.Count > 0;
end;

// Names the folder, so it is clear which file goes.
function OldCopyText(Param: String): String;
begin
  if OldCopies.Count = 1 then
  begin
    Result := ExtractFileName(ExtractFileDir(OldCopies[0]));
    if Result = '' then Result := ExtractFileDrive(OldCopies[0]);
    if Length(Result) > 24 then Result := Copy(Result, 1, 22) + '...';
    Result := 'Delete the old Sideplay.exe in ' + Result;
  end
  else
    Result := 'Delete ' + IntToStr(OldCopies.Count) + ' old copies of Sideplay.exe';
end;

function InitializeSetup(): Boolean;
begin
  FindOldCopies();
  // Noted before anything is copied. The folder is the same as DefaultDirName.
  FirstInstall := not FileExists(ExpandConstant('{localappdata}\Programs\Sideplay\Sideplay.exe'));
  Result := True;
end;

function IsFirstInstall(): Boolean;
begin
  Result := FirstInstall;
end;

// One small window: a heading, the choices and two buttons, all on the same left edge.
procedure InitializeWizard();
var
  Wide, High, Edge, Inner: Integer;
begin
  Wide := ScaleX(380);
  High := ScaleY(208);
  if HasOldCopy() then High := High + ScaleY(24);
  Edge := ScaleX(24);
  Inner := Wide - 2 * Edge;
  with WizardForm do
  begin
    ClientWidth := Wide;
    ClientHeight := High;
    CancelButton.Left := Wide - Edge - CancelButton.Width;
    NextButton.Left := CancelButton.Left - ScaleX(10) - NextButton.Width;
    CancelButton.Top := High - ScaleY(18) - CancelButton.Height;
    NextButton.Top := CancelButton.Top;
    BackButton.Top := CancelButton.Top;
    BackButton.Left := NextButton.Left - ScaleX(10) - BackButton.Width;
    OuterNotebook.SetBounds(0, 0, Wide, CancelButton.Top - ScaleY(8));
    MainPanel.SetBounds(0, 0, Wide, ScaleY(62));
    WizardSmallBitmapImage.Visible := False;
    PageDescriptionLabel.Visible := False;
    PageNameLabel.Font.Size := 15;
    PageNameLabel.SetBounds(Edge, ScaleY(20), Inner, ScaleY(30));
    InnerNotebook.SetBounds(Edge - ScaleX(2), ScaleY(66), Inner + ScaleX(2), OuterNotebook.Height - ScaleY(66));
    SelectTasksLabel.Visible := False;
    TasksList.SetBounds(0, 0, InnerNotebook.Width, InnerNotebook.Height);
    FilenameLabel.Visible := False;
    StatusLabel.Visible := False;
    ProgressGauge.SetBounds(ScaleX(2), ScaleY(14), Inner, ScaleY(10));
    WizardBitmapImage2.Visible := False;
    FinishedLabel.Visible := False;
    FinishedHeadingLabel.Font.Size := 15;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  with WizardForm do
    if CurPageID = wpSelectTasks then
    begin
      // Deleting is asked anew each time, also when it was chosen before.
      WizardSelectTasks('!oldcopy');
      NextButton.Caption := 'Install';
      if not FirstInstall then
      begin
        PageNameLabel.Caption := 'Update Sideplay';
        NextButton.Caption := 'Update';
      end;
    end
    else if CurPageID = wpFinished then
    begin
      // Inno places these again when the page opens.
      FinishedHeadingLabel.SetBounds(ScaleX(24), ScaleY(20), ClientWidth - ScaleX(48), ScaleY(30));
      RunList.SetBounds(ScaleX(22), ScaleY(66), ClientWidth - ScaleX(46), ScaleY(40));
      NextButton.Left := CancelButton.Left;
      if OldPin or OldLeft then
      begin
        if OldLeft then
          FinishedLabel.Caption := 'The old Sideplay.exe couldn''t be deleted. Delete it yourself.'
        else
          FinishedLabel.Caption := 'Your taskbar still has the old Sideplay. Unpin it, then pin the new one.';
        FinishedLabel.SetBounds(ScaleX(24), ScaleY(112), ClientWidth - ScaleX(48), ScaleY(40));
        FinishedLabel.Visible := True;
      end;
    end;
end;

function OpenEvent(Access: Cardinal; Inherit: Integer; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Integer;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';

// Sideplay sets this event while a call plays on this PC. Versions before 1.5.1 don't have it.
function OnCall(): Boolean;
var
  Handle: THandle;
begin
  Handle := OpenEvent($100000, 0, CallName);
  Result := Handle <> 0;
  if not Result then exit;
  Result := WaitForSingleObject(Handle, 0) = 0;
  CloseHandle(Handle);
end;

// True when no call would be cut off, or when the user goes on anyway.
function CallMayEnd(): Boolean;
begin
  Result := True;
  if OnCall() then
    Result := SuppressibleMsgBox('A call is playing on this PC. This closes Sideplay, so you will stop hearing the call here.' + #13#10#13#10 + 'Continue anyway?',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := (CurPageID <> wpSelectTasks) or CallMayEnd();
end;

function InitializeUninstall(): Boolean;
begin
  Result := CallMayEnd();
end;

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
    Result := 'Right-click the Sideplay icon near the clock and choose Exit Sideplay.';
end;

// First time: sets Start with Windows as chosen. Later: keeps what Sideplay's own checkbox says.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Code, I: Integer;
  Startup: String;
  Done: Boolean;
begin
  if CurStep <> ssPostInstall then exit;
  Startup := 'keep';
  if FirstInstall then
    if WizardIsTaskSelected('startup') then Startup := 'on' else Startup := 'off';
  Done := Exec(ExpandConstant('{app}\Sideplay.exe'), '--installed ' + Startup, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  // The old copy only goes when the user saw the choice and the new one works.
  if WizardSilent() or not WizardIsTaskSelected('oldcopy') then exit;
  for I := 0 to OldCopies.Count - 1 do
    if not Done or not FileExists(ExpandConstant('{app}\Sideplay.exe')) or IsInstalledCopy(OldCopies[I]) or not DeleteFile(OldCopies[I]) then OldLeft := True;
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
