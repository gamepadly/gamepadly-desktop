using System.Runtime.InteropServices;
using System.Threading.Channels;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Usbip;

namespace Gamepadly.Desktop.Core.VirtualPro2;

/// <summary>Switch 2 Pro USB gamepad. EP1 carries HID reports, EP2 the WinUSB command channel.</summary>
public sealed class VirtualSwitch2ProDevice : IVirtualControllerDevice
{
    private const int NativeStartupGraceMs = 350;
    private readonly object _gate = new();
    private ControllerState _state = ControllerState.Neutral();
    private readonly Switch2ProDescriptors _model;
    private Switch2ProCommands _commands;
    private Switch2ProReport _reports = new();
    private Channel<byte[]> _replies = NewReplyQueue();
    private ReadOnlyMemory<byte> _tail;
    private TaskCompletionSource<PeriodicTimer?> _started = NewStartSignal();
    private PeriodicTimer? _clock;
    private bool _highResolution;
    private byte _configuration;
    private byte _idle;
    private bool _disposed;

    public UsbipDeviceInfo Info { get; }
    public VirtualOutputProfile OutputProfile => _model.Side.HasValue ? VirtualOutputProfile.JoyCon2 : VirtualOutputProfile.Switch2Pro;
    public string DeviceDisplayName => _model.Side.HasValue ? _model.Product : "Switch 2 Pro (057E:2069)";
    public byte StatusCode { get { lock (_gate) return _commands.ReportId; } }
    public bool ImuEnabled { get { lock (_gate) return (_commands.Features & 4) != 0; } }
    public byte PlayerLedMask { get { lock (_gate) return _commands.PlayerLeds; } }

    public event Action<RumbleCommand>? RumbleCommandReceived;
    public event Action<byte>? PlayerLedChanged;
    public event Action<bool>? HostAttachmentChanged;

    public VirtualSwitch2ProDevice(string busId = "1-1", uint devNum = 1, JoyCon2Side? side = null)
    {
        _model = side switch
        {
            JoyCon2Side.Left => Switch2ProDescriptors.Left,
            JoyCon2Side.Right => Switch2ProDescriptors.Right,
            _ => Switch2ProDescriptors.Pro
        };
        _commands = new(_model);
        Info = new UsbipDeviceInfo($"/sys/devices/gamepadly-desktop/{busId}", busId, 1, devNum,
            UsbipProtocol.UsbSpeedFull, Pro2ProtocolConstants.VendorId, _model.ProductId,
            _model.Revision, 0xEF, 2, 1, 1, 1, 2, [(3, 0, 0), (0xFF, 0, 0)]);
    }

    public void UpdateInputState(ControllerState state)
    {
        var snapshot = state.Clone();
        // The unified report shares a layout with Joy-Con 2, but Pro reserves the rail bits.
        if (!_model.Side.HasValue)
            snapshot.Buttons &= ~(ControllerButtons.LeftSL | ControllerButtons.LeftSR |
                                  ControllerButtons.RightSL | ControllerButtons.RightSR);
        lock (_gate) _state = snapshot;
    }

    public UsbControlResult HandleControlTransfer(UsbSetupPacket setup, ReadOnlySpan<byte> outData)
    {
        if (setup.IsDeviceToHost)
        {
            byte[]? bytes;
            lock (_gate)
            {
                bytes = (setup.Type, setup.Request) switch
                {
                    (0, 0) => [(byte)(setup.Recipient == 0 ? 1 : 0), 0], // GET_STATUS
                    (0, 8) => [_configuration],
                    (0, 10) => [0],
                    (1, 1) when setup.ValueLow is 0 or 5 || setup.ValueLow == _model.InputId => _reports.Build(_state,
                        setup.ValueLow == 0 ? _commands.ReportId : setup.ValueLow, _commands.Features, advance: false),
                    (1, 2) => [_idle],
                    (1, 3) => [1],
                    _ => _model.Get(setup)
                };
            }
            return bytes is null ? UsbControlResult.Stall() :
                UsbControlResult.Ok(bytes[..Math.Min(setup.Length, bytes.Length)]);
        }

        switch (setup.Type, setup.Request)
        {
            case (0, 9) when setup.Value <= 1:
                lock (_gate)
                {
                    if (setup.Value == 0) ResetSession();
                    _configuration = setup.ValueLow;
                }
                break;
            case (0, 1 or 3 or 5 or 11): // clear/set feature, address, interface
            case (1, 11): // SET_PROTOCOL
                break;
            case (1, 10):
                lock (_gate) _idle = setup.ValueHigh;
                break;
            case (1, 9) when setup.ValueLow == _model.OutputId:
                if (outData.Length == 63 || outData.Length == (_model.Side.HasValue ? 16 : 32))
                    HandleEndpointOut(1, [_model.OutputId, .. outData]);
                else HandleEndpointOut(1, outData);
                break;
            default:
                return UsbControlResult.Stall();
        }
        return UsbControlResult.Ok();
    }

    public int HandleEndpointOut(uint endpointNumber, ReadOnlySpan<byte> data)
    {
        if (endpointNumber == 1)
        {
            if (_model.Side is { } side)
            {
                if (data.Length >= 17 && data[0] == 1 && Pro2RumbleEncoder.IsKnownBlockHeader(data[1]))
                {
                    byte[] pair = Pro2RumbleEncoder.BuildNeutralUsbReport(0);
                    data.Slice(1, 16).CopyTo(pair.AsSpan(side == JoyCon2Side.Right ? 17 : 1));
                    RumbleCommandReceived?.Invoke(RumbleCommand.FromPro2HdRumble(pair));
                }
            }
            else if (Pro2RumbleEncoder.HasKnownBlocks(data) && data[0] == 2)
                RumbleCommandReceived?.Invoke(RumbleCommand.FromPro2HdRumble(data));
            return 0;
        }
        if (endpointNumber != 2 || data.Length < 8 || data[1] != 0x91 || data[2] != 0 ||
            data[5] > data.Length - 8) return UsbControlResult.ErrPipe;

        byte? leds = null;
        bool stop;
        lock (_gate)
        {
            if (_disposed) return UsbControlResult.ErrPipe;
            bool rumbling = (_commands.Features & 0x20) != 0;
            byte[] reply = _commands.Respond(data);
            if (!_replies.Writer.TryWrite(reply)) return UsbControlResult.ErrPipe;
            if (data[0] == 9 && data[3] == 7) leds = _commands.PlayerLeds;
            stop = rumbling && (_commands.Features & 0x20) == 0;
            if (_commands.Streaming == true) StartClock();
            else if (_clock is not null)
            {
                StopClock();
                _started = NewStartSignal();
                stop = true;
            }
        }
        if (leds.HasValue) PlayerLedChanged?.Invoke(leds.Value);
        if (stop) RumbleCommandReceived?.Invoke(RumbleCommand.Neutral);
        return 0;
    }

    // UsbipLocalServer serializes reads on the same endpoint, independently of other endpoints.
    public async ValueTask<byte[]?> ReadEndpointInAsync(uint endpointNumber, int maxLength, CancellationToken cancellationToken)
    {
        if (maxLength <= 0) return [];
        if (endpointNumber == 2)
        {
            ChannelReader<byte[]> reader;
            lock (_gate)
            {
                reader = _replies.Reader;
                if (!_tail.IsEmpty) return TakeReply(_tail, maxLength);
            }
            if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) return null;
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return reader == _replies.Reader && reader.TryRead(out byte[]? reply)
                    ? TakeReply(reply, maxLength) : null;
            }
        }
        if (endpointNumber != 1) return null;
        Channel<byte[]> session;
        lock (_gate) session = _replies;
        while (true)
        {
            Task<PeriodicTimer?> started;
            bool allowHidStart;
            lock (_gate)
            {
                if (_disposed || session != _replies) return null;
                started = _started.Task;
                allowHidStart = _configuration == 1 && _commands.Streaming is null;
            }
            // Give native clients first choice of report format. Starting HID immediately
            // can queue stale packets in Windows before a WinUSB client selects 0x05.
            if (allowHidStart && await Task.WhenAny(started,
                    Task.Delay(NativeStartupGraceMs, cancellationToken)).ConfigureAwait(false) != started)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (_disposed || session != _replies) return null;
                    if (_commands.Streaming is null)
                    {
                        _commands.StartHidInput();
                        StartClock();
                    }
                }
            }
            var timer = await started.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (timer is null) return null;
            if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false)) continue;
            lock (_gate)
            {
                if (timer != _clock) continue;
                byte[] report = _reports.Build(_state, _commands.ReportId, _commands.Features, advance: true);
                return report.Length <= maxLength ? report : report[..maxLength];
            }
        }
    }

    private byte[] TakeReply(ReadOnlyMemory<byte> reply, int maxLength)
    {
        int size = Math.Min(reply.Length, maxLength);
        _tail = reply[size..];
        return reply[..size].ToArray();
    }

    private static Channel<byte[]> NewReplyQueue() => Channel.CreateBounded<byte[]>(32);
    private static TaskCompletionSource<PeriodicTimer?> NewStartSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);

    private void StartClock()
    {
        if (_clock is not null) return;
        // A default Windows timer tick (~15.6 ms) would cut a 250 Hz input stream to 64 Hz.
        _highResolution = OperatingSystem.IsWindows() && timeBeginPeriod(1) == 0;
        _clock = new PeriodicTimer(TimeSpan.FromMilliseconds(4));
        _started.TrySetResult(_clock);
    }

    private void StopClock()
    {
        _clock?.Dispose();
        _clock = null;
        if (_highResolution) timeEndPeriod(1);
        _highResolution = false;
    }

    private void ResetSession()
    {
        StopClock();
        _started.TrySetResult(null);
        _replies.Writer.TryComplete();
        _tail = default;
        _started = NewStartSignal();
        _replies = NewReplyQueue();
        _reports = new();
        _commands = new(_model);
        _configuration = _idle = 0;
    }

    public void OnHostAttached()
    {
        lock (_gate) ResetSession();
        HostAttachmentChanged?.Invoke(true);
    }

    public void OnHostDetached()
    {
        lock (_gate) ResetSession();
        HostAttachmentChanged?.Invoke(false);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            StopClock();
            _started.TrySetResult(null);
            _replies.Writer.TryComplete();
        }
    }
}
