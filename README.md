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
  <strong>Use your Nintendo Switch 1 &amp; 2 Pro Controllers on Windows.</strong><br />
  Native Bluetooth &amp; USB-C bridge to virtual <strong>Xbox 360 (XInput)</strong> or <strong>Switch Pro</strong> with live mode hot-swap, 6-axis gyro, HD Rumble, and anti-cheat auto-release.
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
3. **Connect your Switch 1 or 2 Pro Controller**:
   - **Switch 2 Pro (Wireless BLE / USB-C)**: Hold the top **Sync** button until the LEDs flash, then click **Connect** (or **Scan**). No Windows Bluetooth pairing needed, and your Switch 2 console pairing stays intact. For USB-C, close Steam first so it does not lock the controller's vendor interface.
   - **Switch 1 Pro (Classic Bluetooth / USB-C)**: Hold **Sync** to discover and pair directly in-app (or plug in via USB-C). Uses read-only factory &amp; user SPI stick/IMU calibration.
4. **Choose output mode &amp; play**: Switch live between **Xbox 360 (XInput)** (for Game Pass, Epic, non-Steam &amp; legacy PC games, with positional/literal ABXY toggle) and **Switch Pro** (for Steam, emulators &amp; WebHID motion/HD Rumble), or verify at **[gamepadly.com](https://gamepadly.com)**.

## Supported Features

| Feature | Details |
| :--- | :--- |
| **Switch 1 &amp; 2 Pro (Wireless &amp; USB-C)** | Switch 2 Pro via native WinRT BLE &amp; WinUSB/HID; Switch 1 Pro via Classic Bluetooth (with in-app pairing) &amp; USB-C HID |
| **Dual Virtual Output (Live Hot-Swap)** | Switch live while connected between **Xbox 360 (`045E:028E`, XInput)** and **Switch Pro (`057E:2009`)**, plus positional/literal ABXY layout toggle |
| **Sticks, Calibration &amp; Tuning** | Read-only SPI factory/user stick calibration, auto-center learning, 0–20% inner deadzone, 0–150% rumble gain, and one-click reset defaults |
| **GL / GR Back Buttons (Switch 2 Pro)** | Live remapping to any of the 18 standard Switch Pro buttons (shown automatically for Switch 2 Pro, persisted &amp; CLI-supported) |
| **6-Axis Motion (Gyro &amp; Accel)** | 2-second stationary zero-bias calibration; works with Steam Input &amp; emulators in Switch Pro mode |
| **Dual-Band HD Rumble &amp; XInput Synthesis** | Real-time Switch Pro ↔ Switch 2 Pro HD Rumble translation plus XInput dual-motor to HD Rumble synthesis (clamped `≤ 0.85` on Switch 1 Pro LRAs, safe stop-rumble on exit) |
| **Anti-Cheat Auto-Release** | Automatically disconnects and releases the virtual USB controller when strict kernel anti-cheat games (such as VALORANT / League of Legends) launch, and blocks reconnect while running |
| **Battery, LEDs, 10 Languages &amp; Auto-Updates** | Live battery/charging readout, host-driven player LEDs, 10 UI languages, and SHA-256 verified updates |

*Not yet supported: C button and 3.5mm audio (the virtual device emulates a standard Switch Pro `057E:2009`, which does not define these).*

## Trust & Safety

- **Read-only & console-safe**: Never writes to controller Flash, NVRAM, or pairing tables; always emits a zero-amplitude stop-rumble packet on disconnect or shutdown.
- **Loopback-only & zero telemetry**: The local USB/IP bridge binds strictly to `127.0.0.1` and sends zero analytics. Optional update checks query GitHub Releases over HTTPS only and can be disabled in-app.
- **Unsigned binary (SmartScreen)**: Prebuilt releases (~82 MB, .NET 10 bundled) are currently unsigned. On first run, click **More info → Run anyway**, verify `SHA256SUMS.txt`, or build from source below.
- **Full threat model**: See [`SECURITY.md`](./SECURITY.md) for driver verification, update validation, and vulnerability reporting.

<details>
<summary><strong>How it works, portable mode, checksums &amp; clean uninstall</strong></summary>

```text
Switch 1 / 2 Pro (WinRT BLE / Classic BT / USB-C)
  └─► Gamepadly Desktop (single tray process, 127.0.0.1 USB/IP v1.1.1 server)
        └─► usbip-win2 (Microsoft WHQL-signed, BSD-2-Clause virtual USB driver)
              ├─► Virtual Xbox 360 (045E:028E → Windows xusb22.sys / XInput)
              └─► Virtual Switch Pro (057E:2009 → Steam, SDL, Emulators & WebHID)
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
