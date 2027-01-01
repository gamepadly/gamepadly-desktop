# Security Policy

## Architecture & Threat Model

Gamepadly Desktop runs a local loopback USB/IP v1.1.1 server on Windows to bridge physical controllers (Nintendo Switch 2 Pro, Switch Pro, and Joy-Con 2 over native WinRT Bluetooth LE, Classic Bluetooth, or USB-C WinUSB/HID) into local virtual controllers (Switch 2 Pro, Switch Pro, Joy-Con 2, Joy-Con, or Xbox 360) via the Microsoft WHCP-signed, BSD-2-Clause `usbip-win2` driver.

Security and hardware-safety controls enforced across the codebase:

1. **Loopback-Only Binding & Resource Bounds (`UsbipLocalServer.cs`)**:
   - Binds strictly to `IPAddress.Loopback` (`127.0.0.1`), never exposing any port on LAN/WAN interfaces.
   - Caps concurrent TCP connections (`MaxConcurrentClients = 16`), applies a 5-second control-handshake timeout, rejects negative or oversized URB transfer lengths (`> 64 KB`), and guarantees clean URB unlinking (`USBIP_CMD_UNLINK`) without resource leaks.
2. **Read-Only Controller Safety (`Pro2ProtocolConstants.cs`, `Pro2RumbleEncoder.cs`)**:
   - Never writes to controller Flash, NVRAM, or BLE pairing tables (explicitly omits Switch 2 BLE pairing-commit command `0x15/0x03`; Switch 1 Pro Classic Bluetooth uses standard Windows pairing, which replaces its single console slot, whereas Switch 2 Pro / Joy-Con 2 BLE and all USB-C modes preserve console pairing).
   - Emits neutral zero-amplitude stop rumble packets on disconnect, app exit, or Windows session shutdown, and detaches virtual USB/IP ports cleanly.
3. **Physical USB Chain Isolation (`Pro2UsbTransport.cs`)**:
   - Verifies the full PnP ancestor chain via `cfgmgr32` and strictly excludes `USBIP` / `ROOT\USB` / `BTHENUM` nodes so virtualized controllers can never form feedback loops.
4. **Verified One-Click Driver Installation (`UsbipDriverInstaller.cs`)**:
   - Triggered only when the user explicitly clicks **Install Driver** while `usbip-win2` is missing.
   - Enforces HTTPS-only downloads with manual redirect validation (`MaxRedirects = 5`) restricted strictly to `github.com` and `*.githubusercontent.com`, enforces a 100 MB safety cap, performs constant-time **SHA-256 verification** against the pinned official `usbip-win2` release digest before launching elevated installation, and removes the temporary installer immediately after completion.
5. **Verified Application Updates (`AppUpdateManager.cs`, `AppDeploymentManager.cs`)**:
   - Optional automatic update checks (on by default, toggleable via **Auto-check updates** or `"CheckUpdatesOnLaunch": false` in `settings.json`) query only `https://github.com/gamepadly/gamepadly-desktop/releases/latest` (with fallback to `https://api.github.com/repos/gamepadly/gamepadly-desktop/releases/latest`) on launch and periodically every 12 hours, issuing at most one native Windows notification per release version.
   - Before replacing or executing any downloaded update, Gamepadly Desktop enforces HTTPS host allowlists (`github.com`, `*.githubusercontent.com`), downloads `SHA256SUMS.txt`, validates the PE (`MZ`) header, and verifies the binary digest using constant-time SHA-256 comparison (`CryptographicOperations.FixedTimeEquals`), deleting any file that fails validation.
   - Contains zero telemetry, crash reporting, ads, or analytics endpoints.
6. **Zero External Binaries in Source Control**:
   - Source control contains pure source code and first-party visual assets only; release builds fetch and SHA-256 verify `usbip-win2` cleanly during packaging.

## Reporting a Vulnerability

Please report security vulnerabilities privately via GitHub Security Advisories on `gamepadly/gamepadly-desktop` or email `security@gamepadly.com`. Do not open public issues with exploit details.
