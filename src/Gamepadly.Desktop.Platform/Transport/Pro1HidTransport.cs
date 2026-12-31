using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro1;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Transport;
using Microsoft.Win32.SafeHandles;

namespace Gamepadly.Desktop.Platform.Transport;

public enum Pro1ConnectionBus
{
    Usb,
    Bluetooth
}

public sealed record PhysicalPro1Device(
    string HidPath,
    string InstanceId,
    string PhysicalParentId,
    Pro1ConnectionBus Bus,
    int InputReportLength,
    int OutputReportLength,
    string ProductName,
    bool IsDevVirtualUsbip = false,
    bool IsBleHid = false,
    string? BluetoothAddress = null)
{
    public string DisplayLabel => IsDevVirtualUsbip
        ? $"{ProductName} (Dev USBIP)"
        : Bus == Pro1ConnectionBus.Usb
            ? $"{ProductName} (USB-C)"
            : $"{ProductName} (Bluetooth)";
}

internal interface IBluetoothDisconnectPolicy
{
    bool DisconnectBluetoothOnDispose { get; set; }
}

/// <summary>
/// Pure user-mode Windows HID transport for Nintendo Switch Pro Controller 1 (057E:2009) over USB-C and Classic Bluetooth.
/// Guarantees:
/// - Strict cfgmgr32 PnP ancestor filtering to exclude virtual USBIP / ROOT\USB / ViGEm nodes (zero self-loop).
/// - Strict on-demand handle ownership: never opens read/write handles or sends 0x01 subcommands while idle/disconnected.
/// - Clean Bluetooth teardown on disconnect: sends session-only HCI disconnect/sleep (0x06 0x00) and falls back to
///   Windows IOCTL_BTH_DISCONNECT_DEVICE without writing controller Flash/NVRAM or deleting Windows pairing records.
/// - Read-only SPI calibration (0x603D / 0x8010 / 0x6020) with graceful fallback for third-party Switch-mode controllers.
/// - Hardware-safe LRA HD Rumble clamped to <= 0.85 with neutral stop-rumble on detach/shutdown.
/// </summary>
public sealed class Pro1HidTransport : IControllerTransport, IBluetoothDisconnectPolicy
{
    private readonly Pro1ReportParser _parser;
    private readonly Pro1HdRumblePassThroughScaler _pro1RumbleScaler = new();
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _rumbleSignal = new(0, 1);
    private readonly object _rumbleGate = new();

    private FileStream? _hidReader;
    private FileStream? _hidWriter;
    private CancellationTokenSource? _readLoopCts;
    private Task? _readLoopTask;
    private CancellationTokenSource? _rumbleLoopCts;
    private Task? _rumbleLoopTask;
    private (byte Subcmd, uint? SpiAddress, TaskCompletionSource<bool> Waiter)? _pendingSubcmdAck;
    private (byte UsbCmd, TaskCompletionSource<bool> Waiter)? _pendingUsbAck;
    private TaskCompletionSource<bool>? _firstReportTcs;
    private int _receivedAnyReport;
    private int _receivedAnySubcmdAck;
    private readonly object _ackGate = new();

    private Pro1ConnectionBus _bus = Pro1ConnectionBus.Usb;
    private ulong? _bluetoothAddress;
    private string? _bluetoothAddressFormatted;
    private int _inputReportLen = Pro1ProtocolConstants.UsbReportLength;
    private int _outputReportLen = Pro1ProtocolConstants.UsbReportLength;
    private int _packetNum;
    private byte[]? _pendingRumble8;
    private bool _pendingRumbleIsStop;
    private double _rumbleGain;
    private long _rumblePacketsSent;
    private long _rateWindowStartTicks;
    private long _rateWindowCount;
    private double _inputRateHz;
    private bool _isConnected;
    private bool _disposed;

    public const string DevAllowUsbipEnvVar = "GAMEPADLY_DEV_ALLOW_USBIP_PRO1";
    internal const uint IoctlBthDisconnectDevice = 0x0041000Cu;
    private const string SelfVirtualPro1InstanceToken = "VID_057E&PID_2009\\000000000001";
    private const int BluetoothHciSettleDelayMs = 150;

    public ControllerKind ControllerKind => ControllerKind.Switch1Pro;
    public ControllerCapabilities Capabilities => ControllerCapabilities.Switch1Pro;
    public Pro1ConnectionBus Bus => _bus;
    public bool IsDevVirtualUsbip { get; private set; }
    public string? BluetoothAddress => _bluetoothAddressFormatted;
    public string? HidPath { get; private set; }
    public bool DisconnectBluetoothOnDispose { get; set; } = true;
    public string TransportName => IsDevVirtualUsbip
        ? "USB-C (Dev USBIP)"
        : _bus == Pro1ConnectionBus.Usb ? "USB-C (HID)" : "Bluetooth (HID)";
    public string DeviceDescription { get; private set; } = "Switch Pro (HID)";
    public bool IsConnected => Volatile.Read(ref _isConnected);
    public double InputRateHz => Volatile.Read(ref _inputRateHz);
    public long RumblePacketsSent => Interlocked.Read(ref _rumblePacketsSent);

    public double RumbleGain
    {
        get => Volatile.Read(ref _rumbleGain);
        set => Volatile.Write(ref _rumbleGain, double.IsFinite(value) ? Math.Clamp(value, 0.0, 2.0) : 1.0);
    }

    public event Action<ControllerState>? StateReceived;
    public event Action<string>? Disconnected;

    public Pro1HidTransport(Pro1ReportParser parser, double rumbleGain = 1.0, Action<string>? log = null)
    {
        _parser = parser;
        _rumbleGain = double.IsFinite(rumbleGain) ? Math.Clamp(rumbleGain, 0.0, 2.0) : 1.0;
        _log = log ?? (_ => { });
    }

    /// <summary>
    /// Dev-only opt-in hook allowing external USB/IP simulated Switch Pro controllers (e.g. port 3241 test harness)
    /// while strictly compiled out of production Release builds.
    /// </summary>
    public static bool IsExternalUsbipPro1AllowedForDev()
    {
#if GAMEPADLY_DEV_BUILD
        string? raw = Environment.GetEnvironmentVariable(DevAllowUsbipEnvVar);
        return string.Equals(raw, "1", StringComparison.Ordinal) ||
               string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
#else
        return false;
#endif
    }

    /// <summary>
    /// Enumerates physical Switch Pro 1 controllers (057E:2009) over USB-C and Classic Bluetooth
    /// using zero-access metadata queries only (never grabs HID handles or disrupts Steam/emulators).
    /// </summary>
    public static IReadOnlyList<PhysicalPro1Device> EnumerateDevices()
    {
        Win32Native.HidD_GetHidGuid(out Guid hidGuid);
        var found = new List<PhysicalPro1Device>();
        bool allowExternalUsbip = IsExternalUsbipPro1AllowedForDev();

        foreach (var entry in Win32Native.EnumerateDeviceInterfaces(hidGuid))
        {
            using SafeFileHandle h = Win32Native.OpenDevice(entry.Path, 0, async: false);
            if (h.IsInvalid) continue;

            var attr = new Win32Native.HiddAttributes { Size = Marshal.SizeOf<Win32Native.HiddAttributes>() };
            if (!Win32Native.HidD_GetAttributes(h, ref attr) ||
                attr.VendorId != Pro1ProtocolConstants.VendorId ||
                attr.ProductId != Pro1ProtocolConstants.ProductId)
            {
                continue;
            }

            string[] ancestors = Win32Native.GetAncestorInstanceIds(entry.DevInst);
            if (!IsPhysicalPro1Chain(ancestors, out Pro1ConnectionBus bus, allowExternalUsbip, out bool isDevVirtualUsbip))
            {
                continue;
            }

            if (!Win32Native.HidD_GetPreparsedData(h, out IntPtr ppd)) continue;
            try
            {
                if (Win32Native.HidP_GetCaps(ppd, out var caps) != 0x00110000 ||
                    caps.UsagePage != 1 ||
                    caps.Usage is not (4 or 5) ||
                    caps.InputReportByteLength < 12 ||
                    caps.OutputReportByteLength < 10)
                {
                    continue;
                }

                bool isBleHid = bus == Pro1ConnectionBus.Bluetooth &&
                                ancestors.Any(a => a.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase));
                string parent = bus == Pro1ConnectionBus.Usb
                    ? ancestors.LastOrDefault(a => a.StartsWith("USB\\VID_057E", StringComparison.OrdinalIgnoreCase)) ?? entry.InstanceId
                    : ancestors.FirstOrDefault(a =>
                        a.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase) ||
                        a.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase)) ?? entry.InstanceId;

                byte[] nameBuf = new byte[256];
                string rawProduct = Win32Native.HidD_GetProductString(h, nameBuf, nameBuf.Length)
                    ? Encoding.Unicode.GetString(nameBuf)
                    : string.Empty;
                string product = NormalizeProductName(rawProduct);

                string? btAddressFormatted = null;
                if (bus == Pro1ConnectionBus.Bluetooth)
                {
                    if (TryExtractBluetoothAddress(ancestors, serialNumber: null, out ulong btAddr))
                    {
                        btAddressFormatted = FormatBluetoothAddress(btAddr);
                    }
                    else
                    {
                        byte[] serialBuf = new byte[256];
                        string rawSerial = Win32Native.HidD_GetSerialNumberString(h, serialBuf, serialBuf.Length)
                            ? Encoding.Unicode.GetString(serialBuf)
                            : string.Empty;
                        if (TryExtractBluetoothAddress([], rawSerial, out ulong serialBtAddr))
                        {
                            btAddressFormatted = FormatBluetoothAddress(serialBtAddr);
                        }
                    }
                }

                found.Add(new PhysicalPro1Device(
                    entry.Path,
                    entry.InstanceId,
                    parent,
                    bus,
                    caps.InputReportByteLength,
                    caps.OutputReportByteLength,
                    product,
                    isDevVirtualUsbip,
                    isBleHid,
                    btAddressFormatted));
            }
            finally
            {
                Win32Native.HidD_FreePreparsedData(ppd);
            }
        }

        // Prefer USB-C entries first, then Classic Bluetooth, then BLE HOGP HID nodes, then Dev USBIP.
        return found
            .OrderBy(d => d.IsDevVirtualUsbip ? 3 : (d.Bus == Pro1ConnectionBus.Usb ? 0 : (d.IsBleHid ? 2 : 1)))
            .DistinctBy(d => d.PhysicalParentId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Normalizes generic Windows HID / HidBth product strings (such as "Wireless Gamepad")
    /// into a clear "Switch Pro" label while preserving meaningful custom names.
    /// </summary>
    public static string NormalizeProductName(string? rawName)
    {
        if (string.IsNullOrEmpty(rawName))
        {
            return "Switch Pro";
        }

        int nullIdx = rawName.IndexOf('\0');
        string trimmed = (nullIdx >= 0 ? rawName[..nullIdx] : rawName).Trim();
        if (string.IsNullOrWhiteSpace(trimmed) ||
            trimmed.Equals("DeviceName", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Wireless Gamepad", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("HID-compliant game controller", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("USB Input Device", StringComparison.OrdinalIgnoreCase))
        {
            return "Switch Pro";
        }

        return trimmed;
    }

    /// <summary>
    /// Validates that a PnP ancestor chain belongs to a genuine physical Switch Pro 1 controller
    /// (USB-C or Classic Bluetooth) and strictly rejects any virtual USB/IP or virtual controller node.
    /// </summary>
    public static bool IsPhysicalPro1Chain(IEnumerable<string> ancestors, out Pro1ConnectionBus bus) =>
        IsPhysicalPro1Chain(ancestors, out bus, allowExternalUsbip: false, out _);

    public static bool IsPhysicalPro1Chain(
        IEnumerable<string> ancestors,
        out Pro1ConnectionBus bus,
        bool allowExternalUsbip,
        out bool isDevVirtualUsbip)
    {
        bus = Pro1ConnectionBus.Usb;
        isDevVirtualUsbip = false;
        string[] upper = ancestors.Select(a => a.ToUpperInvariant()).ToArray();
        if (upper.Length == 0)
        {
            return false;
        }

        // Always reject ViGEm/Nefarius/software roots.
        if (upper.Any(a =>
                a.Contains("VIGEM") ||
                a.Contains("NEFARIUS") ||
                a.StartsWith("ROOT\\SYSTEM") ||
                a.StartsWith("SWD\\")))
        {
            return false;
        }

        bool isUsbipVirtualBus = upper.Any(a => a.Contains("USBIP") || a.StartsWith("ROOT\\USB"));
        if (isUsbipVirtualBus)
        {
            // Even when Dev USB/IP testing is opted in, strictly reject Desktop's own virtual Switch Pro (serial 000000000001).
            if (allowExternalUsbip &&
                !upper.Any(a => a.Contains(SelfVirtualPro1InstanceToken)) &&
                upper.Any(a => a.StartsWith("USB\\VID_057E&PID_2009\\")))
            {
                bus = Pro1ConnectionBus.Usb;
                isDevVirtualUsbip = true;
                return true;
            }
            return false;
        }

        if (upper.Any(a => a.StartsWith("BTHENUM\\") || a.StartsWith("BTHLEDEVICE\\") || a.StartsWith("BTH\\")))
        {
            bus = Pro1ConnectionBus.Bluetooth;
            return true;
        }

        if (upper.Any(a => a.StartsWith("USB\\ROOT_HUB")))
        {
            bus = Pro1ConnectionBus.Usb;
            return true;
        }

        return false;
    }

    public static string FormatBluetoothAddress(ulong address)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, address);
        return $"{bytes[2]:X2}:{bytes[3]:X2}:{bytes[4]:X2}:{bytes[5]:X2}:{bytes[6]:X2}:{bytes[7]:X2}";
    }

    public static bool TryParseBluetoothAddress(string? raw, out ulong address)
    {
        address = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        int nullIdx = raw.IndexOf('\0');
        string trimmed = (nullIdx >= 0 ? raw[..nullIdx] : raw).Trim();
        string compact = Pro1BluetoothDiscovery.ExtractCompactMacHex(trimmed);
        return TryParseValidMacHex12(compact, out address);
    }

    /// <summary>
    /// Extracts a valid 48-bit Bluetooth MAC address (Windows BTH_ADDR, e.g. 0x000098B6E9123456 for 98:B6:E9:12:34:56)
    /// from Bluetooth PnP ancestor instance IDs or an optional HID serial string while strictly ignoring
    /// USB serial tokens and Bluetooth SIG Base UUID segments (00805F9B34FB).
    /// </summary>
    public static bool TryExtractBluetoothAddress(
        IEnumerable<string> ancestors,
        string? serialNumber,
        out ulong address)
    {
        address = 0;
        if (ancestors is not null)
        {
            foreach (string rawAncestor in ancestors)
            {
                if (string.IsNullOrWhiteSpace(rawAncestor)) continue;
                string upper = rawAncestor.Trim().ToUpperInvariant();
                if (!upper.StartsWith("BTHENUM\\", StringComparison.Ordinal) &&
                    !upper.StartsWith("BTHLE\\", StringComparison.Ordinal) &&
                    !upper.StartsWith("BTHLEDEVICE\\", StringComparison.Ordinal) &&
                    !upper.StartsWith("BTH\\", StringComparison.Ordinal))
                {
                    continue;
                }

                if (TryExtractMacAfterPrefix(upper, "DEV_", out address) ||
                    TryExtractMacAfterPrefix(upper, "BLUETOOTHDEVICE_", out address) ||
                    TryExtractClassicServiceInstanceMac(upper, out address) ||
                    TryExtractBleDeviceNodeMac(upper, out address) ||
                    TryExtractInstanceTailMac(upper, out address))
                {
                    return true;
                }
            }
        }

        return TryParseBluetoothAddress(serialNumber, out address);
    }

    private static bool TryExtractMacAfterPrefix(string upperId, string prefix, out ulong address)
    {
        address = 0;
        int searchStart = 0;
        while (searchStart < upperId.Length)
        {
            int idx = upperId.IndexOf(prefix, searchStart, StringComparison.Ordinal);
            if (idx < 0) return false;
            int hexStart = idx + prefix.Length;
            if (hexStart + 12 <= upperId.Length)
            {
                bool boundaryAfter = hexStart + 12 == upperId.Length ||
                                     upperId[hexStart + 12] is '\\' or '&' or '_' or '#' or '-';
                if (boundaryAfter && TryParseValidMacHex12(upperId.AsSpan(hexStart, 12), out address))
                {
                    return true;
                }
            }
            searchStart = hexStart;
        }
        return false;
    }

    private static bool TryExtractClassicServiceInstanceMac(string upperId, out ulong address)
    {
        address = 0;
        int searchStart = 0;
        while (searchStart < upperId.Length)
        {
            int idx = upperId.IndexOf("_C", searchStart, StringComparison.Ordinal);
            if (idx < 0) return false;
            int hexStart = idx - 12;
            if (hexStart > 0 && upperId[hexStart - 1] is '&' or '\\' or '_')
            {
                if (TryParseValidMacHex12(upperId.AsSpan(hexStart, 12), out address))
                {
                    return true;
                }
            }
            searchStart = idx + 2;
        }
        return false;
    }

    private static bool TryExtractBleDeviceNodeMac(string upperId, out ulong address)
    {
        address = 0;
        if (!upperId.StartsWith("BTHLEDEVICE\\", StringComparison.Ordinal))
        {
            return false;
        }

        int firstSlash = upperId.IndexOf('\\');
        if (firstSlash < 0 || firstSlash + 1 >= upperId.Length) return false;
        int secondSlash = upperId.IndexOf('\\', firstSlash + 1);
        ReadOnlySpan<char> middle = secondSlash > firstSlash
            ? upperId.AsSpan(firstSlash + 1, secondSlash - firstSlash - 1)
            : upperId.AsSpan(firstSlash + 1);

        int lastUnderscore = middle.LastIndexOf('_');
        if (lastUnderscore < 0 || middle.Length - lastUnderscore - 1 != 12)
        {
            return false;
        }

        return TryParseValidMacHex12(middle.Slice(lastUnderscore + 1, 12), out address);
    }

    private static bool TryExtractInstanceTailMac(string upperId, out ulong address)
    {
        address = 0;
        int firstSlash = upperId.IndexOf('\\');
        if (firstSlash < 0) return false;
        int secondSlash = upperId.IndexOf('\\', firstSlash + 1);
        if (secondSlash < 0 || secondSlash + 1 >= upperId.Length) return false;

        ReadOnlySpan<char> instancePart = upperId.AsSpan(secondSlash + 1);
        int lastAmp = instancePart.LastIndexOf('&');
        ReadOnlySpan<char> token = lastAmp >= 0 ? instancePart[(lastAmp + 1)..] : instancePart;
        if (token.Length == 12 && TryParseValidMacHex12(token, out address))
        {
            return true;
        }
        return false;
    }

    private static bool TryParseValidMacHex12(ReadOnlySpan<char> hex12, out ulong address)
    {
        address = 0;
        if (hex12.Length != 12)
        {
            return false;
        }

        for (int i = 0; i < 12; i++)
        {
            if (!Uri.IsHexDigit(hex12[i]))
            {
                return false;
            }
        }

        // Reject all-zero, synthetic USB/IP serial (000000000001), broadcast, and Bluetooth SIG Base UUID node.
        if (hex12.Equals("000000000000", StringComparison.OrdinalIgnoreCase) ||
            hex12.Equals("000000000001", StringComparison.OrdinalIgnoreCase) ||
            hex12.Equals("FFFFFFFFFFFF", StringComparison.OrdinalIgnoreCase) ||
            hex12.Equals("00805F9B34FB", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return ulong.TryParse(hex12, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address) &&
               address != 0;
    }

    public static async Task<IControllerTransport> OpenAsync(
        PhysicalPro1Device device, Pro1ReportParser parser, double rumbleGain, Action<string> log, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var transport = new Pro1HidTransport(parser, rumbleGain, log);
        try
        {
            await transport.ConnectAsync(device, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!transport.IsConnected)
            {
                throw new IOException("Switch Pro disconnected during HID initialization.");
            }
            return transport;
        }
        catch
        {
            transport.DisconnectBluetoothOnDispose = false;
            await transport.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task ConnectAsync(PhysicalPro1Device device, CancellationToken ct)
    {
        HidPath = device.HidPath;
        _bus = device.Bus;
        IsDevVirtualUsbip = device.IsDevVirtualUsbip;
        DeviceDescription = device.DisplayLabel;
        _bluetoothAddress = null;
        _bluetoothAddressFormatted = null;
        if (device.Bus == Pro1ConnectionBus.Bluetooth)
        {
            if (TryParseBluetoothAddress(device.BluetoothAddress, out ulong explicitMac))
            {
                _bluetoothAddress = explicitMac;
                _bluetoothAddressFormatted = FormatBluetoothAddress(explicitMac);
            }
            else if (TryExtractBluetoothAddress([device.PhysicalParentId, device.InstanceId, device.HidPath], serialNumber: null, out ulong inferredMac))
            {
                _bluetoothAddress = inferredMac;
                _bluetoothAddressFormatted = FormatBluetoothAddress(inferredMac);
            }
        }
        // Match HIDP_CAPS report byte lengths strictly so Windows hidclass.sys WriteFile/ReadFile
        // never fails with ERROR_INVALID_USER_BUFFER on third-party Switch-mode controllers.
        _inputReportLen = device.InputReportLength;
        _outputReportLen = device.OutputReportLength;

        _parser.ResetSession();
        _pro1RumbleScaler.Reset();
        Volatile.Write(ref _receivedAnyReport, 0);
        Volatile.Write(ref _receivedAnySubcmdAck, 0);
        _firstReportTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        SafeFileHandle readHandle = Win32Native.OpenDevice(device.HidPath, Win32Native.GenericRead, async: true);
        if (readHandle.IsInvalid)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Cannot open Switch Pro HID input handle (close Steam or other controller tools if locked).");
        }

        SafeFileHandle writeHandle = Win32Native.OpenDevice(device.HidPath, Win32Native.GenericWrite, async: true);
        if (writeHandle.IsInvalid)
        {
            readHandle.Dispose();
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Cannot open Switch Pro HID output handle.");
        }

        Win32Native.HidD_SetNumInputBuffers(readHandle, 64);
        _hidReader = new FileStream(readHandle, FileAccess.Read, bufferSize: 1, isAsync: true);
        _hidWriter = new FileStream(writeHandle, FileAccess.Write, bufferSize: 1, isAsync: true);

        _rateWindowStartTicks = Stopwatch.GetTimestamp();
        Volatile.Write(ref _isConnected, true);

        // Start read loop BEFORE sending SPI calibration subcommands so 0x21 replies are parsed immediately.
        _readLoopCts = new CancellationTokenSource();
        _readLoopTask = Task.Run(() => ReadLoopAsync(_readLoopCts.Token));

        try
        {
            await InitializeReadOnlySessionAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // WriteHidOutputAsync has its own deadline. Only the caller can cancel discovery.
            throw new TimeoutException("Switch Pro HID initialization timed out.", ex);
        }

        // Windows keeps paired BTHLEDEVICE\ HOGP nodes present even while a BLE controller is powered off.
        // Verify that a BLE HID node actually emitted at least one input packet or ACK before reporting connected
        // so sleeping BLE clones never hijack Wireless Connect.
        if (device.IsBleHid &&
            Volatile.Read(ref _receivedAnyReport) == 0 &&
            Volatile.Read(ref _receivedAnySubcmdAck) == 0)
        {
            TaskCompletionSource<bool>? firstWaiter = _firstReportTcs;
            if (firstWaiter is not null)
            {
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                Task delay = Task.Delay(400, probeCts.Token);
                Task done = await Task.WhenAny(firstWaiter.Task, delay).ConfigureAwait(false);
                if (done == firstWaiter.Task)
                {
                    probeCts.Cancel();
                }
                else
                {
                    ct.ThrowIfCancellationRequested();
                }
            }

            if (Volatile.Read(ref _receivedAnyReport) == 0 &&
                Volatile.Read(ref _receivedAnySubcmdAck) == 0)
            {
                Volatile.Write(ref _isConnected, false);
                throw new IOException(
                    $"Bluetooth LE HID device {DeviceDescription} did not respond (controller may be powered off or asleep).");
            }
        }

        _rumbleLoopCts = new CancellationTokenSource();
        _rumbleLoopTask = Task.Run(() => RunRumbleWriterLoopAsync(_rumbleLoopCts.Token));

        string macTag = _bluetoothAddressFormatted is not null ? $" bt={_bluetoothAddressFormatted}" : string.Empty;
        _log($"[PRO1] Connected to {DeviceDescription} (in={_inputReportLen}B out={_outputReportLen}B{macTag})");
    }

    private async Task InitializeReadOnlySessionAsync(CancellationToken ct)
    {
        try
        {
            if (_bus == Pro1ConnectionBus.Usb)
            {
                bool handshakeAcked = await TryWriteUsbCommandWithAckAsync(
                    Pro1ProtocolConstants.UsbCmdHandshake,
                    ct).ConfigureAwait(false);
                if (!handshakeAcked)
                {
                    _log("[PRO1] USB 0x80 0x02 handshake ACK timed out; continuing with streaming enable.");
                }
                await TryWriteReportSafeAsync(
                    Pro1ProtocolConstants.BuildUsbCommandReport(Pro1ProtocolConstants.UsbCmdDisableTimeout, _outputReportLen),
                    ct).ConfigureAwait(false);
                await Task.Delay(25, ct).ConfigureAwait(false);
            }

            // 1. Standard 60Hz full report mode (0x30)
            await TryWriteSubcommandWithAckAsync(Pro1ProtocolConstants.SubcmdSetInputReportMode, [Pro1ProtocolConstants.InputReportStandardFull], ct).ConfigureAwait(false);

            // 2. Enable 6-axis IMU
            await TryWriteSubcommandWithAckAsync(Pro1ProtocolConstants.SubcmdEnableImu, [0x01], ct).ConfigureAwait(false);

            // 3. Enable dual-band LRA HD Rumble
            await TryWriteSubcommandWithAckAsync(Pro1ProtocolConstants.SubcmdEnableVibration, [0x01], ct).ConfigureAwait(false);

            // 4. Default Player 1 LED
            await TryWriteSubcommandWithAckAsync(Pro1ProtocolConstants.SubcmdSetPlayerLights, [0x01], ct).ConfigureAwait(false);

            // 5. Read-only SPI factory stick calibration (0x603D, 18B), user stick calibration (0x8010, 22B),
            //    and IMU calibration (0x6020, 24B)
            await TryWriteSpiReadWithAckAsync(
                Pro1ProtocolConstants.SpiFactoryStickCalAddress,
                Pro1ProtocolConstants.SpiFactoryStickCalLength,
                ct).ConfigureAwait(false);

            await TryWriteSpiReadWithAckAsync(
                Pro1ReportParser.SpiUserStickCalAddress,
                Pro1ReportParser.SpiUserStickCalLength,
                ct).ConfigureAwait(false);
            if (_parser.HasUserStickCalibration)
            {
                StickCalibrationProfile p = _parser.StickNormalizer.Profile;
                _log($"[PRO1] Applied user SPI 0x8010 stick calibration (L={_parser.HasLeftUserStickCalibration} ctr=({p.CenterLeftX},{p.CenterLeftY}), R={_parser.HasRightUserStickCalibration} ctr=({p.CenterRightX},{p.CenterRightY}))");
            }

            await TryWriteSpiReadWithAckAsync(
                Pro1ProtocolConstants.SpiFactoryImuCalAddress,
                Pro1ProtocolConstants.SpiFactoryImuCalLength,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Tolerate partial initialization on third-party Switch-mode controllers (e.g. 8BitDo Switch mode)
            _log($"[PRO1] Optional init step warning (continuing with safe defaults): {ex.Message}");
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        byte[] buf = new byte[Math.Max(64, _inputReportLen)];
        try
        {
            while (!ct.IsCancellationRequested && _hidReader is not null)
            {
                int read = await _hidReader.ReadAsync(buf.AsMemory(0, _inputReportLen), ct).ConfigureAwait(false);
                if (read <= 0) break;

                if (Interlocked.Exchange(ref _receivedAnyReport, 1) == 0)
                {
                    _firstReportTcs?.TrySetResult(true);
                }

                long now = Stopwatch.GetTimestamp();
                if (read >= 2 && buf[0] == Pro1ProtocolConstants.InputReportUsbReply)
                {
                    NotifyUsbReply(buf[1]);
                    continue;
                }

                bool parsed = _parser.TryParseInputReport(buf.AsSpan(0, read), out ControllerState state, now);
                if (read >= 15 && buf[0] == Pro1ProtocolConstants.InputReportSubcommandReply)
                {
                    if ((buf[13] & 0x80) != 0)
                    {
                        Interlocked.Exchange(ref _receivedAnySubcmdAck, 1);
                    }
                    uint? spiAddr = buf[14] == Pro1ProtocolConstants.SubcmdSpiFlashRead && read >= 19
                        ? BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(15, 4))
                        : null;
                    NotifySubcommandReply(buf[14], spiAddr);
                }

                if (parsed)
                {
                    if (buf[0] is Pro1ProtocolConstants.InputReportStandardFull or Pro1ProtocolConstants.InputReportSimpleHid)
                    {
                        UpdateRateCounter(now);
                    }
                    StateReceived?.Invoke(state);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _log($"[PRO1] HID read loop ended: {ex.Message}");
        }

        if (Volatile.Read(ref _isConnected))
        {
            Volatile.Write(ref _isConnected, false);
            Disconnected?.Invoke($"{DeviceDescription} disconnected");
        }
    }

    public void ResetRumbleState() => _pro1RumbleScaler.Reset();

    public ValueTask SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken)
    {
        if (!IsConnected || _hidWriter is null) return ValueTask.CompletedTask;

        byte[] rumble8;
        bool isActive;

        switch (command.Kind)
        {
            case RumbleCommandKind.Neutral:
                _pro1RumbleScaler.Reset();
                rumble8 = XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair.ToArray();
                isActive = false;
                break;

            case RumbleCommandKind.DualMotor:
                _pro1RumbleScaler.Reset();
                rumble8 = new byte[8];
                isActive = XboxRumbleToHdRumbleSynthesizer.WritePro1HdRumble(
                    command.LargeMotor,
                    command.SmallMotor,
                    RumbleGain,
                    rumble8);
                break;

            case RumbleCommandKind.Pro1RawHdRumble:
                if (!_pro1RumbleScaler.TryScale(command.Pro1HdRumble8.Span, RumbleGain, out rumble8, out isActive))
                {
                    return ValueTask.CompletedTask;
                }
                break;

            default:
                return ValueTask.CompletedTask;
        }

        lock (_rumbleGate)
        {
            // Never let a coalesced stale active rumble overwrite an explicit neutral stop packet unless new rumble is active.
            if (!_pendingRumbleIsStop || isActive)
            {
                _pendingRumble8 = rumble8;
                _pendingRumbleIsStop = !isActive;
            }
        }

        if (!Volatile.Read(ref _disposed))
        {
            try
            {
                if (_rumbleSignal.CurrentCount == 0)
                {
                    _rumbleSignal.Release();
                }
            }
            catch (SemaphoreFullException) { }
            catch (ObjectDisposedException) { }
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken)
    {
        if (_hidWriter is null) return;
        lock (_rumbleGate)
        {
            _pendingRumble8 = null;
            _pendingRumbleIsStop = false;
        }

        byte[] report = Pro1ProtocolConstants.BuildNeutralRumbleReport(NextPacketNum(), _outputReportLen);
        try
        {
            await WriteHidOutputAsync(report, cancellationToken).ConfigureAwait(false);
        }
        catch { /* best effort on disconnect/shutdown */ }
    }

    public async ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken)
    {
        if (!IsConnected || _hidWriter is null) return;
        await TryWriteSubcommandAsync(Pro1ProtocolConstants.SubcmdSetPlayerLights, [(byte)(ledMask & 0x0F)], cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task RunRumbleWriterLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _rumbleSignal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            byte[]? rumble8;
            lock (_rumbleGate)
            {
                rumble8 = _pendingRumble8;
                _pendingRumble8 = null;
                _pendingRumbleIsStop = false;
            }

            if (rumble8 is null || _hidWriter is null) continue;

            try
            {
                byte[] report = Pro1ProtocolConstants.BuildRumbleReport(NextPacketNum(), rumble8, _outputReportLen);
                await WriteHidOutputAsync(report, ct).ConfigureAwait(false);
                Interlocked.Increment(ref _rumblePacketsSent);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { /* transient HID write error */ }
        }
    }

    private void NotifyUsbReply(byte usbCmd)
    {
        TaskCompletionSource<bool>? toComplete = null;
        lock (_ackGate)
        {
            if (_pendingUsbAck is { } pending && pending.UsbCmd == usbCmd)
            {
                toComplete = pending.Waiter;
                _pendingUsbAck = null;
            }
        }
        toComplete?.TrySetResult(true);
    }

    private async Task<bool> TryWriteUsbCommandWithAckAsync(byte usbCmd, CancellationToken ct)
    {
        byte[] report = Pro1ProtocolConstants.BuildUsbCommandReport(usbCmd, _outputReportLen);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_ackGate)
            {
                _pendingUsbAck = (usbCmd, waiter);
            }

            try
            {
                await TryWriteReportSafeAsync(report, ct).ConfigureAwait(false);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                Task delayTask = Task.Delay(250, timeoutCts.Token);
                Task done = await Task.WhenAny(waiter.Task, delayTask).ConfigureAwait(false);
                if (done == waiter.Task)
                {
                    timeoutCts.Cancel();
                    return true;
                }
                ct.ThrowIfCancellationRequested();
            }
            finally
            {
                lock (_ackGate)
                {
                    if (_pendingUsbAck is { } pending && ReferenceEquals(pending.Waiter, waiter))
                    {
                        _pendingUsbAck = null;
                    }
                }
            }
        }
        return false;
    }

    private void NotifySubcommandReply(byte subcmd, uint? spiAddress)
    {
        TaskCompletionSource<bool>? toComplete = null;
        lock (_ackGate)
        {
            if (_pendingSubcmdAck is { } pending &&
                pending.Subcmd == subcmd &&
                (!pending.SpiAddress.HasValue || pending.SpiAddress == spiAddress))
            {
                toComplete = pending.Waiter;
                _pendingSubcmdAck = null;
            }
        }
        toComplete?.TrySetResult(true);
    }

    private async Task TryWriteSubcommandWithAckAsync(byte subcmd, byte[] args, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!Pro1ProtocolConstants.TryBuildSubcommandReport(NextPacketNum(), subcmd, args, _outputReportLen, out byte[] report))
            {
                _log($"[PRO1] Skipping subcommand 0x{subcmd:X2}: output report length {_outputReportLen}B too small.");
                return;
            }

            if (await SendAndAwaitSubcmdAckAsync(subcmd, report, ct).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private async Task TryWriteSpiReadWithAckAsync(uint address, byte length, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!Pro1ProtocolConstants.TryBuildSpiReadSubcommand(NextPacketNum(), address, length, _outputReportLen, out byte[] report))
            {
                _log($"[PRO1] Skipping SPI read 0x{address:X4}: output report length {_outputReportLen}B too small.");
                return;
            }

            if (await SendAndAwaitSubcmdAckAsync(Pro1ProtocolConstants.SubcmdSpiFlashRead, report, ct, spiAddress: address).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private async Task<bool> SendAndAwaitSubcmdAckAsync(byte subcmd, byte[] report, CancellationToken ct, uint? spiAddress = null)
    {
        var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_ackGate)
        {
            _pendingSubcmdAck = (subcmd, spiAddress, waiter);
        }

        try
        {
            await TryWriteReportSafeAsync(report, ct).ConfigureAwait(false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task delayTask = Task.Delay(180, timeoutCts.Token);
            Task done = await Task.WhenAny(waiter.Task, delayTask).ConfigureAwait(false);
            if (done == waiter.Task)
            {
                timeoutCts.Cancel();
                return true;
            }
            ct.ThrowIfCancellationRequested();
            return false;
        }
        finally
        {
            lock (_ackGate)
            {
                if (_pendingSubcmdAck is { } pending && ReferenceEquals(pending.Waiter, waiter))
                {
                    _pendingSubcmdAck = null;
                }
            }
        }
    }

    private Task TryWriteSubcommandAsync(byte subcmd, ReadOnlySpan<byte> args, CancellationToken ct)
    {
        if (!Pro1ProtocolConstants.TryBuildSubcommandReport(NextPacketNum(), subcmd, args, _outputReportLen, out byte[] report))
        {
            return Task.CompletedTask;
        }
        return TryWriteReportSafeAsync(report, ct);
    }

    private async Task TryWriteReportSafeAsync(byte[] report, CancellationToken ct)
    {
        try
        {
            await WriteHidOutputAsync(report, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log($"[PRO1] HID write warning (report 0x{report[0]:X2}): {ex.Message}");
        }
    }

    private async Task WriteHidOutputAsync(ReadOnlyMemory<byte> report, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed)) return;
        try
        {
            await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            FileStream? writer = _hidWriter;
            if (writer is null) return;

            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(TimeSpan.FromSeconds(1));
            await writer.WriteAsync(report, bounded.Token).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Transport closed while write was pending
        }
        finally
        {
            try { _writeGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private byte NextPacketNum() => (byte)(Interlocked.Increment(ref _packetNum) & 0x0F);

    private void UpdateRateCounter(long nowTicks)
    {
        Interlocked.Increment(ref _rateWindowCount);
        long start = Volatile.Read(ref _rateWindowStartTicks);
        double elapsed = Stopwatch.GetElapsedTime(start, nowTicks).TotalSeconds;
        if (elapsed >= 1.0 && Interlocked.CompareExchange(ref _rateWindowStartTicks, nowTicks, start) == start)
        {
            long delta = Interlocked.Exchange(ref _rateWindowCount, 0);
            Volatile.Write(ref _inputRateHz, delta / elapsed);
        }
    }

    internal static async Task ExecuteDisconnectSequenceAsync(
        Pro1ConnectionBus bus,
        bool wasConnected,
        bool disconnectBluetoothOnDispose,
        int outputReportLen,
        Func<byte> nextPacketNum,
        Func<byte[], CancellationToken, Task>? writeReportAsync,
        Func<Task> closeWriterAndReaderAsync,
        Task? readLoopTask,
        ulong? bluetoothAddress,
        Func<ulong, Action<string>, bool> disconnectRadioLink,
        Action<string> log,
        int hciSettleDelayMs = BluetoothHciSettleDelayMs)
    {
        bool shouldDisconnectBluetooth = bus == Pro1ConnectionBus.Bluetooth &&
                                         wasConnected &&
                                         disconnectBluetoothOnDispose;

        if (writeReportAsync is not null)
        {
            try
            {
                byte[] stopReport = Pro1ProtocolConstants.BuildNeutralRumbleReport(nextPacketNum(), outputReportLen);
                using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                await writeReportAsync(stopReport, stopCts.Token).ConfigureAwait(false);
            }
            catch { /* best effort on disconnect/shutdown */ }

            if (bus == Pro1ConnectionBus.Usb)
            {
                try
                {
                    byte[] enableTimeoutReport = Pro1ProtocolConstants.BuildUsbCommandReport(
                        Pro1ProtocolConstants.UsbCmdEnableTimeout,
                        outputReportLen);
                    using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
                    await writeReportAsync(enableTimeoutReport, timeoutCts.Token).ConfigureAwait(false);
                }
                catch { /* best effort on USB disconnect */ }
            }
            else if (shouldDisconnectBluetooth &&
                     Pro1ProtocolConstants.TryBuildDisconnectBluetoothSubcommand(nextPacketNum(), outputReportLen, out byte[] hciSleepReport))
            {
                bool sentHciSleep = false;
                try
                {
                    using var hciCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    await writeReportAsync(hciSleepReport, hciCts.Token).ConfigureAwait(false);
                    sentHciSleep = true;
                    log("[PRO1] Sent Bluetooth HCI disconnect/sleep subcommand (0x06 0x00).");
                }
                catch (Exception ex)
                {
                    log($"[PRO1] Bluetooth HCI disconnect subcommand warning: {ex.Message}");
                }

                // Allow the Bluetooth HID OUT packet to clear the radio TX buffer (or return early
                // as soon as the controller drops the link on its own) before closing handles / issuing IOCTL.
                if (sentHciSleep && hciSettleDelayMs > 0)
                {
                    try
                    {
                        Task settleDelay = Task.Delay(hciSettleDelayMs);
                        if (readLoopTask is not null && !readLoopTask.IsCompleted)
                        {
                            await Task.WhenAny(readLoopTask, settleDelay).ConfigureAwait(false);
                        }
                        else
                        {
                            await settleDelay.ConfigureAwait(false);
                        }
                    }
                    catch { /* ignored */ }
                }
            }
        }

        await closeWriterAndReaderAsync().ConfigureAwait(false);

        if (shouldDisconnectBluetooth && bluetoothAddress is { } bthAddr && bthAddr != 0)
        {
            disconnectRadioLink(bthAddr, log);
        }
    }

    internal static bool TryDisconnectWindowsBluetoothDevice(ulong bluetoothAddress, Action<string>? log = null)
    {
        if (bluetoothAddress == 0 || (bluetoothAddress >> 48) != 0)
        {
            return false;
        }

        log ??= _ => { };
        string macLabel = FormatBluetoothAddress(bluetoothAddress);
        IntPtr findHandle = IntPtr.Zero;
        try
        {
            var findParams = new Win32Native.BluetoothFindRadioParams
            {
                Size = Marshal.SizeOf<Win32Native.BluetoothFindRadioParams>()
            };
            findHandle = Win32Native.BluetoothFindFirstRadio(ref findParams, out IntPtr radioHandle);
            if (findHandle == IntPtr.Zero)
            {
                int findErr = Marshal.GetLastWin32Error();
                log($"[PRO1] Windows Bluetooth radio lookup skipped for {macLabel} (Win32 error {findErr}).");
                return false;
            }

            int lastError = 0;
            while (radioHandle != IntPtr.Zero)
            {
                try
                {
                    ulong addr = bluetoothAddress;
                    bool ok = Win32Native.DeviceIoControl(
                        radioHandle,
                        IoctlBthDisconnectDevice,
                        ref addr,
                        sizeof(ulong),
                        IntPtr.Zero,
                        0,
                        out _,
                        IntPtr.Zero);
                    if (ok)
                    {
                        log($"[PRO1] Disconnected Windows Bluetooth link for {macLabel} via IOCTL_BTH_DISCONNECT_DEVICE.");
                        return true;
                    }

                    lastError = Marshal.GetLastWin32Error();
                }
                finally
                {
                    Win32Native.CloseHandle(radioHandle);
                }

                if (!Win32Native.BluetoothFindNextRadio(findHandle, out radioHandle))
                {
                    radioHandle = IntPtr.Zero;
                }
            }

            // ERROR_DEVICE_NOT_CONNECTED (1167) or ERROR_NOT_FOUND (1168) is expected when subcmd 0x06 0x00
            // already powered off the controller and closed the Bluetooth link cleanly.
            if (lastError is 1167 or 1168)
            {
                log($"[PRO1] Windows Bluetooth link for {macLabel} is already disconnected.");
            }
            else if (lastError != 0)
            {
                log($"[PRO1] Windows Bluetooth IOCTL disconnect did not close {macLabel} (Win32 error {lastError}).");
            }

            return false;
        }
        catch (Exception ex)
        {
            log($"[PRO1] Windows Bluetooth IOCTL disconnect unavailable for {macLabel}: {ex.Message}");
            return false;
        }
        finally
        {
            if (findHandle != IntPtr.Zero)
            {
                try { Win32Native.BluetoothFindRadioClose(findHandle); } catch { /* ignored */ }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _disposed)) return;
        Volatile.Write(ref _disposed, true);
        bool wasConnected = Volatile.Read(ref _isConnected);
        Volatile.Write(ref _isConnected, false);

        if (_rumbleLoopCts is not null)
        {
            _rumbleLoopCts.Cancel();
            if (_rumbleLoopTask is not null)
            {
                try { await _rumbleLoopTask.ConfigureAwait(false); } catch { /* ignored */ }
            }
            _rumbleLoopCts.Dispose();
        }

        FileStream? stopWriter = null;
        bool writeGateHeld = false;
        await _writeGate.WaitAsync().ConfigureAwait(false);
        writeGateHeld = true;
        try
        {
            stopWriter = _hidWriter;
            await ExecuteDisconnectSequenceAsync(
                bus: _bus,
                wasConnected: wasConnected,
                disconnectBluetoothOnDispose: DisconnectBluetoothOnDispose,
                outputReportLen: _outputReportLen,
                nextPacketNum: NextPacketNum,
                writeReportAsync: stopWriter is null
                    ? null
                    : (report, ct) => stopWriter.WriteAsync(report, 0, report.Length, ct),
                closeWriterAndReaderAsync: async () =>
                {
                    if (stopWriter is not null)
                    {
                        _hidWriter = null;
                        try { await stopWriter.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
                        stopWriter = null;
                    }

                    if (writeGateHeld)
                    {
                        _writeGate.Release();
                        writeGateHeld = false;
                    }

                    if (_readLoopCts is not null)
                    {
                        _readLoopCts.Cancel();
                        if (_readLoopTask is not null)
                        {
                            try { await _readLoopTask.ConfigureAwait(false); } catch { /* ignored */ }
                        }
                        _readLoopCts.Dispose();
                    }

                    // Completely close physical HID read handle immediately before host-side Bluetooth link cleanup.
                    if (_hidReader is not null)
                    {
                        try { await _hidReader.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
                        _hidReader = null;
                    }
                },
                readLoopTask: _readLoopTask,
                bluetoothAddress: _bluetoothAddress,
                disconnectRadioLink: TryDisconnectWindowsBluetoothDevice,
                log: _log).ConfigureAwait(false);
        }
        finally
        {
            if (stopWriter is not null)
            {
                _hidWriter = null;
                try { await stopWriter.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
            }
            if (writeGateHeld)
            {
                _writeGate.Release();
            }
        }

        _writeGate.Dispose();
        _rumbleSignal.Dispose();
    }

    private static class Win32Native
    {
        public const uint GenericRead = 0x80000000u;
        public const uint GenericWrite = 0x40000000u;

        public sealed record DeviceInterfaceEntry(string Path, string InstanceId, uint DevInst);

        [StructLayout(LayoutKind.Sequential)]
        public struct HiddAttributes { public int Size; public ushort VendorId, ProductId, VersionNumber; }

        [StructLayout(LayoutKind.Sequential)]
        public struct HidpCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SpDevinfoData { public int Size; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SpDeviceInterfaceData { public int Size; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        public struct BluetoothFindRadioParams { public int Size; }

        public static SafeFileHandle OpenDevice(string path, uint access, bool async) =>
            CreateFileW(path, access, 3u, IntPtr.Zero, 3u, async ? 0x40000000u : 0u, IntPtr.Zero);

        public static string[] GetAncestorInstanceIds(uint devInst)
        {
            var list = new List<string>();
            var sb = new StringBuilder(1024);
            for (int depth = 0; depth < 20; depth++)
            {
                sb.Clear();
                if (CM_Get_Device_IDW(devInst, sb, sb.Capacity, 0) != 0) break;
                list.Add(sb.ToString());
                if (CM_Get_Parent(out devInst, devInst, 0) != 0) break;
            }
            return list.ToArray();
        }

        public static IReadOnlyList<DeviceInterfaceEntry> EnumerateDeviceInterfaces(Guid interfaceGuid)
        {
            var list = new List<DeviceInterfaceEntry>();
            IntPtr set = SetupDiGetClassDevsW(ref interfaceGuid, null, IntPtr.Zero, 0x12u);
            if (set == new IntPtr(-1)) return list;

            try
            {
                for (uint idx = 0; ; idx++)
                {
                    var iface = new SpDeviceInterfaceData { Size = Marshal.SizeOf<SpDeviceInterfaceData>() };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref interfaceGuid, idx, ref iface)) break;

                    var dev = new SpDevinfoData { Size = Marshal.SizeOf<SpDevinfoData>() };
                    SetupDiGetDeviceInterfaceDetailW(set, ref iface, IntPtr.Zero, 0, out uint needed, ref dev);
                    if (needed < 8 || needed > 65536) continue;

                    IntPtr detail = Marshal.AllocHGlobal((int)needed);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref iface, detail, needed, out _, ref dev)) continue;
                        string path = Marshal.PtrToStringUni(detail + 4) ?? "";
                        string instId = GetAncestorInstanceIds(dev.DevInst).FirstOrDefault() ?? "";
                        if (path.Length > 0) list.Add(new DeviceInterfaceEntry(path, instId, dev.DevInst));
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }

            return list;
        }

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HiddAttributes attr);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr ppd);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_FreePreparsedData(IntPtr ppd);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr ppd, out HidpCaps caps);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buffer, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetSerialNumberString(SafeFileHandle h, byte[] buffer, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_SetNumInputBuffers(SafeFileHandle h, int count);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint sharing, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeviceIoControl(
            IntPtr hDevice,
            uint dwIoControlCode,
            ref ulong lpInBuffer,
            uint nInBufferSize,
            IntPtr lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern IntPtr BluetoothFindFirstRadio(ref BluetoothFindRadioParams findParams, out IntPtr radioHandle);

        [DllImport("bthprops.cpl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BluetoothFindNextRadio(IntPtr findHandle, out IntPtr radioHandle);

        [DllImport("bthprops.cpl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BluetoothFindRadioClose(IntPtr findHandle);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_IDW(uint devInst, StringBuilder buf, int len, uint flags);
        [DllImport("cfgmgr32.dll")] private static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevsW(ref Guid guid, string? enumerator, IntPtr hwndParent, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, uint index, ref SpDeviceInterfaceData iface);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SpDeviceInterfaceData iface, IntPtr detail, uint detailSize, out uint requiredSize, ref SpDevinfoData devInfo);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
