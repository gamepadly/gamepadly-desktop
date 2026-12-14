; Gamepadly Desktop — Optional Offline Unified Windows x64 Installer (Inno Setup 6)
; Bundles GamepadlyDesktop.exe and optionally invokes the official WHLK-signed
; BSD-2-Clause usbip-win2 installer only when usbip-win2 is not already installed.

#ifndef AppVersion
  #define AppVersion "0.4.0"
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
Name: "{autoprograms}\Gamepadly Desktop"; Filename: "{app}\GamepadlyDesktop.exe"; AppUserModelID: "Gamepadly.Desktop"
Name: "{autodesktop}\Gamepadly Desktop"; Filename: "{app}\GamepadlyDesktop.exe"; AppUserModelID: "Gamepadly.Desktop"; Tasks: desktopicon

[InstallDelete]
Type: files; Name: "{localappdata}\Gamepadly\Desktop\GamepadlyDesktop.exe"; Check: ShouldCleanLegacyStandalone

[Registry]
Root: HKCU; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "GamepadlyDesktop"; ValueData: """{app}\GamepadlyDesktop.exe"" --minimized"; Flags: uninsdeletevalue; Tasks: autostart

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\GamepadlyDesktop"

[Run]
Filename: "{app}\GamepadlyDesktop.exe"; Description: "{cm:LaunchProgram,Gamepadly Desktop}"; Flags: nowait postinstall skipifsilent; Check: not DriverRebootRequired

[Code]
const
  EVENT_MODIFY_STATE = $0002;

function Win32OpenEvent(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function Win32SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function Win32CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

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

function ShouldCleanLegacyStandalone(): Boolean;
begin
  Result :=
    CompareText(
      RemoveBackslashUnlessRoot(ExpandConstant('{localappdata}\Gamepadly\Desktop')),
      RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) <> 0;
end;

procedure RequestRunningDesktopShutdown();
var
  EventHandle: THandle;
  Attempt: Integer;
begin
  EventHandle := Win32OpenEvent(EVENT_MODIFY_STATE, False, 'Local\Gamepadly.Desktop.Shutdown');
  if EventHandle = 0 then
    Exit;

  try
    Win32SetEvent(EventHandle);
  finally
    Win32CloseHandle(EventHandle);
  end;

  // Wait up to 6.0s (matching the 5s USB/IP detach budget + buffer) for clean hardware teardown.
  for Attempt := 1 to 30 do
  begin
    Sleep(200);
    EventHandle := Win32OpenEvent(EVENT_MODIFY_STATE, False, 'Local\Gamepadly.Desktop.Shutdown');
    if EventHandle = 0 then
    begin
      // Allow WPF/CLR to finish releasing its executable file lock after closing the IPC event handle.
      Sleep(400);
      Break;
    end;
    Win32CloseHandle(EventHandle);
  end;
end;

procedure CleanupLegacyStandaloneInstall();
var
  LegacyDir: String;
  LegacyExe: String;
  InstalledDir: String;
  InstalledExe: String;
  UserProgramsDir: String;
  AutoProgramsDir: String;
  UserShortcut: String;
  ExistingRun: String;
  FindRec: TFindRec;
  Attempt: Integer;
begin
  InstalledDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  InstalledExe := AddBackslash(InstalledDir) + 'GamepadlyDesktop.exe';
  LegacyDir := RemoveBackslashUnlessRoot(ExpandConstant('{localappdata}\Gamepadly\Desktop'));
  LegacyExe := AddBackslash(LegacyDir) + 'GamepadlyDesktop.exe';

  // Remove parallel %LocalAppData%\Gamepadly\Desktop standalone copy so only one tray path remains.
  if CompareText(LegacyDir, InstalledDir) <> 0 then
  begin
    if FileExists(LegacyExe) then
    begin
      for Attempt := 1 to 10 do
      begin
        if DeleteFile(LegacyExe) then
          Break;
        Sleep(200);
      end;
    end;

    if FileExists(LegacyExe + '.new') then
      DeleteFile(LegacyExe + '.new');

    if FindFirst(AddBackslash(LegacyDir) + 'GamepadlyDesktop.exe.old*', FindRec) then
    begin
      try
        repeat
          if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
            DeleteFile(AddBackslash(LegacyDir) + FindRec.Name);
        until not FindNext(FindRec);
      finally
        FindClose(FindRec);
      end;
    end;

    // RemoveDir only deletes empty directories (never touches %LocalAppData%\Gamepadly\Link).
    if DirExists(LegacyDir) then
      RemoveDir(LegacyDir);
    if DirExists(ExpandConstant('{localappdata}\Gamepadly')) then
      RemoveDir(ExpandConstant('{localappdata}\Gamepadly'));
  end;

  // Remove duplicate per-user Start Menu shortcut created by standalone mode when installing system-wide.
  UserProgramsDir := RemoveBackslashUnlessRoot(ExpandConstant('{userprograms}'));
  AutoProgramsDir := RemoveBackslashUnlessRoot(ExpandConstant('{autoprograms}'));
  if CompareText(UserProgramsDir, AutoProgramsDir) <> 0 then
  begin
    UserShortcut := AddBackslash(UserProgramsDir) + 'Gamepadly Desktop.lnk';
    if FileExists(UserShortcut) then
      DeleteFile(UserShortcut);
  end;

  // If the user previously enabled autostart from the standalone copy, repoint it to the installed EXE.
  if RegQueryStringValue(HKCU, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'GamepadlyDesktop', ExistingRun) then
  begin
    if Pos(AnsiLowercase(LegacyExe), AnsiLowercase(ExistingRun)) > 0 then
    begin
      RegWriteStringValue(
        HKCU,
        'SOFTWARE\Microsoft\Windows\CurrentVersion\Run',
        'GamepadlyDesktop',
        '"' + InstalledExe + '" --minimized');
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  InstalledExe: String;
  ExistingRun: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    InstalledExe := AddBackslash(RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) + 'GamepadlyDesktop.exe';
    if RegQueryStringValue(HKCU, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'GamepadlyDesktop', ExistingRun) then
    begin
      if Pos(AnsiLowercase(InstalledExe), AnsiLowercase(ExistingRun)) > 0 then
      begin
        RegDeleteValue(HKCU, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'GamepadlyDesktop');
      end;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  // Ask any running installed or standalone GamepadlyDesktop instance to detach virtual hardware
  // and exit cleanly before Inno Setup touches binaries or cleans up legacy standalone files.
  RequestRunningDesktopShutdown();
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  SetupPath: String;
  ResultCode: Integer;
  CommonShortcutPath: String;
  HadCommonShortcut: Boolean;
begin
  if CurStep = ssPostInstall then
  begin
    CleanupLegacyStandaloneInstall();

    UsbipRan := False;
    UsbipExitCode := 0;
    SetupPath := ExpandConstant('{tmp}\usbip-win2-setup.exe');
    if FileExists(SetupPath) and NeedsUsbipInstall() then
    begin
      WizardForm.StatusLabel.Caption := ExpandConstant('{cm:InstallingUsbipDriver}');
      CommonShortcutPath := ExpandConstant('{commondesktop}\USBip.lnk');
      HadCommonShortcut := FileExists(CommonShortcutPath);
      UsbipRan := True;
      if Exec(SetupPath, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /MERGETASKS="!desktopicon"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      begin
        UsbipExitCode := ResultCode;
        if (not HadCommonShortcut) and FileExists(CommonShortcutPath) then
        begin
          DeleteFile(CommonShortcutPath);
        end;
      end
      else
      begin
        UsbipExitCode := -1;
      end;
    end;
  end;
end;
