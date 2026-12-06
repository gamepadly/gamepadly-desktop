; Gamepadly Desktop — Optional Offline Unified Windows x64 Installer (Inno Setup 6)
; Bundles GamepadlyDesktop.exe and optionally invokes the official WHLK-signed
; BSD-2-Clause usbip-win2 installer only when usbip-win2 is not already installed.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#ifndef PublishDir
  #define PublishDir "..\publish\win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\publish"
#endif

[Setup]
AppId={{8E91C73A-2F5B-4B9E-8C24-9A1D72E4F501}
AppName=Gamepadly Desktop
AppVersion={#AppVersion}
AppPublisher=Gamepadly
AppPublisherURL=https://gamepadly.com
AppSupportURL=https://github.com/gamepadly/gamepadly-desktop/issues
DefaultDirName={autopf}\Gamepadly\Desktop
DefaultGroupName=Gamepadly Desktop
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
PrivilegesRequired=admin
OutputDir={#OutputDir}
OutputBaseFilename=GamepadlyDesktop-Setup-v{#AppVersion}-x64
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\GamepadlyDesktop.exe
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[CustomMessages]
english.AutostartTask=Launch minimized to system tray on sign-in
chinesesimplified.AutostartTask=登录 Windows 时最小化到系统托盘启动
english.InstallingUsbipDriver=Installing virtual USB controller driver (usbip-win2)...
chinesesimplified.InstallingUsbipDriver=正在安装虚拟 USB 手柄驱动 (usbip-win2)...

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "{cm:AutostartTask}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\GamepadlyDesktop.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\NOTICE.md"; DestDir: "{app}"; Flags: ignoreversion
#ifdef UsbipInstallerPath
Source: "{#UsbipInstallerPath}"; DestDir: "{tmp}"; DestName: "usbip-win2-setup.exe"; Flags: deleteafterinstall; Check: NeedsUsbipInstall
#endif

[Icons]
Name: "{autoprograms}\Gamepadly Desktop"; Filename: "{app}\GamepadlyDesktop.exe"
Name: "{autodesktop}\Gamepadly Desktop"; Filename: "{app}\GamepadlyDesktop.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "GamepadlyDesktop"; ValueData: """{app}\GamepadlyDesktop.exe"" --minimized"; Flags: uninsdeletevalue; Tasks: autostart

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\GamepadlyDesktop"

[Run]
Filename: "{app}\GamepadlyDesktop.exe"; Description: "{cm:LaunchProgram,Gamepadly Desktop}"; Flags: nowait postinstall skipifsilent; Check: not DriverRebootRequired

[Code]
var
  UsbipExitCode: Integer;
  UsbipRan: Boolean;

function NeedsUsbipInstall(): Boolean;
begin
  Result :=
    (not FileExists(ExpandConstant('{commonpf64}\USBip\usbip.exe'))) and
    (not FileExists(ExpandConstant('{commonpf32}\USBip\usbip.exe')));
end;

function DriverRebootRequired(): Boolean;
begin
  Result := UsbipRan and (UsbipExitCode = 3010);
end;

function NeedRestart(): Boolean;
begin
  Result := DriverRebootRequired();
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  SetupPath: String;
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    UsbipRan := False;
    UsbipExitCode := 0;
    SetupPath := ExpandConstant('{tmp}\usbip-win2-setup.exe');
    if FileExists(SetupPath) and NeedsUsbipInstall() then
    begin
      WizardForm.StatusLabel.Caption := ExpandConstant('{cm:InstallingUsbipDriver}');
      UsbipRan := True;
      if Exec(SetupPath, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      begin
        UsbipExitCode := ResultCode;
      end
      else
      begin
        UsbipExitCode := -1;
      end;
    end;
  end;
end;
