using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Usbip;

namespace Gamepadly.Desktop.Core.VirtualPro1;

/// <summary>
/// Clean-room virtual Nintendo Switch Pro Controller (057E:2009) USB HID device state machine.
/// Supports:
/// - Full USB 2.0 / HID 1.11 enumeration (Windows hidusb.sys, Steam Input, SDL, Chrome WebHID)
/// - Default 0x3F simple HID mode on connect (works in DirectInput/browser without handshake, never floods 0x80 init)
/// - 0x80 USB proprietary handshake (0x01 MAC, 0x02 Handshake, 0x03 3Mbaud, 0x04 Enable streaming)
/// - 0x01 Subcommands (0x02 Info, 0x03 Report Mode, 0x10 Read-Only Virtual SPI Calibration, 0x30 LEDs, 0x40 IMU, 0x48 Vibration)
/// - 0x10 HD Rumble forwarding back to the physical controller
/// </summary>
public sealed class VirtualSwitchPro1Device : IVirtualControllerDevice
{
    // Idle fallback keepalive (20Hz) in 0x30 mode when no physical frames arrive.
    // Must stay comfortably above ~15ms (60-67Hz Switch 1 Pro BT / Joy-Con 2 BLE) plus wireless jitter
    // so synthetic keepalives are never interleaved between real physical frames; real frames still
    // wake _inSignal immediately with zero added latency.
    private const int StandardReportPeriodMs = 50;
    private const int SimpleReportKeepalivePeriodMs = 100; // 10Hz keepalive in configured 0x3F mode so DirectInput focus re-acquire stays centered

    private ControllerButtons SimpleReportButtonMask =>
        ControllerButtons.B | ControllerButtons.A | ControllerButtons.Y | ControllerButtons.X |
        ControllerButtons.L | ControllerButtons.R | ControllerButtons.ZL | ControllerButtons.ZR |
        ControllerButtons.Minus | ControllerButtons.Plus |
        ControllerButtons.LeftStick | ControllerButtons.RightStick |
        ControllerButtons.Home | ControllerButtons.Capture |
        ControllerButtons.DPadUp | ControllerButtons.DPadDown | ControllerButtons.DPadLeft | ControllerButtons.DPadRight |
        (_side.HasValue ? ControllerButtons.LeftSL | ControllerButtons.LeftSR | ControllerButtons.RightSL |
            ControllerButtons.RightSR : ControllerButtons.None);

    private readonly JoyCon2Side? _side;
    private readonly byte[] _deviceDescriptor = (byte[])SwitchPro1Descriptors.DeviceDescriptor.Clone();
    private readonly string _product = SwitchPro1Descriptors.ProductString;
    private readonly string _serial = SwitchPro1Descriptors.SerialNumberString;
    private readonly byte[] _macAddress = [0x98, 0xB6, 0xE9, 0x02, 0x00, 0x01];
    private static readonly byte[] ConfigDescriptor = SwitchPro1Descriptors.BuildConfigurationDescriptor();
    private static readonly byte[] HidDescriptor = SwitchPro1Descriptors.BuildHidDescriptor();

    private readonly object _stateGate = new();
    private readonly ConcurrentQueue<byte[]> _priorityReplies = new();
    private readonly SemaphoreSlim _inSignal = new(0, 1);
    private readonly Action<string> _log;

    private ControllerState _currentState = ControllerState.Neutral();
    private readonly ImuSample[] _recentImu = new ImuSample[3];
    private int _imuHistoryCount;

    private byte _configurationValue;
    private byte _reportMode = 0x3F;
    private bool _usbStreamingEnabled;
    private bool _imuEnabled;
    private bool _rumbleEnabled = true;
    private byte _playerLedMask = 0x01;
    private byte _reportTimer;
    private long _lastTimerTick = Stopwatch.GetTimestamp();
    private volatile bool _disposed;

    private ulong _pushedInputSequence;
    private ulong _lastSentInputSequence;
    private bool _initialSimpleReportPending;
    private bool _pendingSimpleNeutralReset;
    private bool _simpleReportHasNonNeutralState;
    private bool _simpleReportDeliveredSinceConfig;
    private ControllerButtons _lastSimpleButtons;
    private (ushort Lx, ushort Ly, ushort Rx, ushort Ry) _lastSimpleAxes =
        (ControllerState.AxisCenter, ControllerState.AxisCenter, ControllerState.AxisCenter, ControllerState.AxisCenter);

    public UsbipDeviceInfo Info { get; }
    private byte ControllerType => _side switch { JoyCon2Side.Left => 1, JoyCon2Side.Right => 2, _ => 3 };
    public VirtualOutputProfile OutputProfile => _side.HasValue ? VirtualOutputProfile.JoyCon1 : VirtualOutputProfile.SwitchPro1;
    public string DeviceDisplayName => _side.HasValue ? _product : "Switch Pro (057E:2009)";
    public byte StatusCode => ReportMode;

    public byte ReportMode { get { lock (_stateGate) return _reportMode; } }
    public bool UsbStreamingEnabled { get { lock (_stateGate) return _usbStreamingEnabled; } }
    public bool ImuEnabled { get { lock (_stateGate) return _imuEnabled; } }
    public bool RumbleEnabled { get { lock (_stateGate) return _rumbleEnabled; } }
    public byte PlayerLedMask { get { lock (_stateGate) return _playerLedMask; } }

    public event Action<ReadOnlyMemory<byte>>? RumbleReceived;
    public event Action<RumbleCommand>? RumbleCommandReceived;
    public event Action<byte>? PlayerLedChanged;
    public event Action<bool>? HostAttachmentChanged;

    public VirtualSwitchPro1Device(string busId = "1-1", uint devNum = 1, Action<string>? log = null,
        JoyCon2Side? side = null)
    {
        _log = log ?? (_ => { });
        _side = side;
        ushort productId = SwitchPro1Descriptors.ProductId;
        if (side.HasValue)
        {
            bool right = side == JoyCon2Side.Right;
            productId = (ushort)(right ? 0x2007 : 0x2006);
            BinaryPrimitives.WriteUInt16LittleEndian(_deviceDescriptor.AsSpan(10), productId);
            _product = right ? "Joy-Con (R)" : "Joy-Con (L)";
            _serial = right ? "GPDR00000001" : "GPDL00000001";
            _macAddress[5] = (byte)(right ? 3 : 2);
        }
        Info = new UsbipDeviceInfo(
            Path: $"/sys/devices/gamepadly-desktop/{busId}",
            BusId: busId,
            BusNum: 1,
            DevNum: devNum,
            Speed: UsbipProtocol.UsbSpeedFull,
            VendorId: SwitchPro1Descriptors.VendorId,
            ProductId: productId,
            BcdDevice: SwitchPro1Descriptors.BcdDevice,
            DeviceClass: 0x00,
            DeviceSubClass: 0x00,
            DeviceProtocol: 0x00,
            ConfigurationValue: 1,
            NumConfigurations: 1,
            NumInterfaces: 1,
            Interfaces: [(0x03, 0x00, 0x00)]);
    }

    public void UpdateInputState(ControllerState state)
    {
        bool shouldWake;
        lock (_stateGate)
        {
            _currentState = state.Clone();
            if (state.ImuValid)
            {
                if (_imuHistoryCount == 0)
                {
                    _recentImu[0] = state.Imu;
                    _recentImu[1] = state.Imu;
                    _recentImu[2] = state.Imu;
                    _imuHistoryCount = 3;
                }
                else
                {
                    _recentImu[0] = _recentImu[1];
                    _recentImu[1] = _recentImu[2];
                    _recentImu[2] = state.Imu;
                }
            }

            _pushedInputSequence++;
            shouldWake = IsStandardStreamingLocked() || SimpleStateChangedLocked(_currentState);
        }

        if (shouldWake)
        {
            SignalInputAvailable();
        }
    }

    public void OnHostAttached()
    {
        lock (_stateGate)
        {
            _configurationValue = 0;
            _reportMode = 0x3F;
            _usbStreamingEnabled = false;
            _imuEnabled = false;
            _rumbleEnabled = true;
            _initialSimpleReportPending = false;
            _pendingSimpleNeutralReset = false;
            _simpleReportHasNonNeutralState = false;
            _simpleReportDeliveredSinceConfig = false;
            _lastSimpleButtons = ControllerButtons.None;
            _lastSimpleAxes = (ControllerState.AxisCenter, ControllerState.AxisCenter, ControllerState.AxisCenter, ControllerState.AxisCenter);
            while (_priorityReplies.TryDequeue(out _)) { }
        }
        HostAttachmentChanged?.Invoke(true);
    }

    public void OnHostDetached()
    {
        lock (_stateGate)
        {
            _configurationValue = 0;
            _reportMode = 0x3F;
            _usbStreamingEnabled = false;
            _initialSimpleReportPending = false;
            _pendingSimpleNeutralReset = false;
            _simpleReportHasNonNeutralState = false;
            _simpleReportDeliveredSinceConfig = false;
            _lastSimpleButtons = ControllerButtons.None;
            _lastSimpleAxes = (ControllerState.AxisCenter, ControllerState.AxisCenter, ControllerState.AxisCenter, ControllerState.AxisCenter);
            while (_priorityReplies.TryDequeue(out _)) { }
        }
        HostAttachmentChanged?.Invoke(false);
    }

    public UsbControlResult HandleControlTransfer(UsbSetupPacket setup, ReadOnlySpan<byte> outData)
    {
        // Standard Device / Interface / Endpoint Requests (Type == 0)
        if (setup.Type == 0)
        {
            switch (setup.Request)
            {
                case 0x06: // GET_DESCRIPTOR
                    return HandleGetDescriptor(setup);

                case 0x09: // SET_CONFIGURATION
                {
                    bool shouldSignal = false;
                    lock (_stateGate)
                    {
                        _configurationValue = setup.ValueLow;
                        _pendingSimpleNeutralReset = false;
                        _simpleReportHasNonNeutralState = false;
                        _simpleReportDeliveredSinceConfig = false;
                        _lastSimpleButtons = ControllerButtons.None;
                        _lastSimpleAxes = (ControllerState.AxisCenter, ControllerState.AxisCenter, ControllerState.AxisCenter, ControllerState.AxisCenter);
                        if (_configurationValue != 0)
                        {
                            if (!IsStandardStreamingLocked() && _reportMode == 0x3F)
                            {
                                _initialSimpleReportPending = true;
                                shouldSignal = true;
                            }
                        }
                        else
                        {
                            _usbStreamingEnabled = false;
                            _reportMode = 0x3F;
                            _initialSimpleReportPending = false;
                        }
                    }
                    if (shouldSignal)
                    {
                        SignalInputAvailable();
                    }
                    return UsbControlResult.Ok();
                }

                case 0x08: // GET_CONFIGURATION
                    byte cfg;
                    lock (_stateGate) cfg = _configurationValue;
                    return UsbControlResult.Ok([cfg]);

                case 0x00: // GET_STATUS
                    return UsbControlResult.Ok([0x00, 0x00]);

                case 0x01: // CLEAR_FEATURE (e.g., ENDPOINT_HALT)
                case 0x03: // SET_FEATURE
                case 0x0B: // SET_INTERFACE
                    return UsbControlResult.Ok();

                case 0x0A: // GET_INTERFACE
                    return UsbControlResult.Ok([0x00]);

                default:
                    return UsbControlResult.Stall();
            }
        }

        // HID Class Requests (Type == 1)
        if (setup.Type == 1)
        {
            switch (setup.Request)
            {
                case 0x0A: // SET_IDLE
                case 0x0B: // SET_PROTOCOL
                    return UsbControlResult.Ok();

                case 0x02: // GET_IDLE
                    return UsbControlResult.Ok([0x00]);

                case 0x03: // GET_PROTOCOL
                    return UsbControlResult.Ok([0x01]); // Report protocol

                case 0x09: // SET_REPORT
                    if (!outData.IsEmpty)
                    {
                        ProcessHostOutputReport(outData);
                    }
                    return UsbControlResult.Ok();

                case 0x01: // GET_REPORT
                    return UsbControlResult.Ok(BuildCurrentGetReport(setup.ValueLow));

                default:
                    return UsbControlResult.Stall();
            }
        }

        return UsbControlResult.Stall();
    }

    public int HandleEndpointOut(uint endpointNumber, ReadOnlySpan<byte> data)
    {
        if (endpointNumber != SwitchPro1Descriptors.EndpointOutNumber)
        {
            return UsbipProtocol.ErrPipe;
        }

        if (!data.IsEmpty)
        {
            ProcessHostOutputReport(data);
        }
        return 0;
    }

    public async ValueTask<byte[]?> ReadEndpointInAsync(uint endpointNumber, int maxLength, CancellationToken cancellationToken)
    {
        if (endpointNumber != SwitchPro1Descriptors.EndpointInNumber)
        {
            return null;
        }

        while (!cancellationToken.IsCancellationRequested && !_disposed)
        {
            // 1. Always deliver handshake (0x81) and subcommand (0x21) replies with highest priority.
            if (_priorityReplies.TryDequeue(out byte[]? reply))
            {
                return reply;
            }

            // 2. Check if we have an input report ready to emit now.
            byte[]? inputReport = TryTakeInputReport();
            if (inputReport is not null)
            {
                return inputReport;
            }

            // 3. Wait for new input, reply, or periodic keepalive in streaming 0x30 or configured 0x3F mode.
            bool streaming;
            bool simpleKeepalive;
            lock (_stateGate)
            {
                streaming = IsStandardStreamingLocked();
                simpleKeepalive = !streaming && _reportMode == 0x3F && _configurationValue != 0;
            }

            try
            {
                if (streaming)
                {
                    bool signaled = await _inSignal.WaitAsync(StandardReportPeriodMs, cancellationToken).ConfigureAwait(false);
                    if (!signaled)
                    {
                        // Idle fallback keepalive report in standard 0x30 mode.
                        if (_priorityReplies.TryDequeue(out byte[]? lateReply))
                        {
                            return lateReply;
                        }
                        byte[]? keepalive = TryBuildStandardKeepaliveReport();
                        if (keepalive is not null)
                        {
                            return keepalive;
                        }
                    }
                }
                else if (simpleKeepalive)
                {
                    bool signaled = await _inSignal.WaitAsync(SimpleReportKeepalivePeriodMs, cancellationToken).ConfigureAwait(false);
                    if (!signaled)
                    {
                        if (_priorityReplies.TryDequeue(out byte[]? lateReply))
                        {
                            return lateReply;
                        }
                        byte[]? simpleReport = TryBuildSimpleKeepaliveReport();
                        if (simpleReport is not null)
                        {
                            return simpleReport;
                        }
                    }
                }
                else
                {
                    await _inSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }

        return null;
    }

    private UsbControlResult HandleGetDescriptor(UsbSetupPacket setup)
    {
        byte descType = setup.ValueHigh;
        byte descIndex = setup.ValueLow;

        switch (descType)
        {
            case 0x01: // DEVICE
                return UsbControlResult.Ok(_deviceDescriptor);

            case 0x02: // CONFIGURATION
                return UsbControlResult.Ok(ConfigDescriptor);

            case 0x03: // STRING
                byte[]? str = SwitchPro1Descriptors.BuildStringDescriptor(descIndex, _product, _serial);
                return str is not null ? UsbControlResult.Ok(str) : UsbControlResult.Stall();

            case 0x21: // HID
                return UsbControlResult.Ok(HidDescriptor);

            case 0x22: // HID REPORT
                return UsbControlResult.Ok(SwitchPro1Descriptors.HidReportDescriptor);

            case 0x06: // DEVICE_QUALIFIER (not supported on Full-Speed USB 2.0)
            case 0x0F: // BOS (not supported on USB 2.00)
            default:
                return UsbControlResult.Stall();
        }
    }

    private void ProcessHostOutputReport(ReadOnlySpan<byte> report)
    {
        byte reportId = report[0];
        switch (reportId)
        {
            case 0x80:
                HandleUsbProprietaryCommand(report);
                break;

            case 0x01:
                HandleSubcommandReport(report);
                break;

            case 0x10:
                HandleRumbleOnlyReport(report);
                break;
        }
    }

    private void HandleUsbProprietaryCommand(ReadOnlySpan<byte> report)
    {
        if (report.Length < 2) return;
        byte cmd = report[1];

        switch (cmd)
        {
            case 0x01: // Request MAC address and device type
            {
                byte[] reply = new byte[64];
                reply[0] = 0x81;
                reply[1] = 0x01;
                reply[2] = 0x00;
                reply[3] = ControllerType;
                // Switch Pro USB sends MAC bytes reversed in 0x81 0x01 reply
                for (int i = 0; i < 6; i++)
                {
                    reply[4 + i] = _macAddress[5 - i];
                }
                EnqueuePriorityReply(reply);
                _log("[PRO1] Host requested MAC/type (0x80 0x01)");
                break;
            }

            case 0x02: // Handshake
            {
                byte[] reply = new byte[64];
                reply[0] = 0x81;
                reply[1] = 0x02;
                EnqueuePriorityReply(reply);
                _log("[PRO1] Host handshake (0x80 0x02)");
                break;
            }

            case 0x03: // 3Mbaud high-speed baudrate switch
            {
                byte[] reply = new byte[64];
                reply[0] = 0x81;
                reply[1] = 0x03;
                EnqueuePriorityReply(reply);
                break;
            }

            case 0x04: // Disable USB timeout (enable HID input streaming)
            {
                lock (_stateGate)
                {
                    EnterStandardStreamingLocked(0x30);
                }
                _log("[PRO1] Host enabled USB streaming (0x80 0x04 -> 0x30 full mode)");
                SignalInputAvailable();
                break;
            }

            case 0x05: // Re-enable USB timeout
            {
                bool shouldSignal;
                lock (_stateGate)
                {
                    shouldSignal = EnterSimpleModeLocked();
                }
                if (shouldSignal)
                {
                    SignalInputAvailable();
                }
                break;
            }
        }
    }

    private void HandleSubcommandReport(ReadOnlySpan<byte> report)
    {
        if (report.Length < 11) return;

        // Forward embedded 8-byte HD Rumble payload if vibration is enabled and non-neutral/active
        ForwardRumbleIfAllowed(report.Slice(2, 8));

        byte subcmd = report[10];
        ReadOnlySpan<byte> args = report.Length > 11 ? report[11..] : ReadOnlySpan<byte>.Empty;

        byte[] reply = new byte[64];
        ControllerState snapshot;
        byte timer;
        lock (_stateGate)
        {
            snapshot = _currentState.Clone();
            timer = NextTimerLocked();
        }
        SwitchPro1HidReport.WriteStandardHeader(reply, 0x21, timer, snapshot, _side);
        reply[13] = 0x80; // Default positive ACK without data payload
        reply[14] = subcmd;

        byte? newLedMask = null;
        byte? requestedReportMode = null;
        bool emitNeutralRumble = false;

        switch (subcmd)
        {
            case 0x01: // Bluetooth manual pairing (no-op ACK)
                reply[13] = 0x81;
                reply[15] = 0x03;
                break;

            case 0x02: // Request Device Info
                reply[13] = 0x82;
                reply[15] = 0x04; // Firmware major 4.00
                reply[16] = 0x00; // Firmware minor
                reply[17] = ControllerType;
                reply[18] = 0x02; // Unknown constant (always 0x02)
                _macAddress.CopyTo(reply.AsSpan(19, 6));
                reply[25] = 0x01; // Unknown constant
                reply[26] = 0x02; // Use SPI colors
                break;

            case 0x03: // Set Input Report Mode
                if (args.Length >= 1)
                {
                    byte mode = args[0];
                    if (IsStandardReportMode(mode) || mode == 0x3F)
                    {
                        requestedReportMode = mode;
                    }
                    else
                    {
                        reply[13] = 0x00; // NACK unsupported report mode without corrupting state
                        _log($"[PRO1] Ignored unsupported input report mode 0x{mode:X2}");
                    }
                }
                else
                {
                    reply[13] = 0x00;
                }
                break;

            case 0x04: // Trigger Buttons Elapsed Time
                reply[13] = 0x83;
                break;

            case 0x08: // Set Shipment Low Power State
                reply[13] = 0x80;
                break;

            case 0x10: // SPI Flash Read (Read-Only virtual factory calibration)
                if (args.Length >= 5)
                {
                    uint address = BinaryPrimitives.ReadUInt32LittleEndian(args.Slice(0, 4));
                    byte length = Math.Min(args[4], (byte)29); // Max payload fits within 64 - 20 = 44 bytes (Nintendo caps at 0x1D = 29)
                    reply[13] = 0x90;
                    BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(15, 4), address);
                    reply[19] = length;
                    ReadVirtualSpiFlash(address, reply.AsSpan(20, length));
                    if (_side.HasValue)
                    {
                        Span<byte> region = reply.AsSpan(20, length);
                        CopyRegion(address, region, 0x6000, System.Text.Encoding.ASCII.GetBytes(_serial.PadRight(16, '0')));
                        CopyRegion(address, region, 0x6012, [ControllerType]);
                    }
                }
                break;

            case 0x21: // Set NFC/IR MCU Configuration
                reply[13] = 0xA0;
                reply[15] = 0x01;
                break;

            case 0x22: // Set NFC/IR MCU State
                reply[13] = 0x80;
                break;

            case 0x30: // Set Player Lights
                if (args.Length >= 1)
                {
                    lock (_stateGate) _playerLedMask = args[0];
                    newLedMask = args[0];
                    _log($"[PRO1] Host set player LEDs 0x{args[0]:X2}");
                }
                break;

            case 0x31: // Get Player Lights
                reply[13] = 0xB0;
                lock (_stateGate) reply[15] = _playerLedMask;
                break;

            case 0x38: // Set Home Light
                reply[13] = 0x80;
                break;

            case 0x40: // Enable IMU
                if (args.Length >= 1)
                {
                    lock (_stateGate) _imuEnabled = args[0] != 0;
                    _log($"[PRO1] Host set IMU enabled={args[0] != 0}");
                }
                break;

            case 0x41: // Set IMU Sensitivity
                reply[13] = 0x80;
                break;

            case 0x48: // Enable Vibration
                if (args.Length >= 1)
                {
                    bool enabled = args[0] != 0;
                    lock (_stateGate) _rumbleEnabled = enabled;
                    if (!enabled)
                    {
                        emitNeutralRumble = true;
                    }
                    _log($"[PRO1] Host set vibration enabled={enabled}");
                }
                break;

            case 0x50: // Get Regulated Voltage
                reply[13] = 0xD0;
                ushort rawVolt = (ushort)(snapshot.Battery.VoltageMillivolts > 0 ? snapshot.Battery.VoltageMillivolts * 10 / 25 : 1680);
                BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(15, 2), rawVolt);
                break;
        }

        // Enqueue the 0x21 ACK and apply any report-mode transition atomically under _stateGate
        // so ReadEndpointInAsync always delivers the ACK ahead of post-transition 0x3F/0x30 packets.
        lock (_stateGate)
        {
            _priorityReplies.Enqueue(reply);
            if (requestedReportMode is byte targetMode)
            {
                if (IsStandardReportMode(targetMode))
                {
                    EnterStandardStreamingLocked(targetMode);
                }
                else if (targetMode == 0x3F)
                {
                    EnterSimpleModeLocked();
                }
            }
        }
        if (requestedReportMode is byte appliedMode)
        {
            _log($"[PRO1] Host set input report mode 0x{appliedMode:X2}");
        }
        SignalInputAvailable();

        if (emitNeutralRumble)
        {
            byte[] neutral = XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair.ToArray();
            RumbleReceived?.Invoke(neutral);
            RumbleCommandReceived?.Invoke(RumbleCommand.Neutral);
        }

        if (newLedMask.HasValue)
        {
            PlayerLedChanged?.Invoke(newLedMask.Value);
        }
    }

    private void HandleRumbleOnlyReport(ReadOnlySpan<byte> report)
    {
        if (report.Length < 10) return;
        ForwardRumbleIfAllowed(report.Slice(2, 8));
    }

    private void ForwardRumbleIfAllowed(ReadOnlySpan<byte> rumble8)
    {
        bool enabled;
        lock (_stateGate) enabled = _rumbleEnabled;
        if (!enabled) return;

        // Ignore completely empty 8-zero blocks (some subcommand packets leave rumble bytes all 0).
        bool allZero = true;
        for (int i = 0; i < 8; i++)
        {
            if (rumble8[i] != 0)
            {
                allZero = false;
                break;
            }
        }
        if (allZero) return;

        byte[] copy = rumble8.ToArray();
        RumbleReceived?.Invoke(copy);
        RumbleCommandReceived?.Invoke(RumbleCommand.FromPro1HdRumble(copy));
    }

    /// <summary>
    /// Serves read-only virtual Switch Pro 1 SPI calibration data so Steam, SDL, and WebHID receive
    /// ideal 1:1 stick and IMU calibration curves matching our already-normalized Switch 2 Pro inputs.
    /// </summary>
    public static void ReadVirtualSpiFlash(uint address, Span<byte> dest)
    {
        // Unmapped SPI regions read as 0xFF (matches real Switch Pro flash semantics, e.g. empty user cal at 0x8010/0x8026).
        dest.Fill(0xFF);

        // Build small canonical virtual regions and copy overlapping bytes.
        CopyRegion(address, dest, 0x6000, BuildSerialRegion());
        CopyRegion(address, dest, 0x6020, BuildFactoryImuCalibration());
        CopyRegion(address, dest, 0x603D, BuildFactoryStickCalibration());
        CopyRegion(address, dest, 0x6050, BuildColorRegion());
        CopyRegion(address, dest, 0x6080, BuildStickParametersRegion());
    }

    private static byte[] BuildSerialRegion()
    {
        byte[] data = new byte[16];
        "GPDDESKTOP000001"u8.CopyTo(data);
        return data;
    }

    private static byte[] BuildFactoryImuCalibration()
    {
        // 24 bytes: Accel origin (6B), Accel sensitivity (6B), Gyro origin (6B), Gyro sensitivity (6B)
        byte[] data = new byte[24];
        // Accel origin = 0,0,0; Accel sensitivity = 0x4000 (16384 -> exact 1.0x at 4096 LSB/g)
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(6, 2), 0x4000);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(8, 2), 0x4000);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(10, 2), 0x4000);
        // Gyro origin = 0,0,0; Gyro sensitivity = 0x3BE7 (15335 -> standard Pro 1 factory sensitivity)
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(18, 2), 0x3BE7);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(20, 2), 0x3BE7);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(22, 2), 0x3BE7);
        return data;
    }

    private static byte[] BuildFactoryStickCalibration()
    {
        // 18 bytes at 0x603D:
        // Left (0..8):  [MaxAboveCenter (3B), Center (3B), MinBelowCenter (3B)]
        // Right (9..17): [Center (3B), MinBelowCenter (3B), MaxAboveCenter (3B)]
        // Using center=2048 and symmetric range=2047 gives exact 1:1 passthrough of our 0..4095 normalized sticks.
        byte[] data = new byte[18];
        SwitchPro1HidReport.Pack12BitPair(data.AsSpan(0, 3), 2047, 2047);
        SwitchPro1HidReport.Pack12BitPair(data.AsSpan(3, 3), 2048, 2048);
        SwitchPro1HidReport.Pack12BitPair(data.AsSpan(6, 3), 2047, 2047);

        SwitchPro1HidReport.Pack12BitPair(data.AsSpan(9, 3), 2048, 2048);
        SwitchPro1HidReport.Pack12BitPair(data.AsSpan(12, 3), 2047, 2047);
        SwitchPro1HidReport.Pack12BitPair(data.AsSpan(15, 3), 2047, 2047);
        return data;
    }

    private static byte[] BuildColorRegion() =>
    [
        0x32, 0x32, 0x32, // Body color (dark charcoal)
        0xE6, 0xE6, 0xE6, // Button color (light gray)
        0x32, 0x32, 0x32, // Left grip
        0x32, 0x32, 0x32  // Right grip
    ];

    private static byte[] BuildStickParametersRegion() =>
    [
        0x50, 0xFD, 0x00, 0x00, 0xC6, 0x0F, 0x0F, 0x30,
        0x61, 0xAE, 0x90, 0xD9, 0xD4, 0x14, 0x54, 0x41,
        0x15, 0x54, 0xC7, 0x79, 0x9C, 0x33, 0x36, 0x63
    ];

    private static void CopyRegion(uint reqAddr, Span<byte> dest, uint regionAddr, ReadOnlySpan<byte> regionData)
    {
        long reqStart = reqAddr;
        long reqEnd = reqAddr + dest.Length;
        long regStart = regionAddr;
        long regEnd = regionAddr + regionData.Length;

        long overlapStart = Math.Max(reqStart, regStart);
        long overlapEnd = Math.Min(reqEnd, regEnd);
        if (overlapStart >= overlapEnd) return;

        int srcOffset = (int)(overlapStart - regStart);
        int dstOffset = (int)(overlapStart - reqStart);
        int len = (int)(overlapEnd - overlapStart);
        regionData.Slice(srcOffset, len).CopyTo(dest.Slice(dstOffset, len));
    }

    private byte[]? TryTakeInputReport()
    {
        lock (_stateGate)
        {
            if (_priorityReplies.TryDequeue(out byte[]? priorityReply))
            {
                return priorityReply;
            }

            if (_pendingSimpleNeutralReset)
            {
                _pendingSimpleNeutralReset = false;
                return BuildAndRecordSimpleReportLocked(ControllerState.Neutral());
            }

            if (IsStandardStreamingLocked())
            {
                if (_pushedInputSequence == _lastSentInputSequence)
                {
                    return null;
                }

                _lastSentInputSequence = _pushedInputSequence;
                return SwitchPro1HidReport.BuildStandardReport(
                    NextTimerLocked(),
                    _currentState,
                    _imuEnabled,
                    _recentImu, _side);
            }

            if (_reportMode == 0x3F &&
                (_initialSimpleReportPending ||
                 (_pushedInputSequence != _lastSentInputSequence && SimpleStateChangedLocked(_currentState))))
            {
                _initialSimpleReportPending = false;
                _lastSentInputSequence = _pushedInputSequence;
                return BuildAndRecordSimpleReportLocked(_currentState);
            }

            return null;
        }
    }

    private byte[] BuildCurrentGetReport(byte requestedReportId)
    {
        lock (_stateGate)
        {
            bool useSimple = requestedReportId == 0x3F ||
                             (requestedReportId == 0x00 && !IsStandardStreamingLocked() && _reportMode == 0x3F);
            if (useSimple)
            {
                return SwitchPro1HidReport.BuildSimpleReport(_currentState, _side);
            }

            return SwitchPro1HidReport.BuildStandardReport(
                NextTimerLocked(),
                _currentState,
                _imuEnabled,
                _recentImu, _side);
        }
    }

    private byte[]? TryBuildStandardKeepaliveReport()
    {
        lock (_stateGate)
        {
            if (_priorityReplies.TryDequeue(out byte[]? priorityReply))
            {
                return priorityReply;
            }

            if (_pendingSimpleNeutralReset || !IsStandardStreamingLocked())
            {
                return null;
            }

            _lastSentInputSequence = _pushedInputSequence;
            return SwitchPro1HidReport.BuildStandardReport(
                NextTimerLocked(),
                _currentState,
                _imuEnabled,
                _recentImu, _side);
        }
    }

    private byte[]? TryBuildSimpleKeepaliveReport()
    {
        lock (_stateGate)
        {
            if (_priorityReplies.TryDequeue(out byte[]? priorityReply))
            {
                return priorityReply;
            }

            if (_pendingSimpleNeutralReset || IsStandardStreamingLocked() || _reportMode != 0x3F || _configurationValue == 0)
            {
                return null;
            }

            _initialSimpleReportPending = false;
            _lastSentInputSequence = _pushedInputSequence;
            return BuildAndRecordSimpleReportLocked(_currentState);
        }
    }

    private void EnterStandardStreamingLocked(byte mode)
    {
        // Flush Windows' cached 0x3F HID state to neutral whenever a non-neutral 0x3F was last emitted,
        // or when configured in 0x3F mode before the initial centered 0x3F baseline was delivered.
        // Note: _simpleReportHasNonNeutralState is cleared only when the neutral 0x3F report is actually emitted.
        if (_simpleReportHasNonNeutralState || (_configurationValue != 0 && !_simpleReportDeliveredSinceConfig))
        {
            _pendingSimpleNeutralReset = true;
        }
        _initialSimpleReportPending = false;
        _usbStreamingEnabled = true;
        _reportMode = mode;
    }

    private bool EnterSimpleModeLocked()
    {
        _usbStreamingEnabled = false;
        _reportMode = 0x3F;
        _pendingSimpleNeutralReset = false;
        if (_configurationValue != 0)
        {
            _initialSimpleReportPending = true;
            return true;
        }

        _initialSimpleReportPending = false;
        return false;
    }

    private byte[] BuildAndRecordSimpleReportLocked(ControllerState state)
    {
        _lastSimpleButtons = state.Buttons & SimpleReportButtonMask;
        _lastSimpleAxes = (state.LeftX, state.LeftY, state.RightX, state.RightY);
        _simpleReportHasNonNeutralState = IsNonNeutralSimpleState(state);
        _simpleReportDeliveredSinceConfig = true;
        return SwitchPro1HidReport.BuildSimpleReport(state, _side);
    }

    private static bool IsStandardReportMode(byte mode) =>
        mode is 0x30 or 0x31 or 0x32 or 0x33;

    private bool IsStandardStreamingLocked() =>
        _usbStreamingEnabled || IsStandardReportMode(_reportMode);

    private bool SimpleStateChangedLocked(ControllerState s)
    {
        return (s.Buttons & SimpleReportButtonMask) != _lastSimpleButtons ||
               AxisChangedForSimpleReport(s.LeftX, _lastSimpleAxes.Lx) ||
               AxisChangedForSimpleReport(s.LeftY, _lastSimpleAxes.Ly) ||
               AxisChangedForSimpleReport(s.RightX, _lastSimpleAxes.Rx) ||
               AxisChangedForSimpleReport(s.RightY, _lastSimpleAxes.Ry);
    }

    private static bool AxisChangedForSimpleReport(ushort current, ushort last) =>
        Math.Abs(current - last) >= 16 ||
        (current == ControllerState.AxisCenter && last != ControllerState.AxisCenter);

    private bool IsNonNeutralSimpleState(ControllerState s) =>
        (s.Buttons & SimpleReportButtonMask) != ControllerButtons.None ||
        s.LeftX != ControllerState.AxisCenter ||
        s.LeftY != ControllerState.AxisCenter ||
        s.RightX != ControllerState.AxisCenter ||
        s.RightY != ControllerState.AxisCenter;

    private byte NextTimerLocked()
    {
        long now = Stopwatch.GetTimestamp();
        double elapsedMs = Stopwatch.GetElapsedTime(_lastTimerTick, now).TotalMilliseconds;
        int steps = Math.Max(1, (int)Math.Floor(elapsedMs / 5.0));
        _lastTimerTick = now;
        _reportTimer = unchecked((byte)(_reportTimer + steps));
        return _reportTimer;
    }

    private void EnqueuePriorityReply(byte[] reply)
    {
        _priorityReplies.Enqueue(reply);
        SignalInputAvailable();
    }

    private void SignalInputAvailable()
    {
        if (_disposed) return;
        try
        {
            if (_inSignal.CurrentCount == 0)
            {
                _inSignal.Release();
            }
        }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _inSignal.Dispose();
    }
}
