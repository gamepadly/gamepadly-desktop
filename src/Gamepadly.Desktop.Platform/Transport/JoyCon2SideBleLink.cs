using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Transport;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace Gamepadly.Desktop.Platform.Transport;

internal readonly record struct JoyCon2ConnectAttempt(
    TimeSpan Timeout, bool IsRememberedFallback, CancellationToken CallerToken, CancellationToken ProbeToken)
{
    internal Task HandshakeAsync(bool advertised, Func<bool, TimeSpan, CancellationToken, Task> connect,
        Func<Pro2BleLink?> current, Action releaseGatt)
    {
        // ProbeToken also expires when the other side comes online. A fresh scan or a
        // matching advertisement proves this side is awake, so only the caller can cancel it.
        var ct = advertised ? CallerToken : ProbeToken;
        return Pro2BleLink.HandshakeAsync((fast, budget) => connect(fast, budget, ct),
            current, releaseGatt, ct, Timeout, minimumSeconds: 12, briefProbe: IsRememberedFallback && !advertised);
    }
}

/// <summary>
/// Manages one Nintendo Switch 2 Joy-Con 2 WinRT BLE GATT session (Left 057E:2067 or Right 057E:2066).
/// Uses strictly read-only session initialization (zero pairing-commit / zero Flash writes),
/// subscribes to 63-byte FD2 notifications, and drives the side-specific HD Rumble 2 characteristic
/// (Left 289326cb 21B, Right fa19b0fb 17B) on a serialized background writer loop.
/// </summary>
internal sealed class JoyCon2SideBleLink : IControllerTransport
{
    private readonly JoyCon2Side _side;
    private readonly JoyCon2ReportParser _parser;
    private readonly Action<string> _log;
    private readonly object _gate = new();

    private BluetoothLEDevice? _device;
    private GattSession? _gattSession;
    private Pro2BleLink? _link;
    private Pro2BleTimerPolicy? _timerPolicy;
    private Pro2BleRateMeter? _rateMeter;
    private readonly List<GattDeviceService> _services = [];

    private GattCharacteristic? _cmdChar;
    private GattCharacteristic? _ackChar;
    private GattCharacteristic? _fd2Char;
    private GattCharacteristic? _primaryChar;
    private GattCharacteristic? _rumbleChar;
    private GattCharacteristic? _disFwChar;
    private GattCharacteristic? _disHwChar;
    private GattCharacteristic? _disPnpChar;
    private bool _isWindowsPaired;
    private int _firstSecondTelemetryLogged;

    private sealed record PendingAckWaiter(byte Command, byte Subcommand, TaskCompletionSource<byte[]> Tcs);

    private PendingAckWaiter? _pendingAck;
    private CancellationTokenSource? _rumbleLoopCts;
    private Task? _rumbleLoopTask;
    private CancellationTokenSource? _watchdogCts;
    private Task? _watchdogTask;
    private readonly SemaphoreSlim _rumbleSignal = new(0, 1);
    private readonly SemaphoreSlim _rumbleWriteGate = new(1, 1);
    private readonly SemaphoreSlim _cmdWriteGate = new(1, 1);

    private byte[]? _pendingRumblePacket;
    private bool _pendingRumbleIsStop;
    private byte _rumbleSeq;
    private long _rumblePacketsSent;

    private readonly object _inputGate = new();
    private long _lastFd2Ticks;
    private long? _neutralSince;
    private BatteryInfo _lastBattery = BatteryInfo.Empty;
    private double _inputRateHz;
    private bool _isConnected;
    private bool _disposed;

    private const double SilentLinkTimeoutSeconds = 5.0;

    public JoyCon2Side Side => _side;
    public JoyCon2ReportParser Parser => _parser;
    public ulong BluetoothAddress { get; private set; }
    public string? FormattedAddress { get; private set; }
    public bool IsConnected => Volatile.Read(ref _isConnected);
    public double InputRateHz => IsConnected ? Volatile.Read(ref _inputRateHz) : 0;
    public long RumblePacketsSent => Interlocked.Read(ref _rumblePacketsSent);

    public ControllerKind ControllerKind => ControllerKind.JoyCon2Pair;
    public ControllerCapabilities Capabilities => ControllerCapabilities.JoyCon2Pair;
    public string TransportName => "BLE (WinRT)";
    public string DeviceDescription => _side == JoyCon2Side.Left ? "Joy-Con 2 (L)" : "Joy-Con 2 (R)";
    public double RumbleGain { get; set; } = 1;
    private readonly Switch1ToPro2RumbleTranslator _translator = new();
    public event Action<ControllerState>? StateReceived;
    public event Action<string>? Disconnected;
    public event Action<JoyCon2SideBleLink, JoyCon2SideFrame>? FrameReceived;
    public event Action<JoyCon2SideBleLink, string>? LinkDisconnected;

    public JoyCon2SideBleLink(JoyCon2Side side, JoyCon2ReportParser parser, Action<string>? log = null)
    {
        _side = side;
        _parser = parser;
        _log = log ?? (_ => { });
    }

    private string Tag => _side == JoyCon2Side.Left ? "JC2-L" : "JC2-R";
    private Guid ExpectedRumbleUuid => _side == JoyCon2Side.Left
        ? Pro2ProtocolConstants.JoyCon2LeftRumbleUuid
        : Pro2ProtocolConstants.JoyCon2RightRumbleUuid;
    private Guid ExpectedPrimaryUuid => _side == JoyCon2Side.Left
        ? Pro2ProtocolConstants.JoyCon2LeftPrimaryUuid
        : Pro2ProtocolConstants.JoyCon2RightPrimaryUuid;

    public async Task ConnectAsync(
        ulong address,
        bool waitForAdvertisementFirst,
        bool preferExtendedAdvertising,
        JoyCon2ConnectAttempt attempt)
    {
        BluetoothAddress = address;
        FormattedAddress = Pro2BleTransport.FormatBluetoothAddress(address);

        bool heardAd = true;
        if (waitForAdvertisementFirst)
        {
            _log($"[{Tag}] Waiting for advertisement from {FormattedAddress}...");
            heardAd = await Pro2BleTransport.WaitForAdvertisementAsync(
                address,
                TimeSpan.FromSeconds(Math.Clamp(attempt.Timeout.TotalSeconds, 2.0, 3.5)),
                preferExtendedAdvertising,
                _log,
                attempt.ProbeToken).ConfigureAwait(false);
            _log(heardAd
                ? $"[{Tag}] Heard advertisement from {FormattedAddress}; opening GATT..."
                : $"[{Tag}] No advertisement heard yet for {FormattedAddress}; attempting direct GATT connect...");
        }

        await attempt.HandshakeAsync(heardAd, (fast, budget, ct) => ConnectGattAsync(address, budget, fast, ct),
            () => _link, ReleaseGatt).ConfigureAwait(false);
    }

    private async Task ConnectGattAsync(ulong address, TimeSpan timeout, bool tryFast, CancellationToken ct)
    {
        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        handshakeCts.CancelAfter(timeout);
        CancellationToken hct = handshakeCts.Token;

        long gattMs = 0;
        int initAcked = 0;
        int initTotal = 0;
        List<int>? initTimedOut = null;
        string spiCalSummary = "auto";
        string fd2RateSummary = "unchanged";
        string disSummary = "none";

        try
        {
            hct.ThrowIfCancellationRequested();
            _device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(hct).ConfigureAwait(false)
                ?? throw new IOException($"Failed to open Joy-Con 2 ({(_side == JoyCon2Side.Left ? "L" : "R")}) BLE device {FormattedAddress}.");

            _isWindowsPaired = Pro2BleTransport.TryCheckWindowsPaired(_device);
            _device.ConnectionStatusChanged += OnDeviceConnectionStatusChanged;
            _log($"[{Tag}] Opened BLE device {FormattedAddress} (os={Environment.OSVersion.Version}, winPaired={_isWindowsPaired}, connStatus={_device.ConnectionStatus})");

            try
            {
                _gattSession = await GattSession.FromDeviceIdAsync(_device.BluetoothDeviceId).AsTask(hct).ConfigureAwait(false);
                if (_gattSession is not null)
                {
                    _gattSession.MaintainConnection = true;
                }
            }
            catch (Exception ex)
            {
                _log($"[{Tag}] GattSession.MaintainConnection warning: {ex.Message}");
            }

            // The radio can grant different intervals to each side. A hot join starts a fresh trial.
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                _link = Pro2BleLink.Open(_device, _log, tryFast, Tag);

            long gattStart = Stopwatch.GetTimestamp();
            var discoveryStatus = await DiscoverCharacteristicsAsync(hct).ConfigureAwait(false);
            gattMs = (long)Math.Round(Stopwatch.GetElapsedTime(gattStart).TotalMilliseconds);

            if (_cmdChar is null || _ackChar is null || _fd2Char is null)
            {
                string pairedHint = _isWindowsPaired
                    ? Pro2BleTransport.FormatGattFailureHint(GattCommunicationStatus.Unreachable, isWindowsPaired: true, isJoyCon2: true)
                    : string.Empty;
                throw Pro2BleLink.GattFailure(discoveryStatus,
                    $"Target Joy-Con 2 BLE device {FormattedAddress} is missing required GATT characteristics " +
                    $"(cmd={_cmdChar is not null}, ack={_ackChar is not null}, fd2={_fd2Char is not null}){pairedHint}.");
            }

            _ackChar.ValueChanged += OnAckValueChanged;
            await WriteCccdWithRetryAsync(_ackChar, GattClientCharacteristicConfigurationDescriptorValue.Notify, "ack", hct)
                .ConfigureAwait(false);

            // Execute strictly read-only Joy-Con 2 session initialization (official mask 0x37, per-side report ID 0x07/0x08,
            // Joy-Con 2 rumble profile; zero 0x15/0x03 pairing-commit, zero Flash writes).
            byte[][] initCommands = Pro2ProtocolConstants.GetSafeJoyCon2BleInitCommands(_side == JoyCon2Side.Right);
            initTotal = initCommands.Length;
            for (int i = 0; i < initCommands.Length; i++)
            {
                byte[] cmd = initCommands[i];
                byte[]? ack = await SendCommandWaitAckAsync(cmd, $"init-{i}", hct).ConfigureAwait(false);
                if (ack is null && cmd.Length >= 4 && cmd[0] == 0x0A && cmd[3] == 0x08)
                {
                    _log($"[{Tag}] Retrying HD Rumble 2 init with universal 0x0A/0x08 profile...");
                    ack = await SendCommandWaitAckAsync(
                        Pro2ProtocolConstants.UniversalBleRumbleInitCommand,
                        $"init-{i}-universal",
                        hct,
                        timeoutMs: 800).ConfigureAwait(false);
                }

                if (ack is not null) initAcked++;
                else (initTimedOut ??= []).Add(i);
            }

            // Read factory + user SPI stick calibration (strictly read-only 0x02/0x04) for exact circularity.
            spiCalSummary = await TryLoadSpiStickCalibrationAsync(hct).ConfigureAwait(false);

            // Capture native 0..9 fuel-gauge battery snapshot on primary characteristic (0x07/0x08), then unsubscribe cleanly.
            await TryCaptureInitialBatteryAsync(hct).ConfigureAwait(false);

            // Play Nintendo's soft click-click connection confirmation haptic chime (best effort).
            await TryPlayConnectionChimeAsync(hct).ConfigureAwait(false);

            // Request 133Hz FD2 report cadence via the custom report-rate descriptor if present.
            fd2RateSummary = await TryConfigureFd2ReportRateAsync(hct).ConfigureAwait(false);

            // Best-effort read-only Bluetooth SIG Device Information metadata (non-PII: PnP/FW/HW).
            disSummary = await Pro2BleTransport.ReadDisDiagnosticsAsync(_disFwChar, _disHwChar, _disPnpChar, hct).ConfigureAwait(false);

            _fd2Char.ValueChanged += OnFd2ValueChanged;
            await WriteCccdWithRetryAsync(_fd2Char, GattClientCharacteristicConfigurationDescriptorValue.Notify, "fd2", hct)
                .ConfigureAwait(false);
            hct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            string pairedHint = _isWindowsPaired
                ? Pro2BleTransport.FormatGattFailureHint(GattCommunicationStatus.Unreachable, isWindowsPaired: true, isJoyCon2: true)
                : string.Empty;
            throw new TimeoutException(
                $"Timed out connecting to Joy-Con 2 ({(_side == JoyCon2Side.Left ? "L" : "R")}) {FormattedAddress}{pairedHint}. Long-press the sync button on the magnetic rail and retry.");
        }

        BeginInput(Stopwatch.GetTimestamp());

        // Verify the BLE link did not drop between FD2 CCCD write and flipping _isConnected = true.
        if (_device.ConnectionStatus != BluetoothConnectionStatus.Connected || !IsConnected)
        {
            Volatile.Write(ref _isConnected, false);
            throw Pro2BleLink.GattFailure(GattCommunicationStatus.Unreachable,
                $"Joy-Con 2 ({(_side == JoyCon2Side.Left ? "L" : "R")}) BLE link dropped during handshake.");
        }

        if (_rumbleChar is not null)
        {
            _rumbleLoopCts = new CancellationTokenSource();
            _rumbleLoopTask = Task.Run(() => RunRumbleWriterLoopAsync(_rumbleLoopCts.Token));
        }

        _timerPolicy = Pro2BleTimerPolicy.Acquire();
        _watchdogCts = new CancellationTokenSource();
        _watchdogTask = Task.Run(() => RunWatchdogAsync(_watchdogCts.Token));

        string timedOutTag = initTimedOut is not null ? $" (timedOut=[{string.Join(",", initTimedOut)}])" : string.Empty;
        string rumbleDesc = _rumbleChar is null
            ? "False"
            : (_rumbleChar.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0 ? "True(WNR)" : "True(WR)";
        _log($"[{Tag}] Connected {FormattedAddress} | os={Environment.OSVersion.Version} winPaired={_isWindowsPaired} connParams={_link?.Preference ?? "system"} gattMs={gattMs} initAck={initAcked}/{initTotal}{timedOutTag} spiCal={spiCalSummary} fd2Rate={fd2RateSummary} rumble={rumbleDesc} primary={_primaryChar is not null} dis=[{disSummary}]");
    }

    private async Task<GattCommunicationStatus> DiscoverCharacteristicsAsync(CancellationToken ct)
    {
        GattDeviceServicesResult svcResult = await _device!.GetGattServicesAsync(BluetoothCacheMode.Uncached)
            .AsTask(ct).ConfigureAwait(false);
        if (svcResult.Status != GattCommunicationStatus.Success)
        {
            string hint = Pro2BleTransport.FormatGattFailureHint(svcResult.Status, _isWindowsPaired, isJoyCon2: true);
            throw Pro2BleLink.GattFailure(svcResult.Status, $"BLE GATT service discovery failed on {Tag}: {svcResult.Status}{hint}");
        }

        var failure = GattCommunicationStatus.Success;
        _services.AddRange(svcResult.Services);
        foreach (GattDeviceService service in _services)
        {
            GattCharacteristicsResult charResult = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached)
                .AsTask(ct).ConfigureAwait(false);
            if (charResult.Status != GattCommunicationStatus.Success)
            {
                failure = Pro2BleLink.MergeDiscoveryStatus(failure, charResult.Status);
                continue;
            }

            foreach (GattCharacteristic ch in charResult.Characteristics)
            {
                if (ch.Uuid == Pro2ProtocolConstants.CommandUuid) _cmdChar = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.AckUuid) _ackChar = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.NotifyFd2Uuid) _fd2Char = ch;
                else if (ch.Uuid == ExpectedPrimaryUuid) _primaryChar = ch;
                else if (ch.Uuid == ExpectedRumbleUuid) _rumbleChar = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.DisFirmwareRevisionUuid) _disFwChar = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.DisHardwareRevisionUuid) _disHwChar = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.DisPnpIdUuid) _disPnpChar = ch;
            }
        }
        return failure;
    }

    private async Task<byte[]?> SendCommandWaitAckAsync(byte[] command, string label, CancellationToken ct, int timeoutMs = 1200)
    {
        var ackTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiter = new PendingAckWaiter(command[0], command.Length >= 4 ? command[3] : (byte)0, ackTcs);
        Volatile.Write(ref _pendingAck, waiter);

        try
        {
            GattWriteOption option = (_cmdChar!.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0
                ? GattWriteOption.WriteWithoutResponse
                : GattWriteOption.WriteWithResponse;

            GattCommunicationStatus status = await _cmdChar.WriteValueAsync(command.AsBuffer(), option)
                .AsTask(ct).ConfigureAwait(false);
            if (status != GattCommunicationStatus.Success)
            {
                throw Pro2BleLink.GattFailure(status, $"{Tag} command '{label}' write failed: {status}");
            }

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task delayTask = Task.Delay(timeoutMs, delayCts.Token);
            Task finished = await Task.WhenAny(ackTcs.Task, delayTask).ConfigureAwait(false);
            if (finished == ackTcs.Task)
            {
                delayCts.Cancel();
                return ackTcs.Task.Result;
            }

            ct.ThrowIfCancellationRequested();
            _log($"[{Tag}] Command '{label}' ACK timed out; continuing cautiously.");
            return null;
        }
        finally
        {
            Interlocked.CompareExchange(ref _pendingAck, null, waiter);
        }
    }

    private async Task<string> TryLoadSpiStickCalibrationAsync(CancellationToken ct)
    {
        try
        {
            SingleStickCalibration? cal = null;
            string source = "auto";

            byte[]? factoryAck = await SendCommandWaitAckAsync(
                Pro2ProtocolConstants.BuildBleFlashReadCommand(
                    Pro2ProtocolConstants.SpiFactoryPrimaryStickAddress,
                    Pro2ProtocolConstants.SpiStickCalibrationLength),
                "spi-stick-factory",
                ct,
                timeoutMs: 500).ConfigureAwait(false);
            if (Pro2BleTransport.TryParseSingleStickCalibrationAck(
                    factoryAck,
                    Pro2ProtocolConstants.SpiFactoryPrimaryStickAddress,
                    Pro2ProtocolConstants.SpiStickCalibrationLength,
                    isUserBlock: false,
                    out SingleStickCalibration parsedFactory))
            {
                cal = parsedFactory;
                source = "factory";
            }

            byte[]? userAck = await SendCommandWaitAckAsync(
                Pro2ProtocolConstants.BuildBleFlashReadCommand(
                    Pro2ProtocolConstants.SpiUserPrimaryStickAddress,
                    Pro2ProtocolConstants.SpiUserStickCalibrationLength),
                "spi-stick-user",
                ct,
                timeoutMs: 500).ConfigureAwait(false);
            if (Pro2BleTransport.TryParseSingleStickCalibrationAck(
                    userAck,
                    Pro2ProtocolConstants.SpiUserPrimaryStickAddress,
                    Pro2ProtocolConstants.SpiUserStickCalibrationLength,
                    isUserBlock: true,
                    out SingleStickCalibration parsedUser))
            {
                cal = parsedUser;
                source = "user";
            }

            if (cal.HasValue)
            {
                StickCalibrationProfile profile = _parser.StickNormalizer.Profile;
                profile = _side == JoyCon2Side.Left
                    ? profile.WithLeftStick(cal.Value, isExplicit: true)
                    : profile.WithRightStick(cal.Value, isExplicit: true);
                _parser.StickNormalizer.SetProfile(profile);
                _log($"[{Tag}] Loaded SPI stick calibration ({source}): center=({cal.Value.CenterX},{cal.Value.CenterY}) rangeX=(-{cal.Value.RangeMinusX}/+{cal.Value.RangePlusX}) rangeY=(-{cal.Value.RangeMinusY}/+{cal.Value.RangePlusY})");
                return source;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log($"[{Tag}] SPI stick calibration skipped (using auto-center): {ex.Message}");
        }
        return "auto";
    }

    private async Task TryCaptureInitialBatteryAsync(CancellationToken ct)
    {
        GattCharacteristic? ch = _primaryChar;
        if (ch is null || (ch.CharacteristicProperties & GattCharacteristicProperties.Notify) == 0)
        {
            return;
        }

        byte[]? firstPacket = null;
        var livePacketTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            try
            {
                byte[] bytes = Pro2BleTransport.ReadIBuffer(args.CharacteristicValue);
                if (bytes.Length < 8) return;
                Interlocked.CompareExchange(ref firstPacket, bytes, null);
                // Prefer a live notification (counter > 0) over a cached counter=0 snapshot if one arrives quickly.
                if (bytes[0] != 0)
                {
                    livePacketTcs.TrySetResult(bytes);
                }
            }
            catch { /* ignored */ }
        }

        ch.ValueChanged += Handler;
        bool subscribed = false;
        try
        {
            GattCommunicationStatus sub = await ch.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct).ConfigureAwait(false);
            if (sub == GattCommunicationStatus.Success)
            {
                subscribed = true;
                using var snapCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                Task delayTask = Task.Delay(500, snapCts.Token);
                Task completed = await Task.WhenAny(livePacketTcs.Task, delayTask).ConfigureAwait(false);
                if (completed == livePacketTcs.Task)
                {
                    snapCts.Cancel();
                }
                else
                {
                    ct.ThrowIfCancellationRequested();
                }
                byte[]? snapshot = completed == livePacketTcs.Task ? livePacketTcs.Task.Result : Volatile.Read(ref firstPacket);
                if (snapshot is not null && _parser.TryUpdatePrimaryBattery(snapshot, out BatteryInfo bat))
                {
                    _log($"[{Tag}] Initial native battery snapshot: {bat.LevelNineScale}/9 (~{bat.ApproximatePercent}%), charging={bat.Charging}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log($"[{Tag}] Initial native battery snapshot skipped: {ex.Message}");
        }
        finally
        {
            ch.ValueChanged -= Handler;
            if (subscribed)
            {
                try
                {
                    using var unsubCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    await ch.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.None).AsTask(unsubCts.Token).ConfigureAwait(false);
                }
                catch { /* best effort */ }
            }
        }
    }

    private async Task TryPlayConnectionChimeAsync(CancellationToken ct)
    {
        try
        {
            await SendCommandWaitAckAsync(
                Pro2ProtocolConstants.BuildBleVibrationSampleCommand(),
                "connect-chime",
                ct,
                timeoutMs: 300).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch { /* non-fatal haptic chime */ }
    }

    private async Task<string> TryConfigureFd2ReportRateAsync(CancellationToken ct)
    {
        if (_fd2Char is null) return "none";
        try
        {
            GattDescriptorsResult descResult = await _fd2Char.GetDescriptorsAsync(BluetoothCacheMode.Uncached)
                .AsTask(ct).ConfigureAwait(false);
            if (descResult.Status != GattCommunicationStatus.Success) return $"desc-{descResult.Status}";

            var candidates = descResult.Descriptors
                .Where(d => d.Uuid != Pro2ProtocolConstants.CccdUuid)
                .OrderBy(d => d.AttributeHandle)
                .ToList();

            int pref1 = _fd2Char.AttributeHandle + 3;
            int pref2 = _fd2Char.AttributeHandle + 2;
            GattDescriptor? target = candidates.FirstOrDefault(d => d.AttributeHandle == pref1)
                ?? candidates.FirstOrDefault(d => d.AttributeHandle == pref2)
                ?? (candidates.Count == 1 ? candidates[0] : null);

            if (target is null) return "no-desc";

            byte[] req = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(req, Pro2ProtocolConstants.RequestedFd2ReportRateHz);
            GattCommunicationStatus st = await target.WriteValueAsync(req.AsBuffer()).AsTask(ct).ConfigureAwait(false);
            _log($"[{Tag}] Requested FD2 report rate {Pro2ProtocolConstants.RequestedFd2ReportRateHz}Hz on descriptor 0x{target.AttributeHandle:X4}: {st}");
            return $"{Pro2ProtocolConstants.RequestedFd2ReportRateHz}Hz({st})";
        }
        catch (Exception ex)
        {
            _log($"[{Tag}] FD2 report rate descriptor write skipped: {ex.Message}");
            return $"error({ex.GetType().Name})";
        }
    }

    private async Task WriteCccdWithRetryAsync(
        GattCharacteristic ch,
        GattClientCharacteristicConfigurationDescriptorValue value,
        string label,
        CancellationToken ct)
    {
        GattCommunicationStatus lastStatus = GattCommunicationStatus.Unreachable;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            lastStatus = await ch.WriteClientCharacteristicConfigurationDescriptorAsync(value)
                .AsTask(ct).ConfigureAwait(false);
            if (lastStatus == GattCommunicationStatus.Success)
            {
                return;
            }
            if (lastStatus == GattCommunicationStatus.AccessDenied) break;
            await Task.Delay(250 * attempt, ct).ConfigureAwait(false);
        }
        string hint = Pro2BleTransport.FormatGattFailureHint(lastStatus, _isWindowsPaired, isJoyCon2: true);
        throw Pro2BleLink.GattFailure(lastStatus, $"Failed to subscribe {Tag} characteristic '{label}': {lastStatus}{hint}");
    }

    private void OnAckValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        if (sender != _ackChar) return;
        PendingAckWaiter? waiter = Volatile.Read(ref _pendingAck);
        if (waiter is null) return;
        try
        {
            byte[] bytes = Pro2BleTransport.ReadIBuffer(args.CharacteristicValue);
            if (bytes.Length >= 4 && bytes[0] == waiter.Command && bytes[3] == waiter.Subcommand)
            {
                waiter.Tcs.TrySetResult(bytes);
            }
        }
        catch { /* ignored */ }
    }

    internal void BeginInput(long now)
    {
        lock (_inputGate)
        {
            _lastFd2Ticks = now;
            _neutralSince = null;
            _lastBattery = BatteryInfo.Empty;
            Volatile.Write(ref _rateMeter, new Pro2BleRateMeter(now));
            Volatile.Write(ref _isConnected, true);
        }
    }

    private void OnFd2ValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        if (!IsConnected || sender != _fd2Char) return;
        long now = Stopwatch.GetTimestamp();
        byte[] payload;
        try
        {
            payload = Pro2BleTransport.ReadIBuffer(args.CharacteristicValue);
        }
        catch
        {
            Volatile.Read(ref _rateMeter)?.Record(now, null);
            return;
        }
        ProcessFd2Payload(payload, now);
    }

    internal void ProcessFd2Payload(ReadOnlySpan<byte> payload, long now)
    {
        JoyCon2SideFrame frame;
        lock (_inputGate)
        {
            if (!IsConnected || now < _lastFd2Ticks || now <= _neutralSince) return;
            if (!_parser.TryParseFd2Payload(payload, out frame, now))
            {
                _rateMeter!.Record(now, null);
                return;
            }
            _lastFd2Ticks = now;
            _neutralSince = null;
            _lastBattery = frame.Battery;
            _rateMeter!.Record(now, frame.MotionTimestampUs);
            FrameReceived?.Invoke(this, frame);
        }

        if (Volatile.Read(ref _firstSecondTelemetryLogged) == 0 && InputRateHz > 0 &&
            Interlocked.CompareExchange(ref _firstSecondTelemetryLogged, 1, 0) == 0)
        {
            _log($"[{Tag}] First-second telemetry: rate={InputRateHz:F1}Hz, fd2Len={payload.Length}, rawStick=({frame.RawStickX},{frame.RawStickY}), imuValid={frame.ImuValid}, accel=({frame.Imu.AccelX},{frame.Imu.AccelY},{frame.Imu.AccelZ}), optValid={frame.Optical.Valid}, optDist={frame.Optical.Distance}, optQual={frame.Optical.Quality}, bat={frame.Battery.ApproximatePercent}%({frame.Battery.VoltageMillivolts}mV)");
        }
    }

    private async Task RunWatchdogAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref _isConnected))
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                if (!Volatile.Read(ref _isConnected) || Volatile.Read(ref _disposed)) break;

                var interval = Pro2BleLink.ReadInterval(_device);
                WatchdogTick(Stopwatch.GetTimestamp(), interval);
            }
        }
        catch (OperationCanceledException) { }
        catch { /* non-fatal watchdog */ }
    }

    internal void WatchdogTick(long now, ushort? interval)
    {
        var sample = _rateMeter!.SampleAndLog(now, interval, _link?.Preference ?? "system", _log, Tag);
        double seconds;
        lock (_inputGate)
        {
            if (!IsConnected) return;
            seconds = Stopwatch.GetElapsedTime(_lastFd2Ticks, now).TotalSeconds;
            Volatile.Write(ref _inputRateHz, seconds >= 1 ? 0 : sample.ParsedHz);
            if (seconds >= 1 && !_neutralSince.HasValue)
            {
                // Use the normal side path to clear split input, combined input and
                // optical mouse holds without changing pair membership or input counts.
                _neutralSince = now;
                const ushort center = ControllerState.AxisCenter;
                FrameReceived?.Invoke(this, new JoyCon2SideFrame(_side, ControllerButtons.None,
                    center, center, center, center, false, default, 0, _lastBattery, default, now));
            }
            if (seconds >= SilentLinkTimeoutSeconds)
                Volatile.Write(ref _isConnected, false);
        }

        if (seconds >= SilentLinkTimeoutSeconds)
        {
            _log($"[{Tag}] FD2 stream silent for {seconds:F1}s; treating BLE link as disconnected.");
            NotifyDisconnected($"{Tag} BLE stream timed out");
        }
        else if (IsConnected) _link?.Observe(sample);
    }

    private void OnDeviceConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender != _device || sender.ConnectionStatus != BluetoothConnectionStatus.Disconnected) return;
        lock (_inputGate)
        {
            if (!IsConnected) return;
            Volatile.Write(ref _isConnected, false);
            Volatile.Write(ref _inputRateHz, 0);
            if (!_neutralSince.HasValue) StateReceived?.Invoke(ControllerState.Neutral());
        }
        _log($"[{Tag}] Link disconnected.");
        NotifyDisconnected($"{Tag} BLE link disconnected");
    }

    private void NotifyDisconnected(string reason)
    {
        Disconnected?.Invoke(reason);
        LinkDisconnected?.Invoke(this, reason);
    }

    public void PublishSideState(JoyCon2SideFrame frame, bool mouseActive) =>
        StateReceived?.Invoke(JoyCon2PairCombiner.BuildSideState(frame, mouseActive));

    public void ResetRumbleState()
    {
        lock (_translator) _translator.Reset();
    }

    public ValueTask SendNeutralRumbleAsync(CancellationToken ct) => SendNeutralRumbleDirectAsync(ct);

    public ValueTask SendRumbleAsync(RumbleCommand command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (command.Kind)
        {
            case RumbleCommandKind.Neutral:
                EnqueueNeutralRumble();
                break;
            case RumbleCommandKind.Pro2RawHdRumble:
                EnqueueRaw02Rumble(command.Pro2HdRumble.Span, RumbleGain);
                break;
            case RumbleCommandKind.Pro1RawHdRumble:
                byte[] packet;
                lock (_translator)
                {
                    if (!_translator.TryTranslate(command.Pro1HdRumble8.Span, out packet, out _))
                        break;
                }
                // A standalone host can address either block. Route it only to this physical side.
                bool left = Pro2RumbleEncoder.HasActiveEffectInBlock(packet.AsSpan(1, 16));
                bool right = Pro2RumbleEncoder.HasActiveEffectInBlock(packet.AsSpan(17, 16));
                EnqueueRaw02Rumble(packet, RumbleGain, left != right ? right : null);
                break;
        }
        return ValueTask.CompletedTask;
    }

    public void EnqueueRaw02Rumble(ReadOnlySpan<byte> raw02Report, double gain, bool? sourceRightBlockOverride = null)
    {
        if (!IsConnected || _rumbleChar is null || Volatile.Read(ref _disposed)) return;

        bool physicalIsRight = _side == JoyCon2Side.Right;
        bool sourceIsRight = sourceRightBlockOverride ?? physicalIsRight;
        byte[] packet = new byte[Pro2RumbleEncoder.GetJoyCon2BlePacketSize(physicalIsRight)];
        byte seq;
        lock (_gate)
        {
            seq = (byte)(_rumbleSeq++ & 0x0F);
        }

        bool encodedActive;
        if (sourceIsRight == physicalIsRight)
        {
            if (!Pro2RumbleEncoder.TryEncodeJoyCon2SideBlePacket(raw02Report, physicalIsRight, seq, gain, packet, out encodedActive))
            {
                return;
            }
        }
        else
        {
            // Single-side fallback: encode the opposite side's active 16B block into this physical side's packet length.
            byte[] temp = new byte[Pro2RumbleEncoder.GetJoyCon2BlePacketSize(sourceIsRight)];
            if (!Pro2RumbleEncoder.TryEncodeJoyCon2SideBlePacket(raw02Report, sourceIsRight, seq, gain, temp, out encodedActive))
            {
                return;
            }
            temp.AsSpan(1, Pro2RumbleEncoder.SingleSideBlockSize).CopyTo(packet.AsSpan(1, Pro2RumbleEncoder.SingleSideBlockSize));
        }

        lock (_gate)
        {
            // Never let a coalesced stale rumble overwrite a pending explicit stop packet unless new rumble is active.
            if (!_pendingRumbleIsStop || encodedActive)
            {
                _pendingRumblePacket = packet;
                _pendingRumbleIsStop = !encodedActive;
            }
        }

        SignalRumbleWriter();
    }

    public void EnqueueNeutralRumble()
    {
        if (!IsConnected || _rumbleChar is null || Volatile.Read(ref _disposed)) return;

        bool isRight = _side == JoyCon2Side.Right;
        byte seq;
        lock (_gate)
        {
            seq = (byte)(_rumbleSeq++ & 0x0F);
            _pendingRumblePacket = Pro2RumbleEncoder.BuildNeutralJoyCon2BlePacket(isRight, seq);
            _pendingRumbleIsStop = true;
        }

        SignalRumbleWriter();
    }

    public async ValueTask SendNeutralRumbleDirectAsync(CancellationToken ct)
    {
        GattCharacteristic? ch = _rumbleChar;
        if (ch is null) return;

        bool isRight = _side == JoyCon2Side.Right;
        byte seq;
        lock (_gate)
        {
            seq = (byte)(_rumbleSeq++ & 0x0F);
            _pendingRumblePacket = null;
            _pendingRumbleIsStop = false;
        }

        byte[] stop = Pro2RumbleEncoder.BuildNeutralJoyCon2BlePacket(isRight, seq);
        bool entered = false;
        try
        {
            await _rumbleWriteGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            await WriteRumbleBufferAsync(ch, stop, ct).ConfigureAwait(false);
        }
        catch { /* best effort on shutdown or hot-swap */ }
        finally
        {
            if (entered)
            {
                try { _rumbleWriteGate.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public async ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken ct)
    {
        GattCharacteristic? ch = _cmdChar;
        if (!IsConnected || ch is null || Volatile.Read(ref _disposed)) return;

        byte[] cmd = Pro2ProtocolConstants.BuildBlePlayerLedCommand(ledMask);
        bool entered = false;
        try
        {
            await _cmdWriteGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            if (!IsConnected || Volatile.Read(ref _disposed)) return;
            GattWriteOption option = (ch.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0
                ? GattWriteOption.WriteWithoutResponse
                : GattWriteOption.WriteWithResponse;
            await ch.WriteValueAsync(cmd.AsBuffer(), option).AsTask(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) { /* disposed during fire-and-forget LED sync */ }
        catch (OperationCanceledException) { /* cancelled during disconnect */ }
        catch (Exception ex)
        {
            _log($"[{Tag}] Player LED write warning: {ex.Message}");
        }
        finally
        {
            if (entered)
            {
                try { _cmdWriteGate.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private void SignalRumbleWriter()
    {
        if (Volatile.Read(ref _disposed)) return;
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
            catch (ObjectDisposedException)
            {
                break;
            }

            byte[]? packet;
            lock (_gate)
            {
                packet = _pendingRumblePacket;
                _pendingRumblePacket = null;
                _pendingRumbleIsStop = false;
            }

            if (packet is null || _rumbleChar is null) continue;

            bool entered = false;
            try
            {
                await _rumbleWriteGate.WaitAsync(ct).ConfigureAwait(false);
                entered = true;
                GattCommunicationStatus status = await WriteRumbleBufferAsync(_rumbleChar, packet, ct).ConfigureAwait(false);
                if (status == GattCommunicationStatus.Success)
                {
                    Interlocked.Increment(ref _rumblePacketsSent);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch { /* transient BLE write error */ }
            finally
            {
                if (entered)
                {
                    try { _rumbleWriteGate.Release(); } catch (ObjectDisposedException) { }
                }
            }
        }
    }

    private static Task<GattCommunicationStatus> WriteRumbleBufferAsync(
        GattCharacteristic ch,
        byte[] data,
        CancellationToken ct)
    {
        GattWriteOption opt = (ch.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0
            ? GattWriteOption.WriteWithoutResponse
            : GattWriteOption.WriteWithResponse;
        return ch.WriteValueAsync(data.AsBuffer(), opt).AsTask(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref _isConnected, false);
        Volatile.Write(ref _inputRateHz, 0.0);
        _timerPolicy?.Dispose();

        if (_watchdogCts is not null)
        {
            _watchdogCts.Cancel();
            if (_watchdogTask is not null)
            {
                try { await _watchdogTask.ConfigureAwait(false); } catch { /* ignored */ }
            }
            _watchdogCts.Dispose();
        }

        if (_rumbleLoopCts is not null)
        {
            _rumbleLoopCts.Cancel();
            if (_rumbleLoopTask is not null)
            {
                try { await _rumbleLoopTask.ConfigureAwait(false); } catch { /* ignored */ }
            }
            _rumbleLoopCts.Dispose();
        }

        using (var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(450)))
        {
            await SendNeutralRumbleDirectAsync(stopCts.Token).ConfigureAwait(false);
        }

        if (_fd2Char is not null)
        {
            try
            {
                using var unsubCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                await _fd2Char.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.None).AsTask(unsubCts.Token).ConfigureAwait(false);
            }
            catch { /* ignored */ }
        }

        ReleaseGatt();
        _rumbleSignal.Dispose();
        _rumbleWriteGate.Dispose();
        _cmdWriteGate.Dispose();
    }

    private void ReleaseGatt()
    {
        _link?.Dispose();
        _link = null;
        if (_fd2Char is not null) _fd2Char.ValueChanged -= OnFd2ValueChanged;
        if (_ackChar is not null) _ackChar.ValueChanged -= OnAckValueChanged;
        if (_device is not null) _device.ConnectionStatusChanged -= OnDeviceConnectionStatusChanged;
        _cmdChar = _ackChar = _fd2Char = _primaryChar = _rumbleChar = null;
        _disFwChar = _disHwChar = _disPnpChar = null;
        _gattSession?.Dispose();
        _gattSession = null;
        foreach (GattDeviceService s in _services) s.Dispose();
        _services.Clear();
        _device?.Dispose();
        _device = null;
    }
}
