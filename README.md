# Gamepadly Desktop

[![Latest Release](https://img.shields.io/github/v/release/gamepadly/gamepadly-desktop?display_name=tag&color=007AFF)](https://github.com/gamepadly/gamepadly-desktop/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-34C759.svg)](./LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20x64-1C1C1E.svg)](#quick-start)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![YouTube Walkthrough](https://img.shields.io/badge/YouTube-70s%20Walkthrough-FF0000.svg?logo=youtube&logoColor=white)](https://youtu.be/GiqeRIUGLrk)

**Open-source Windows desktop companion for PC controllers — starting with wireless Bluetooth LE & wired USB-C Nintendo Switch 2 Pro Controller support on Windows 10/11.**

Gamepadly Desktop connects your physical Switch 2 Pro Controller over native Windows Bluetooth LE or USB-C and exposes it locally as a standard **Switch Pro (`057E:2009`)** USB HID controller for Steam, emulators, and PC games — with 12-bit calibrated sticks, 6-axis motion, battery telemetry, player LEDs, and dual-band HD Rumble translation.

<p align="center">
  <a href="https://youtu.be/GiqeRIUGLrk" title="Watch the 70-second setup walkthrough on YouTube">
    <img src="https://i.ytimg.com/vi/GiqeRIUGLrk/maxresdefault.jpg" alt="Gamepadly Desktop — Switch 2 Pro Wireless on PC (70-second setup walkthrough)" width="680" />
  </a>
  <br />
  <sub>▶ <a href="https://youtu.be/GiqeRIUGLrk"><strong>Watch the 70-second setup walkthrough on YouTube</strong></a> (EN / 简体中文 / 日本語 captions)</sub>
</p>

## Quick Start

1. **Download** from the **[Latest Release](https://github.com/gamepadly/gamepadly-desktop/releases/latest)**:
   - **Standalone Single-File EXE (Recommended)**: `GamepadlyDesktop-vX.Y.Z-win-x64.exe` — double-click to run directly; includes one-click in-app SHA-256 verified driver setup and automatic updates. Standardizes into `%LocalAppData%\Gamepadly\Desktop\GamepadlyDesktop.exe` to keep a single Windows 11 tray identity across upgrades (place an empty `portable` file next to the EXE or pass `--portable` to run strictly in place).
   - **Offline Unified Installer (Optional)**: `GamepadlyDesktop-Setup-vX.Y.Z-x64.exe` — Inno Setup installer bundling the official WHLK-signed `usbip-win2` driver at release build time.
2. **Install the virtual USB driver (one-time)**: If **Virtual Driver** shows **Not Installed**, click **Install Driver**. Gamepadly Desktop downloads the official Microsoft WHLK-signed BSD-2-Clause `usbip-win2` driver, verifies its pinned SHA-256 digest, and installs it silently. *A one-time Windows restart may be required after the first driver installation; future app updates never require a reboot.*
3. **Connect your Switch 2 Pro Controller**:
   - **Wireless Bluetooth LE**: Hold the top **Sync** button on the controller until the LEDs flash, then click **Connect** (or **Scan** to pick a specific controller). No Windows Bluetooth pairing needed, and your Switch 2 console pairing is never overwritten.
   - **Wired USB-C**: **Close Steam first** so Steam does not exclusively lock the Switch 2 Pro vendor interface (`MI_01`), plug in via USB-C, click **Connect**, then reopen Steam normally.
4. **Verify inputs**: Open Steam or test buttons, sticks, gyro, and HD Rumble directly in Chrome/Edge at **[gamepadly.com](https://gamepadly.com)**.

<p align="center">
  <img src="./assets/screenshot.png" alt="Gamepadly Desktop main window" width="360" />
</p>

## Supported Features & Known Limitations

| Capability | Status | Notes |
| :--- | :---: | :--- |
| Wireless Bluetooth LE | Supported | Native Windows WinRT BLE — does not replace system Bluetooth drivers |
| Wired USB-C | Supported | Native WinUSB + HID (close Steam before connecting, reopen after) |
| Buttons & 12-bit Sticks | Supported | Auto-center learning + configurable 0–20% inner deadzone |
| 6-Axis Motion (Gyro & Accel) | Supported | 2-second stationary zero-bias calibration; works with Steam Input & emulators |
| Dual-Band HD Rumble 2 | Supported | Real-time Switch Pro 1 → Switch 2 Pro translation, 0–150% gain, safe stop-rumble on exit |
| Battery & Player LEDs | Supported | Live level/charging indicator + host-driven player LED sync |
| UI Languages & Auto-Updates | Supported | 10 languages: English, 简体中文, 繁體中文, 日本語, 한국어, Español, Português, Deutsch, Français & Русский (follows Windows UI language, switchable in-app) + SHA-256 verified in-app updates |
| GL / GR / C Buttons & 3.5mm Audio | Not yet | Virtual device emulates standard Switch Pro (`057E:2009`), which does not define these fields |

## How It Works & Hardware Safety

```text
Switch 2 Pro (WinRT BLE / USB-C)
  └─► Gamepadly Desktop (single tray process, 127.0.0.1 USB/IP v1.1.1 server)
        └─► usbip-win2 (Microsoft WHLK-signed, BSD-2-Clause virtual USB driver)
              └─► Native Switch Pro (057E:2009) in Windows, Steam, SDL & Chrome WebHID
```

- **Read-only controller safety**: Never writes to controller Flash, NVRAM, or pairing tables (explicitly omits BLE `0x15/0x03` pairing-commit commands); emits neutral zero-amplitude stop rumble packets on disconnect, exit, or Windows shutdown.
- **Single tray icon, single instance**: Enforces one running desktop instance across versions (`Local\Gamepadly.Desktop.SingleInstance`), cleanly hands off upgrades to the canonical tray path, and requires zero secondary helper processes.
- **Loopback-only networking**: The embedded USB/IP server binds strictly to `127.0.0.1`.
- **Clean uninstall**: Quit Gamepadly Desktop from the tray and delete `%LocalAppData%\Gamepadly\Desktop\` (and `%LocalAppData%\GamepadlyDesktop\` for saved settings, or uninstall via **Windows Settings → Apps** if installed with Setup). To remove the virtual USB driver as well, uninstall **USBip** in **Windows Settings → Apps** (if a virtual controller was active during the current boot session, restart Windows before uninstalling the driver).

## Security, SmartScreen & Checksums

- **Self-contained size (~82 MB)**: Release binaries bundle the .NET 10 Windows desktop runtime so end users do not need to install `.NET` separately.
- **Windows SmartScreen**: Open-source release binaries are currently unsigned. On first launch, Windows SmartScreen may show an "Unknown publisher" warning; click **More info → Run anyway**, or build from source below.
- **Verify release checksums**: Every GitHub Release includes a `SHA256SUMS.txt` generated by GitHub Actions:
  ```powershell
  (Get-FileHash .\GamepadlyDesktop-vX.Y.Z-win-x64.exe -Algorithm SHA256).Hash.ToLowerInvariant()
  ```
- **In-app updates & telemetry**: Automatic update checks (enabled by default, toggleable via **Auto-check updates** or `"CheckUpdatesOnLaunch": false` in `settings.json`) query GitHub Releases over HTTPS only (at launch and every 12 hours while running), surface a one-time native Windows notification per new release, and verify PE headers and `SHA256SUMS.txt` before applying updates. Contains zero telemetry or analytics. See [SECURITY.md](./SECURITY.md) for the full threat model and vulnerability reporting.

## Build From Source & CLI

- Windows 10 (2004 / Build 19041+) or Windows 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/)

```powershell
# Build & run all unit/protocol tests (no physical controller required)
dotnet test

# Launch the desktop app
dotnet run --project src/Gamepadly.Desktop.App

# Or use the CLI directly
dotnet run --project src/Gamepadly.Desktop.Cli -- doctor
dotnet run --project src/Gamepadly.Desktop.Cli -- scan
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble

# Build standalone single-file EXE only
.\installer\build-installer.ps1 -Version 0.2.0 -SkipInstaller

# Build both standalone EXE and offline unified Setup EXE (requires Inno Setup 6)
.\installer\build-installer.ps1 -Version 0.2.0
```

### Project Structure

- `src/Gamepadly.Desktop.Core/` — Platform-agnostic protocol library: Switch 2 Pro report parser, stick & gyro calibration, Switch 1 → Pro 2 HD Rumble translator, virtual Switch Pro HID state machine, and loopback USB/IP v1.1.1 server.
- `src/Gamepadly.Desktop.Windows/` — Windows runtime: WinRT BLE transport, USB-C WinUSB/HID transport, `usbip-win2` orchestration, SHA-256 verified driver installer, single-identity deployment & app updater, portable/AppData settings store, and startup registration.
- `src/Gamepadly.Desktop.App/` — Minimalist single-tray WPF desktop application (`GamepadlyDesktop.exe`).
- `src/Gamepadly.Desktop.Cli/` — Lightweight CLI (`gamepadly-desktop-cli.exe`) for diagnostics, BLE scanning, and scripting.
- `installer/` — Inno Setup 6 offline unified installer script and SHA-256 verified release packaging script.
- `tests/` — Unit & loopback TCP integration tests (`Gamepadly.Desktop.Core.Tests` and `Gamepadly.Desktop.Windows.Tests`).

## Gamepadly Ecosystem & License

- **[gamepadly.com](https://gamepadly.com)** — Free online controller tester (0% deadzone stick drift, 360° circularity, adaptive triggers, HD Rumble, and tactile mini-games in Chrome/Edge).
- **[`@gamepadly/sdk`](https://github.com/gamepadly/gamepadly-sdk)** — Open-source headless TypeScript SDK for web gamepad diagnostics, triggers, and haptics.
- **[Gamepadly Link](https://github.com/gamepadly/gamepadly-link)** — Lightweight (`~165 KB`, zero kernel drivers) Windows companion specifically for web DualSense 4-channel WASAPI voice-coil haptics & controller speaker audio.
- **License**: MIT — see [LICENSE](./LICENSE), [NOTICE.md](./NOTICE.md), and [SECURITY.md](./SECURITY.md).
