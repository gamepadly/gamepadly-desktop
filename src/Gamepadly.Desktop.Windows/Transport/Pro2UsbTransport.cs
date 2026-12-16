using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Transport;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Gamepadly.Desktop.Windows.Transport;

public sealed record PhysicalPro2UsbDevice(
    string HidPath,
    string InstanceId,
    string PhysicalParentId,
    int InputReportLength,
    int OutputReportLength,
    string ProductName);

/// <summary>
/// Wired USB-C transport for Nintendo Switch 2 Pro Controller (057E:2069).
/// Uses Windows HID for report 0x05 input / 0x02 rumble output and the device's existing WinUSB vendor interface (MI_01)
/// for session-only initialization (never modifies drivers or controller Flash).
/// </summary>
public sealed class Pro2UsbTransport : IPro2Transport
{
    private readonly Pro2ReportParser _parser;
    private readonly Switch1ToPro2RumbleTranslator _pro1RumbleTranslator = new();
    private readonly object _translatorGate = new();
    private double _rumbleGain;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    private FileStream? _hidReader;
    private FileStream? _hidWriter;
    private WinUsbVendorChannel? _vendorChannel;
    private CancellationTokenSource? _readLoopCts;
    private Task? _readLoopTask;

    private int _inputReportLen;
    private int _outputReportLen;
    private int _rumbleSeq;
    private long _rumblePacketsSent;
    private long _rateWindowStartTicks;
    private long _rateWindowCount;
    private double _inputRateHz;
    private bool _isConnected;
    private bool _disposed;

    public ControllerKind ControllerKind => ControllerKind.Switch2Pro;
    public ControllerCapabilities Capabilities => ControllerCapabilities.Switch2Pro;
    public string TransportName => "USB-C (HID + WinUSB)";
    public string DeviceDescription { get; private set; } = "Switch 2 Pro (USB-C)";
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

    public Pro2UsbTransport(Pro2ReportParser parser, double rumbleGain = 1.0, Action<string>? log = null)
    {
        _parser = parser;
        _rumbleGain = double.IsFinite(rumbleGain) ? Math.Clamp(rumbleGain, 0.0, 2.0) : 1.0;
        _log = log ?? (_ => { });
    }

    public static IReadOnlyList<PhysicalPro2UsbDevice> EnumerateDevices()
    {
        Win32Native.HidD_GetHidGuid(out Guid hidGuid);
        var found = new List<PhysicalPro2UsbDevice>();

        foreach (var entry in Win32Native.EnumerateDeviceInterfaces(hidGuid))
        {
            using SafeFileHandle h = Win32Native.OpenDevice(entry.Path, 0, async: false);
            if (h.IsInvalid) continue;

            var attr = new Win32Native.HiddAttributes { Size = Marshal.SizeOf<Win32Native.HiddAttributes>() };
            if (!Win32Native.HidD_GetAttributes(h, ref attr) ||
                attr.VendorId != Pro2ProtocolConstants.VendorId ||
                attr.ProductId != Pro2ProtocolConstants.ProductId)
            {
                continue;
            }

            string[] ancestors = Win32Native.GetAncestorInstanceIds(entry.DevInst);
            if (!IsPhysicalUsbChain(ancestors)) continue;

            if (!Win32Native.HidD_GetPreparsedData(h, out IntPtr ppd)) continue;
            try
            {
                if (Win32Native.HidP_GetCaps(ppd, out var caps) != 0x00110000 ||
                    caps.UsagePage != 1 ||
                    caps.Usage is not (4 or 5) ||
                    caps.InputReportByteLength < 61 ||
                    caps.OutputReportByteLength < 33)
                {
                    continue;
                }

                string parent = ancestors.LastOrDefault(a => a.StartsWith("USB\\VID_057E", StringComparison.OrdinalIgnoreCase))
                    ?? entry.InstanceId;
                byte[] nameBuf = new byte[256];
                string rawProduct = Win32Native.HidD_GetProductString(h, nameBuf, nameBuf.Length)
                    ? Encoding.Unicode.GetString(nameBuf).TrimEnd('\0').Trim()
                    : string.Empty;
                string product = string.IsNullOrWhiteSpace(rawProduct) ||
                                 rawProduct.Equals("If_Hid", StringComparison.OrdinalIgnoreCase) ||
                                 rawProduct.Equals("DeviceName", StringComparison.OrdinalIgnoreCase)
                    ? "Switch 2 Pro"
                    : rawProduct;

                found.Add(new PhysicalPro2UsbDevice(
                    entry.Path,
                    entry.InstanceId,
                    parent,
                    caps.InputReportByteLength,
                    caps.OutputReportByteLength,
                    product));
            }
            finally
            {
                Win32Native.HidD_FreePreparsedData(ppd);
            }
        }

        return found.DistinctBy(d => d.PhysicalParentId, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public Task ConnectAsync(PhysicalPro2UsbDevice device, CancellationToken ct)
    {
        DeviceDescription = $"{device.ProductName} (USB-C)";
        _inputReportLen = device.InputReportLength;
        _outputReportLen = device.OutputReportLength;

        // 1. Open and initialize vendor bulk channel (MI_01) to unlock 250Hz 0x05 HID reports & rumble.
        _vendorChannel = WinUsbVendorChannel.Open(device, _log);
        foreach (var (cmd, sub, data) in Pro2ProtocolConstants.SafeUsbInitCommands)
        {
            ct.ThrowIfCancellationRequested();
            _vendorChannel.SendCommand(cmd, sub, data);
        }
        _log("[USB] Vendor interface (MI_01) initialized successfully.");

        // 2. Open asynchronous HID read/write handles.
        SafeFileHandle readHandle = Win32Native.OpenDevice(device.HidPath, Win32Native.GenericRead, async: true);
        if (readHandle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "Cannot open Switch 2 Pro HID input handle (close Steam or other controller tools first).");
        }

        SafeFileHandle writeHandle = Win32Native.OpenDevice(device.HidPath, Win32Native.GenericWrite, async: true);
        if (writeHandle.IsInvalid)
        {
            readHandle.Dispose();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot open Switch 2 Pro HID output handle.");
        }

        Win32Native.HidD_SetNumInputBuffers(readHandle, 64);
        _hidReader = new FileStream(readHandle, FileAccess.Read, bufferSize: 1, isAsync: true);
        _hidWriter = new FileStream(writeHandle, FileAccess.Write, bufferSize: 1, isAsync: true);

        _rateWindowStartTicks = Stopwatch.GetTimestamp();
        Volatile.Write(ref _isConnected, true);

        _readLoopCts = new CancellationTokenSource();
        _readLoopTask = Task.Run(() => ReadLoopAsync(_readLoopCts.Token));
        _log($"[USB] Streaming HID report 0x05 from {device.ProductName}");
        return Task.CompletedTask;
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        byte[] buf = new byte[Math.Max(64, _inputReportLen)];
        long lastModeRecoveryTicks = 0;
        int modeRecoveryAttempts = 0;
        try
        {
            while (!ct.IsCancellationRequested && _hidReader is not null)
            {
                int read = await _hidReader.ReadAsync(buf.AsMemory(0, _inputReportLen), ct).ConfigureAwait(false);
                if (read <= 0) break;

                long now = Stopwatch.GetTimestamp();
                if (_parser.TryParseUsbReport(buf.AsSpan(0, read), out ControllerState state, now))
                {
                    bool imuMissing = state.MotionTimestampUs == 0 &&
                                      state.Imu.AccelX == 0 && state.Imu.AccelY == 0 && state.Imu.AccelZ == 0 &&
                                      state.Imu.GyroX == 0 && state.Imu.GyroY == 0 && state.Imu.GyroZ == 0;
                    if (!imuMissing)
                    {
                        modeRecoveryAttempts = 0;
                    }
                    else if (_vendorChannel is not null && modeRecoveryAttempts < 5 &&
                             (lastModeRecoveryTicks == 0 || Stopwatch.GetElapsedTime(lastModeRecoveryTicks, now).TotalMilliseconds >= 500))
                    {
                        lastModeRecoveryTicks = now;
                        modeRecoveryAttempts++;
                        _log($"[USB] Report 0x05 arrived with IMU disabled (ts=0); re-running USB feature/rumble init (attempt {modeRecoveryAttempts})...");
                        TryReinitializeVendorSession(ct);
                    }

                    UpdateRateCounter(now);
                    StateReceived?.Invoke(state);
                }
                else if (buf[0] != 0x05 && _vendorChannel is not null && modeRecoveryAttempts < 5 &&
                         (lastModeRecoveryTicks == 0 || Stopwatch.GetElapsedTime(lastModeRecoveryTicks, now).TotalMilliseconds >= 500))
                {
                    lastModeRecoveryTicks = now;
                    modeRecoveryAttempts++;
                    _log($"[USB] Received HID report 0x{buf[0]:X2} instead of 0x05; re-running USB init (attempt {modeRecoveryAttempts})...");
                    TryReinitializeVendorSession(ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _log($"[USB] HID read loop ended: {ex.Message}");
        }

        if (Volatile.Read(ref _isConnected))
        {
            Volatile.Write(ref _isConnected, false);
            Disconnected?.Invoke("USB-C controller disconnected");
        }
    }

    private void TryReinitializeVendorSession(CancellationToken ct)
    {
        WinUsbVendorChannel? ch = _vendorChannel;
        if (ch is null) return;
        try
        {
            foreach (var (cmd, sub, data) in Pro2ProtocolConstants.SafeUsbInitCommands)
            {
                if (ct.IsCancellationRequested) break;
                ch.SendCommand(cmd, sub, data);
            }
        }
        catch (Exception ex)
        {
            _log($"[USB] Vendor re-init retry failed: {ex.Message}");
        }
    }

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

    public void ResetRumbleState()
    {
        lock (_translatorGate)
        {
            _pro1RumbleTranslator.Reset();
        }
    }

    public ValueTask SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken)
    {
        switch (command.Kind)
        {
            case RumbleCommandKind.Neutral:
                return SendNeutralRumbleAsync(cancellationToken);

            case RumbleCommandKind.DualMotor:
                if (XboxRumbleToHdRumbleSynthesizer.TryEncodeToPro2Raw02(
                        command.LargeMotor,
                        command.SmallMotor,
                        out byte[] dualRaw02,
                        out bool dualActive))
                {
                    return SendRumbleAsync(dualRaw02, dualActive, cancellationToken);
                }
                return ValueTask.CompletedTask;

            case RumbleCommandKind.Pro1RawHdRumble:
                byte[] pro1Raw02;
                bool pro1Active;
                lock (_translatorGate)
                {
                    if (!_pro1RumbleTranslator.TryTranslate(command.Pro1HdRumble8.Span, out pro1Raw02, out pro1Active))
                    {
                        return ValueTask.CompletedTask;
                    }
                }
                return SendRumbleAsync(pro1Raw02, pro1Active, cancellationToken);

            default:
                return ValueTask.CompletedTask;
        }
    }

    public async ValueTask SendRumbleAsync(ReadOnlyMemory<byte> raw02Report, bool isActive, CancellationToken cancellationToken)
    {
        if (!IsConnected || _hidWriter is null) return;

        byte[] usb64 = new byte[Math.Max(Pro2RumbleEncoder.UsbReportSize, _outputReportLen)];
        byte seq = (byte)(Interlocked.Increment(ref _rumbleSeq) & 0x0F);
        if (!Pro2RumbleEncoder.TryEncodeUsbReport(raw02Report.Span, seq, RumbleGain, usb64, out _))
        {
            return;
        }

        await WriteHidOutputAsync(usb64.AsMemory(0, _outputReportLen), cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _rumblePacketsSent);
    }

    public async ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken)
    {
        if (_hidWriter is null) return;
        byte seq = (byte)(Interlocked.Increment(ref _rumbleSeq) & 0x0F);
        byte[] neutral = Pro2RumbleEncoder.BuildNeutralUsbReport(seq);
        byte[] padded = new byte[_outputReportLen];
        neutral.AsSpan(0, Math.Min(neutral.Length, padded.Length)).CopyTo(padded);
        try
        {
            await WriteHidOutputAsync(padded, cancellationToken).ConfigureAwait(false);
        }
        catch { /* best effort */ }
    }

    public ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken)
    {
        if (!IsConnected || _vendorChannel is null) return ValueTask.CompletedTask;
        try
        {
            _vendorChannel.SendCommand(0x09, 0x07, Pro2ProtocolConstants.BuildUsbPlayerLedPayload(ledMask));
        }
        catch (Exception ex)
        {
            _log($"[USB] Player LED sync warning: {ex.Message}");
        }
        return ValueTask.CompletedTask;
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
            if (writer is null || Volatile.Read(ref _disposed)) return;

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

    public static bool IsPhysicalUsbChain(IEnumerable<string> ancestors)
    {
        string[] upper = ancestors.Select(a => a.ToUpperInvariant()).ToArray();
        return !upper.Any(a => a.Contains("USBIP") || a.StartsWith("ROOT\\USB") || a.StartsWith("BTHENUM\\")) &&
               upper.Any(a => a.StartsWith("USB\\ROOT_HUB"));
    }

    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _disposed)) return;
        Volatile.Write(ref _disposed, true);
        Volatile.Write(ref _isConnected, false);

        // Serialize final neutral stop-rumble and writer teardown under _writeGate so no concurrent
        // SendRumbleAsync write can race against _hidWriter or _writeGate disposal.
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            FileStream? stopWriter = _hidWriter;
            if (stopWriter is not null)
            {
                try
                {
                    byte seq = (byte)(Interlocked.Increment(ref _rumbleSeq) & 0x0F);
                    byte[] neutral = Pro2RumbleEncoder.BuildNeutralUsbReport(seq);
                    byte[] padded = new byte[_outputReportLen];
                    neutral.AsSpan(0, Math.Min(neutral.Length, padded.Length)).CopyTo(padded);
                    using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    await stopWriter.WriteAsync(padded, stopCts.Token).ConfigureAwait(false);
                }
                catch { /* best effort on disconnect/shutdown */ }

                _hidWriter = null;
                try { await stopWriter.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
            }
        }
        finally
        {
            _writeGate.Release();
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

        if (_hidReader is not null)
        {
            try { await _hidReader.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
            _hidReader = null;
        }

        try { _vendorChannel?.Dispose(); } catch { /* ignored */ }
        _vendorChannel = null;
        _writeGate.Dispose();
    }

    private sealed class WinUsbVendorChannel : IDisposable
    {
        private readonly SafeFileHandle _handle;
        private readonly IntPtr _usb;
        private readonly byte _inPipe;
        private readonly byte _outPipe;
        private readonly object _gate = new();
        private bool _disposed;

        private WinUsbVendorChannel(SafeFileHandle handle, IntPtr usb, byte inPipe, byte outPipe)
        {
            _handle = handle;
            _usb = usb;
            _inPipe = inPipe;
            _outPipe = outPipe;
        }

        public static WinUsbVendorChannel Open(PhysicalPro2UsbDevice device, Action<string> log)
        {
            var guids = new HashSet<Guid>();
            using RegistryKey? usbRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            foreach (string keyName in usbRoot?.GetSubKeyNames() ?? [])
            {
                if (!keyName.StartsWith("VID_057E&PID_2069", StringComparison.OrdinalIgnoreCase)) continue;
                using RegistryKey? devGroup = usbRoot!.OpenSubKey(keyName);
                foreach (string instance in devGroup?.GetSubKeyNames() ?? [])
                {
                    using RegistryKey? parms = devGroup!.OpenSubKey(instance + @"\Device Parameters");
                    ExtractGuids(parms?.GetValue("DeviceInterfaceGUIDs"), guids);
                    ExtractGuids(parms?.GetValue("DeviceInterfaceGUID"), guids);
                }
            }

            string lastErr = "no_matching_winusb_interface";
            foreach (Guid guid in guids)
            {
                foreach (var entry in Win32Native.EnumerateDeviceInterfaces(guid))
                {
                    string[] chain = Win32Native.GetAncestorInstanceIds(entry.DevInst);
                    if (!IsPhysicalUsbChain(chain) ||
                        !chain.Contains(device.PhysicalParentId, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    SafeFileHandle h = Win32Native.OpenDevice(entry.Path, Win32Native.GenericRead | Win32Native.GenericWrite, async: true);
                    if (h.IsInvalid)
                    {
                        lastErr = $"CreateFile win32={Marshal.GetLastWin32Error()}";
                        h.Dispose();
                        continue;
                    }

                    if (!Win32Native.WinUsb_Initialize(h, out IntPtr usb))
                    {
                        lastErr = $"WinUsb_Initialize win32={Marshal.GetLastWin32Error()}";
                        h.Dispose();
                        continue;
                    }

                    bool ok = false;
                    try
                    {
                        if (!Win32Native.WinUsb_QueryInterfaceSettings(usb, 0, out var desc))
                        {
                            lastErr = $"QueryInterfaceSettings win32={Marshal.GetLastWin32Error()}";
                            continue;
                        }

                        byte inPipe = 0, outPipe = 0;
                        for (byte i = 0; i < desc.NumEndpoints; i++)
                        {
                            if (Win32Native.WinUsb_QueryPipe(usb, 0, i, out var pipe) && pipe.PipeType == 2) // Bulk
                            {
                                if ((pipe.PipeId & 0x80) != 0) inPipe = pipe.PipeId;
                                else outPipe = pipe.PipeId;
                            }
                        }

                        if (inPipe == 0 || outPipe == 0)
                        {
                            lastErr = "bulk_endpoints_missing";
                            continue;
                        }

                        uint timeoutMs = 1200;
                        Win32Native.WinUsb_SetPipePolicy(usb, inPipe, 3, 4, ref timeoutMs);
                        Win32Native.WinUsb_SetPipePolicy(usb, outPipe, 3, 4, ref timeoutMs);
                        ok = true;
                        log($"[USB] Opened WinUSB MI_{desc.InterfaceNumber:D2} bulk pipes IN=0x{inPipe:X2} OUT=0x{outPipe:X2}");
                        return new WinUsbVendorChannel(h, usb, inPipe, outPipe);
                    }
                    finally
                    {
                        if (!ok)
                        {
                            Win32Native.WinUsb_Free(usb);
                            h.Dispose();
                        }
                    }
                }
            }

            string hint = lastErr == "CreateFile win32=5"
                ? " Close Steam or any other controller manager before starting Gamepadly Desktop, then reopen Steam after connection."
                : "";
            throw new IOException($"Could not open Switch 2 Pro USB vendor interface ({lastErr}).{hint}");
        }

        public byte[] SendCommand(byte command, byte subcommand, byte[] payload)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                byte[] req = new byte[8 + payload.Length];
                req[0] = command;
                req[1] = 0x91;
                req[3] = subcommand;
                req[5] = checked((byte)payload.Length);
                payload.CopyTo(req, 8);

                if (!Win32Native.WinUsb_WritePipe(_usb, _outPipe, req, req.Length, out int written, IntPtr.Zero) || written != req.Length)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"Pro2 USB command 0x{command:X2}/0x{subcommand:X2} write failed.");
                }

                byte[] resp = new byte[512];
                for (int i = 0; i < 8; i++)
                {
                    if (!Win32Native.WinUsb_ReadPipe(_usb, _inPipe, resp, resp.Length, out int len, IntPtr.Zero))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), $"Pro2 USB command 0x{command:X2}/0x{subcommand:X2} ACK timeout.");
                    }

                    if (len >= 8 && resp[0] == command && resp[1] is 0x01 or 0x04 && resp[3] == subcommand)
                    {
                        if (resp[5] is not (0xF8 or 0x78))
                        {
                            throw new IOException($"Pro2 USB command 0x{command:X2}/0x{subcommand:X2} rejected with status 0x{resp[5]:X2}");
                        }
                        return resp[..len];
                    }
                }

                throw new IOException($"Pro2 USB command 0x{command:X2}/0x{subcommand:X2} did not receive matching ACK.");
            }
        }

        private static void ExtractGuids(object? raw, HashSet<Guid> target)
        {
            if (raw is string single && Guid.TryParse(single, out Guid g1)) target.Add(g1);
            else if (raw is string[] many)
            {
                foreach (string s in many)
                {
                    if (Guid.TryParse(s, out Guid g)) target.Add(g);
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                Win32Native.WinUsb_Free(_usb);
                _handle.Dispose();
            }
        }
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

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct UsbInterfaceDescriptor { public byte Length, DescriptorType, InterfaceNumber, AlternateSetting, NumEndpoints, InterfaceClass, InterfaceSubClass, InterfaceProtocol, InterfaceIndex; }

        [StructLayout(LayoutKind.Sequential)]
        public struct WinUsbPipeInfo { public int PipeType; public byte PipeId; public ushort MaximumPacketSize; public byte Interval; }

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
            IntPtr set = SetupDiGetClassDevsW(ref interfaceGuid, null, IntPtr.Zero, 0x12u); // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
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
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_SetNumInputBuffers(SafeFileHandle h, int count);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint sharing, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_IDW(uint devInst, StringBuilder buf, int len, uint flags);
        [DllImport("cfgmgr32.dll")] private static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevsW(ref Guid guid, string? enumerator, IntPtr hwndParent, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, uint index, ref SpDeviceInterfaceData iface);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SpDeviceInterfaceData iface, IntPtr detail, uint detailSize, out uint requiredSize, ref SpDevinfoData devInfo);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("winusb.dll", SetLastError = true)] public static extern bool WinUsb_Initialize(SafeFileHandle handle, out IntPtr usb);
        [DllImport("winusb.dll")] public static extern bool WinUsb_Free(IntPtr usb);
        [DllImport("winusb.dll")] public static extern bool WinUsb_QueryInterfaceSettings(IntPtr usb, byte alternate, out UsbInterfaceDescriptor descriptor);
        [DllImport("winusb.dll")] public static extern bool WinUsb_QueryPipe(IntPtr usb, byte alternate, byte pipeIndex, out WinUsbPipeInfo pipe);
        [DllImport("winusb.dll", SetLastError = true)] public static extern bool WinUsb_SetPipePolicy(IntPtr usb, byte pipeId, uint policyType, uint valueLength, ref uint value);
        [DllImport("winusb.dll", SetLastError = true)] public static extern bool WinUsb_WritePipe(IntPtr usb, byte pipeId, byte[] buffer, int length, out int transferred, IntPtr overlapped);
        [DllImport("winusb.dll", SetLastError = true)] public static extern bool WinUsb_ReadPipe(IntPtr usb, byte pipeId, byte[] buffer, int length, out int transferred, IntPtr overlapped);
    }
}
