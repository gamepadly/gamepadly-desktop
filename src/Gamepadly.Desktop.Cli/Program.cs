using System.Globalization;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro1;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro1;
using Gamepadly.Desktop.Core.VirtualXbox360;
using Gamepadly.Desktop.Windows.Driver;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Transport;

namespace Gamepadly.Desktop.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        string command = args[0].ToLowerInvariant();
        string[] rest = args[1..];

        return command switch
        {
            "doctor" => await RunDoctorAsync().ConfigureAwait(false),
            "scan" => await RunScanAsync(rest).ConfigureAwait(false),
            "run" => await RunBridgeAsync(rest).ConfigureAwait(false),
            _ => UnknownCommand(command)
        };
    }

    private static int UnknownCommand(string cmd)
    {
        Console.Error.WriteLine($"Unknown command: {cmd}");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            Gamepadly Desktop (Clean-Room MIT CLI)
            Bridges Nintendo Switch 2 Pro (BLE / USB-C), Switch 2 Joy-Con 2 (Dual BLE + Optical Mouse),
            or Switch Pro 1 (USB-C / Bluetooth HID) to a virtual Xbox 360 (045E:028E) or Switch Pro 1 (057E:2009) via usbip-win2.

            Usage:
              gamepadly-desktop-cli doctor
              gamepadly-desktop-cli scan [--seconds 8]
              gamepadly-desktop-cli run [options]

            Run options:
              --auto                   Prefer wired USB-C if plugged in, otherwise wireless (default)
              --ble                    Connect wirelessly only (Switch 2 Pro / Joy-Con 2 BLE or paired Switch Pro BT)
              --usb                    Connect via wired USB-C only
              --controller <type>      Physical controller: auto | pro2 | pro1 | joycon2 (default: auto)
              --output <profile>       Virtual output: xbox360 | pro1 (default: pro1)
              --abxy <layout>          Xbox 360 face buttons: xbox (positional B->A, default) | nintendo (literal)
              --virtual-only           Attach virtual controller without a physical controller (driver test)
              --address <MAC>          Connect directly to a known Switch 2 Pro BLE MAC (e.g. AA:BB:CC:DD:EE:FF)
              --no-mouse               Disable Joy-Con 2 optical mouse cursor mode
              --mouse-speed <0.3..3>   Joy-Con 2 optical mouse speed multiplier (default: 1.0)
              --deadzone <0..20>       Stick inner deadzone percentage (default: 0)
              --rumble-gain <0..2>     Rumble output gain multiplier (default: 1.0)
              --gl <button>            Map Switch 2 Pro GL back button (e.g. a, b, x, y, l3, r3, zl, zr, none)
              --gr <button>            Map Switch 2 Pro GR back button (e.g. a, b, x, y, l3, r3, zl, zr, none)
              --port <1024..65535>     Localhost USB/IP TCP port (default: 3240)
              --scan-seconds <N>       BLE scan window in seconds (default: 10)
              --no-attach              Start USB/IP server without invoking usbip.exe attach
              --trace                  Log USB/IP control & endpoint traffic
            """);
    }

    private static async Task<int> RunDoctorAsync()
    {
        Console.WriteLine("=== Gamepadly Desktop Doctor ===");
        Console.WriteLine($"OS: {Environment.OSVersion}");

        UsbipWin2Client? usbip = UsbipWin2Client.TryLocate();
        if (usbip is null)
        {
            Console.WriteLine("usbip-win2 CLI: NOT FOUND (install usbip-win2 to C:\\Program Files\\USBip\\usbip.exe)");
        }
        else
        {
            var ver = await usbip.GetVersionAsync().ConfigureAwait(false);
            Console.WriteLine($"usbip-win2 CLI: {usbip.ExePath} (version: {ver.StdOut.Trim()})");
            var ports = await usbip.ListPortsAsync().ConfigureAwait(false);
            Console.WriteLine(string.IsNullOrWhiteSpace(ports.StdOut)
                ? "Active USB/IP virtual ports: none"
                : $"Active USB/IP virtual ports:\n{ports.StdOut.TrimEnd()}");
        }

        IReadOnlyList<PhysicalPro2UsbDevice> pro2UsbDevices = Pro2UsbTransport.EnumerateDevices();
        Console.WriteLine($"Physical Switch 2 Pro (USB-C) detected: {pro2UsbDevices.Count}");
        foreach (PhysicalPro2UsbDevice d in pro2UsbDevices)
        {
            Console.WriteLine($"  - {d.ProductName} | {d.PhysicalParentId} (in={d.InputReportLength}B out={d.OutputReportLength}B)");
        }

        IReadOnlyList<PhysicalPro1Device> pro1Devices = Pro1HidTransport.EnumerateDevices();
        Console.WriteLine($"Physical Switch Pro 1 (HID) detected: {pro1Devices.Count}");
        foreach (PhysicalPro1Device d in pro1Devices)
        {
            Console.WriteLine($"  - {d.DisplayLabel} | {d.PhysicalParentId} (in={d.InputReportLength}B out={d.OutputReportLength}B)");
        }

        BleAdapterStatus bleStatus = await Pro2BleTransport.ProbeAdapterAsync().ConfigureAwait(false);
        Console.WriteLine($"Bluetooth LE adapter: {bleStatus.Summary}");

        return usbip is null ? 1 : 0;
    }

    private static async Task<int> RunScanAsync(string[] args)
    {
        int seconds = 8;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h":
                case "--help":
                    PrintUsage();
                    return 0;
                case "--seconds":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --seconds. Expected integer 2..30.");
                        return 1;
                    }
                    string secArg = args[++i];
                    if (!int.TryParse(secArg, CultureInfo.InvariantCulture, out int s) || s is < 2 or > 30)
                    {
                        Console.Error.WriteLine($"Invalid --seconds value: {secArg}. Expected integer 2..30.");
                        return 1;
                    }
                    seconds = s;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown option for scan: {args[i]}");
                    PrintUsage();
                    return 1;
            }
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        Console.WriteLine($"Scanning BLE advertisements for {seconds}s... Put Switch 2 Pro or Joy-Con 2 in sync/wake mode.");
        try
        {
            IReadOnlyList<BleScanCandidate> list = await Pro2BleTransport.ScanAsync(
                TimeSpan.FromSeconds(seconds),
                Console.WriteLine,
                cts.Token).ConfigureAwait(false);

            Console.WriteLine($"\nFound {list.Count} candidate(s):");
            foreach (BleScanCandidate c in list)
            {
                Console.WriteLine($"  {c.FormattedAddress}  Kind={c.DeviceKind,-12}  Adv={c.AdvertisementKind,-9}  RSSI={c.Rssi,4} dBm  Score={c.Score,3}  Name=\"{c.Name}\"");
            }
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("\n[SCAN] Cancelled.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ERROR] {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunBridgeAsync(string[] args)
    {
        string mode = "auto";
        string controllerPref = "auto";
        VirtualOutputProfile? explicitOutput = null;
        FaceButtonLayout faceLayout = FaceButtonLayout.PositionalXbox;
        ulong? bleAddress = null;
        double deadzone = StickDeadzoneConfig.DefaultPercent;
        double rumbleGain = 1.0;
        bool joyCon2Mouse = true;
        double joyCon2MouseSpeed = 1.0;
        BackButtonTarget gripLeftTarget = BackButtonTarget.None;
        BackButtonTarget gripRightTarget = BackButtonTarget.None;
        int tcpPort = UsbipLocalServer.DefaultPort;
        int scanSeconds = 10;
        bool autoAttach = true;
        bool trace = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h":
                case "--help":
                    PrintUsage();
                    return 0;
                case "--auto": mode = "auto"; break;
                case "--ble": mode = "ble"; break;
                case "--usb": mode = "usb"; break;
                case "--virtual-only": mode = "virtual"; break;
                case "--no-attach": autoAttach = false; break;
                case "--no-mouse": joyCon2Mouse = false; break;
                case "--trace": trace = true; break;
                case "--mouse-speed":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --mouse-speed. Expected number 0.3..3.0");
                        return 1;
                    }
                    string msArg = args[++i];
                    if (!double.TryParse(msArg, CultureInfo.InvariantCulture, out double ms) ||
                        !double.IsFinite(ms) || ms is < 0.3 or > 3.0)
                    {
                        Console.Error.WriteLine($"Invalid --mouse-speed value: {msArg}. Expected number 0.3..3.0");
                        return 1;
                    }
                    joyCon2MouseSpeed = ms;
                    break;
                case "--controller":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --controller. Expected auto | pro2 | pro1 | joycon2");
                        return 1;
                    }
                    string ctrlArg = args[++i].Trim().ToLowerInvariant();
                    if (ctrlArg is not ("auto" or "pro2" or "pro1" or "joycon2" or "jc2"))
                    {
                        Console.Error.WriteLine($"Invalid --controller value: {ctrlArg}. Expected auto | pro2 | pro1 | joycon2");
                        return 1;
                    }
                    controllerPref = ctrlArg == "jc2" ? "joycon2" : ctrlArg;
                    break;
                case "--output":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --output. Expected xbox360 | pro1");
                        return 1;
                    }
                    string outArg = args[++i];
                    if (!ControllerProfileParser.TryParseOutputProfile(outArg, out VirtualOutputProfile parsedOut))
                    {
                        Console.Error.WriteLine($"Invalid --output value: {outArg}. Expected xbox360 | pro1");
                        return 1;
                    }
                    explicitOutput = parsedOut;
                    break;
                case "--abxy":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --abxy. Expected xbox | nintendo");
                        return 1;
                    }
                    string abxyArg = args[++i];
                    if (!ControllerProfileParser.TryParseFaceButtonLayout(abxyArg, out faceLayout))
                    {
                        Console.Error.WriteLine($"Invalid --abxy value: {abxyArg}. Expected xbox | nintendo");
                        return 1;
                    }
                    break;
                case "--address":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --address. Expected AA:BB:CC:DD:EE:FF");
                        return 1;
                    }
                    if (!Pro2BleTransport.TryParseBluetoothAddress(args[++i], out ulong parsedAddr))
                    {
                        Console.Error.WriteLine("Invalid --address format. Expected AA:BB:CC:DD:EE:FF");
                        return 1;
                    }
                    bleAddress = parsedAddr;
                    mode = "ble";
                    controllerPref = "pro2";
                    break;
                case "--deadzone":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --deadzone. Expected number 0..20");
                        return 1;
                    }
                    string dzArg = args[++i];
                    if (!double.TryParse(dzArg, CultureInfo.InvariantCulture, out double dz) ||
                        !double.IsFinite(dz) || dz is < 0.0 or > 20.0)
                    {
                        Console.Error.WriteLine($"Invalid --deadzone value: {dzArg}. Expected number 0..20");
                        return 1;
                    }
                    deadzone = dz;
                    break;
                case "--rumble-gain":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --rumble-gain. Expected number 0..2");
                        return 1;
                    }
                    string rgArg = args[++i];
                    if (!double.TryParse(rgArg, CultureInfo.InvariantCulture, out double rg) ||
                        !double.IsFinite(rg) || rg is < 0.0 or > 2.0)
                    {
                        Console.Error.WriteLine($"Invalid --rumble-gain value: {rgArg}. Expected number 0..2");
                        return 1;
                    }
                    rumbleGain = rg;
                    break;
                case "--gl":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --gl");
                        return 1;
                    }
                    string glArg = args[++i];
                    if (!BackButtonMapping.TryParseTarget(glArg, out gripLeftTarget))
                    {
                        Console.Error.WriteLine($"Invalid --gl button target: {glArg}");
                        return 1;
                    }
                    break;
                case "--gr":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --gr");
                        return 1;
                    }
                    string grArg = args[++i];
                    if (!BackButtonMapping.TryParseTarget(grArg, out gripRightTarget))
                    {
                        Console.Error.WriteLine($"Invalid --gr button target: {grArg}");
                        return 1;
                    }
                    break;
                case "--port":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --port. Expected integer 1024..65535");
                        return 1;
                    }
                    string portArg = args[++i];
                    if (!int.TryParse(portArg, CultureInfo.InvariantCulture, out int p) || p is < 1024 or > 65535)
                    {
                        Console.Error.WriteLine($"Invalid --port value: {portArg}. Expected integer 1024..65535");
                        return 1;
                    }
                    tcpPort = p;
                    break;
                case "--scan-seconds":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --scan-seconds. Expected integer 2..60");
                        return 1;
                    }
                    string scArg = args[++i];
                    if (!int.TryParse(scArg, CultureInfo.InvariantCulture, out int sc) || sc is < 2 or > 60)
                    {
                        Console.Error.WriteLine($"Invalid --scan-seconds value: {scArg}. Expected integer 2..60");
                        return 1;
                    }
                    scanSeconds = sc;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown option: {args[i]}");
                    PrintUsage();
                    return 1;
            }
        }

        UsbipWin2Client? usbip = autoAttach ? UsbipWin2Client.TryLocate() : null;
        if (autoAttach && usbip is null)
        {
            Console.Error.WriteLine("usbip-win2 CLI not found at C:\\Program Files\\USBip\\usbip.exe. Install usbip-win2 or pass --no-attach.");
            return 1;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            Console.WriteLine("\n[MAIN] Stopping bridge safely...");
            cts.Cancel();
        };

        var normalizer = new StickNormalizer { Deadzones = new StickDeadzoneConfig(deadzone, deadzone).Normalize() };
        var gyroCal = new Pro2GyroCalibration();
        var pro2Parser = new Pro2ReportParser(normalizer, gyroCal);
        var pro1Parser = new Pro1ReportParser(normalizer, gyroCal);
        IControllerTransport? transport = null;

        try
        {
            if (mode != "virtual")
            {
                transport = await ConnectPhysicalAsync(
                    mode,
                    controllerPref,
                    bleAddress,
                    scanSeconds,
                    pro2Parser,
                    pro1Parser,
                    deadzone,
                    rumbleGain,
                    joyCon2Mouse,
                    joyCon2MouseSpeed,
                    cts.Token).ConfigureAwait(false);
            }
            else
            {
                Console.WriteLine("[MAIN] Running in --virtual-only mode (no physical controller required).");
            }

            VirtualOutputProfile targetOutput = explicitOutput ?? VirtualOutputProfile.SwitchPro1;

            if (transport is not null)
            {
                if (transport is Pro1HidTransport connectedPro1)
                {
                    // Do not put physical Switch 1 Pro Bluetooth to sleep if virtual bridge startup fails
                    // or is cancelled before entering the active monitor loop.
                    connectedPro1.DisconnectBluetoothOnDispose = false;
                }
                bool allowPro1ToPro1 = !(transport is Pro1HidTransport pro1 && pro1.IsDevVirtualUsbip);
                targetOutput = BridgeControllerService.ResolveEffectiveOutputProfile(
                    transport.ControllerKind,
                    targetOutput,
                    allowPro1ToPro1: allowPro1ToPro1);
            }

            const string busId = "1-1";
            var backButtons = new BackButtonMapping(gripLeftTarget, gripRightTarget).Sanitize();
            if (backButtons.IsActive)
            {
                Console.WriteLine($"[MAIN] Back buttons: GL -> {backButtons.GripLeft}, GR -> {backButtons.GripRight}");
            }

            using IVirtualControllerDevice virtualDev = targetOutput == VirtualOutputProfile.Xbox360
                ? new VirtualXbox360Device(busId: busId, devNum: 1, faceButtonLayout: faceLayout, log: Console.WriteLine)
                : new VirtualSwitchPro1Device(busId: busId, devNum: 1, log: Console.WriteLine);

            if (targetOutput == VirtualOutputProfile.Xbox360)
            {
                Console.WriteLine($"[MAIN] Virtual output: Xbox 360 (045E:028E), ABXY layout={faceLayout}");
            }

            await using var pipeline = new ControllerBridgePipeline(transport, virtualDev, Console.WriteLine, backButtons, faceLayout);
            await using var server = new UsbipLocalServer(virtualDev, tcpPort, Console.WriteLine, trace);

            // Detach any stale virtual ports left over from an abnormal previous exit on this TCP port.
            if (usbip is not null)
            {
                foreach (int stalePort in await usbip.FindAttachedPortsForLocalServerAsync(tcpPort, cts.Token).ConfigureAwait(false))
                {
                    Console.WriteLine($"[USBIP] Cleaning up stale virtual port {stalePort}...");
                    await usbip.DetachPortAsync(stalePort, cts.Token).ConfigureAwait(false);
                }
            }

            server.Start();

            int? attachedVhciPort = null;
            if (usbip is not null)
            {
                Console.WriteLine($"[USBIP] Attaching virtual {virtualDev.DeviceDisplayName} via usbip-win2 on 127.0.0.1:{tcpPort}...");
                var (ok, vhciPort, output) = await usbip.AttachLocalAsync(tcpPort, busId, cts.Token).ConfigureAwait(false);
                if (!ok)
                {
                    Console.Error.WriteLine($"[USBIP] Attach failed: {output}");
                    return 1;
                }
                attachedVhciPort = vhciPort;
                Console.WriteLine($"[USBIP] Attached virtual {virtualDev.DeviceDisplayName} on VHCI port {attachedVhciPort?.ToString() ?? "?"}!");
            }

            Console.WriteLine("[MAIN] Bridge active! Press Ctrl+C to disconnect cleanly.\n");

            if (transport is not null)
            {
                transport.Disconnected += reason =>
                {
                    if (transport is Pro1HidTransport lostPro1)
                    {
                        lostPro1.DisconnectBluetoothOnDispose = false;
                    }
                    Console.WriteLine($"\n[MAIN] Physical controller lost: {reason}");
                    cts.Cancel();
                };
                if (!transport.IsConnected)
                {
                    Console.WriteLine("\n[MAIN] Physical controller disconnected before bridge entered monitor loop.");
                    cts.Cancel();
                }
                else if (transport is Pro1HidTransport runningPro1 && !cts.IsCancellationRequested)
                {
                    // Bridge is now live; enable clean Bluetooth disconnect on intentional shutdown.
                    runningPro1.DisconnectBluetoothOnDispose = true;
                }
            }

            try
            {
                await MonitorLoopAsync(pipeline, server, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (usbip is not null)
                {
                    await DetachCleanupAsync(usbip, attachedVhciPort, tcpPort).ConfigureAwait(false);
                }
            }

            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("[MAIN] Cancelled.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ERROR] {ex.Message}");
            return 1;
        }
        finally
        {
            if (transport is not null)
            {
                await transport.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<IControllerTransport> ConnectPhysicalAsync(
        string mode,
        string controllerPref,
        ulong? bleAddress,
        int scanSeconds,
        Pro2ReportParser pro2Parser,
        Pro1ReportParser pro1Parser,
        double deadzone,
        double rumbleGain,
        bool joyCon2Mouse,
        double joyCon2MouseSpeed,
        CancellationToken ct)
    {
        if (controllerPref == "joycon2")
        {
            if (mode == "usb")
            {
                throw new IOException("Joy-Con 2 connects wirelessly over Bluetooth LE, not Wired USB.");
            }
            var jc2 = new JoyCon2PairBleTransport(
                deadzonePercent: deadzone,
                rumbleGain: rumbleGain,
                opticalMouseEnabled: joyCon2Mouse,
                opticalMouseSensitivity: joyCon2MouseSpeed,
                singleSideHorizontalMode: true,
                log: Console.WriteLine);
            try
            {
                await jc2.ConnectAsync(null, null, TimeSpan.FromSeconds(scanSeconds), ct).ConfigureAwait(false);
                return jc2;
            }
            catch
            {
                await jc2.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        if (controllerPref == "pro1")
        {
            IReadOnlyList<PhysicalPro1Device> allPro1 = Pro1HidTransport.EnumerateDevices();
            PhysicalPro1Device? chosen = mode switch
            {
                "usb" => allPro1.FirstOrDefault(d => d.Bus == Pro1ConnectionBus.Usb),
                "ble" => allPro1.FirstOrDefault(d => d.Bus == Pro1ConnectionBus.Bluetooth),
                _ => allPro1.FirstOrDefault()
            };

            if (chosen is null)
            {
                throw new IOException(mode == "ble"
                    ? "No paired Switch Pro 1 Bluetooth controller found. Pair in Windows Bluetooth settings first, or connect via USB-C."
                    : "No physical Switch Pro 1 (057E:2009) controller found.");
            }

            Console.WriteLine($"[MAIN] Detected Switch Pro 1: {chosen.DisplayLabel}");
            var pro1 = new Pro1HidTransport(pro1Parser, rumbleGain, Console.WriteLine);
            try
            {
                await pro1.ConnectAsync(chosen, ct).ConfigureAwait(false);
                return pro1;
            }
            catch
            {
                pro1.DisconnectBluetoothOnDispose = false;
                await pro1.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        if (mode is "usb" or "auto")
        {
            IReadOnlyList<PhysicalPro2UsbDevice> pro2Usb = Pro2UsbTransport.EnumerateDevices();
            if (pro2Usb.Count > 0)
            {
                Console.WriteLine($"[MAIN] Detected wired Switch 2 Pro: {pro2Usb[0].ProductName}");
                var usb = new Pro2UsbTransport(pro2Parser, rumbleGain, Console.WriteLine);
                try
                {
                    await usb.ConnectAsync(pro2Usb[0], ct).ConfigureAwait(false);
                    return usb;
                }
                catch
                {
                    await usb.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            if (controllerPref == "auto")
            {
                PhysicalPro1Device? pro1Usb = Pro1HidTransport.EnumerateDevices()
                    .FirstOrDefault(d => d.Bus == Pro1ConnectionBus.Usb);
                if (pro1Usb is not null)
                {
                    Console.WriteLine($"[MAIN] Detected wired Switch Pro 1: {pro1Usb.DisplayLabel}");
                    var pro1 = new Pro1HidTransport(pro1Parser, rumbleGain, Console.WriteLine);
                    try
                    {
                        await pro1.ConnectAsync(pro1Usb, ct).ConfigureAwait(false);
                        return pro1;
                    }
                    catch
                    {
                        pro1.DisconnectBluetoothOnDispose = false;
                        await pro1.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }
                }
            }

            if (mode == "usb")
            {
                throw new IOException("No physical Switch 2 Pro or Switch Pro 1 USB-C device found.");
            }
        }

        if (controllerPref == "auto" && bleAddress is null)
        {
            PhysicalPro1Device? pro1Bt = Pro1HidTransport.EnumerateDevices()
                .FirstOrDefault(d => d.Bus == Pro1ConnectionBus.Bluetooth);
            if (pro1Bt is not null)
            {
                Console.WriteLine($"[MAIN] Detected Bluetooth Switch Pro 1: {pro1Bt.DisplayLabel}");
                var pro1 = new Pro1HidTransport(pro1Parser, rumbleGain, Console.WriteLine);
                try
                {
                    await pro1.ConnectAsync(pro1Bt, ct).ConfigureAwait(false);
                    return pro1;
                }
                catch
                {
                    pro1.DisconnectBluetoothOnDispose = false;
                    await pro1.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }
        }

        bool scannedPro2Fresh = false;
        if (controllerPref == "auto" && bleAddress is null)
        {
            IReadOnlyList<BleScanCandidate> found = await Pro2BleTransport.ScanAsync(
                TimeSpan.FromSeconds(scanSeconds),
                Console.WriteLine,
                ct,
                stopEarlyOnExactMatch: true).ConfigureAwait(false);
            if (found.Count == 0)
            {
                throw new TimeoutException("No Switch 2 Pro or Joy-Con 2 BLE advertisement detected.");
            }
            if (Pro2ProtocolConstants.IsJoyCon2(found[0].DeviceKind))
            {
                BleScanCandidate? left = found.FirstOrDefault(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Left);
                BleScanCandidate? right = found.FirstOrDefault(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Right);
                var jc2 = new JoyCon2PairBleTransport(
                    deadzonePercent: deadzone,
                    rumbleGain: rumbleGain,
                    opticalMouseEnabled: joyCon2Mouse,
                    opticalMouseSensitivity: joyCon2MouseSpeed,
                    singleSideHorizontalMode: true,
                    log: Console.WriteLine);
                try
                {
                    await jc2.ConnectAsync(left?.Address, right?.Address, TimeSpan.FromSeconds(scanSeconds), ct, addressesFromFreshScan: true).ConfigureAwait(false);
                    return jc2;
                }
                catch
                {
                    await jc2.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }
            bleAddress = found[0].Address;
            scannedPro2Fresh = true;
        }

        var ble = new Pro2BleTransport(pro2Parser, rumbleGain, Console.WriteLine);
        try
        {
            await ble.ConnectAsync(bleAddress, TimeSpan.FromSeconds(scanSeconds), ct, skipAdvertisementWait: scannedPro2Fresh).ConfigureAwait(false);
            return ble;
        }
        catch
        {
            await ble.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task MonitorLoopAsync(ControllerBridgePipeline pipeline, UsbipLocalServer server, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);

            ControllerState s = pipeline.LatestState;
            string bat = s.Battery.HasLevel
                ? $"{s.Battery.LevelNineScale}/9(~{s.Battery.ApproximatePercent}%){(s.Battery.Charging ? " CHG" : "")}"
                : s.Battery.VoltageMillivolts > 0 ? $"{s.Battery.VoltageMillivolts}mV" : "n/a";
            string transportStr = pipeline.Transport is null
                ? "VirtualOnly"
                : $"{pipeline.Transport.TransportName} {pipeline.Transport.InputRateHz:F0}Hz";
            string outStr = pipeline.VirtualDevice.OutputProfile == VirtualOutputProfile.Xbox360
                ? $"x360({pipeline.FaceButtonLayout}) led=0x{pipeline.VirtualDevice.PlayerLedMask:X1}"
                : $"pro1(0x{pipeline.VirtualDevice.StatusCode:X2}) imu={(pipeline.VirtualDevice.ImuEnabled ? "on" : "off")} led=0x{pipeline.VirtualDevice.PlayerLedMask:X1}";

            Console.Write(
                $"\r[LIVE] {transportStr} | host={(server.IsHostAttached ? "attached" : "wait")} {outStr} | " +
                $"L({s.LeftX,4},{s.LeftY,4}) R({s.RightX,4},{s.RightY,4}) btn=0x{(uint)s.Buttons:X6} | " +
                $"bat={bat} | rumble={pipeline.TranslatedRumbles}   ");
        }
    }

    private static async Task DetachCleanupAsync(UsbipWin2Client usbip, int? knownPort, int tcpPort)
    {
        try
        {
            using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            if (knownPort.HasValue)
            {
                Console.WriteLine($"\n[USBIP] Detaching VHCI port {knownPort.Value}...");
                await usbip.DetachPortAsync(knownPort.Value, cleanupCts.Token).ConfigureAwait(false);
                return;
            }

            foreach (int p in await usbip.FindAttachedPortsForLocalServerAsync(tcpPort, cleanupCts.Token).ConfigureAwait(false))
            {
                Console.WriteLine($"\n[USBIP] Detaching VHCI port {p}...");
                await usbip.DetachPortAsync(p, cleanupCts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[USBIP] Detach cleanup warning: {ex.Message}");
        }
    }
}
