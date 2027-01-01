using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro1;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Platform.Driver;
using Gamepadly.Desktop.Platform.Runtime;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Platform.Transport;

namespace Gamepadly.Desktop.Windows.Service;

public enum BridgeLifecycleState
{
    Disconnected,
    Connecting,
    Connected,
    Disconnecting,
    Error
}

public sealed record JoyCon2ConnectTarget(
    string? LeftAddress,
    string? RightAddress,
    bool AllowCompanionHotJoin = true,
    bool IsRememberedFallback = false);

public sealed record BridgeStatusSnapshot(
    BridgeLifecycleState Lifecycle,
    string StatusDetail,
    string? ErrorMessage,
    bool DriverInstalled,
    string? DriverVersion,
    string? TransportName,
    string? DeviceDescription,
    bool VirtualHostAttached,
    int? VirtualVhciPort,
    byte VirtualReportMode,
    bool ImuEnabled,
    byte PlayerLedMask,
    double InputRateHz,
    long TranslatedRumbles,
    ControllerState LatestState,
    BleScanFailureReason? ErrorReason = null,
    ControllerKind? ActiveControllerKind = null,
    VirtualOutputProfile? ActiveOutputProfile = null,
    Pro1ConnectionBus? ActivePro1Bus = null,
    string? PausedForProcess = null,
    bool IsDevVirtualUsbip = false,
    bool JoyCon2LeftOutput = false,
    bool JoyCon2RightOutput = false,
    bool JoyCon2LeftConnected = false,
    bool JoyCon2RightConnected = false,
    BatteryInfo? JoyCon2LeftBattery = null,
    BatteryInfo? JoyCon2RightBattery = null,
    bool JoyCon2MouseActive = false,
    bool JoyCon2SingleSideHorizontalActive = false,
    string? ActivePro1HidPath = null,
    WirelessScanTarget? ScanTarget = null,
    JoyCon2InputRates JoyCon2Rates = default)
{
    public string FormatInputRate() => ActiveControllerKind == ControllerKind.JoyCon2Pair
        ? JoyCon2Rates.Format()
        : InputRateHz >= 1 ? $"{InputRateHz:F0} Hz" : "-";
}

/// <summary>
/// Thread-safe session controller shared by desktop UI hosts to connect, monitor, tune, and cleanly disconnect
/// physical controllers bridged to one or two virtual devices via usbip-win2.
/// </summary>
public sealed class BridgeControllerService : IAsyncDisposable
{
    private const string DriverUnavailable = "Driver unavailable";
    private readonly SemaphoreSlim _opGate = new(1, 1);
    private readonly object _snapshotGate = new();
    private readonly Func<IBridgeUsbipClient?> _locateDriver;
    private readonly Func<string?> _detectStrictGame;
    private CancellationTokenSource? _switchStop;
    private readonly StickNormalizer _stickNormalizer = new();
    private readonly Pro2GyroCalibration _gyroCalibration = new();
    private readonly Pro2ReportParser _pro2Parser;
    private readonly Pro1ReportParser _pro1Parser;

    private BridgeLifecycleState _lifecycle = BridgeLifecycleState.Disconnected;
    private string _statusDetail = "";
    private WirelessScanTarget? _scanTarget;
    private string? _errorMessage;
    private BleScanFailureReason? _errorReason;
    private string? _pausedForProcess;
    private bool _driverInstalled;
    private string? _driverVersion;
    private volatile bool _disposed;

    private IControllerTransport? _transport;
    private Action<string>? _transportDisconnectHandler;
    private Action<string?, string?>? _joyCon2MembershipHandler;
    private volatile BridgeOutputs? _outputs;
    private volatile bool _autoPause;
    private IBridgeUsbipDriver? _usbip;
    private int _activeTcpPort = UsbipLocalServer.DefaultPort;
    private double _deadzonePercent = StickDeadzoneConfig.DefaultPercent;
    private double _rumbleGain = 1.0;
    private bool _joyCon2OpticalMouseEnabled = true;
    private double _joyCon2MouseSensitivity = JoyCon2OpticalMouseEngine.DefaultSensitivity;
    private bool _joyCon2SingleSideHorizontal = true;
    private BackButtonMapping _backButtonMapping = BackButtonMapping.None;
    private FaceButtonLayout _faceButtonLayout = FaceButtonLayout.PositionalXbox;

    public event Action? StateChanged;
    public event Action<string>? LogEmitted;
    public event Action<string, string>? BleDeviceConnected;
    public event Action<string?, string?>? JoyCon2Connected;

    public BridgeLifecycleState Lifecycle
    {
        get { lock (_snapshotGate) return _lifecycle; }
    }

    public BridgeControllerService()
        : this(UsbipWin2Client.TryLocate, EnvironmentGuard.DetectStrictAntiCheatGame)
    {
    }

    internal BridgeControllerService(Func<IBridgeUsbipClient?> locateDriver, Func<string?> detectStrictGame)
    {
        _locateDriver = locateDriver;
        _detectStrictGame = detectStrictGame;
        _pro2Parser = new Pro2ReportParser(_stickNormalizer, _gyroCalibration);
        _pro1Parser = new Pro1ReportParser(_stickNormalizer, _gyroCalibration);
    }

    /// <summary>
    /// Resolves the safe effective virtual output profile for a physical controller.
    /// Switch 2 Pro output accepts a physical Pro 2 or merged Joy-Con 2. Simulated Switch 1 Pro inputs pass
    /// <paramref name="allowPro1ToPro1"/> = false to force Xbox 360 and avoid dev-harness loops.
    /// </summary>
    public static VirtualOutputProfile ResolveEffectiveOutputProfile(
        ControllerKind controllerKind,
        VirtualOutputProfile requested,
        bool allowPro1ToPro1 = true)
    {
        VirtualOutputProfile clean = ControllerProfileParser.SanitizeOutputProfile(requested);
        if ((clean == VirtualOutputProfile.Switch2Pro && controllerKind is not (ControllerKind.Switch2Pro or ControllerKind.JoyCon2Pair)) ||
            (clean.IsSplit() && controllerKind != ControllerKind.JoyCon2Pair))
        {
            clean = VirtualOutputProfile.SwitchPro1;
        }
        if (controllerKind == ControllerKind.Switch1Pro &&
            clean == VirtualOutputProfile.SwitchPro1 &&
            !allowPro1ToPro1)
        {
            return VirtualOutputProfile.Xbox360;
        }
        return clean;
    }

    /// <summary>
    /// Determines whether a failed Joy-Con 2 direct-MAC connection attempt came from remembered settings
    /// (rather than a fresh scan or an explicit third-party MAC) and should gracefully fall back to a live wireless scan.
    /// </summary>
    public static bool ShouldFallbackToWirelessScanOnJoyCon2Failure(
        BridgeSettings settings,
        JoyCon2ConnectTarget target,
        bool addressesFromFreshScan)
    {
        if (addressesFromFreshScan)
        {
            return false;
        }

        if (target.IsRememberedFallback)
        {
            return true;
        }

        bool hasAnyAddress = false;
        if (!string.IsNullOrWhiteSpace(target.LeftAddress))
        {
            hasAnyAddress = true;
            if (!string.Equals(target.LeftAddress.Trim(), settings.LastJoyCon2LeftAddress, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        if (!string.IsNullOrWhiteSpace(target.RightAddress))
        {
            hasAnyAddress = true;
            if (!string.Equals(target.RightAddress.Trim(), settings.LastJoyCon2RightAddress, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return hasAnyAddress;
    }

    public async Task RefreshDriverStatusAsync(CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            await ProbeDriverAsync(ct).ConfigureAwait(false);
        }
        finally { _opGate.Release(); }
        StateChanged?.Invoke();
    }

    private async Task<IBridgeUsbipDriver?> ProbeDriverAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var client = _locateDriver();
        var check = await UsbipWin2Client.CheckDriverAsync(client, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        lock (_snapshotGate)
        {
            _driverInstalled = check.Ready;
            _driverVersion = check.Version;
            if (check.Ready && _lifecycle == BridgeLifecycleState.Error && _statusDetail == DriverUnavailable)
            {
                _lifecycle = BridgeLifecycleState.Disconnected;
                _statusDetail = "";
                _errorMessage = null;
            }
        }
        if (client is not null && !check.Ready) Log($"[USB/IP] {check.Error}");
        return check.Ready ? client : null;
    }

    public void SetAutoPause(bool enabled) => _autoPause = enabled;

    public void ApplyTuning(double deadzonePercent, double rumbleGain)
    {
        var dz = new StickDeadzoneConfig(deadzonePercent, deadzonePercent).Normalize();
        _deadzonePercent = dz.LeftPercent;
        _stickNormalizer.Deadzones = dz;
        _rumbleGain = double.IsFinite(rumbleGain) ? Math.Clamp(rumbleGain, 0.0, 2.0) : 1.0;

        IControllerTransport? active = _transport;
        if (active is not null)
        {
            active.RumbleGain = _rumbleGain;
            if (active is JoyCon2PairBleTransport jc2)
            {
                jc2.ApplyDeadzone(_deadzonePercent);
            }
        }
    }

    public void ApplyJoyCon2Options(bool opticalMouseEnabled, double mouseSensitivity, bool singleSideHorizontal)
    {
        double cleanSens = JoyCon2OpticalMouseEngine.SanitizeSensitivity(mouseSensitivity);
        lock (_snapshotGate)
        {
            _joyCon2OpticalMouseEnabled = opticalMouseEnabled;
            _joyCon2MouseSensitivity = cleanSens;
            _joyCon2SingleSideHorizontal = singleSideHorizontal;
        }

        if (_transport is JoyCon2PairBleTransport jc2)
        {
            jc2.OpticalMouseEnabled = opticalMouseEnabled;
            jc2.OpticalMouseSensitivity = cleanSens;
            jc2.SingleSideHorizontalMode = singleSideHorizontal;
            StateChanged?.Invoke();
        }
    }

    public void ApplyBackButtonMapping(BackButtonMapping mapping)
    {
        BackButtonMapping clean = mapping.Sanitize();
        lock (_snapshotGate)
        {
            _backButtonMapping = clean;
        }

        var activePipeline = _outputs?.Slots.FirstOrDefault()?.Pipeline;
        activePipeline?.SetBackButtonMapping(clean);
    }

    public void ApplyFaceButtonLayout(FaceButtonLayout layout)
    {
        FaceButtonLayout clean = ControllerProfileParser.SanitizeFaceButtonLayout(layout);
        lock (_snapshotGate)
        {
            _faceButtonLayout = clean;
        }

        var activePipeline = _outputs?.Slots.FirstOrDefault()?.Pipeline;
        activePipeline?.SetFaceButtonLayout(clean);
    }

    public void RecalibrateStickCenter()
    {
        _stickNormalizer.ResetAutoCenter();
        (_transport as JoyCon2PairBleTransport)?.ResetStickCalibration();
        Log("[CAL] Stick center auto-calibration reset.");
    }

    public void RecalibrateGyro()
    {
        _gyroCalibration.Reset();
        (_transport as JoyCon2PairBleTransport)?.ResetGyroCalibration();
        Log("[CAL] Gyroscope zero-bias calibration reset; keep controller still for 2s.");
    }

    public const string Pro1RePairSelectionRequiredMessage =
        "Scan, then select the Switch Pro marked SYNC to pair it again.";

    public Task<IReadOnlyList<BleScanCandidate>> ScanBleAsync(
        TimeSpan duration,
        CancellationToken ct = default,
        bool stopEarlyOnExactMatch = false,
        Action<BleScanCandidate>? onCandidateFound = null,
        CancellationToken softStopToken = default,
        ControllerKind? preferredControllerKind = null) =>
        preferredControllerKind == ControllerKind.Switch1Pro
            ? Task.FromResult<IReadOnlyList<BleScanCandidate>>([])
            : Pro2BleTransport.ScanAsync(duration, Log, ct, stopEarlyOnExactMatch,
                filterKind: preferredControllerKind == ControllerKind.Switch2Pro ? Switch2BleDeviceKind.Switch2Pro : null,
                joyCon2Only: preferredControllerKind == ControllerKind.JoyCon2Pair,
                onCandidateFound: onCandidateFound, softStopToken: softStopToken);

    public Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> ScanUnpairedPro1BluetoothAsync(
        TimeSpan duration,
        CancellationToken ct = default,
        bool stopEarlyOnMatch = false) =>
        Pro1BluetoothDiscovery.ScanUnpairedPro1Async(duration, ct, Log, stopEarlyOnMatch);

    public IReadOnlyList<PhysicalPro2UsbDevice> GetConnectedUsbDevices() =>
        Pro2UsbTransport.EnumerateDevices();

    public IReadOnlyList<PhysicalPro1Device> GetConnectedPro1Devices() =>
        Pro1HidTransport.EnumerateDevices();

    public Task ConnectAsync(
        BridgeSettings settings,
        string? explicitBleAddress = null,
        CancellationToken ct = default,
        string? explicitPro1HidPath = null,
        bool allowPro1ToPro1 = true,
        ClassicBluetoothPro1Candidate? explicitUnpairedPro1 = null,
        JoyCon2ConnectTarget? explicitJoyCon2 = null,
        bool addressesFromFreshScan = false,
        ControllerKind? preferredControllerKind = null,
        bool isUserSelectedDevice = false)
    {
        BridgeSettings clean = settings.Sanitize();
        return ConnectSessionAsync(clean, allowPro1ToPro1,
            token => ConnectPhysicalTransportAsync(
                clean, explicitBleAddress, explicitPro1HidPath, explicitUnpairedPro1,
                explicitJoyCon2, addressesFromFreshScan, preferredControllerKind, isUserSelectedDevice, token),
            ct);
    }

    internal async Task ConnectSessionAsync(
        BridgeSettings clean,
        bool allowPro1ToPro1,
        Func<CancellationToken, Task<IControllerTransport>> connectPhysical,
        CancellationToken ct)
    {
        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed || _lifecycle is BridgeLifecycleState.Connected or BridgeLifecycleState.Connecting)
            {
                return;
            }

            try
            {
                SetLifecycle(BridgeLifecycleState.Connecting, "Checking virtual USB driver...", null);
                if (await PauseIfBlockedLockedAsync(clean.AntiCheatAutoPause, ct).ConfigureAwait(false))
                {
                    return;
                }

                var driver = await ProbeDriverAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (_disposed) throw new OperationCanceledException();
                if (driver is null)
                {
                    SetLifecycle(BridgeLifecycleState.Error, DriverUnavailable,
                        "Check the usbip-win2 installation. Both usbip.exe and the usbip2_ude driver are required.");
                    return;
                }

                // The version command can take several seconds. Recheck protection before opening a pad.
                if (await PauseIfBlockedLockedAsync(clean.AntiCheatAutoPause, ct).ConfigureAwait(false)) return;
                if (_disposed) throw new OperationCanceledException();
                _usbip = driver;
                ResetSessionCalibration();
                ApplyTuning(clean.StickDeadzonePercent, clean.RumbleGain);
                ApplyJoyCon2Options(clean.JoyCon2OpticalMouseEnabled, clean.JoyCon2MouseSensitivity, clean.JoyCon2SingleSideHorizontal);
                ApplyBackButtonMapping(clean.GetBackButtonMapping());
                ApplyFaceButtonLayout(clean.FaceButtonLayout);
                _activeTcpPort = clean.UsbipTcpPort;

                IControllerTransport transport = await connectPhysical(ct).ConfigureAwait(false);
                _transport = transport;
                ct.ThrowIfCancellationRequested();
                Action<string> disconnectHandler = reason => OnPhysicalDisconnected(transport, reason);
                _transportDisconnectHandler = disconnectHandler;
                transport.Disconnected += disconnectHandler;
                if (!transport.IsConnected)
                {
                    throw new IOException("Physical controller disconnected before virtual bridge could attach.");
                }
                if (transport is IJoyCon2Pair jc2Transport)
                {
                    Action<string?, string?> membershipHandler = (lAddr, rAddr) =>
                    {
                        _ = SyncJoyConOutputsAsync(jc2Transport);
                        JoyCon2Connected?.Invoke(lAddr, rAddr);
                        StateChanged?.Invoke();
                    };
                    _joyCon2MembershipHandler = membershipHandler;
                    jc2Transport.PairMembershipChanged += membershipHandler;
                }

                bool allowLoopOutput = allowPro1ToPro1 &&
                                       !(transport is Pro1HidTransport pro1 && pro1.IsDevVirtualUsbip);
                VirtualOutputProfile effectiveOutput = ResolveEffectiveOutputProfile(
                    transport.ControllerKind,
                    clean.GetOutputProfile(transport.ControllerKind),
                    allowLoopOutput);

                string targetVirtualName = effectiveOutput switch
                {
                    VirtualOutputProfile.JoyCon2 => "Joy-Con 2",
                    VirtualOutputProfile.JoyCon1 => "Joy-Con",
                    VirtualOutputProfile.Switch2Pro => "Switch 2 Pro",
                    VirtualOutputProfile.Xbox360 => "Xbox 360",
                    _ => "Switch Pro"
                };
                SetLifecycle(BridgeLifecycleState.Connecting, $"Attaching virtual {targetVirtualName}...", null);

                if (!await AttachVirtualOutputLockedAsync(transport, effectiveOutput, clean.AntiCheatAutoPause, ct).ConfigureAwait(false))
                {
                    return;
                }
                if (transport is Pro2BleTransport ble && !string.IsNullOrEmpty(ble.ConnectedAddress))
                {
                    BleDeviceConnected?.Invoke(ble.ConnectedAddress, ble.ConnectedName ?? "Switch 2 Pro");
                }
                else if (transport is JoyCon2PairBleTransport jc2Connected)
                {
                    JoyCon2Connected?.Invoke(jc2Connected.LeftAddress, jc2Connected.RightAddress);
                }

                SetLifecycle(BridgeLifecycleState.Connected, transport.DeviceDescription, null, pausedForProcess: null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || _disposed)
            {
                await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Disconnected, "Cancelled", null);
            }
            catch (Exception ex)
            {
                Log($"[ERROR] {ex.Message}");
                await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                BleScanFailureReason? reason = ex is BleScanException bleEx ? bleEx.Reason : null;
                SetLifecycle(BridgeLifecycleState.Error, "Connection failed", ex.Message, reason,
                    scanTarget: (ex as ControllerNotFoundException)?.Target);
            }
        }
        finally
        {
            _opGate.Release();
        }
    }

    /// <summary>
    /// Hot-swaps virtual USB outputs without dropping
    /// the physical controller transport or losing stick/gyro calibration.
    /// </summary>
    public async Task<bool> SwitchOutputProfileAsync(
        VirtualOutputProfile requestedProfile,
        bool allowPro1ToPro1 = true,
        bool checkAntiCheat = false,
        CancellationToken ct = default)
    {
        if (_disposed) return false;

        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        using var stop = new CancellationTokenSource();
        Volatile.Write(ref _switchStop, stop);
        try
        {
            IControllerTransport? transport = _transport;
            if (_disposed || _lifecycle != BridgeLifecycleState.Connected || transport is null || _usbip is null)
            {
                return false;
            }

            bool allowLoopOutput = allowPro1ToPro1 &&
                                   !(transport is Pro1HidTransport pro1 && pro1.IsDevVirtualUsbip);
            VirtualOutputProfile effectiveOutput = ResolveEffectiveOutputProfile(
                transport.ControllerKind,
                requestedProfile,
                allowLoopOutput);

            VirtualOutputProfile? previousOutput = _outputs?.Profile;
            if (previousOutput == effectiveOutput)
            {
                return true;
            }

            using var switchCts = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
            CancellationToken token = switchCts.Token;
            if (await PauseIfBlockedLockedAsync(checkAntiCheat, token).ConfigureAwait(false))
            {
                return false;
            }

            await TeardownVirtualSideLockedAsync().ConfigureAwait(false);
            try
            {
                if (!await AttachVirtualOutputLockedAsync(transport, effectiveOutput, checkAntiCheat, token).ConfigureAwait(false))
                {
                    return false;
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested && !_disposed &&
                                       transport.IsConnected && previousOutput.HasValue)
            {
                Log($"[ERROR] Output switch failed: {ex.Message}");
                await TeardownVirtualSideLockedAsync().ConfigureAwait(false);

                using var restoreCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                restoreCts.CancelAfter(TimeSpan.FromSeconds(6));
                if (await AttachVirtualOutputLockedAsync(transport, previousOutput.Value, checkAntiCheat, restoreCts.Token)
                        .ConfigureAwait(false))
                {
                    Log($"[BRIDGE] Restored previous {previousOutput.Value} virtual output.");
                    SetLifecycle(BridgeLifecycleState.Connected, transport.DeviceDescription, null);
                }
                return false;
            }

            Log($"[BRIDGE] Switched virtual output to {effectiveOutput} without disconnecting physical controller.");
            SetLifecycle(BridgeLifecycleState.Connected, transport.DeviceDescription, null);
            return true;
        }
        catch (Exception) when (stop.IsCancellationRequested || _disposed)
        {
            // The queued disconnect owns the physical transport and its Bluetooth sleep policy.
            return false;
        }
        catch (Exception ex)
        {
            bool disconnected = _transport?.IsConnected != true || ct.IsCancellationRequested;
            await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
            if (disconnected)
            {
                SetLifecycle(BridgeLifecycleState.Disconnected, "Disconnected", null);
            }
            else
            {
                Log($"[ERROR] Output switch failed: {ex.Message}");
                SetLifecycle(BridgeLifecycleState.Error, "Output switch failed", ex.Message);
            }
            return false;
        }
        finally
        {
            Volatile.Write(ref _switchStop, null);
            _opGate.Release();
        }
    }

    /// <summary>
    /// Checks for running strict anti-cheat game processes off the UI thread while connected
    /// and safely detaches the virtual controller port &amp; physical HID handles if detected.
    /// </summary>
    public async Task<string?> CheckAntiCheatAutoPauseAsync(
        bool autoPauseEnabled,
        IReadOnlyList<string>? runningProcessSnapshot = null)
    {
        if (!autoPauseEnabled || _disposed || Lifecycle != BridgeLifecycleState.Connected)
        {
            return null;
        }

        string? detectedGame = runningProcessSnapshot is not null
            ? EnvironmentGuard.FindStrictAntiCheatGame(runningProcessSnapshot)
            : await Task.Run(_detectStrictGame).ConfigureAwait(false);
        if (string.IsNullOrEmpty(detectedGame))
        {
            return null;
        }

        Log($"[SAFE] Detected {detectedGame}; releasing virtual controller port cleanly.");
        await DisconnectInternalAsync(pausedForProcess: detectedGame).ConfigureAwait(false);
        return detectedGame;
    }

    internal static bool ShouldDisconnectBluetoothOnTeardown(string? pausedForProcess) =>
        string.IsNullOrEmpty(pausedForProcess);

    public Task DisconnectAsync() => DisconnectInternalAsync(pausedForProcess: null);

    private async Task DisconnectInternalAsync(string? pausedForProcess)
    {
        // A switch or hot-join holds the operation gate during attachment. Interrupt it
        // before waiting, but let this request choose whether the physical pad sleeps.
        CancellationTokenSource? stop = Volatile.Read(ref _switchStop);
        try { stop?.Cancel(); }
        catch (ObjectDisposedException) { /* the switch already finished */ }
        await _opGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_lifecycle == BridgeLifecycleState.Disconnected && _transport is null && _outputs is null)
            {
                return;
            }

            SetLifecycle(BridgeLifecycleState.Disconnecting, "Disconnecting...", null, pausedForProcess: pausedForProcess);
            // Anti-cheat auto-pause only releases the virtual USB/IP controller and HID handle;
            // keep the physical Bluetooth controller awake instead of putting it to sleep.
            await TeardownLockedAsync(disconnectBluetooth: ShouldDisconnectBluetoothOnTeardown(pausedForProcess))
                .ConfigureAwait(false);
            string detail = string.IsNullOrEmpty(pausedForProcess)
                ? "Disconnected"
                : $"Paused for {pausedForProcess}";
            SetLifecycle(BridgeLifecycleState.Disconnected, detail, null, pausedForProcess: pausedForProcess);
        }
        finally
        {
            _opGate.Release();
        }
    }

    public BridgeStatusSnapshot GetSnapshot()
    {
        IControllerTransport? tr = _transport;
        BridgeOutputs.Slot[] slots = _outputs?.Slots ?? [];
        var first = slots.FirstOrDefault();
        var vd = first?.Pipeline.VirtualDevice;

        BridgeLifecycleState lifecycle;
        string detail;
        WirelessScanTarget? scanTarget;
        string? error;
        BleScanFailureReason? errorReason;
        string? pausedForProcess;
        bool driverInstalled;
        string? driverVersion;
        lock (_snapshotGate)
        {
            lifecycle = _lifecycle;
            detail = _statusDetail;
            scanTarget = _scanTarget;
            error = _errorMessage;
            errorReason = _errorReason;
            pausedForProcess = _pausedForProcess;
            driverInstalled = _driverInstalled;
            driverVersion = _driverVersion;
        }

        var jc2Snap = tr as JoyCon2PairBleTransport;
        var rates = (tr as IJoyCon2Pair)?.InputRates;
        return new BridgeStatusSnapshot(
            Lifecycle: lifecycle,
            StatusDetail: detail,
            ScanTarget: scanTarget,
            ErrorMessage: error,
            DriverInstalled: driverInstalled,
            DriverVersion: driverVersion,
            TransportName: tr?.TransportName,
            DeviceDescription: tr?.DeviceDescription,
            VirtualHostAttached: slots.Length > 0 && slots.All(s => s.Server.IsHostAttached),
            VirtualVhciPort: first?.Port,
            VirtualReportMode: vd?.StatusCode ?? 0x3F,
            ImuEnabled: slots.Any(s => s.Pipeline.VirtualDevice.ImuEnabled),
            PlayerLedMask: vd?.PlayerLedMask ?? 0x01,
            InputRateHz: rates?.AverageHz ?? tr?.InputRateHz ?? 0.0,
            TranslatedRumbles: slots.Sum(s => s.Pipeline.TranslatedRumbles),
            LatestState: jc2Snap?.CurrentState ?? first?.Pipeline.LatestState ?? ControllerState.Neutral(),
            ErrorReason: errorReason,
            ActiveControllerKind: tr?.ControllerKind,
            ActiveOutputProfile: vd?.OutputProfile,
            ActivePro1Bus: (tr as Pro1HidTransport)?.Bus,
            ActivePro1HidPath: (tr as Pro1HidTransport)?.HidPath,
            PausedForProcess: pausedForProcess,
            IsDevVirtualUsbip: (tr as Pro1HidTransport)?.IsDevVirtualUsbip ?? false,
            JoyCon2LeftOutput: slots.Any(s => s.Side == JoyCon2Side.Left),
            JoyCon2RightOutput: slots.Any(s => s.Side == JoyCon2Side.Right),
            JoyCon2Rates: rates ?? default,
            JoyCon2LeftConnected: rates?.LeftHz.HasValue == true,
            JoyCon2RightConnected: rates?.RightHz.HasValue == true,
            JoyCon2LeftBattery: jc2Snap?.LeftBattery,
            JoyCon2RightBattery: jc2Snap?.RightBattery,
            JoyCon2MouseActive: jc2Snap?.IsMouseActiveOnSurface ?? false,
            JoyCon2SingleSideHorizontalActive: jc2Snap?.IsSingleSideHorizontalActive ?? false);
    }

    private async Task<IControllerTransport> ConnectPhysicalTransportAsync(
        BridgeSettings settings,
        string? explicitBleAddress,
        string? explicitPro1HidPath,
        ClassicBluetoothPro1Candidate? explicitUnpairedPro1,
        JoyCon2ConnectTarget? explicitJoyCon2,
        bool addressesFromFreshScan,
        ControllerKind? preferredControllerKind,
        bool isUserSelectedDevice,
        CancellationToken ct)
    {
        // 0. Explicit unpaired Classic Bluetooth Switch 1 Pro selection (pair + await HID + connect)
        if (explicitUnpairedPro1 is not null)
        {
            if (settings.ConnectionMode == ConnectionModePreference.Usb)
            {
                throw new IOException("Selected Switch Pro controller is Bluetooth, not Wired USB.");
            }
            if (preferredControllerKind is ControllerKind.Switch2Pro or ControllerKind.JoyCon2Pair ||
                explicitJoyCon2 is not null || explicitBleAddress is not null || explicitPro1HidPath is not null)
            {
                throw new IOException("The selected Switch Pro does not match the connection target.");
            }
            return await PairAndConnectPro1Async(explicitUnpairedPro1, isUserSelectedDevice, ct).ConfigureAwait(false);
        }

        // 0b. Explicit Joy-Con 2 pair or single-side selection
        if (explicitJoyCon2 is not null)
        {
            if (settings.ConnectionMode == ConnectionModePreference.Usb)
            {
                throw new IOException("Joy-Con 2 connects wirelessly over Bluetooth LE, not Wired USB.");
            }

            ulong? leftMac = null;
            ulong? rightMac = null;
            if (!string.IsNullOrWhiteSpace(explicitJoyCon2.LeftAddress) &&
                Pro2BleTransport.TryParseBluetoothAddress(explicitJoyCon2.LeftAddress, out ulong lm))
            {
                leftMac = lm;
            }
            if (!string.IsNullOrWhiteSpace(explicitJoyCon2.RightAddress) &&
                Pro2BleTransport.TryParseBluetoothAddress(explicitJoyCon2.RightAddress, out ulong rm))
            {
                rightMac = rm;
            }

            if (isUserSelectedDevice &&
                ((!leftMac.HasValue && !rightMac.HasValue) ||
                 (explicitJoyCon2.LeftAddress is not null && !leftMac.HasValue) ||
                 (explicitJoyCon2.RightAddress is not null && !rightMac.HasValue)))
            {
                // Null addresses request discovery, which could substitute an unrelated controller.
                throw new IOException("Invalid Joy-Con 2 Bluetooth address.");
            }

            bool allowFallbackScan = !isUserSelectedDevice && ShouldFallbackToWirelessScanOnJoyCon2Failure(
                settings,
                explicitJoyCon2,
                addressesFromFreshScan);
            try
            {
                return await ConnectJoyCon2Async(
                    leftMac,
                    rightMac,
                    explicitJoyCon2.AllowCompanionHotJoin,
                    addressesFromFreshScan: addressesFromFreshScan,
                    isRememberedFallback: allowFallbackScan,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (allowFallbackScan && ex is not BleScanException && !ct.IsCancellationRequested)
            {
                Log($"[JC2] Saved Joy-Con 2 address reconnect failed ({ex.Message}); scanning for Joy-Con 2...");
                return await DiscoverAndConnectWirelessAsync(ct, ControllerKind.JoyCon2Pair).ConfigureAwait(false);
            }
        }

        // 1. Explicit Switch 1 Pro selection (respecting ConnectionMode == Usb bus constraint)
        if (!string.IsNullOrWhiteSpace(explicitPro1HidPath))
        {
            IReadOnlyList<PhysicalPro1Device> pro1List = Pro1HidTransport.EnumerateDevices();
            PhysicalPro1Device? chosen = pro1List.FirstOrDefault(
                d => string.Equals(d.HidPath, explicitPro1HidPath, StringComparison.OrdinalIgnoreCase));
            if (chosen is null)
            {
                throw new IOException("Selected Switch Pro controller is no longer connected.");
            }
            if (settings.ConnectionMode == ConnectionModePreference.Usb && chosen.Bus != Pro1ConnectionBus.Usb)
            {
                throw new IOException("Selected Switch Pro controller is Bluetooth, not Wired USB.");
            }
            if (settings.ConnectionMode == ConnectionModePreference.Ble && chosen.Bus != Pro1ConnectionBus.Bluetooth)
            {
                throw new IOException("Selected Switch Pro controller is wired, not Bluetooth.");
            }
            return await ConnectPro1Async(chosen, ct).ConfigureAwait(false);
        }

        // Auto prefers wired devices unless the user selected a particular wireless controller.
        if (settings.ConnectionMode == ConnectionModePreference.Usb ||
            (settings.ConnectionMode == ConnectionModePreference.Auto && !(isUserSelectedDevice && explicitBleAddress is not null)))
        {
            PhysicalPro2UsbDevice? pro2Usb = preferredControllerKind is null or ControllerKind.Switch2Pro
                ? Pro2UsbTransport.EnumerateDevices().FirstOrDefault()
                : null;
            if (pro2Usb is not null)
            {
                SetLifecycle(BridgeLifecycleState.Connecting, "Connecting Switch 2 Pro via USB-C...", null);
                var usb = new Pro2UsbTransport(_pro2Parser, _rumbleGain, Log);
                try
                {
                    await usb.ConnectAsync(pro2Usb, ct).ConfigureAwait(false);
                    return usb;
                }
                catch
                {
                    await usb.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            PhysicalPro1Device? pro1Usb = preferredControllerKind is null or ControllerKind.Switch1Pro
                ? Pro1HidTransport.EnumerateDevices().FirstOrDefault(d => d.Bus == Pro1ConnectionBus.Usb)
                : null;
            if (pro1Usb is not null)
            {
                return await ConnectPro1Async(pro1Usb, ct).ConfigureAwait(false);
            }

            if (settings.ConnectionMode == ConnectionModePreference.Usb)
            {
                throw new IOException("No wired Switch 2 Pro or Switch Pro USB-C controller detected.");
            }
        }

        if (preferredControllerKind is ControllerKind.Switch1Pro or ControllerKind.JoyCon2Pair)
        {
            return await DiscoverAndConnectWirelessAsync(ct, preferredControllerKind).ConfigureAwait(false);
        }

        if (explicitBleAddress is null && preferredControllerKind is null)
        {
            var (_, preferredJc2Key) = settings.ResolveInitialWirelessSelection();
            if (preferredJc2Key is not null)
            {
                ulong? prefLeftMac = null;
                ulong? prefRightMac = null;
                if (preferredJc2Key is BridgeSettings.PreferredTargetJoyCon2Pair or BridgeSettings.PreferredTargetJoyCon2Left &&
                    !string.IsNullOrWhiteSpace(settings.LastJoyCon2LeftAddress) &&
                    Pro2BleTransport.TryParseBluetoothAddress(settings.LastJoyCon2LeftAddress, out ulong lm))
                {
                    prefLeftMac = lm;
                }
                if (preferredJc2Key is BridgeSettings.PreferredTargetJoyCon2Pair or BridgeSettings.PreferredTargetJoyCon2Right &&
                    !string.IsNullOrWhiteSpace(settings.LastJoyCon2RightAddress) &&
                    Pro2BleTransport.TryParseBluetoothAddress(settings.LastJoyCon2RightAddress, out ulong rm))
                {
                    prefRightMac = rm;
                }

                if (prefLeftMac.HasValue || prefRightMac.HasValue)
                {
                    try
                    {
                        return await ConnectJoyCon2Async(
                            prefLeftMac,
                            prefRightMac,
                            allowCompanionHotJoin: true,
                            addressesFromFreshScan: false,
                            isRememberedFallback: true,
                            ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not BleScanException && !ct.IsCancellationRequested)
                    {
                        Log($"[JC2] Saved Joy-Con 2 address reconnect failed ({ex.Message}); scanning...");
                    }
                    return await DiscoverAndConnectWirelessAsync(ct).ConfigureAwait(false);
                }
            }
        }

        string? addrStr = explicitBleAddress ?? settings.LastBleAddress;
        bool isRememberedFallback = !isUserSelectedDevice && !addressesFromFreshScan &&
                                    (explicitBleAddress is null ||
                                     string.Equals(explicitBleAddress, settings.LastBleAddress, StringComparison.OrdinalIgnoreCase));
        ulong? parsedAddr = null;
        if (!string.IsNullOrWhiteSpace(addrStr) && Pro2BleTransport.TryParseBluetoothAddress(addrStr, out ulong mac))
        {
            parsedAddr = mac;
        }
        if (isUserSelectedDevice && explicitBleAddress is not null && !parsedAddr.HasValue)
        {
            throw new IOException("Invalid Switch 2 Pro Bluetooth address.");
        }

        if (parsedAddr.HasValue)
        {
            SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting BLE {Pro2BleTransport.FormatBluetoothAddress(parsedAddr.Value)}...", null);
            var directBle = new Pro2BleTransport(_pro2Parser, _rumbleGain, Log);
            try
            {
                await directBle.ConnectAsync(
                    parsedAddr,
                    TimeSpan.FromSeconds(8),
                    ct,
                    skipAdvertisementWait: addressesFromFreshScan && explicitBleAddress is not null,
                    isRememberedFallback: isRememberedFallback).ConfigureAwait(false);
                return directBle;
            }
            catch (Exception ex) when (isRememberedFallback && ex is not BleScanException && !ct.IsCancellationRequested)
            {
                Log($"[BLE] Saved address reconnect failed ({ex.Message}); scanning...");
                await directBle.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                await directBle.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        return await DiscoverAndConnectWirelessAsync(ct, preferredControllerKind).ConfigureAwait(false);
    }

    private async Task<IControllerTransport> DiscoverAndConnectWirelessAsync(
        CancellationToken ct,
        ControllerKind? preferredControllerKind = null)
    {
        var scan = new WirelessScanTarget(preferredControllerKind);
        SetLifecycle(BridgeLifecycleState.Connecting, scan.Status, null, scanTarget: scan);
        TimeSpan scanWindow = TimeSpan.FromSeconds(12);
        using var bleSoftStopCts = new CancellationTokenSource();
        using var btScanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var pro1HidCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int pro1AttemptedConnect = 0;
        bool scanPro1 = preferredControllerKind is null or ControllerKind.Switch1Pro;
        Task<IControllerTransport?> pro1HidTask = scanPro1
            ? Pro1BluetoothConnector.TryConnectAsync(_pro1Parser, _rumbleGain, Log, ct,
                scanWindow, _ => Volatile.Write(ref pro1AttemptedConnect, 1), stopPolling: pro1HidCts.Token)
            : Task.FromResult<IControllerTransport?>(null);
        Task<IReadOnlyList<BleScanCandidate>> bleScanTask = ScanBleAsync(
            scanWindow, ct, stopEarlyOnExactMatch: true,
            softStopToken: bleSoftStopCts.Token, preferredControllerKind: preferredControllerKind);
        Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> classicBtTask = scanPro1
            ? Pro1BluetoothDiscovery.ScanUnpairedPro1Async(scanWindow, btScanCts.Token, Log,
                stopEarlyOnMatch: true, includePairedLiveSync: preferredControllerKind == ControllerKind.Switch1Pro,
                stopEarlyOnRePair: false)
            : Task.FromResult<IReadOnlyList<ClassicBluetoothPro1Candidate>>([]);

        WirelessScanRaceResult race = await AwaitWirelessScanRaceAsync(
            pro1HidTask,
            bleScanTask,
            classicBtTask,
            pro1HidCts,
            bleSoftStopCts,
            btScanCts,
            preferredControllerKind,
            Log,
            ct).ConfigureAwait(false);

        IControllerTransport? wakingPro1Transport = race.WakingPro1Transport;
        try
        {
            ct.ThrowIfCancellationRequested();

            if (wakingPro1Transport is not null)
            {
                if (!wakingPro1Transport.IsConnected)
                {
                    Log("[PRO1] Waking Bluetooth Switch Pro disconnected before bridge could start.");
                    await DisposeUnusedTransportWithoutBluetoothSleepAsync(wakingPro1Transport).ConfigureAwait(false);
                    wakingPro1Transport = null;
                }
                else
                {
                    IControllerTransport winner = wakingPro1Transport;
                    wakingPro1Transport = null;
                    return winner;
                }
            }

            IReadOnlyList<ClassicBluetoothPro1Candidate> btFound = race.ClassicBtCandidates;
            Exception? bleError = race.BleError;

            WirelessScanWinner scanWinner = ResolveWirelessScanWinner(race, preferredControllerKind);
            if (scanWinner == WirelessScanWinner.ClassicPro1 && btFound.Count > 0)
            {
                var candidate = btFound.FirstOrDefault(c => c.CanPairAutomatically) ?? btFound[0];
                return await PairAndConnectPro1Async(candidate, isUserSelectedDevice: false, ct).ConfigureAwait(false);
            }

            if (scanWinner == WirelessScanWinner.Ble)
            {
                // Reset shared stick normalizer if an aborted Pro 1 HID probe touched SPI calibration before BLE won.
                if (Volatile.Read(ref pro1AttemptedConnect) != 0)
                {
                    _stickNormalizer.ResetToDefaults();
                    _pro1Parser.ResetSession();
                }

                var best = race.BleCandidates.First(c => MatchesBleTarget(c, preferredControllerKind));
                if (Pro2ProtocolConstants.IsJoyCon2(best.DeviceKind))
                {
                    var jc2Left = race.BleCandidates.FirstOrDefault(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Left);
                    var jc2Right = race.BleCandidates.FirstOrDefault(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Right);
                    return await ConnectJoyCon2Async(
                        jc2Left?.Address,
                        jc2Right?.Address,
                        allowCompanionHotJoin: true,
                        addressesFromFreshScan: true,
                        isRememberedFallback: false,
                        ct).ConfigureAwait(false);
                }

                SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting BLE {best.FormattedAddress}...", null);
                var scanBle = new Pro2BleTransport(_pro2Parser, _rumbleGain, Log);
                try
                {
                    await scanBle.ConnectAsync(best.Address, TimeSpan.FromSeconds(8), ct, skipAdvertisementWait: true).ConfigureAwait(false);
                    return scanBle;
                }
                catch
                {
                    await scanBle.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            if (bleError is not null)
            {
                ExceptionDispatchInfo.Capture(bleError).Throw();
            }

            throw new ControllerNotFoundException(scan);
        }
        catch
        {
            await DisposeUnusedTransportWithoutBluetoothSleepAsync(wakingPro1Transport).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<IControllerTransport> ConnectJoyCon2Async(
        ulong? leftAddress,
        ulong? rightAddress,
        bool allowCompanionHotJoin,
        bool addressesFromFreshScan,
        bool isRememberedFallback,
        CancellationToken ct)
    {
        string sideTag = leftAddress.HasValue && rightAddress.HasValue
            ? "Joy-Con 2 (L + R)"
            : leftAddress.HasValue
                ? "Joy-Con 2 (L)"
                : rightAddress.HasValue
                    ? "Joy-Con 2 (R)"
                    : "Joy-Con 2";
        WirelessScanTarget? scan = leftAddress is null && rightAddress is null
            ? new WirelessScanTarget(ControllerKind.JoyCon2Pair)
            : null;
        SetLifecycle(BridgeLifecycleState.Connecting, scan?.Status ?? $"Connecting {sideTag}...", null, scanTarget: scan);

        bool mouseEnabled;
        double mouseSens;
        bool singleSideHoriz;
        lock (_snapshotGate)
        {
            mouseEnabled = _joyCon2OpticalMouseEnabled;
            mouseSens = _joyCon2MouseSensitivity;
            singleSideHoriz = _joyCon2SingleSideHorizontal;
        }

        var jc2 = new JoyCon2PairBleTransport(
            deadzonePercent: _deadzonePercent,
            rumbleGain: _rumbleGain,
            opticalMouseEnabled: mouseEnabled,
            opticalMouseSensitivity: mouseSens,
            singleSideHorizontalMode: singleSideHoriz,
            log: Log);
        try
        {
            await jc2.ConnectAsync(
                leftAddress,
                rightAddress,
                TimeSpan.FromSeconds(isRememberedFallback ? 6 : 10),
                ct,
                allowCompanionHotJoin: allowCompanionHotJoin,
                addressesFromFreshScan: addressesFromFreshScan,
                isRememberedFallback: isRememberedFallback).ConfigureAwait(false);
            return jc2;
        }
        catch
        {
            await jc2.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task<IControllerTransport> PairAndConnectPro1Async(
        ClassicBluetoothPro1Candidate candidate,
        bool isUserSelectedDevice,
        CancellationToken ct)
    {
        EnsurePairingAllowed(candidate, isUserSelectedDevice);
        SetLifecycle(BridgeLifecycleState.Connecting, "Pairing Switch Pro (Bluetooth)...", null);
        PhysicalPro1Device paired = await Pro1BluetoothDiscovery.PairAndAwaitHidDeviceAsync(candidate, ct, Log)
            .ConfigureAwait(false);
        return await ConnectPro1Async(paired, ct).ConfigureAwait(false);
    }

    internal static void EnsurePairingAllowed(ClassicBluetoothPro1Candidate candidate, bool isUserSelectedDevice)
    {
        // Discovery can prove that a controller is in SYNC, never that the user chose to erase its pairing.
        if ((candidate.NeedsRePair || candidate.IsPaired) && !isUserSelectedDevice)
        {
            throw new IOException(Pro1RePairSelectionRequiredMessage);
        }
    }

    public enum WirelessScanWinner
    {
        None,
        WakingPro1,
        ClassicPro1,
        Ble
    }

    public readonly record struct WirelessScanRaceResult(
        IControllerTransport? WakingPro1Transport,
        IReadOnlyList<BleScanCandidate> BleCandidates,
        IReadOnlyList<ClassicBluetoothPro1Candidate> ClassicBtCandidates,
        Exception? BleError);

    /// <summary>
    /// Shared winner selection used by both wireless Connect and manual Scan so targeting
    /// Switch 1 Pro consistently prioritizes Switch 1 Pro over faster Switch 2 BLE advertisements.
    /// </summary>
    public static WirelessScanWinner ResolveWirelessScanWinner(
        WirelessScanRaceResult race,
        ControllerKind? preferredControllerKind)
    {
        if (preferredControllerKind is ControllerKind.Switch2Pro or ControllerKind.JoyCon2Pair)
        {
            return race.BleCandidates.Any(c => MatchesBleTarget(c, preferredControllerKind))
                ? WirelessScanWinner.Ble : WirelessScanWinner.None;
        }
        if (race.WakingPro1Transport is { IsConnected: true }) return WirelessScanWinner.WakingPro1;
        if (preferredControllerKind is null && race.BleCandidates.Count > 0) return WirelessScanWinner.Ble;
        return race.ClassicBtCandidates.Count > 0 ? WirelessScanWinner.ClassicPro1 : WirelessScanWinner.None;
    }

    internal static bool MatchesBleTarget(BleScanCandidate candidate, ControllerKind? target) => target switch
    {
        ControllerKind.Switch1Pro => false,
        ControllerKind.Switch2Pro => candidate.DeviceKind == Switch2BleDeviceKind.Switch2Pro,
        ControllerKind.JoyCon2Pair => Pro2ProtocolConstants.IsJoyCon2(candidate.DeviceKind),
        _ => true
    };

    // Each discovery task owns its deadline. A Classic result must not shorten the BLE
    // window, including the companion wait after the first Joy-Con 2 advertisement.
    public static async Task<WirelessScanRaceResult> AwaitWirelessScanRaceAsync(
        Task<IControllerTransport?> pro1HidTask,
        Task<IReadOnlyList<BleScanCandidate>> bleScanTask,
        Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> classicBtTask,
        CancellationTokenSource pro1HidCts,
        CancellationTokenSource bleSoftStopCts,
        CancellationTokenSource btScanCts,
        ControllerKind? preferredControllerKind,
        Action<string>? log,
        CancellationToken ct)
    {
        var remaining = new List<Task> { pro1HidTask, bleScanTask, classicBtTask };
        bool allowPro1 = preferredControllerKind is null or ControllerKind.Switch1Pro;
        while (remaining.Count > 0)
        {
            Task finished = await Task.WhenAny(remaining).ConfigureAwait(false);
            remaining.Remove(finished);
            if (ct.IsCancellationRequested)
            {
                pro1HidCts.Cancel();
                bleSoftStopCts.Cancel();
                btScanCts.Cancel();
                break;
            }

            if (finished == pro1HidTask && allowPro1 && pro1HidTask.IsCompletedSuccessfully &&
                pro1HidTask.Result is { IsConnected: true })
            {
                bleSoftStopCts.Cancel();
                btScanCts.Cancel();
                break;
            }

            if (finished == bleScanTask)
            {
                // A BLE-only failure (unsupported LE or a busy watcher) still permits Classic and HID.
                bool bluetoothUnavailable = bleScanTask.Exception?.GetBaseException() is BleScanException
                {
                    Reason: BleScanFailureReason.NoBluetoothAdapter or BleScanFailureReason.BluetoothRadioOff
                        or BleScanFailureReason.BluetoothDisabledByPolicy
                };
                if (bluetoothUnavailable || (bleScanTask.IsCompletedSuccessfully &&
                    bleScanTask.Result.Any(c => MatchesBleTarget(c, preferredControllerKind))))
                {
                    pro1HidCts.Cancel();
                    btScanCts.Cancel();
                    break;
                }
            }

            // SYNC is only a hint for manual selection. A different paired pad may still wake.
            if (allowPro1 && (preferredControllerKind == ControllerKind.Switch1Pro || bleScanTask.IsCompleted) &&
                classicBtTask.IsCompletedSuccessfully && classicBtTask.Result.Any(c => c.CanPairAutomatically))
            {
                if (preferredControllerKind == ControllerKind.Switch1Pro) bleSoftStopCts.Cancel();
                pro1HidCts.Cancel();
                break;
            }
        }

        // Drain every producer, even if cancellation or a watcher fault races a successful HID open.
        // Only hand out a still-connected transport that matches this request.
        try { await Task.WhenAll(pro1HidTask, bleScanTask, classicBtTask).ConfigureAwait(false); }
        catch { /* individual failures are handled below */ }

        IControllerTransport? waking = pro1HidTask.IsCompletedSuccessfully ? pro1HidTask.Result : null;
        if (ct.IsCancellationRequested)
        {
            await DisposeUnusedTransportWithoutBluetoothSleepAsync(waking).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        if (waking is not null && (!allowPro1 || !waking.IsConnected))
        {
            await DisposeUnusedTransportWithoutBluetoothSleepAsync(waking).ConfigureAwait(false);
            waking = null;
        }

        if (pro1HidTask.IsFaulted) log?.Invoke($"[PRO1] HID discovery failed: {pro1HidTask.Exception!.GetBaseException().Message}");
        if (classicBtTask.IsFaulted) log?.Invoke($"[BT] Discovery failed: {classicBtTask.Exception!.GetBaseException().Message}");
        return new WirelessScanRaceResult(
            waking,
            bleScanTask.IsCompletedSuccessfully ? bleScanTask.Result : [],
            classicBtTask.IsCompletedSuccessfully ? classicBtTask.Result : [],
            bleScanTask.Exception?.GetBaseException());
    }

    private static async Task DisposeUnusedTransportWithoutBluetoothSleepAsync(IControllerTransport? transport)
    {
        if (transport is null) return;
        if (transport is IBluetoothDisconnectPolicy pro1)
        {
            pro1.DisconnectBluetoothOnDispose = false;
        }
        try { await transport.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
    }

    private Task<IControllerTransport> ConnectPro1Async(PhysicalPro1Device device, CancellationToken ct)
    {
        SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting {device.DisplayLabel}...", null);
        return Pro1HidTransport.OpenAsync(device, _pro1Parser, _rumbleGain, Log, ct);
    }

    private void OnPhysicalDisconnected(IControllerTransport sourceTransport, string reason)
    {
        if (_disposed) return;
        Log($"[BRIDGE] Physical controller disconnected: {reason}");
        _ = Task.Run(async () =>
        {
            if (_disposed) return;
            try
            {
                await _opGate.WaitAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            try
            {
                // Ignore stale callbacks if a disconnect/auto-pause already tore down this transport
                // or a newer session has replaced it.
                if (_disposed || !ReferenceEquals(_transport, sourceTransport)) return;
                await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Disconnected, reason, null);
            }
            finally
            {
                try { _opGate.Release(); } catch (ObjectDisposedException) { }
            }
        });
    }

    private void ResetSessionCalibration()
    {
        _stickNormalizer.ResetToDefaults();
        _gyroCalibration.Reset();
        _pro2Parser.ResetSession();
        _pro1Parser.ResetSession();
    }

    private async Task<bool> PauseIfBlockedLockedAsync(bool enabled, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!enabled) return false;

        string? game = await Task.Run(_detectStrictGame, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(game)) return false;

        Log($"[SAFE] {game} is running; skipped attaching virtual controller.");
        if (_transport is not null)
        {
            await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
        }
        SetLifecycle(BridgeLifecycleState.Disconnected, $"Paused for {game}", null, pausedForProcess: game);
        return true;
    }

    private async Task<bool> AttachVirtualOutputLockedAsync(
        IControllerTransport transport,
        VirtualOutputProfile effectiveOutput,
        bool checkAntiCheat,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_disposed || !transport.IsConnected)
        {
            throw new IOException("Controller disconnected before virtual output could attach.");
        }

        var usbip = _usbip ?? throw new InvalidOperationException("USB/IP client is not initialized.");
        BackButtonMapping mapping;
        FaceButtonLayout layout;
        lock (_snapshotGate)
        {
            mapping = _backButtonMapping;
            layout = _faceButtonLayout;
        }

        _autoPause = checkAntiCheat;
        var outputs = new BridgeOutputs(effectiveOutput, usbip, _activeTcpPort, Log);
        _outputs = outputs;
        if (!await outputs.AttachAsync(transport, mapping, layout, CheckBeforeAttachAsync, ct).ConfigureAwait(false))
            return false;
        if (_disposed || !transport.IsConnected)
            throw new IOException("Controller disconnected while attaching virtual output.");
        _activeTcpPort = outputs.Slots[0].Server.Port;
        return true;
    }

    private async Task<bool> CheckBeforeAttachAsync(CancellationToken ct)
    {
        if (await PauseIfBlockedLockedAsync(_autoPause, ct).ConfigureAwait(false)) return true;
        if (_disposed || _transport?.IsConnected != true)
            throw new IOException("Controller disconnected before virtual output could attach.");
        return false;
    }

    private async Task SyncJoyConOutputsAsync(IJoyCon2Pair pair)
    {
        await _opGate.WaitAsync().ConfigureAwait(false);
        using var stop = new CancellationTokenSource();
        Volatile.Write(ref _switchStop, stop);
        try
        {
            if (_disposed || _transport != pair || !pair.IsConnected ||
                Lifecycle != BridgeLifecycleState.Connected || _outputs is not { } outputs ||
                !outputs.Profile.IsSplit()) return;
            try
            {
                if (await outputs.SyncSidesAsync(pair, CheckBeforeAttachAsync, stop.Token).ConfigureAwait(false))
                    SetLifecycle(BridgeLifecycleState.Connected, pair.DeviceDescription, null);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log($"[JC2] Could not update virtual devices: {ex.Message}");
                // A failed companion attachment must not interrupt a working side.
                if (outputs.Slots.Length == 0)
                {
                    await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                    SetLifecycle(BridgeLifecycleState.Error, "Joy-Con output failed", ex.Message);
                }
                else
                {
                    SetLifecycle(BridgeLifecycleState.Connected, pair.DeviceDescription, ex.Message);
                }
            }
        }
        finally
        {
            Volatile.Write(ref _switchStop, null);
            _opGate.Release();
        }
    }

    /// <summary>
    /// Starts the loopback USB/IP server on <paramref name="preferredTcpPort"/> and automatically falls back
    /// to an OS-assigned ephemeral loopback port (0) if the preferred port (e.g. 3240) is already occupied.
    /// </summary>
    public static async Task<(UsbipLocalServer Server, int BoundPort)> StartLocalServerWithFallbackAsync(
        IVirtualControllerDevice virtualDev,
        int preferredTcpPort,
        Action<string>? log = null, bool trace = false)
    {
        var server = new UsbipLocalServer(virtualDev, preferredTcpPort, log, trace);
        try
        {
            server.Start();
            return (server, server.Port);
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse && preferredTcpPort != 0)
        {
            try { await server.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
            log?.Invoke($"[USBIP] TCP port {preferredTcpPort} is already in use; retrying on an ephemeral loopback port...");

            var fallback = new UsbipLocalServer(virtualDev, 0, log, trace);
            try
            {
                fallback.Start();
                return (fallback, fallback.Port);
            }
            catch
            {
                try { await fallback.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
                throw;
            }
        }
        catch
        {
            try { await server.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
            throw;
        }
    }

    private async Task TeardownVirtualSideLockedAsync()
    {
        var outputs = _outputs;
        _outputs = null;
        if (outputs is not null) await outputs.DisposeAsync().ConfigureAwait(false);
    }

    private async Task TeardownLockedAsync(bool disconnectBluetooth)
    {
        if (_transport is JoyCon2PairBleTransport jc2Immediate)
        {
            // Stop OS mouse injection immediately before waiting on USB/IP detach (up to 5s).
            jc2Immediate.ReleaseMouseInputImmediately();
        }
        if (_transport is not null && _transportDisconnectHandler is not null)
        {
            _transport.Disconnected -= _transportDisconnectHandler;
            _transportDisconnectHandler = null;
        }
        if (_transport is IJoyCon2Pair jc2 && _joyCon2MembershipHandler is not null)
        {
            jc2.PairMembershipChanged -= _joyCon2MembershipHandler;
            _joyCon2MembershipHandler = null;
        }

        await TeardownVirtualSideLockedAsync().ConfigureAwait(false);
        _usbip = null;

        if (_transport is not null)
        {
            if (_transport is IBluetoothDisconnectPolicy pro1)
            {
                pro1.DisconnectBluetoothOnDispose = disconnectBluetooth && _transport.IsConnected;
            }
            await _transport.DisposeAsync().ConfigureAwait(false);
            _transport = null;
        }

        ResetSessionCalibration();
    }

    private void SetLifecycle(
        BridgeLifecycleState state,
        string detail,
        string? error,
        BleScanFailureReason? errorReason = null,
        string? pausedForProcess = null,
        WirelessScanTarget? scanTarget = null)
    {
        lock (_snapshotGate)
        {
            _lifecycle = state;
            _statusDetail = detail;
            _scanTarget = scanTarget;
            _errorMessage = error;
            _errorReason = errorReason;
            _pausedForProcess = pausedForProcess;
        }
        StateChanged?.Invoke();
    }

    private void Log(string message) => LogEmitted?.Invoke(message);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        // A simultaneous user disconnect or physical-loss callback can still be queued.
        // Let those waiters drain. The managed gate never exposes its wait handle.
    }
}
