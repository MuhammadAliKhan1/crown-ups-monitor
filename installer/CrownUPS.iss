; Inno Setup script for Crown UPS Monitor.
; Built by build.ps1:  ISCC /DAppVersion=1.0.0 installer\CrownUPS.iss

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\build\app"
#endif
#define AppName "Crown UPS Monitor"
#define AppExe "CrownUPS.exe"
#define ServiceExe "CrownUpsService.exe"

[Setup]
AppId={{6C5B6D2E-8A4F-4C1B-9E7D-3F2A1B0C9D8E}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Crown UPS Monitor contributors
AppComments=Open-source monitor and automatic shutdown for Crown (Megatec protocol) UPSes. Not affiliated with Crown Micro.
DefaultDirName={autopf}\Crown UPS Monitor
DefaultGroupName=Crown UPS Monitor
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=CrownUPS-Setup-{#AppVersion}
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
LicenseFile=..\LICENSE
CloseApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}

[Tasks]
Name: "startup"; Description: "Start {#AppName} when I sign in (minimized to the tray)"; GroupDescription: "Options:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Options:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; 1.0.x - 1.1.2 placed the shortcut at the top of the Start menu; it now lives in a folder with the uninstaller.
Type: files; Name: "{autoprograms}\{#AppName}.lnk"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#ServiceExe}"; Parameters: "--install"; StatusMsg: "Installing the UPS monitoring service..."; Flags: runhidden waituntilterminated
; "Start when I sign in" is a per-user setting, so the app writes it itself, running as the signed-in user. Writing HKCU
; from this elevated installer would put it under the administrator account that approved the install, if that is another account.
Filename: "{app}\{#AppExe}"; Parameters: "--set-startup on"; StatusMsg: "Setting up start at sign-in..."; Tasks: startup; Flags: runasoriginaluser runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; Description: "Open {#AppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\{#ServiceExe}"; Parameters: "--uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"

[Code]
procedure StopRunningCopies();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop CrownUPS', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(2500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningCopies();
  Result := '';
end;

function WebView2Installed(): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
            and (Version <> '') and (Version <> '0.0.0.0');
  if not Result then
    Result := RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
              and (Version <> '') and (Version <> '0.0.0.0');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and (not WizardSilent()) and (not WebView2Installed()) then
    MsgBox('The dashboard window needs the Microsoft Edge WebView2 Runtime, which was not found on this PC.' + #13#10#13#10 +
           'UPS protection and automatic shutdown work without it. To see the dashboard, install WebView2 from:' + #13#10 +
           'https://developer.microsoft.com/microsoft-edge/webview2/', mbInformation, MB_OK);
end;

function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // Remove the start-at-sign-in entry of the account running the uninstaller. An entry left in another
  // account only points to a file that no longer exists, which Windows ignores.
  if CurUninstallStep = usUninstall then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'CrownUPS');
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent()) then
    if MsgBox('Also delete the UPS history, event log and settings?' + #13#10 + ExpandConstant('{commonappdata}\CrownUPS'),
              mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{commonappdata}\CrownUPS'), True, True, True);
end;
