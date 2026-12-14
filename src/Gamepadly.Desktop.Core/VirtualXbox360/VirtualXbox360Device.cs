using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;

namespace Gamepadly.Desktop.Core.VirtualXbox360;

/// <summary>
/// Clean-room virtual wired Xbox 360 Controller (045E:028E) exposed over the loopback USB/IP server
/// and bound directly by Windows native xusb22.sys with zero additional kernel drivers.
/// </summary>
public sealed class VirtualXbox360Device : IVirtualControllerDevice, IFaceButtonLayoutConfigurable
{
    private static readonly byte[] ConfigDescriptor = Xbox360Descriptors.BuildConfigurationDescriptor();

    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _inSignal = new(0, 1);
    private readonly Action<string> _log;

    private ControllerState _currentState = ControllerState.Neutral();
    private FaceButtonLayout _faceButtonLayout;
    private byte _configurationValue;
    private byte _playerLedMask = 0x01;
    private byte _lastLargeMotor;
    private byte _lastSmallMotor;
    private byte[] _lastSentReport = new byte[Xbox360ReportCodec.InputReportLength];
    private bool _initialReportPending = true;
    private volatile bool _disposed;

    public UsbipDeviceInfo Info { get; }
    public VirtualOutputProfile OutputProfile => VirtualOutputProfile.Xbox360;
    public string DeviceDisplayName => "Xbox 360 (045E:028E)";
    public byte StatusCode => Xbox360ReportCodec.InputReportLength;
    public bool ImuEnabled => false;

    public byte PlayerLedMask
    {
        get { lock (_stateGate) return _playerLedMask; }
    }

    public (byte LargeMotor, byte SmallMotor) LastRumble
    {
        get { lock (_stateGate) return (_lastLargeMotor, _lastSmallMotor); }
    }

    public FaceButtonLayout FaceButtonLayout
    {
        get { lock (_stateGate) return _faceButtonLayout; }
        set
        {
            FaceButtonLayout clean = ControllerProfileParser.SanitizeFaceButtonLayout(value);
            bool changed;
            lock (_stateGate)
            {
                changed = _faceButtonLayout != clean;
                _faceButtonLayout = clean;
            }
            if (changed)
            {
                SignalInputAvailable();
            }
        }
    }

    public event Action<RumbleCommand>? RumbleCommandReceived;
    public event Action<byte>? PlayerLedChanged;
    public event Action<bool>? HostAttachmentChanged;

    public VirtualXbox360Device(
        string busId = "1-1",
        uint devNum = 1,
        FaceButtonLayout faceButtonLayout = FaceButtonLayout.PositionalXbox,
        Action<string>? log = null)
    {
        _faceButtonLayout = ControllerProfileParser.SanitizeFaceButtonLayout(faceButtonLayout);
        _log = log ?? (_ => { });

        Info = new UsbipDeviceInfo(
            Path: $"/sys/devices/gamepadly-desktop/{busId}",
            BusId: busId,
            BusNum: 1,
            DevNum: devNum,
            Speed: UsbipProtocol.UsbSpeedFull,
            VendorId: Xbox360Descriptors.VendorId,
            ProductId: Xbox360Descriptors.ProductId,
            BcdDevice: Xbox360Descriptors.BcdDevice,
            DeviceClass: Xbox360Descriptors.DeviceClass,
            DeviceSubClass: Xbox360Descriptors.DeviceSubClass,
            DeviceProtocol: Xbox360Descriptors.DeviceProtocol,
            ConfigurationValue: 1,
            NumConfigurations: 1,
            NumInterfaces: 1,
            Interfaces: [(Xbox360Descriptors.InterfaceClass, Xbox360Descriptors.InterfaceSubClass, Xbox360Descriptors.InterfaceProtocol)]);
    }

    public void UpdateInputState(ControllerState state)
    {
        bool shouldSignal;
        lock (_stateGate)
        {
            _currentState = state.Clone();
            Span<byte> encoded = stackalloc byte[Xbox360ReportCodec.InputReportLength];
            Xbox360ReportCodec.WriteInputReport(encoded, _currentState, _faceButtonLayout);
            shouldSignal = _initialReportPending || !encoded.SequenceEqual(_lastSentReport);
        }

        if (shouldSignal)
        {
            SignalInputAvailable();
        }
    }

    public void OnHostAttached()
    {
        lock (_stateGate)
        {
            _configurationValue = 0;
            _lastLargeMotor = 0;
            _lastSmallMotor = 0;
            _initialReportPending = true;
            Array.Clear(_lastSentReport);
        }
        SignalInputAvailable();
        HostAttachmentChanged?.Invoke(true);
    }

    public void OnHostDetached()
    {
        lock (_stateGate)
        {
            _lastLargeMotor = 0;
            _lastSmallMotor = 0;
        }
        HostAttachmentChanged?.Invoke(false);
    }

    public UsbControlResult HandleControlTransfer(UsbSetupPacket setup, ReadOnlySpan<byte> outData)
    {
        // Standard USB Requests (Type == 0)
        if (setup.Type == 0)
        {
            switch (setup.Request)
            {
                case 0x06: // GET_DESCRIPTOR
                    return HandleGetDescriptor(setup);

                case 0x09: // SET_CONFIGURATION
                    lock (_stateGate)
                    {
                        _configurationValue = setup.ValueLow;
                        _initialReportPending = true;
                    }
                    SignalInputAvailable();
                    return UsbControlResult.Ok();

                case 0x08: // GET_CONFIGURATION
                    byte cfg;
                    lock (_stateGate) cfg = _configurationValue;
                    return UsbControlResult.Ok([cfg]);

                case 0x00: // GET_STATUS
                    return UsbControlResult.Ok([0x00, 0x00]);

                case 0x01: // CLEAR_FEATURE (e.g. ENDPOINT_HALT)
                case 0x03: // SET_FEATURE
                case 0x0B: // SET_INTERFACE
                    return UsbControlResult.Ok();

                case 0x0A: // GET_INTERFACE
                    return UsbControlResult.Ok([0x00]);

                default:
                    return UsbControlResult.Stall();
            }
        }

        // Vendor Requests (Type == 2): Microsoft OS Extended Compat ID & XUSB capability queries
        if (setup.Type == 2)
        {
            // MS OS Feature Descriptors (dedicated vendor code 0x20)
            if (setup.IsDeviceToHost && setup.Request == Xbox360Descriptors.MsOsVendorCode)
            {
                if (setup.Value == 0x0000 && setup.Index == Xbox360Descriptors.MsOsExtendedCompatIdIndex)
                {
                    return UsbControlResult.Ok(Xbox360Descriptors.MsOsExtendedCompatIdDescriptor);
                }

                // Extended Properties (0x0005) or other MS OS feature pages are intentionally unsupported -> STALL
                return UsbControlResult.Stall();
            }

            // XUSB Interface 0 Capability Queries (bmRequestType == 0xC1, bRequest == 0x01, wIndex == 0)
            if (setup.IsDeviceToHost && setup.Recipient == 1 && setup.Request == 0x01 && setup.Index == 0)
            {
                if (setup.Value == 0x0100)
                {
                    return UsbControlResult.Ok(Xbox360Descriptors.InputCapabilitiesResponse);
                }

                if (setup.Value == 0x0000)
                {
                    return UsbControlResult.Ok(Xbox360Descriptors.OutputCapabilitiesResponse);
                }
            }

            return UsbControlResult.Stall();
        }

        return UsbControlResult.Stall();
    }

    public int HandleEndpointOut(uint endpointNumber, ReadOnlySpan<byte> data)
    {
        if (endpointNumber != Xbox360Descriptors.EndpointOutNumber)
        {
            return UsbipProtocol.ErrPipe;
        }

        if (!Xbox360ReportCodec.TryDecodeOutputReport(data, out Xbox360OutputPacket packet))
        {
            return 0;
        }

        switch (packet.Kind)
        {
            case Xbox360OutputPacketKind.Rumble:
                lock (_stateGate)
                {
                    _lastLargeMotor = packet.LargeMotor;
                    _lastSmallMotor = packet.SmallMotor;
                }
                RumbleCommandReceived?.Invoke(RumbleCommand.FromDualMotor(packet.LargeMotor, packet.SmallMotor));
                break;

            case Xbox360OutputPacketKind.PlayerLed:
                lock (_stateGate)
                {
                    _playerLedMask = packet.NormalizedLedMask;
                }
                _log($"[X360] Host set player LED pattern 0x{packet.RawLedPattern:X2} -> mask 0x{packet.NormalizedLedMask:X2}");
                PlayerLedChanged?.Invoke(packet.NormalizedLedMask);
                break;
        }

        return 0;
    }

    public async ValueTask<byte[]?> ReadEndpointInAsync(uint endpointNumber, int maxLength, CancellationToken cancellationToken)
    {
        if (endpointNumber != Xbox360Descriptors.EndpointInNumber)
        {
            return null;
        }

        while (!cancellationToken.IsCancellationRequested && !_disposed)
        {
            byte[]? pending = TryTakeNextInputReport();
            if (pending is not null)
            {
                return pending;
            }

            try
            {
                await _inSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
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
                return UsbControlResult.Ok(Xbox360Descriptors.DeviceDescriptor);

            case 0x02: // CONFIGURATION
                return UsbControlResult.Ok(ConfigDescriptor);

            case 0x03: // STRING (including 0xEE MS OS String Descriptor)
                byte[]? str = Xbox360Descriptors.BuildStringDescriptor(descIndex);
                return str is not null ? UsbControlResult.Ok(str) : UsbControlResult.Stall();

            case 0x06: // DEVICE_QUALIFIER (not supported on Full-Speed USB 2.0)
            case 0x0F: // BOS (not supported on USB 2.00)
            default:
                return UsbControlResult.Stall();
        }
    }

    private byte[]? TryTakeNextInputReport()
    {
        lock (_stateGate)
        {
            byte[] report = Xbox360ReportCodec.BuildInputReport(_currentState, _faceButtonLayout);
            if (!_initialReportPending && report.AsSpan().SequenceEqual(_lastSentReport))
            {
                return null;
            }

            _initialReportPending = false;
            report.CopyTo(_lastSentReport, 0);
            return report;
        }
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
