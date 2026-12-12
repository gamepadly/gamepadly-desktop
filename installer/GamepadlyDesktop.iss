; Gamepadly Desktop — Optional Offline Unified Windows x64 Installer (Inno Setup 6)
; Bundles GamepadlyDesktop.exe and optionally invokes the official WHLK-signed
; BSD-2-Clause usbip-win2 installer only when usbip-win2 is not already installed.

#ifndef AppVersion
  #define AppVersion "0.3.2"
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
VersionInfoVersion={#AppVersion}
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
OutputBaseFilename=GamepadlyDesktop-Setup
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
#ifdef HasChineseSimplified
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
#endif
#ifdef HasChineseTraditional
Name: "chinesetraditional"; MessagesFile: "compiler:Languages\ChineseTraditional.isl"
#endif
#ifdef HasJapanese
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
#endif
#ifdef HasKorean
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
#endif
#ifdef HasSpanish
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
#endif
#ifdef HasBrazilianPortuguese
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
#endif
#ifdef HasGerman
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
#endif
#ifdef HasFrench
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
#endif
#ifdef HasRussian
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
#endif

[CustomMessages]
AutostartTask=Launch minimized to system tray on sign-in
InstallingUsbipDriver=Installing virtual USB controller driver (usbip-win2)...
#ifdef HasChineseSimplified
chinesesimplified.AutostartTask=登录 Windows 时最小化到系统托盘启动
chinesesimplified.InstallingUsbipDriver=正在安装虚拟 USB 手柄驱动 (usbip-win2)...
#endif
#ifdef HasChineseTraditional
chinesetraditional.AutostartTask=登入 Windows 時最小化至系統匣啟動
chinesetraditional.InstallingUsbipDriver=正在安裝虛擬 USB 控制器驅動程式 (usbip-win2)...
#endif
#ifdef HasJapanese
japanese.AutostartTask=Windows サインイン時にシステムトレイへ最小化起動
japanese.InstallingUsbipDriver=仮想 USB コントローラードライバー (usbip-win2) をインストールしています...
#endif
#ifdef HasKorean
korean.AutostartTask=Windows 로그인 시 시스템 트레이로 최소화 시작
korean.InstallingUsbipDriver=가상 USB 컨트롤러 드라이버(usbip-win2) 설치 중...
#endif
#ifdef HasSpanish
spanish.AutostartTask=Iniciar minimizado en la bandeja del sistema al iniciar sesión
spanish.InstallingUsbipDriver=Instalando el controlador USB virtual (usbip-win2)...
#endif
#ifdef HasBrazilianPortuguese
brazilianportuguese.AutostartTask=Iniciar minimizado na bandeja do sistema no login
brazilianportuguese.InstallingUsbipDriver=Instalando o driver USB virtual (usbip-win2)...
#endif
#ifdef HasGerman
german.AutostartTask=Bei Anmeldung minimiert im Infobereich starten
german.InstallingUsbipDriver=Virtueller USB-Controller-Treiber (usbip-win2) wird installiert...
#endif
#ifdef HasFrench
french.AutostartTask=Démarrer réduit dans la zone de notification à la session
french.InstallingUsbipDriver=Installation du pilote USB virtuel (usbip-win2)...
#endif
#ifdef HasRussian
russian.AutostartTask=Запускать свёрнутым в трее при входе в Windows
russian.InstallingUsbipDriver=Установка виртуального USB-драйвера (usbip-win2)...
#endif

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
