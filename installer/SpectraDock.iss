; SpectraDock installer (Inno Setup 6). Formerly Nexus Dock.
; Built by the GitHub workflow:  ISCC /DAppVersion=40.2.3 /DSourceDir=..\dist installer\SpectraDock.iss
; Installs for the current Windows account only (no admin needed), so the dock's own updater can keep
; replacing SpectraDock.exe in place.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist"
#endif

#define AppName "SpectraDock"
#define AppExe "SpectraDock.exe"
#define AppUrl "https://github.com/jmmcglothin-byte/SpectraDock"

[Setup]
; Never change AppId: it's how Windows recognises updates and the uninstaller across versions (and a rename).
AppId={{8F3C2A51-6B7D-4E9A-9C21-5D4E7A1B3C90}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
; Installs to the new folder even over a Nexus Dock install (the old folder is cleaned up below).
UsePreviousAppDir=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\dist
OutputBaseFilename=SpectraDockSetup
SetupIconFile=..\src\SpectraDock\Assets\SpectraDock.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardImageFile=wizard.bmp,wizard@2x.bmp
WizardSmallImageFile=wizard-small.bmp,wizard-small@2x.bmp
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=no
RestartApplications=no

[Messages]
WelcomeLabel2=This will install [name/ver] on your computer.%n%nIf SpectraDock (or Nexus Dock) is running, it will be closed first and your taskbar put back. Your settings are kept.
FinishedLabel=SpectraDock is installed. It updates itself from now on.

[Tasks]
Name: "startup"; Description: "Start SpectraDock when I sign in to Windows"; GroupDescription: "Options:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Options:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\NexusDock.js"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "The dock for gaming PCs: live temps, app lists and SignalRGB lighting"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; The same value the dock's own "Start with Windows" setting uses, so the two stay in step.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\{#AppExe}"""; Tasks: startup; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "{#AppName}"; Flags: deletevalue; Tasks: not startup
; The entry from before the rename.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "NexusDock"; Flags: deletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start SpectraDock now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Close the dock properly (taskbar back, sensor helper stopped) before its files are removed.
Filename: "{app}\{#AppExe}"; Parameters: "--quit"; Flags: runhidden waituntilterminated; RunOnceId: "QuitDock"

[InstallDelete]
; From before the rename: the old program folder and shortcuts (settings move over by themselves).
Type: filesandordirs; Name: "{localappdata}\Programs\Nexus Dock"
Type: files; Name: "{autoprograms}\Nexus Dock.lnk"
Type: files; Name: "{autodesktop}\Nexus Dock.lnk"
Type: files; Name: "{app}\NexusDock.exe"

[UninstallDelete]
; Left over by the self-updater.
Type: files; Name: "{app}\SpectraDock.old.exe"
Type: files; Name: "{app}\NexusDock.old.exe"
Type: files; Name: "{app}\NexusDock.exe"
Type: dirifempty; Name: "{app}"

[Code]
const
  SensorTask = 'NexusDockSensors';   // versions before the helper became a service
  SensorService = 'SYSTEM\CurrentControlSet\Services\SpectraDockSensors';

// Before installing: ask a running dock (wherever it runs from) to close the normal way.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  ExtractTemporaryFile('{#AppExe}');
  Exec(ExpandConstant('{tmp}\{#AppExe}'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function TaskExists(): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\schtasks.exe'), '/Query /TN ' + SensorTask, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  SettingsDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    // The temperature helper was installed with admin rights, so removing it asks for them once.
    if RegKeyExists(HKLM64, SensorService) or TaskExists() then
      ShellExec('runas', ExpandConstant('{app}\{#AppExe}'), '--remove-helper', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    SettingsDir := ExpandConstant('{userappdata}\SpectraDock');
    if DirExists(SettingsDir) and not UninstallSilent() then
      if MsgBox('Also remove your SpectraDock settings (your app lists, layout and look)?' + #13#10#13#10 +
                'Choose No to keep them in case you install it again.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(SettingsDir, True, True, True);
        DelTree(ExpandConstant('{userappdata}\NexusDock'), True, True, True);
      end;
  end;
end;
