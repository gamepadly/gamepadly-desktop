# Destructive integration tests. Never install, upgrade or uninstall on a developer PC.
param([ValidateSet('fresh', 'upgrade', 'driver-errors')][string]$Scenario = 'fresh')

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ARCH -ne 'X64' -or !$IsWindows -or
    !$env:RUNNER_TEMP -or !$env:GITHUB_WORKSPACE -or
    (Split-Path -Parent $PSScriptRoot) -ne $env:GITHUB_WORKSPACE) {
    throw 'Setup tests require a disposable GitHub-hosted Windows x64 runner.'
}
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'The hosted test account must already be elevated.'
}

$publish = Join-Path $env:GITHUB_WORKSPACE 'publish'
$setup = Join-Path $publish 'GamepadlyDesktop-Setup.exe'
$portable = Join-Path $publish 'GamepadlyDesktop.exe'
$appDir = Join-Path $env:ProgramFiles 'Gamepadly\Desktop'
$installed = Join-Path $appDir 'GamepadlyDesktop.exe'
$uninstaller = Join-Path $appDir 'unins000.exe'
$uninstallRoot = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
$appKey = "$uninstallRoot\{8E91C73A-2F5B-4B9E-8C24-9A1D72E4F501}_is1"
$usbipKey = "$uninstallRoot\{199505b0-b93d-4521-a8c7-897818e0205a}_is1"
$controller = 'HKLM:\SYSTEM\CurrentControlSet\Services\usbip2_ude'
$cli = Join-Path $env:ProgramFiles 'USBip\usbip.exe'
$runKey = 'HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run'
$startLink = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Gamepadly Desktop.lnk'
$desktopLink = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'Gamepadly Desktop.lnk'
$driverLink = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'USBip.lnk'
$userLink = Join-Path ([Environment]::GetFolderPath('Programs', 'DoNotVerify')) 'Gamepadly Desktop.lnk'
$legacyDir = Join-Path $env:LOCALAPPDATA 'Gamepadly\Desktop'
$legacy = Join-Path $legacyDir 'GamepadlyDesktop.exe'
$dataDir = Join-Path $env:LOCALAPPDATA 'GamepadlyDesktop'
$settings = Join-Path $dataDir 'settings.json'
$silent = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
$installFlags = $silent + @('/SP-', '/LANG=english', '/RESTARTEXITCODE=3010')

function Assert-Absent([string[]]$Paths) {
    foreach ($path in $Paths) {
        if (Test-Path -LiteralPath $path) { throw "Unexpected existing path $path" }
    }
}

function Assert-Autostart([string]$Target) {
    $actual = [Microsoft.Win32.Registry]::GetValue($runKey, 'GamepadlyDesktop', $null)
    $expected = if ($Target) { '"{0}" --minimized' -f $Target }
    if ($actual -ne $expected) { throw "Unexpected autostart value '$actual', expected '$expected'." }
}

function Invoke-CheckedProcess([string]$File, [string[]]$Arguments, [int[]]$Expected = @(0)) {
    $info = [Diagnostics.ProcessStartInfo]::new($File)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($info)
    try {
        if (!$process.WaitForExit(180000)) {
            $process.Kill($true)
            throw "Timeout waiting for $File"
        }
        $code = $process.ExitCode
        Write-Host "$File returned $code"
        if ($code -notin $Expected) { throw "Unexpected exit $code for $File (expected $Expected)" }
        return $code
    } finally { $process.Dispose() }
}

function Assert-Shortcut([string]$Path, [string]$Target) {
    if (!(Test-Path -LiteralPath $Path) -or $shell.CreateShortcut($Path).TargetPath -ne $Target) {
        throw "Missing shortcut or wrong target for $Path"
    }
}

function Assert-Installed([string]$Version, [bool]$DesktopIcon, [bool]$Autostart) {
    $entry = Get-ItemProperty -LiteralPath $appKey
    if ($entry.DisplayVersion -ne $Version -or $entry.UninstallString.Trim('"') -ne $uninstaller) {
        throw "Unexpected uninstall entry for version $Version"
    }
    foreach ($file in $installed, $uninstaller, "$appDir\LICENSE", "$appDir\NOTICE.md", $cli) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing installed file $file" }
    }
    if (!(Test-Path -LiteralPath $usbipKey) -or !(Get-ItemPropertyValue -LiteralPath $controller -Name ImagePath)) {
        throw 'USBip or the virtual controller is not registered.'
    }
    Assert-Shortcut $startLink $installed
    if ($DesktopIcon) { Assert-Shortcut $desktopLink $installed } else { Assert-Absent $desktopLink }
    if ($Autostart) { Assert-Autostart $installed } else { Assert-Autostart }
    Assert-Absent $driverLink
    $null = Invoke-CheckedProcess $cli @('--version')
}

function Write-TestSettings {
    [IO.Directory]::CreateDirectory($dataDir) | Out-Null
    '{"Language":"ja","StickDeadzonePercent":7,"CheckUpdatesOnLaunch":false,"StartWithWindows":true}' |
        Set-Content -LiteralPath $settings -Encoding utf8NoBOM
}

function Start-TestTray {
    $info = [Diagnostics.ProcessStartInfo]::new($installed)
    $info.UseShellExecute = $false
    $info.ArgumentList.Add('--minimized')
    $trayApp = [Diagnostics.Process]::Start($info)
    $eventHandle = $null
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (![Threading.EventWaitHandle]::TryOpenExisting('Local\Gamepadly.Desktop.Shutdown', [ref]$eventHandle)) {
        if ($trayApp.HasExited -or $timer.Elapsed.TotalSeconds -gt 45) { throw 'Tray app failed to start.' }
        Start-Sleep -Milliseconds 250
    }
    $eventHandle.Dispose()
    return $trayApp
}

function Assert-TrayExited([Diagnostics.Process]$App) {
    try {
        if (!$App.WaitForExit(10000) -or $App.ExitCode -ne 0) { throw 'Tray process did not exit cleanly.' }
    } finally { $App.Dispose() }
}

function Assert-LegacyInstallIntact {
    Assert-Absent @($appDir, $appKey, $startLink, $desktopLink, $controller, $usbipKey)
    Assert-Shortcut $userLink $legacy
    Assert-Autostart $legacy
    if ((Get-FileHash $legacy).Hash -ne (Get-FileHash $portable).Hash -or
        (Get-FileHash $settings).Hash -ne $settingsHash -or
        (Get-Content -LiteralPath "$legacy.new" -Raw).Trim() -cne 'pending' -or
        (Get-Content -LiteralPath "$legacy.old1" -Raw).Trim() -cne 'backup') {
        throw 'A failed installation modified user files.'
    }
}

function Test-DriverFailures {
    # Compile small, isolated variants with the production Pascal code. Never write to publish/.
    $fixture = (New-Item -ItemType Directory -Path "$work\fixtures").FullName
    & iscc.exe /Qp "/O$fixture" "$PSScriptRoot\tests\UsbipStub.iss"
    if ($LASTEXITCODE -ne 0) { throw 'Driver fixture compilation failed.' }
    Copy-Item -LiteralPath "$fixture\UsbipStub.exe" -Destination "$fixture\GamepadlyDesktop.exe"
    $fixtureSetup = "$fixture\GamepadlyDesktop-Setup.exe"
    foreach ($driver in 'UsbipStub.exe', 'invalid.exe') {
        if ($driver -eq 'invalid.exe') { Set-Content -LiteralPath "$fixture\$driver" -Value 'Invalid executable' }
        & iscc.exe /Qp "/DUsbipInstallerPath=$fixture\$driver" "/DPublishDir=$fixture" "/DOutputDir=$fixture" "$PSScriptRoot\GamepadlyDesktop.iss"
        if ($LASTEXITCODE -ne 0) { throw 'Setup fixture compilation failed.' }
        $cases = if ($driver -eq 'invalid.exe') { 'launch' } else { '1603', '2', '0', '3010' }
        foreach ($case in $cases) {
            $env:TEST_USBIP_EXIT_CODE = $case
            $log = "$work\failure-$case.log"
            $null = Invoke-CheckedProcess $fixtureSetup ($installFlags + "/LOG=$log") @(7)
            $message = if ($case -eq 'launch') { 'USBip: launch failed' } else { "USBip: installer exit code $case\b" }
            if (!(Select-String -LiteralPath $log -Pattern $message -Quiet)) { throw "Wrong failure for $case" }
            Assert-Absent $cli
            Assert-LegacyInstallIntact
        }
    }
    $env:TEST_USBIP_EXIT_CODE = $null

    # A leftover CLI does not prove the virtual controller was installed.
    $partialDir = New-Item -ItemType Directory -Path (Split-Path -Parent $cli)
    Copy-Item -LiteralPath "$fixture\UsbipStub.exe" -Destination $cli
    $log = "$work\partial.log"
    $null = Invoke-CheckedProcess $setup ($installFlags + "/LOG=$log") @(7)
    if (!(Select-String -LiteralPath $log -SimpleMatch 'USBip is incomplete' -Quiet) -or
        (Get-FileHash $cli).Hash -ne (Get-FileHash "$fixture\UsbipStub.exe").Hash) {
        throw 'Setup failed to protect an incomplete USBip installation.'
    }
    Assert-LegacyInstallIntact
    Remove-Item -LiteralPath $cli
    $partialDir.Delete()
}

# Reject dirty images instead of cleaning up pre-existing software or user data.
Assert-Absent @($appDir, $appKey, $legacyDir, $dataDir, $startLink, $desktopLink, $userLink,
    $driverLink, (Split-Path -Parent $cli), $usbipKey, $controller, (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'USBip\usbip.exe'))
Assert-Autostart
$work = (New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP 'desktop-setup-tests')).FullName
$shell = New-Object -ComObject WScript.Shell
$portableInfo = (Get-Item -LiteralPath $portable).VersionInfo
$setupInfo = (Get-Item -LiteralPath $setup).VersionInfo
$version = $portableInfo.FileVersionRaw.ToString(3)
# Inno Setup writes fixed-width, space-padded version strings into its prebuilt stub.
if ($setupInfo.FileVersionRaw.ToString(3) -ne $version -or
    $portableInfo.ProductName -cne 'Gamepadly Desktop' -or
    $setupInfo.ProductName.Trim() -cne 'Gamepadly Desktop' -or
    $portableInfo.CompanyName -cne 'Gamepadly' -or
    $setupInfo.CompanyName.Trim() -cne 'Gamepadly' -or
    $portableInfo.ProductVersion -cne $version -or
    $setupInfo.ProductVersion.Trim() -cne $version) {
    throw "Unexpected PE metadata: portable=($($portableInfo.ProductName)|$($portableInfo.CompanyName)|$($portableInfo.ProductVersion)|$($portableInfo.FileVersion)), setup=($($setupInfo.ProductName.Trim())|$($setupInfo.CompanyName.Trim())|$($setupInfo.ProductVersion.Trim())|$($setupInfo.FileVersion.Trim()))"
}

if ($Scenario -eq 'upgrade') {
    # Exercise an actual older release, even while main still has the last shipped version.
    $prior = if ([version]$version -gt [version]'0.6.1') { '0.6.1' } else { '0.6.0' }
    $hashes = @{
        '0.6.0' = 'b6c8bf6b4923a8d8a355a19d13504b1e44fa0f4ec98137f7e04059a2cd045ae8'
        '0.6.1' = '2a4ccd7a8b2ab48ffb6b97a6eaecdcee6b56c705575612fcf34dd5d425e926cb'
    }
    if ([version]$prior -ge [version]$version) { throw 'The upgrade baseline must be older than the candidate.' }
    $oldSetup = Join-Path $work "Setup-$prior.exe"
    Invoke-WebRequest "https://github.com/gamepadly/gamepadly-desktop/releases/download/v$prior/GamepadlyDesktop-Setup.exe" -OutFile $oldSetup
    if ((Get-FileHash $oldSetup).Hash -ne $hashes[$prior]) { throw "Unexpected SHA-256 for v$prior" }
    $null = Invoke-CheckedProcess $oldSetup ($installFlags + @('/TASKS=desktopicon,autostart', "/LOG=$work\baseline.log")) @(0,3010)
    Assert-Installed $prior $true $true
    $driverHash = (Get-FileHash $cli).Hash
    Write-TestSettings

    # Require a graceful exit from the old tray process, without relying on Restart Manager.
    $oldApp = Start-TestTray
    $installFlags += '/NOCLOSEAPPLICATIONS'
}

if ($Scenario -eq 'driver-errors') {
    # Start with a standalone installation so that a failed prerequisite cannot delete it.
    [IO.Directory]::CreateDirectory($legacyDir) | Out-Null
    Copy-Item -LiteralPath $portable -Destination $legacy
    Set-Content -LiteralPath "$legacy.new" -Value 'pending'
    Set-Content -LiteralPath "$legacy.old1" -Value 'backup'
    [IO.Directory]::CreateDirectory((Split-Path -Parent $userLink)) | Out-Null
    $shortcut = $shell.CreateShortcut($userLink)
    $shortcut.TargetPath = $legacy
    $shortcut.Save()
    [Microsoft.Win32.Registry]::SetValue($runKey, 'GamepadlyDesktop', ('"{0}" --minimized' -f $legacy))
    Write-TestSettings
    $settingsHash = (Get-FileHash $settings).Hash
    Test-DriverFailures
}

# All scenarios finish with the exact offline package produced by the build job.
$log = "$work\candidate.log"
$exitCode = Invoke-CheckedProcess $setup ($installFlags + "/LOG=$log") @(0,3010)
if ($Scenario -eq 'upgrade') {
    Assert-TrayExited $oldApp
    if (!(Select-String -LiteralPath $log -SimpleMatch 'Skipping driver installation.' -Quiet) -or
        $driverHash -ne (Get-FileHash $cli).Hash -or $exitCode -ne 0) {
        throw 'Upgrade replaced the existing driver or requested another reboot.'
    }
} else {
    # The pinned USBip release uses AlwaysRestart=yes. Never reboot the runner.
    if ($exitCode -ne 3010 -or !(Select-String -LiteralPath $log -SimpleMatch 'USBip: installer exit code 3010' -Quiet)) {
        throw 'The fresh driver installation did not propagate its reboot request.'
    }
}
Assert-Installed $version ($Scenario -eq 'upgrade') ($Scenario -ne 'fresh')
Assert-Absent @($legacy, "$legacy.new", "$legacy.old1", $userLink)
if ((Get-FileHash $installed).Hash -ne (Get-FileHash $portable).Hash) { throw 'Installed EXE differs from the portable asset.' }
if ($Scenario -eq 'fresh') {
    Write-TestSettings
} else {
    $saved = Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json
    if ($saved.Language -ne 'ja' -or $saved.StickDeadzonePercent -ne 7 -or $saved.CheckUpdatesOnLaunch) {
        throw 'Setup did not preserve settings.'
    }
}
$png = "$work\installed.png"
$null = Invoke-CheckedProcess $installed @('--screenshot', $png, '--demo-time', '1.0')
$image = [Drawing.Image]::FromFile($png)
try {
    if ($image.Width -lt 100 -or $image.Height -lt 100) { throw 'Invalid installed app screenshot.' }
} finally { $image.Dispose() }

$driverHash = (Get-FileHash $cli).Hash
if ($Scenario -eq 'upgrade') { $currentApp = Start-TestTray }
$null = Invoke-CheckedProcess $uninstaller ($silent + "/LOG=$work\uninstall.log")
if ($Scenario -eq 'upgrade') { Assert-TrayExited $currentApp }
$timer = [Diagnostics.Stopwatch]::StartNew()
while ((Test-Path -LiteralPath $appDir) -and $timer.Elapsed.TotalSeconds -lt 20) { Start-Sleep -Milliseconds 250 }
Assert-Absent @($appDir, $appKey, $startLink, $desktopLink, $userLink, $dataDir, $legacy)
Assert-Autostart
if (!(Test-Path -LiteralPath $usbipKey) -or !(Test-Path -LiteralPath $controller) -or
    (Get-FileHash $cli).Hash -ne $driverHash) { throw 'Uninstall changed the independently installed USBip driver.' }
$null = Invoke-CheckedProcess $cli @('--version')
Write-Host "Passed $Scenario, installed app launch and uninstall. USBip remains installed."
