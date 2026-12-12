using System.Globalization;
using Gamepadly.Desktop.Windows.Driver;
using Gamepadly.Desktop.Windows.Transport;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro1;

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
            Bridges a Nintendo Switch 2 Pro Controller (BLE / USB-C) to a virtual Switch Pro 1 (057E:2009) via usbip-win2.

            Usage:
              gamepadly-desktop-cli doctor
              gamepadly-desktop-cli scan [--seconds 8]
              gamepadly-desktop-cli run [options]

            Run options:
              --auto                Prefer wired USB-C if plugged in, otherwise scan BLE (default)
              --ble                 Connect via WinRT Bluetooth LE only
              --usb                 Connect via wired USB-C only
              --virtual-only        Attach virtual Switch Pro 1 without a physical controller (driver test)
              --address <MAC>       Connect directly to a known Switch 2 Pro BLE MAC (e.g. AA:BB:CC:DD:EE:FF)
              --deadzone <0..20>    Stick inner deadzone percentage (default: 4)
              --rumble-gain <0..2>  HD Rumble 2 output gain multiplier (default: 1.0)
              --gl <button>         Map left back button GL (e.g. a, b, x, y, l3, r3, zl, zr, none)
              --gr <button>         Map right back button GR (e.g. a, b, x, y, l3, r3, zl, zr, none)
              --port <1024..65535>  Localhost USB/IP TCP port (default: 3240)
              --scan-seconds <N>    BLE scan window in seconds (default: 10)
              --no-attach           Start USB/IP server without invoking usbip.exe attach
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

        IReadOnlyList<PhysicalPro2UsbDevice> usbDevices = Pro2UsbTransport.EnumerateDevices();
        Console.WriteLine($"Physical Switch 2 Pro (USB-C) detected: {usbDevices.Count}");
        foreach (PhysicalPro2UsbDevice d in usbDevices)
        {
            Console.WriteLine($"  - {d.ProductName} | {d.PhysicalParentId} (in={d.InputReportLength}B out={d.OutputReportLength}B)");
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
            if (args[i] == "--seconds" && i + 1 < args.Length && int.TryParse(args[i + 1], out int s))
            {
                seconds = Math.Clamp(s, 2, 30);
                i++;
            }
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        Console.WriteLine($"Scanning BLE advertisements for {seconds}s... Put Switch 2 Pro in sync/wake mode.");
        try
        {
            IReadOnlyList<BleScanCandidate> list = await Pro2BleTransport.ScanAsync(
                TimeSpan.FromSeconds(seconds),
                Console.WriteLine,
                cts.Token).ConfigureAwait(false);

            Console.WriteLine($"\nFound {list.Count} candidate(s):");
            foreach (BleScanCandidate c in list)
            {
                Console.WriteLine($"  {c.FormattedAddress}  RSSI={c.Rssi,4} dBm  Score={c.Score,3}  NintendoMfg={c.HasNintendoCompanyId}  Name=\"{c.Name}\"");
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
        ulong? bleAddress = null;
        double deadzone = 4.0;
        double rumbleGain = 1.0;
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
                case "--auto": mode = "auto"; break;
                case "--ble": mode = "ble"; break;
                case "--usb": mode = "usb"; break;
                case "--virtual-only": mode = "virtual"; break;
                case "--no-attach": autoAttach = false; break;
                case "--trace": trace = true; break;
                case "--address" when i + 1 < args.Length:
                    if (!Pro2BleTransport.TryParseBluetoothAddress(args[++i], out ulong parsedAddr))
                    {
                        Console.Error.WriteLine("Invalid --address format. Expected AA:BB:CC:DD:EE:FF");
                        return 1;
                    }
                    bleAddress = parsedAddr;
                    mode = "ble";
                    break;
                case "--deadzone" when i + 1 < args.Length:
                    if (double.TryParse(args[++i], CultureInfo.InvariantCulture, out double dz)) deadzone = dz;
                    break;
                case "--rumble-gain" when i + 1 < args.Length:
                    if (double.TryParse(args[++i], CultureInfo.InvariantCulture, out double rg)) rumbleGain = rg;
                    break;
                case "--gl" when i + 1 < args.Length:
                    string glArg = args[++i];
                    if (!BackButtonMapping.TryParseTarget(glArg, out gripLeftTarget))
                    {
                        Console.Error.WriteLine($"Invalid --gl button target: {glArg}");
                        return 1;
                    }
                    break;
                case "--gr" when i + 1 < args.Length:
                    string grArg = args[++i];
                    if (!BackButtonMapping.TryParseTarget(grArg, out gripRightTarget))
                    {
                        Console.Error.WriteLine($"Invalid --gr button target: {grArg}");
                        return 1;
                    }
                    break;
                case "--port" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out int p) && p is >= 1024 and <= 65535) tcpPort = p;
                    break;
                case "--scan-seconds" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out int sc)) scanSeconds = Math.Clamp(sc, 2, 60);
                    break;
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
        var parser = new Pro2ReportParser(normalizer);
        IPro2Transport? transport = null;

        try
        {
            if (mode != "virtual")
            {
                transport = await ConnectPhysicalAsync(mode, bleAddress, scanSeconds, parser, rumbleGain, cts.Token)
                    .ConfigureAwait(false);
            }
            else
            {
                Console.WriteLine("[MAIN] Running in --virtual-only mode (no physical Switch 2 Pro required).");
            }

            const string busId = "1-1";
            var backButtons = new BackButtonMapping(gripLeftTarget, gripRightTarget).Sanitize();
            if (backButtons.IsActive)
            {
                Console.WriteLine($"[MAIN] Back buttons: GL -> {backButtons.GripLeft}, GR -> {backButtons.GripRight}");
            }

            using var virtualPro1 = new VirtualSwitchPro1Device(busId: busId, devNum: 1, log: Console.WriteLine);

            await using var pipeline = new Switch2ToPro1Pipeline(transport, virtualPro1, Console.WriteLine, backButtons);
            await using var server = new UsbipLocalServer(virtualPro1, tcpPort, Console.WriteLine, trace);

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
                Console.WriteLine($"[USBIP] Attaching virtual Switch Pro 1 (057E:2009) via usbip-win2 on 127.0.0.1:{tcpPort}...");
                var (ok, vhciPort, output) = await usbip.AttachLocalAsync(tcpPort, busId, cts.Token).ConfigureAwait(false);
                if (!ok)
                {
                    Console.Error.WriteLine($"[USBIP] Attach failed: {output}");
                    return 1;
                }
                attachedVhciPort = vhciPort;
                Console.WriteLine($"[USBIP] Attached virtual Switch Pro 1 on VHCI port {attachedVhciPort?.ToString() ?? "?"}!");
            }

            Console.WriteLine("[MAIN] Bridge active! Press Ctrl+C to disconnect cleanly.\n");

            if (transport is not null)
            {
                transport.Disconnected += reason =>
                {
                    Console.WriteLine($"\n[MAIN] Physical controller lost: {reason}");
                    cts.Cancel();
                };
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

    private static async Task<IPro2Transport> ConnectPhysicalAsync(
        string mode,
        ulong? bleAddress,
        int scanSeconds,
        Pro2ReportParser parser,
        double rumbleGain,
        CancellationToken ct)
    {
        if (mode is "usb" or "auto")
        {
            IReadOnlyList<PhysicalPro2UsbDevice> usbDevices = Pro2UsbTransport.EnumerateDevices();
            if (usbDevices.Count > 0)
            {
                Console.WriteLine($"[MAIN] Detected wired Switch 2 Pro: {usbDevices[0].ProductName}");
                var usb = new Pro2UsbTransport(parser, rumbleGain, Console.WriteLine);
                try
                {
                    await usb.ConnectAsync(usbDevices[0], ct).ConfigureAwait(false);
                    return usb;
                }
                catch
                {
                    await usb.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            if (mode == "usb")
            {
                throw new IOException("No physical Switch 2 Pro USB-C device (057E:2069) found.");
            }
        }

        var ble = new Pro2BleTransport(parser, rumbleGain, Console.WriteLine);
        try
        {
            await ble.ConnectAsync(bleAddress, TimeSpan.FromSeconds(scanSeconds), ct).ConfigureAwait(false);
            return ble;
        }
        catch
        {
            await ble.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task MonitorLoopAsync(Switch2ToPro1Pipeline pipeline, UsbipLocalServer server, CancellationToken ct)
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
            string modeStr = $"mode=0x{pipeline.VirtualDevice.ReportMode:X2} imu={(pipeline.VirtualDevice.ImuEnabled ? "on" : "off")} led=0x{pipeline.VirtualDevice.PlayerLedMask:X1}";

            Console.Write(
                $"\r[LIVE] {transportStr} | host={(server.IsHostAttached ? "attached" : "wait")} {modeStr} | " +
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
