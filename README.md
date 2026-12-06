# Gamepadly Desktop

**Open-source Windows desktop companion for PC controllers — starting with wireless BLE & wired USB-C Nintendo Switch 2 Pro Controller support on Windows 10/11.**

Gamepadly Desktop connects a physical Switch 2 Pro Controller over native Windows Bluetooth LE or USB-C and exposes it locally as a standard **Switch Pro (`057E:2009`)** USB HID controller for Steam, emulators, and PC games — complete with 12-bit calibrated sticks, 6-axis motion, battery telemetry, player LEDs, and dual-band HD Rumble translation.

- **Portable single-file EXE**: runs directly with zero app installation; place an empty `portable` file next to the EXE to store `settings.json` side-by-side.
- **In-app one-click driver setup**: if the WHLK-signed BSD-2-Clause `usbip-win2` virtual USB driver is not installed, click **Install Driver** in the app to download, verify SHA-256, and install silently.
- **Single tray icon, single process**: embeds a native loopback USB/IP v1.1.1 server directly in C# — no secondary background helper or duplicate tray icon.
- **Native Windows transports & read-only safety**: uses Windows WinRT Bluetooth LE and standard WinUSB/HID APIs without replacing system Bluetooth drivers or writing controller Flash/pairing tables; emits neutral stop rumble packets on disconnect or exit.

## Distribution Formats

1. **Portable Single-File EXE (Recommended)**: `GamepadlyDesktop-vX.Y.Z-win-x64.exe` — zero installation for the app, includes built-in one-click SHA-256 verified `usbip-win2` driver setup.
2. **Offline Unified Installer (Optional)**: `GamepadlyDesktop-Setup-vX.Y.Z-x64.exe` — Inno Setup installer bundling `usbip-win2` at release build time (zero binaries stored in source control).

## Project Structure

- `src/Gamepadly.Desktop.Core/` — Platform-agnostic protocol library: Switch 2 Pro report parser, stick & gyro calibration, Switch 1 → Pro 2 HD Rumble translator, virtual Switch Pro HID state machine, and loopback USB/IP v1.1.1 server.
- `src/Gamepadly.Desktop.Windows/` — Shared Windows runtime: WinRT BLE transport, USB-C WinUSB/HID transport, `usbip-win2` orchestration, one-click SHA-256 verified driver installer, portable/AppData settings store, and startup registration.
- `src/Gamepadly.Desktop.App/` — Minimalist single-tray WPF desktop application (`GamepadlyDesktop.exe`).
- `src/Gamepadly.Desktop.Cli/` — Lightweight CLI (`gamepadly-desktop-cli.exe`) for diagnostics, BLE scanning, and scripting.
- `installer/` — Inno Setup 6 offline unified installer script and SHA-256 verified release packaging script.
- `tests/Gamepadly.Desktop.Core.Tests/` — Unit & loopback TCP integration tests covering every protocol layer without physical hardware.
- `tests/Gamepadly.Desktop.Windows.Tests/` — Security, SHA-256 verification, redirect allowlist, portable settings, and physical USB chain tests.

## Development & Build

- Windows 10 (2004 / Build 19041+) or Windows 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/)

```powershell
# Build & run all unit/protocol tests
dotnet test

# Launch the single-tray desktop app
dotnet run --project src/Gamepadly.Desktop.App

# Or use the CLI directly
dotnet run --project src/Gamepadly.Desktop.Cli -- doctor
dotnet run --project src/Gamepadly.Desktop.Cli -- scan
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble

# Build portable single-file EXE only
.\installer\build-installer.ps1 -Version 0.1.0 -SkipInstaller

# Build both portable EXE and offline unified Setup EXE (requires Inno Setup 6)
.\installer\build-installer.ps1 -Version 0.1.0
```

> **Note for USB-C mode**: Close Steam before connecting so Steam does not exclusively lock the Switch 2 Pro vendor interface (`MI_01`). Once connected, reopen Steam normally.

## Security, SmartScreen & Checksums

- **Self-contained size (~82 MB)**: Release binaries bundle the .NET 10 Windows desktop runtime so end users do not need to install `.NET` separately.
- **Windows SmartScreen**: Open-source release binaries are currently unsigned. On first launch, Windows SmartScreen may show a warning; click **More info → Run anyway**, or build from source locally with `dotnet publish`.
- **Verify release checksums**: Every GitHub Release includes a `SHA256SUMS.txt` generated directly by GitHub Actions:
  ```powershell
  Get-FileHash .\GamepadlyDesktop-v0.1.0-win-x64.exe -Algorithm SHA256
  ```
- **Security policy & driver details**: See [SECURITY.md](./SECURITY.md) for loopback-only USB/IP boundaries, pinned SHA-256 verification of `usbip-win2`, and vulnerability reporting.

## License

MIT — see [LICENSE](./LICENSE) and [NOTICE.md](./NOTICE.md).
