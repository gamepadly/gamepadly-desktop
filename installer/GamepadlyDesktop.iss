; Gamepadly Desktop — Optional Offline Unified Windows x64 Installer (Inno Setup 6)
; Bundles GamepadlyDesktop.exe and optionally invokes the official WHLK-signed
; BSD-2-Clause usbip-win2 installer only when usbip-win2 is not already installed.

#ifndef AppVersion
  #define AppVersion "0.6.1"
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
UsbipInstallFailed=Could not install usbip-win2 (%1). Check the driver installation and try again.
UsbipIncomplete=USBip is incomplete. Repair its command-line tool and virtual USB controller, then try again.
#ifdef HasChineseSimplified
chinesesimplified.AutostartTask=登录 Windows 时最小化到系统托盘启动
chinesesimplified.InstallingUsbipDriver=正在安装虚拟 USB 手柄驱动 (usbip-win2)...
chinesesimplified.UsbipInstallFailed=无法安装 usbip-win2（%1）。请检查驱动安装情况后重试。
chinesesimplified.UsbipIncomplete=USBip 安装不完整。请修复命令行工具和虚拟 USB 控制器后重试。
#endif
#ifdef HasChineseTraditional
chinesetraditional.AutostartTask=登入 Windows 時最小化至系統匣啟動
chinesetraditional.InstallingUsbipDriver=正在安裝虛擬 USB 控制器驅動程式 (usbip-win2)...
chinesetraditional.UsbipInstallFailed=無法安裝 usbip-win2（%1）。請檢查驅動程式安裝狀態後再試一次。
chinesetraditional.UsbipIncomplete=USBip 安裝不完整。請修復命令列工具和虛擬 USB 控制器後再試一次。
#endif
#ifdef HasJapanese
japanese.AutostartTask=Windows サインイン時にシステムトレイへ最小化起動
japanese.InstallingUsbipDriver=仮想 USB コントローラードライバー (usbip-win2) をインストールしています...
japanese.UsbipInstallFailed=usbip-win2 をインストールできませんでした（%1）。ドライバーの状態を確認してから、もう一度お試しください。
japanese.UsbipIncomplete=USBip のインストールが不完全です。コマンドラインツールと仮想 USB コントローラーを修復してから、もう一度お試しください。
#endif
#ifdef HasKorean
korean.AutostartTask=Windows 로그인 시 시스템 트레이로 최소화 시작
korean.InstallingUsbipDriver=가상 USB 컨트롤러 드라이버(usbip-win2) 설치 중...
korean.UsbipInstallFailed=usbip-win2를 설치할 수 없습니다(%1). 드라이버 설치 상태를 확인하고 다시 시도하세요.
korean.UsbipIncomplete=USBip 설치가 완료되지 않았습니다. 명령줄 도구와 가상 USB 컨트롤러를 복구한 후 다시 시도하세요.
#endif
#ifdef HasSpanish
spanish.AutostartTask=Iniciar minimizado en la bandeja del sistema al iniciar sesión
spanish.InstallingUsbipDriver=Instalando el controlador USB virtual (usbip-win2)...
spanish.UsbipInstallFailed=No se pudo instalar usbip-win2 (%1). Comprueba la instalación del controlador e inténtalo de nuevo.
spanish.UsbipIncomplete=La instalación de USBip está incompleta. Repara la herramienta de línea de comandos y el controlador USB virtual e inténtalo de nuevo.
#endif
#ifdef HasBrazilianPortuguese
brazilianportuguese.AutostartTask=Iniciar minimizado na bandeja do sistema no login
brazilianportuguese.InstallingUsbipDriver=Instalando o driver USB virtual (usbip-win2)...
brazilianportuguese.UsbipInstallFailed=Não foi possível instalar o usbip-win2 (%1). Verifique a instalação do driver e tente novamente.
brazilianportuguese.UsbipIncomplete=A instalação do USBip está incompleta. Repare a ferramenta de linha de comando e o controlador USB virtual e tente novamente.
#endif
#ifdef HasGerman
german.AutostartTask=Bei Anmeldung minimiert im Infobereich starten
german.InstallingUsbipDriver=Virtueller USB-Controller-Treiber (usbip-win2) wird installiert...
german.UsbipInstallFailed=usbip-win2 konnte nicht installiert werden (%1). Prüfen Sie die Treiberinstallation und versuchen Sie es erneut.
german.UsbipIncomplete=USBip ist unvollständig installiert. Reparieren Sie das Befehlszeilentool und den virtuellen USB-Controller und versuchen Sie es erneut.
#endif
#ifdef HasFrench
french.AutostartTask=Démarrer réduit dans la zone de notification à la session
french.InstallingUsbipDriver=Installation du pilote USB virtuel (usbip-win2)...
french.UsbipInstallFailed=Impossible d’installer usbip-win2 (%1). Vérifiez l’installation du pilote et réessayez.
french.UsbipIncomplete=L’installation d’USBip est incomplète. Réparez l’outil en ligne de commande et le contrôleur USB virtuel, puis réessayez.
#endif
#ifdef HasRussian
russian.AutostartTask=Запускать свёрнутым в трее при входе в Windows
russian.InstallingUsbipDriver=Установка виртуального USB-драйвера (usbip-win2)...
russian.UsbipInstallFailed=Не удалось установить usbip-win2 (%1). Проверьте установку драйвера и повторите попытку.
russian.UsbipIncomplete=USBip установлен не полностью. Восстановите утилиту командной строки и виртуальный USB-контроллер и повторите попытку.
#endif

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "{cm:AutostartTask}"; Flags: unchecked

[Files]
#ifdef UsbipInstallerPath
; Extract this prerequisite before replacing any application files in the solid archive.
Source: "{#UsbipInstallerPath}"; DestName: "usbip-win2-setup.exe"; Flags: dontcopy
#endif
Source: "{#PublishDir}\GamepadlyDesktop.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\NOTICE.md"; DestDir: "{app}"; Flags: ignoreversion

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
  UsbipUninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{199505b0-b93d-4521-a8c7-897818e0205a}_is1';

function Win32OpenEvent(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function Win32SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function Win32CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

var
  UsbipRebootPending: Boolean;

function DriverRebootRequired(): Boolean;
begin
  Result := UsbipRebootPending;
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
    // Stop the tray instance before removing its executable, settings and open log.
    RequestRunningDesktopShutdown();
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

#ifdef UsbipInstallerPath
function UsbipCliPresent(): Boolean;
var
  InstallDir: String;
begin
  Result :=
    FileExists(ExpandConstant('{commonpf64}\USBip\usbip.exe')) or
    FileExists(ExpandConstant('{commonpf32}\USBip\usbip.exe'));
  if not Result and RegQueryStringValue(HKLM, UsbipUninstallKey, 'InstallLocation', InstallDir) then
  begin
    InstallDir := RemoveQuotes(Trim(InstallDir));
    if (Length(InstallDir) >= 3) and (Copy(InstallDir, 2, 2) = ':\') then
      Result := FileExists(AddBackslash(InstallDir) + 'usbip.exe');
  end;
end;

function UsbipControllerRegistered(): Boolean;
var
  DriverPath: String;
begin
  // The upstream installer runs devnode separately. Its exit code alone cannot prove
  // that the controller was installed. The driver need not be running before reboot.
  Result := RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Services\usbip2_ude', 'ImagePath', DriverPath)
    and (Trim(DriverPath) <> '');
end;

function EnsureUsbip(): String;
var
  Code: Integer;
  Args, Shortcut, SetupLog: String;
  HadShortcut, HasCli, HasController: Boolean;
begin
  Result := '';
  HasCli := UsbipCliPresent();
  HasController := UsbipControllerRegistered();
  if HasCli and HasController then
  begin
    Log('USBip: existing CLI and controller found. Skipping driver installation.');
    Exit;
  end;

  // The upstream installer removes an existing package before reinstalling it.
  // Do not silently replace a partial or nonstandard installation.
  if HasCli or HasController or RegKeyExists(HKLM, UsbipUninstallKey) then
  begin
    Result := CustomMessage('UsbipIncomplete');
    Exit;
  end;

  WizardForm.PreparingLabel.Caption := CustomMessage('InstallingUsbipDriver');
  WizardForm.AdjustLabelHeight(WizardForm.PreparingLabel);
  WizardForm.PreparingLabel.Visible := True;
  WizardForm.PreparingLabel.Update;
  ExtractTemporaryFile('usbip-win2-setup.exe');
  Args := '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTEXITCODE=3010 /SP- /MERGETASKS="!desktopicon"';
  SetupLog := ExpandConstant('{log}');
  if SetupLog <> '' then
    Args := Args + ' /LOG="' + SetupLog + '.usbip.log"';

  Shortcut := ExpandConstant('{commondesktop}\USBip.lnk');
  HadShortcut := FileExists(Shortcut);
  try
    if not Exec(ExpandConstant('{tmp}\usbip-win2-setup.exe'), Args, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    begin
      Log('USBip: launch failed, Win32 error ' + IntToStr(Code));
      Result := FmtMessage(CustomMessage('UsbipInstallFailed'), [IntToStr(Code) + ' - ' + SysErrorMessage(Code)]);
      Exit;
    end;
  finally
    if (not HadShortcut) and FileExists(Shortcut) then
      DeleteFile(Shortcut);
  end;

  Log('USBip: installer exit code ' + IntToStr(Code));
  if (Code <> 0) and (Code <> 3010) then
    Result := FmtMessage(CustomMessage('UsbipInstallFailed'), [IntToStr(Code)])
  else if (not UsbipCliPresent()) or (not UsbipControllerRegistered()) then
    Result := CustomMessage('UsbipIncomplete')
  else
    UsbipRebootPending := Code = 3010;
end;
#endif

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
#ifdef UsbipInstallerPath
  try
    Result := EnsureUsbip();
  except
    Result := FmtMessage(CustomMessage('UsbipInstallFailed'), [GetExceptionMessage()]);
  end;
  WizardForm.PreparingLabel.Visible := False;
  if Result <> '' then
  begin
    Log('USBip: ' + Result);
    Exit;
  end;
#endif
  // A failed prerequisite must leave the running app and any standalone copy intact.
  RequestRunningDesktopShutdown();
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    CleanupLegacyStandaloneInstall();
end;
