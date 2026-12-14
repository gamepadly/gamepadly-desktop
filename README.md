<p align="center">
  <a href="https://gamepadly.com/desktop">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://gamepadly.com/brand/gamepadly-desktop-lockup-dark.svg" />
      <source media="(prefers-color-scheme: light)" srcset="https://gamepadly.com/brand/gamepadly-desktop-lockup-light.svg" />
      <img src="https://gamepadly.com/brand/gamepadly-desktop-lockup-light.svg" alt="Gamepadly / Desktop" height="44" />
    </picture>
  </a>
</p>

<p align="center">
  <strong>Use your Nintendo Switch 2 Pro Controller wirelessly on Windows.</strong><br />
  Native Bluetooth LE &amp; USB-C support for Steam, emulators, and PC games — without touching system Bluetooth drivers or console pairing.
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases/latest"><img src="https://img.shields.io/github/v/release/gamepadly/gamepadly-desktop?display_name=tag&style=flat&color=007AFF" alt="Latest Release" /></a>
  <a href="#quick-start"><img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-1C1C1E?style=flat" alt="Windows 10 / 11 x64" /></a>
  <a href="./LICENSE"><img src="https://img.shields.io/badge/license-MIT-34C759?style=flat" alt="License: MIT" /></a>
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases/latest"><strong>Download Latest</strong></a> ·
  <a href="https://gamepadly.com/desktop">Guide (EN / 中文 / 日本語)</a> ·
  <a href="https://youtu.be/GiqeRIUGLrk">70s Video Walkthrough</a> ·
  <a href="./SECURITY.md">Security</a>
</p>

<p align="center">
  <a href="https://youtu.be/GiqeRIUGLrk" title="Watch the 70-second setup walkthrough on YouTube">
    <img src="./assets/video-preview.webp" alt="Gamepadly Desktop — Switch 2 Pro Wireless on PC (70-second setup walkthrough)" width="680" />
  </a>
</p>

## Quick Start

1. **Download** `GamepadlyDesktop.exe` from the **[Latest Release](https://github.com/gamepadly/gamepadly-desktop/releases/latest)** (self-contained, no separate `.NET` install needed; an offline `GamepadlyDesktop-Setup.exe` is also available).
2. **Install the virtual USB driver (one-time)**: Click **Install Driver** in the app to silently install the official Microsoft WHLK-signed `usbip-win2` driver (verified by pinned SHA-256). *A one-time reboot may be required after first install.*
3. **Connect your Switch 2 Pro Controller**:
   - **Wireless (Bluetooth LE)**: Hold the top **Sync** button until the LEDs flash, then click **Connect** (or **Scan**). No Windows Bluetooth pairing needed, and your Switch 2 console pairing stays intact.
   - **Wired (USB-C)**: Close Steam first so it does not lock the controller's vendor interface, plug in via USB-C, click **Connect**, then reopen Steam.
4. **Play or verify**: Open Steam, or test sticks, gyro, and HD Rumble in Chrome/Edge at **[gamepadly.com](https://gamepadly.com)**.

## Supported Features

| Feature | Details |
| :--- | :--- |
| **Wireless BLE & Wired USB-C** | Native Windows WinRT BLE (keeps system Bluetooth untouched) & WinUSB/HID |
| **Buttons & 12-bit Sticks** | Auto-center learning + configurable 0–20% inner deadzone |
| **GL / GR Back Buttons** | Live remapping to any of the 18 standard Switch Pro buttons (persisted & CLI-supported) |
| **6-Axis Motion (Gyro & Accel)** | 2-second stationary zero-bias calibration; works with Steam Input & emulators |
| **Dual-Band HD Rumble 2** | Real-time Switch Pro → Switch 2 Pro translation, 0–150% gain, safe stop-rumble on exit |
| **Battery & Player LEDs** | Live battery/charging indicator + host-driven player LED sync |
| **10 Languages & Auto-Updates** | Follows Windows UI language (switchable in-app) + optional SHA-256 verified updates |

*Not yet supported: C button and 3.5mm audio (the virtual device emulates a standard Switch Pro `057E:2009`, which does not define these).*

## Trust & Safety

- **Read-only & console-safe**: Never writes to controller Flash, NVRAM, or pairing tables; always emits a zero-amplitude stop-rumble packet on disconnect or shutdown.
- **Loopback-only & zero telemetry**: The local USB/IP bridge binds strictly to `127.0.0.1` and sends zero analytics. Optional update checks query GitHub Releases over HTTPS only and can be disabled in-app.
- **Unsigned binary (SmartScreen)**: Prebuilt releases (~82 MB, .NET 10 bundled) are currently unsigned. On first run, click **More info → Run anyway**, verify `SHA256SUMS.txt`, or build from source below.
- **Full threat model**: See [`SECURITY.md`](./SECURITY.md) for driver verification, update validation, and vulnerability reporting.

<details>
<summary><strong>How it works, portable mode, checksums &amp; clean uninstall</strong></summary>

```text
Switch 2 Pro (WinRT BLE / USB-C)
  └─► Gamepadly Desktop (single tray process, 127.0.0.1 USB/IP v1.1.1 server)
        └─► usbip-win2 (Microsoft WHLK-signed, BSD-2-Clause virtual USB driver)
              └─► Native Switch Pro (057E:2009) in Windows, Steam, SDL & Chrome WebHID
```

- **Portable mode**: By default, `GamepadlyDesktop.exe` standardizes into `%LocalAppData%\Gamepadly\Desktop\` to keep one Windows 11 tray entry across upgrades. Place an empty `gamepadly-desktop.portable` file (or `portable` in a dedicated folder) next to the EXE, or pass `--portable` to run strictly in place.
- **Verify SHA-256** (compare with `SHA256SUMS.txt` on the release page):
  ```powershell
  (Get-FileHash .\GamepadlyDesktop.exe -Algorithm SHA256).Hash.ToLowerInvariant()
  ```
- **Clean uninstall**: Quit from the tray and delete `%LocalAppData%\Gamepadly\Desktop\` and `%LocalAppData%\GamepadlyDesktop\` (or uninstall via **Windows Settings → Apps** if installed with Setup). To also remove the virtual driver, uninstall **USBip** in **Windows Settings → Apps** (reboot first if a virtual controller was active in the current session).

</details>

<details>
<summary><strong>Build from source, CLI &amp; project structure</strong></summary>

Requires Windows 10 (Build 19041+) or Windows 11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/).

```powershell
# Run all unit & loopback protocol tests (no physical controller required)
dotnet test

# Run the desktop app or CLI
dotnet run --project src/Gamepadly.Desktop.App
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --gl l3 --gr r3

# Package standalone EXE (omit -SkipInstaller to also build Setup EXE via Inno Setup 6)
.\installer\build-installer.ps1 -Version <version> -SkipInstaller
```

- `src/Gamepadly.Desktop.Core/` — Protocol parser, stick/gyro calibration, HD Rumble translator, virtual HID state machine, loopback USB/IP server
- `src/Gamepadly.Desktop.Windows/` — WinRT BLE & WinUSB/HID transports, `usbip-win2` driver installer, updater & settings
- `src/Gamepadly.Desktop.App/` — Single-tray WPF application (`GamepadlyDesktop.exe`)
- `src/Gamepadly.Desktop.Cli/` — CLI (`doctor`, `scan`, `run`) for diagnostics and scripting
- `installer/` & `tests/` — Inno Setup packaging script and xUnit/integration test suites

</details>

---

Part of the **[Gamepadly](https://gamepadly.com)** ecosystem · [`@gamepadly/sdk`](https://github.com/gamepadly/gamepadly-sdk) · [Gamepadly Link](https://github.com/gamepadly/gamepadly-link) · Licensed under [MIT](./LICENSE) ([`NOTICE.md`](./NOTICE.md))
