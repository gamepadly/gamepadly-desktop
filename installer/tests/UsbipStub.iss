; Inert prerequisite used only in the hosted failure tests. No files, registry or restart.
[Setup]
AppName=Driver exit code fixture
AppVersion=1.0
CreateAppDir=no
Uninstallable=no
OutputBaseFilename=UsbipStub
PrivilegesRequired=lowest

[Code]
function GetCustomSetupExitCode(): Integer;
begin
  Result := StrToIntDef(GetEnv('TEST_USBIP_EXIT_CODE'), 99);
end;
