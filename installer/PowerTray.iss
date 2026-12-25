; Power Tray for Windows — Native Standard-User Windows 11 Installer (Inno Setup 6)
; Zero administrator privileges required (PrivilegesRequired=lowest).
; Registers in Windows Settings -> Apps -> Installed Apps, creates Start Menu shortcut,
; and restores original Windows power/display/GPU/OEM settings cleanly BEFORE uninstalling.
; Cancels uninstall cleanly (leaving files, registry, and recovery journal intact) if restore fails.

#ifndef AppVersion
  #define AppVersion "1.6.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\dist\publish-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist\installer"
#endif

[Setup]
AppId={{7B2E4D1F-9A63-4C84-B1F2-5E90D8A41C73}
AppName=Power Tray for Windows
AppVersion={#AppVersion}
AppVerName=Power Tray for Windows {#AppVersion}
AppPublisher=Power Tray for Windows Contributors
AppPublisherURL=https://github.com/ramamoo3/Power-Tray-for-Windows
AppSupportURL=https://github.com/ramamoo3/Power-Tray-for-Windows/issues
AppUpdatesURL=https://github.com/ramamoo3/Power-Tray-for-Windows/releases
DefaultDirName={localappdata}\Programs\PowerTray
DefaultGroupName=Power Tray for Windows
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=PowerTray-Setup-{#AppVersion}-x64
SetupIconFile=..\assets\branding\powertray-icon.ico
UninstallDisplayIcon={app}\PowerTray.exe
UninstallDisplayName=Power Tray for Windows
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
AppMutex=Local\PowerTray.SingleInstance.{username}
LicenseFile=..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &Desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "startup"; Description: "Start Power Tray minimized in the system tray when Windows starts"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Power Tray for Windows"; Filename: "{app}\PowerTray.exe"; IconFilename: "{app}\PowerTray.exe"; Comment: "Safe Windows Power Manager & Hardware Analytics"
Name: "{autodesktop}\Power Tray for Windows"; Filename: "{app}\PowerTray.exe"; IconFilename: "{app}\PowerTray.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PowerTray"; ValueData: """{app}\PowerTray.exe"" --minimized"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\PowerTray.exe"; Description: "Launch Power Tray for Windows"; Flags: nowait postinstall skipifsilent

[Code]
function HasForceUninstallParam(): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), '/FORCEUNINSTALL') = 0 then
    begin
      Result := True;
      exit;
    end;
  end;
end;

function ConfirmAbandonRestore(const DetailMsg: string): Boolean;
begin
  if UninstallSilent then
  begin
    Result := HasForceUninstallParam();
    if Result then
      Log('WARNING: /FORCEUNINSTALL supplied; abandoning incomplete restore: ' + DetailMsg)
    else
      Log('Uninstall cancelled in silent mode (pass /FORCEUNINSTALL to override): ' + DetailMsg);
    exit;
  end;

  Result := MsgBox(
    DetailMsg + #13#10#13#10 +
    'Click NO (recommended) to cancel uninstall and keep recovery tools intact.' + #13#10 +
    'Click YES to abandon restore and uninstall Power Tray anyway (warning: persistent firmware settings such as a Battery Care charge limit may remain active until reset).',
    mbError, MB_YESNO or MB_DEFBUTTON2) = IDYES;
  if Result then
    Log('WARNING: User chose to abandon incomplete restore and continue uninstall: ' + DetailMsg);
end;

function InitializeUninstall(): Boolean;
var
  CliPath: string;
  ResultCode: Integer;
begin
  Result := False;
  { Kept until uninstaller process exit, including the post-restore removal phase. }
  CreateMutex(ExpandConstant('Local\PowerTray.Removing.{username}'));
  CliPath := ExpandConstant('{app}\PowerTray.Cli.exe');

  if not FileExists(CliPath) then
  begin
    Log('Missing recovery CLI at ' + CliPath);
    Result := ConfirmAbandonRestore(
      'Power Tray cannot verify recovery because PowerTray.Cli.exe is missing:' + #13#10 + CliPath);
    exit;
  end;

  if not Exec(CliPath, 'restore --stop-tray --timeout-seconds 25', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    Log('Failed to launch restore CLI, error ' + IntToStr(ResultCode));
    Result := ConfirmAbandonRestore(
      'Power Tray failed to launch PowerTray.Cli.exe restore (error code ' + IntToStr(ResultCode) + ').');
    exit;
  end;

  if ResultCode <> 0 then
  begin
    Log('Restore CLI returned exit code ' + IntToStr(ResultCode));
    Result := ConfirmAbandonRestore(
      'Power Tray could not complete restoring original settings (exit code ' + IntToStr(ResultCode) + ').' + #13#10 +
      'Run "' + CliPath + '" restore from a terminal to inspect remaining items.');
    exit;
  end;

  Result := True;
end;
