<p align="center">
  <a href="https://gamepadly.com/desktop">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://gamepadly.com/brand/gamepadly-desktop-lockup-dark.svg" />
      <source media="(prefers-color-scheme: light)" srcset="https://gamepadly.com/brand/gamepadly-desktop-lockup-light.svg" />
      <img src="https://gamepadly.com/brand/gamepadly-desktop-lockup-light.svg" alt="Gamepadly / Desktop" height="40" />
    </picture>
  </a>
</p>

<p align="center">
  <strong>Use your Nintendo Switch 1 Pro, Switch 2 Pro &amp; Joy-Con 2 on Windows.</strong><br />
  Connect over Bluetooth or USB-C and switch virtual controllers on the fly. Includes <strong>Joy-Con 2 wireless optical mouse</strong>, 6-axis motion, HD Rumble, built-in pairing guides, and anti-cheat auto-release.
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases/latest"><img src="https://img.shields.io/github/v/release/gamepadly/gamepadly-desktop?display_name=tag&style=flat&color=007AFF" alt="Latest Release" /></a>
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases"><img src="https://img.shields.io/github/downloads/gamepadly/gamepadly-desktop/total?label=downloads&style=flat&color=007AFF" alt="Total Downloads" /></a>
  <a href="#quick-start"><img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-1C1C1E?style=flat" alt="Windows 10 / 11 x64" /></a>
  <a href="./LICENSE"><img src="https://img.shields.io/badge/license-MIT-34C759?style=flat" alt="License: MIT" /></a>
</p>

<p align="center">
  <strong>English</strong> ·
  <a href="./README.zh-CN.md">简体中文</a> ·
  <a href="./README.ja.md">日本語</a>
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases/latest"><strong>Download Latest</strong></a> ·
  <a href="https://gamepadly.com/desktop">Guide</a> ·
  <a href="https://gamepadly.itch.io/gamepadly-desktop">itch.io (Mirror &amp; Support)</a> ·
  <a href="./SECURITY.md">Security</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./assets/hero-en-dark.png" />
    <source media="(prefers-color-scheme: light)" srcset="./assets/hero-en-light.png" />
    <img src="./assets/hero-en-light.png" alt="Gamepadly Desktop interface showing the Joy-Con 2 pairing guide and live connected optical mouse view" width="860" />
  </picture>
</p>

## Interactive Pairing Guides

Click any controller card in the app to follow real-time vector guidance showing the exact Sync button and LED pattern for **Switch 2 Pro**, **Switch Pro**, and **Joy-Con 2 (L + R)**:

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./assets/pairing-guides-en-dark.gif" />
    <source media="(prefers-color-scheme: light)" srcset="./assets/pairing-guides-en-light.gif" />
    <img src="./assets/pairing-guides-en-light.gif" alt="Live animated pairing guides for Switch 2 Pro, Switch Pro, and Joy-Con 2" width="860" />
  </picture>
</p>

## Quick Start

1. **Download** `GamepadlyDesktop.exe` from the **[Latest Release](https://github.com/gamepadly/gamepadly-desktop/releases/latest)** (self-contained, no separate `.NET` install needed; an offline `GamepadlyDesktop-Setup.exe` is also available).
2. **Install the virtual USB driver (one-time)**: Click **Install Driver** in the app to silently install the official Microsoft WHQL-signed `usbip-win2` driver (verified by pinned SHA-256). *A one-time reboot may be required after first install.*
3. **Connect your controller**:
   - **Switch 2 Pro (Wireless BLE / USB-C)**: Hold the top **Sync** button until the top LEDs flash, then click **Connect** (or **Scan**). No Windows Bluetooth pairing needed, and your Switch 2 console pairing stays intact. For USB-C, close Steam first so it does not lock the controller's vendor interface.
   - **Joy-Con 2 (Wireless BLE only: Dual L + R / Single-Side / Optical Mouse)**: Detach L &amp; R, hold the inner rail **Sync** button (one by one or together), then click **Connect**. Supports paired play, single-side horizontal grip, hot-join/reconnect, and toggling **Optical Mouse** directly in-app.
   - **Switch 1 Pro (Classic Bluetooth / USB-C)**: Hold **Sync** and click **Connect** to pair for the first time. To replace a Windows pairing, hold **Sync**, click **Scan**, select your controller marked **SYNC**, then click **Connect**. Use USB-C to keep your console pairing. The app filters stale Bluetooth entries and reads SPI calibration without writing to the controller.
4. **Choose an output mode.** Your selection is saved for each controller model. Switch 2 Pro and Switch Pro default to their own profiles. All models offer **Switch Pro** and **Xbox 360 (XInput)**. You can test inputs at [gamepadly.com](https://gamepadly.com).

Under **Separate controllers**, the default for Joy-Con 2 is **Joy-Con 2**. Each connected side appears as a separate device. Choose **Joy-Con (for emulators)** if your emulator only recognizes the original Joy-Con. Both modes keep each stick, SL, SR, motion and rumble independent through native USB / SDL input (no DSU server setup needed). Under **Combined controller**, choose **Switch 2 Pro**, **Switch Pro** or **Xbox 360** to use both sides as one controller. These modes also support sideways play with a single Joy-Con. The right C button works independently in Joy-Con 2 and Switch 2 Pro modes.

## Supported Features

| Feature | Details |
| :--- | :--- |
| **Switch 2 Pro (BLE &amp; USB-C)** | Native WinRT BLE &amp; WinUSB/HID, read-only SPI stick calibration, native `0..9` battery readout, independent GL, GR and C inputs or local remapping, preserves console pairing |
| **Joy-Con 2 (L + R &amp; Optical Mouse)** | Connect either side or both over Bluetooth, use a single controller sideways, and reconnect one side mid-session. Each side supports optical mouse input with 5 ms smoothing, immediate stops, and distance and orientation checks. |
| **Switch 1 Pro (Bluetooth &amp; USB-C)** | Classic Bluetooth in-app discovery &amp; pairing (skips stale Windows Bluetooth cache) plus USB-C HID, with read-only factory/user SPI stick &amp; IMU calibration |
| **Interactive Pairing Guides** | Built-in vector blueprint animations inside the main window for Switch 2 Pro (wireless &amp; USB-C), Switch Pro (wireless &amp; USB-C), and Joy-Con 2 (wireless) |
| **Live output switching** | Switch profiles without reconnecting the physical controller. Xbox 360 output supports ABXY by position or by label |
| **6-Axis Motion &amp; Dual-Band HD Rumble** | 2-second stationary gyro calibration; real-time Switch Pro to Switch 2 / Joy-Con 2 HD Rumble translation plus XInput dual-motor synthesis with LRA safety ceilings and guaranteed stop-rumble on disconnect or sleep |
| **Anti-Cheat Auto-Release** | Automatically disconnects and releases the virtual USB controller when strict kernel anti-cheat games (such as VALORANT / League of Legends) launch, and blocks reconnect while running |
| **10 Languages, Diagnostics &amp; Auto-Updates** | 10 UI languages, system sleep auto-disconnect protection, local rolling log (`%LocalAppData%\GamepadlyDesktop\desktop.log`), and SHA-256 verified updates |

**Switch 2 Pro output** sends GL, GR and C as separate inputs to compatible software. With **Switch Pro** or **Xbox 360** output, use **Extra Buttons** to map them to standard buttons, such as C to R3. Only Switch Pro output supports Capture as a mapping target. Switching back to Switch 2 Pro keeps your mappings saved but inactive. Audio through the 3.5 mm jack is not supported.

## Trust & Safety

- **Read-only &amp; motor-safe**: Never writes to controller Flash or NVRAM, and always sends a zero-amplitude stop-rumble packet on disconnect, sleep, or shutdown. Switch 2 Pro / Joy-Con 2 wireless BLE and USB-C across all controllers preserve console pairing; Switch 1 Pro over Classic Bluetooth uses standard Windows pairing, which replaces its single console pairing slot (use USB-C to keep console pairing).
- **Loopback-only &amp; zero telemetry**: The local USB/IP bridge binds strictly to `127.0.0.1` and sends zero analytics. Optional update checks query GitHub Releases over HTTPS only and can be disabled in-app.
- **Unsigned binary (SmartScreen)**: Prebuilt releases (~82 MB, .NET 10 bundled) are currently unsigned. On first run, click **More info -> Run anyway**, verify `SHA256SUMS.txt`, or build from source below.
- **Switch 2 Pro and Joy-Con 2 over Bluetooth** target 133 Hz on Windows 11. The app requests a 7.5 ms interval for each controller and falls back to a Windows preset if the request fails or input stays slow or unstable. Joy-Con 2 controllers negotiate independently. The app shows the measured rate for each side, even when both control one virtual gamepad.
- **Troubleshooting logs** are in `%LocalAppData%\GamepadlyDesktop\desktop.log` or next to the portable executable. Look for `[BLE] FD2` (Switch 2 Pro), `[JC2-L] FD2` or `[JC2-R] FD2` to check the negotiated interval (`interval`) and valid reports per second (`parsedHz`). Remove device addresses before sharing logs.
- **Full threat model**: See [`SECURITY.md`](./SECURITY.md) for driver verification, update validation, and vulnerability reporting.

<details>
<summary><strong>How it works, portable mode, checksums &amp; clean uninstall</strong></summary>

```text
Switch 1 Pro / Switch 2 Pro / Joy-Con 2 (WinRT BLE / Classic BT / USB-C)
  └─► Gamepadly Desktop (single tray process, 127.0.0.1 USB/IP v1.1.1 server)
        ├─► usbip-win2 (Microsoft WHQL-signed, BSD-2-Clause virtual USB driver)
        │     ├─► Virtual Switch 2 Pro (057E:2069, Switch 2 Pro or combined Joy-Con 2)
        │     ├─► Virtual Joy-Con 2 (L 057E:2067 / R 057E:2066)
        │     ├─► Virtual Joy-Con   (L 057E:2006 / R 057E:2007)
        │     ├─► Virtual Xbox 360 (045E:028E -> Windows xusb22.sys / XInput)
        │     └─► Virtual Switch Pro (057E:2009 -> Steam, SDL, Emulators & WebHID)
        └─► Joy-Con 2 Optical Mouse (BLE movement -> ~200 Hz / 5 ms Windows mouse input)
```

- **Portable mode**: By default, `GamepadlyDesktop.exe` standardizes into `%LocalAppData%\Gamepadly\Desktop\` to keep one Windows 11 tray entry across upgrades. Place an empty `gamepadly-desktop.portable` file (or `portable` in a dedicated folder) next to the EXE, or pass `--portable` to run strictly in place.
- **Verify SHA-256** (compare with `SHA256SUMS.txt` on the release page):
  ```powershell
  (Get-FileHash .\GamepadlyDesktop.exe -Algorithm SHA256).Hash.ToLowerInvariant()
  ```
- **Clean uninstall**: Quit from the tray and delete `%LocalAppData%\Gamepadly\Desktop\` and `%LocalAppData%\GamepadlyDesktop\` (or uninstall via **Windows Settings -> Apps** if installed with Setup). To also remove the virtual driver, uninstall **USBip** in **Windows Settings -> Apps** (reboot first if a virtual controller was active in the current session).

</details>

<details>
<summary><strong>Build from source, CLI &amp; project structure</strong></summary>

Requires Windows 10 (Build 19041+) or Windows 11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/).

```powershell
# Run all unit & loopback protocol tests (no physical controller required)
dotnet test

# Run the desktop app or CLI
dotnet run --project src/Gamepadly.Desktop.App
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --controller pro2 --output pro1 --gl l3 --gr r3 --c plus
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --controller joycon2 --output joycon1
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --controller joycon2 --output pro2

# Package standalone EXE (omit -SkipInstaller to also build Setup EXE via Inno Setup 6)
.\installer\build-installer.ps1 -Version <version> -SkipInstaller
```

To test Setup, run [Build & Release](./.github/workflows/ci-release.yml) manually in GitHub Actions. The [installer tests](./installer/test-setup.ps1) use disposable Windows VMs to install USBip, upgrade a previous release, check driver failures and uninstall Desktop. A manual run does not publish a release.

- `src/Gamepadly.Desktop.Core/`: Protocol parsers, Joy-Con 2 optical mouse &amp; pairing guide specs, stick/gyro SPI calibration, HD Rumble translator, virtual HID state machines, loopback USB/IP server
- `src/Gamepadly.Desktop.Platform/`: WinRT BLE, Classic Bluetooth, WinUSB/HID, driver tools, process checks, logging and mouse input
- `src/Gamepadly.Desktop.Ui/`: WPF theme, icons and vector pairing guides
- `src/Gamepadly.Desktop.Windows/`: Bridge sessions, settings and updates
- `src/Gamepadly.Desktop.App/`: WPF tray application
- `src/Gamepadly.Desktop.Cli/`: CLI (`doctor`, `scan`, `run`) for diagnostics and scripting
- `installer/` &amp; `tests/`: Inno Setup packaging script and xUnit/integration test suites

Reference the matching project and replace the namespace prefix `Gamepadly.Desktop.Windows` with `Gamepadly.Desktop.Platform` for transports and drivers, and `Gamepadly.Desktop.App` with `Gamepadly.Desktop.Ui` for pairing controls. Use `Gamepadly.Desktop.Ui.Branding.AppIconFactory` for icons. Rebuild callers after migration.

</details>

---

Gamepadly Desktop is free, ad-free, and MIT open source. If it helped you connect your controller on PC, giving this repository a **Star** helps other players find it, and optional support on **[itch.io](https://gamepadly.itch.io/gamepadly-desktop)** helps fund new controllers for hardware testing.

Part of the **[Gamepadly](https://gamepadly.com)** ecosystem · [`@gamepadly/sdk`](https://github.com/gamepadly/gamepadly-sdk) · Licensed under [MIT](./LICENSE) ([`NOTICE.md`](./NOTICE.md))
