using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro1;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro1;
using Gamepadly.Desktop.Core.VirtualXbox360;
using Gamepadly.Desktop.Windows.Driver;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Windows.Transport;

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
    bool JoyCon2LeftConnected = false,
    bool JoyCon2RightConnected = false,
    BatteryInfo? JoyCon2LeftBattery = null,
    BatteryInfo? JoyCon2RightBattery = null,
    bool JoyCon2MouseActive = false,
    bool JoyCon2SingleSideHorizontalActive = false);

/// <summary>
/// Thread-safe session controller shared by desktop UI hosts to connect, monitor, tune, and cleanly disconnect
/// a physical Switch 2 Pro or Switch 1 Pro controller bridged to a virtual Xbox 360 (045E:028E) or
/// Switch Pro 1 (057E:2009) controller via usbip-win2.
/// </summary>
public sealed class BridgeControllerService : IAsyncDisposable
{
    private const string VirtualBusId = "1-1";

    private readonly SemaphoreSlim _opGate = new(1, 1);
    private readonly object _snapshotGate = new();
    private readonly StickNormalizer _stickNormalizer = new();
    private readonly Pro2GyroCalibration _gyroCalibration = new();
    private readonly Pro2ReportParser _pro2Parser;
    private readonly Pro1ReportParser _pro1Parser;

    private BridgeLifecycleState _lifecycle = BridgeLifecycleState.Disconnected;
    private string _statusDetail = "";
    private string? _errorMessage;
    private BleScanFailureReason? _errorReason;
    private string? _pausedForProcess;
    private bool _driverInstalled;
    private string? _driverVersion;
    private volatile bool _disposed;

    private IControllerTransport? _transport;
    private Action<string>? _transportDisconnectHandler;
    private Action<string?, string?>? _joyCon2MembershipHandler;
    private IVirtualControllerDevice? _virtualDevice;
    private ControllerBridgePipeline? _pipeline;
    private UsbipLocalServer? _server;
    private UsbipWin2Client? _usbip;
    private int? _attachedVhciPort;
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
    {
        _pro2Parser = new Pro2ReportParser(_stickNormalizer, _gyroCalibration);
        _pro1Parser = new Pro1ReportParser(_stickNormalizer, _gyroCalibration);
    }

    /// <summary>
    /// Resolves the safe effective virtual output profile for a physical controller.
    /// Physical Switch 2 Pro, Switch 1 Pro, and Joy-Con 2 all honor the requested output profile
    /// (defaulting to Switch Pro 1), while dev USB/IP simulated Switch 1 Pro inputs pass
    /// <paramref name="allowPro1ToPro1"/> = false to force Xbox 360 and avoid dev-harness loops.
    /// </summary>
    public static VirtualOutputProfile ResolveEffectiveOutputProfile(
        ControllerKind controllerKind,
        VirtualOutputProfile requested,
        bool allowPro1ToPro1 = true)
    {
        VirtualOutputProfile clean = ControllerProfileParser.SanitizeOutputProfile(requested);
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
        UsbipWin2Client? client = UsbipWin2Client.TryLocate();
        _usbip = client;
        bool installed = client is not null;
        string? version = null;
        if (client is not null)
        {
            try
            {
                UsbipCommandResult ver = await client.GetVersionAsync(ct).ConfigureAwait(false);
                version = ver.Success ? ver.StdOut.Trim() : null;
            }
            catch
            {
                version = null;
            }
        }

        lock (_snapshotGate)
        {
            _driverInstalled = installed;
            _driverVersion = version;
        }

        StateChanged?.Invoke();
    }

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

        ControllerBridgePipeline? activePipeline = _pipeline;
        activePipeline?.SetBackButtonMapping(clean);
    }

    public void ApplyFaceButtonLayout(FaceButtonLayout layout)
    {
        FaceButtonLayout clean = ControllerProfileParser.SanitizeFaceButtonLayout(layout);
        lock (_snapshotGate)
        {
            _faceButtonLayout = clean;
        }

        ControllerBridgePipeline? activePipeline = _pipeline;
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

    public Task<IReadOnlyList<BleScanCandidate>> ScanBleAsync(
        TimeSpan duration,
        CancellationToken ct = default,
        bool stopEarlyOnExactMatch = false,
        Action<BleScanCandidate>? onCandidateFound = null,
        CancellationToken softStopToken = default) =>
        Pro2BleTransport.ScanAsync(duration, Log, ct, stopEarlyOnExactMatch, onCandidateFound: onCandidateFound, softStopToken: softStopToken);

    public Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> ScanUnpairedPro1BluetoothAsync(
        TimeSpan duration,
        CancellationToken ct = default,
        bool stopEarlyOnMatch = false) =>
        Pro1BluetoothDiscovery.ScanUnpairedPro1Async(duration, ct, Log, stopEarlyOnMatch);

    public IReadOnlyList<PhysicalPro2UsbDevice> GetConnectedUsbDevices() =>
        Pro2UsbTransport.EnumerateDevices();

    public IReadOnlyList<PhysicalPro1Device> GetConnectedPro1Devices() =>
        Pro1HidTransport.EnumerateDevices();

    public async Task ConnectAsync(
        BridgeSettings settings,
        string? explicitBleAddress = null,
        CancellationToken ct = default,
        string? explicitPro1HidPath = null,
        bool allowPro1ToPro1 = true,
        ClassicBluetoothPro1Candidate? explicitUnpairedPro1 = null,
        JoyCon2ConnectTarget? explicitJoyCon2 = null,
        bool addressesFromFreshScan = false,
        ControllerKind? preferredControllerKind = null)
    {
        BridgeSettings clean = settings.Sanitize();
        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_lifecycle is BridgeLifecycleState.Connected or BridgeLifecycleState.Connecting)
            {
                return;
            }

            SetLifecycle(BridgeLifecycleState.Connecting, "Checking virtual USB driver...", null, pausedForProcess: null);

            // Prevent hot-plugging a virtual USB controller while a strict anti-cheat game is already running.
            if (clean.AntiCheatAutoPause)
            {
                string? activeAntiCheat = await Task.Run(EnvironmentGuard.DetectStrictAntiCheatGame, ct)
                    .ConfigureAwait(false);
                if (!string.IsNullOrEmpty(activeAntiCheat))
                {
                    Log($"[SAFE] {activeAntiCheat} is running; skipped attaching virtual controller.");
                    SetLifecycle(
                        BridgeLifecycleState.Disconnected,
                        $"Paused for {activeAntiCheat}",
                        null,
                        pausedForProcess: activeAntiCheat);
                    return;
                }
            }

            UsbipWin2Client? usbip = UsbipWin2Client.TryLocate();
            _usbip = usbip;
            if (usbip is null)
            {
                lock (_snapshotGate) _driverInstalled = false;
                SetLifecycle(BridgeLifecycleState.Error, "Driver missing", "usbip-win2 driver is not installed.");
                return;
            }

            lock (_snapshotGate) _driverInstalled = true;
            ResetSessionCalibration();
            ApplyTuning(clean.StickDeadzonePercent, clean.RumbleGain);
            ApplyJoyCon2Options(clean.JoyCon2OpticalMouseEnabled, clean.JoyCon2MouseSensitivity, clean.JoyCon2SingleSideHorizontal);
            ApplyBackButtonMapping(clean.GetBackButtonMapping());
            ApplyFaceButtonLayout(clean.FaceButtonLayout);
            _activeTcpPort = clean.UsbipTcpPort;

            try
            {
                IControllerTransport transport = await ConnectPhysicalTransportAsync(
                    clean,
                    explicitBleAddress,
                    explicitPro1HidPath,
                    explicitUnpairedPro1,
                    explicitJoyCon2,
                    addressesFromFreshScan,
                    preferredControllerKind,
                    ct).ConfigureAwait(false);
                _transport = transport;
                Action<string> disconnectHandler = reason => OnPhysicalDisconnected(transport, reason);
                _transportDisconnectHandler = disconnectHandler;
                transport.Disconnected += disconnectHandler;
                if (!transport.IsConnected)
                {
                    throw new IOException("Physical controller disconnected before virtual bridge could attach.");
                }
                if (transport is JoyCon2PairBleTransport jc2Transport)
                {
                    Action<string?, string?> membershipHandler = (lAddr, rAddr) =>
                    {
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
                    clean.OutputProfile,
                    allowLoopOutput);

                string targetVirtualName = effectiveOutput == VirtualOutputProfile.Xbox360
                    ? "Xbox 360"
                    : "Switch Pro";
                SetLifecycle(BridgeLifecycleState.Connecting, $"Attaching virtual {targetVirtualName}...", null);

                await AttachVirtualOutputLockedAsync(transport, effectiveOutput, ct).ConfigureAwait(false);
                if (!transport.IsConnected)
                {
                    throw new IOException("Physical controller disconnected while attaching virtual output.");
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
            catch (OperationCanceledException)
            {
                await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Disconnected, "Cancelled", null);
            }
            catch (Exception ex)
            {
                Log($"[ERROR] {ex.Message}");
                await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                BleScanFailureReason? reason = ex is BleScanException bleEx ? bleEx.Reason : null;
                SetLifecycle(BridgeLifecycleState.Error, "Connection failed", ex.Message, reason);
            }
        }
        finally
        {
            _opGate.Release();
        }
    }

    /// <summary>
    /// Hot-swaps the virtual USB output device (Xbox 360 <-> Switch Pro) without dropping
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
        try
        {
            if (_disposed || _lifecycle != BridgeLifecycleState.Connected || _transport is null || _usbip is null)
            {
                return false;
            }

            bool allowLoopOutput = allowPro1ToPro1 &&
                                   !(_transport is Pro1HidTransport pro1 && pro1.IsDevVirtualUsbip);
            VirtualOutputProfile effectiveOutput = ResolveEffectiveOutputProfile(
                _transport.ControllerKind,
                requestedProfile,
                allowLoopOutput);

            if (_virtualDevice?.OutputProfile == effectiveOutput)
            {
                return true;
            }

            if (checkAntiCheat)
            {
                string? activeAntiCheat = await Task.Run(EnvironmentGuard.DetectStrictAntiCheatGame, ct)
                    .ConfigureAwait(false);
                if (!string.IsNullOrEmpty(activeAntiCheat))
                {
                    Log($"[SAFE] {activeAntiCheat} is running; releasing virtual controller instead of switching output.");
                    await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                    SetLifecycle(
                        BridgeLifecycleState.Disconnected,
                        $"Paused for {activeAntiCheat}",
                        null,
                        pausedForProcess: activeAntiCheat);
                    return false;
                }
            }

            if (!_transport.IsConnected)
            {
                await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Disconnected, "Disconnected", null);
                return false;
            }

            VirtualOutputProfile? previousOutput = _virtualDevice?.OutputProfile;
            string targetVirtualName = effectiveOutput == VirtualOutputProfile.Xbox360
                ? "Xbox 360"
                : "Switch Pro";

            try
            {
                await TeardownVirtualSideLockedAsync().ConfigureAwait(false);

                if (_disposed || _transport is null || !_transport.IsConnected)
                {
                    await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                    SetLifecycle(BridgeLifecycleState.Disconnected, "Disconnected", null);
                    return false;
                }

                await AttachVirtualOutputLockedAsync(_transport, effectiveOutput, ct).ConfigureAwait(false);
                if (_disposed || _transport is null || !_transport.IsConnected)
                {
                    await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                    SetLifecycle(BridgeLifecycleState.Disconnected, "Disconnected", null);
                    return false;
                }
                Log($"[BRIDGE] Switched virtual output to {targetVirtualName} without disconnecting physical controller.");
                SetLifecycle(BridgeLifecycleState.Connected, _transport.DeviceDescription, null, pausedForProcess: null);
                return true;
            }
            catch (OperationCanceledException)
            {
                await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Disconnected, "Disconnected", null);
                return false;
            }
            catch (Exception ex)
            {
                Log($"[ERROR] Output switch failed: {ex.Message}");
                await TeardownVirtualSideLockedAsync().ConfigureAwait(false);

                if (!_disposed && _transport is not null && _transport.IsConnected && previousOutput.HasValue)
                {
                    try
                    {
                        using var restoreCts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                        await AttachVirtualOutputLockedAsync(_transport, previousOutput.Value, restoreCts.Token).ConfigureAwait(false);
                        string prevName = previousOutput.Value == VirtualOutputProfile.Xbox360 ? "Xbox 360" : "Switch Pro";
                        Log($"[BRIDGE] Restored previous {prevName} virtual output while keeping physical controller connected.");
                        SetLifecycle(BridgeLifecycleState.Connected, _transport.DeviceDescription, null, pausedForProcess: null);
                        return false;
                    }
                    catch (Exception restoreEx)
                    {
                        Log($"[ERROR] Failed to restore previous virtual output: {restoreEx.Message}");
                    }
                }

                await TeardownLockedAsync(disconnectBluetooth: false).ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Error, "Output switch failed", ex.Message);
                return false;
            }
        }
        finally
        {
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
            : await Task.Run(EnvironmentGuard.DetectStrictAntiCheatGame).ConfigureAwait(false);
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
        await _opGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_lifecycle == BridgeLifecycleState.Disconnected && _transport is null && _server is null)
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
        IVirtualControllerDevice? vd = _virtualDevice;
        ControllerBridgePipeline? pipe = _pipeline;
        UsbipLocalServer? srv = _server;

        BridgeLifecycleState lifecycle;
        string detail;
        string? error;
        BleScanFailureReason? errorReason;
        string? pausedForProcess;
        bool driverInstalled;
        string? driverVersion;
        lock (_snapshotGate)
        {
            lifecycle = _lifecycle;
            detail = _statusDetail;
            error = _errorMessage;
            errorReason = _errorReason;
            pausedForProcess = _pausedForProcess;
            driverInstalled = _driverInstalled;
            driverVersion = _driverVersion;
        }

        var jc2Snap = tr as JoyCon2PairBleTransport;
        return new BridgeStatusSnapshot(
            Lifecycle: lifecycle,
            StatusDetail: detail,
            ErrorMessage: error,
            DriverInstalled: driverInstalled,
            DriverVersion: driverVersion,
            TransportName: tr?.TransportName,
            DeviceDescription: tr?.DeviceDescription,
            VirtualHostAttached: srv?.IsHostAttached ?? false,
            VirtualVhciPort: _attachedVhciPort,
            VirtualReportMode: vd?.StatusCode ?? 0x3F,
            ImuEnabled: vd?.ImuEnabled ?? false,
            PlayerLedMask: vd?.PlayerLedMask ?? 0x01,
            InputRateHz: tr?.InputRateHz ?? 0.0,
            TranslatedRumbles: pipe?.TranslatedRumbles ?? 0,
            LatestState: pipe?.LatestState ?? ControllerState.Neutral(),
            ErrorReason: errorReason,
            ActiveControllerKind: tr?.ControllerKind,
            ActiveOutputProfile: vd?.OutputProfile,
            ActivePro1Bus: (tr as Pro1HidTransport)?.Bus,
            PausedForProcess: pausedForProcess,
            IsDevVirtualUsbip: (tr as Pro1HidTransport)?.IsDevVirtualUsbip ?? false,
            JoyCon2LeftConnected: jc2Snap?.LeftConnected ?? false,
            JoyCon2RightConnected: jc2Snap?.RightConnected ?? false,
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
        CancellationToken ct)
    {
        // 0. Explicit unpaired Classic Bluetooth Switch 1 Pro selection (pair + await HID + connect)
        if (explicitUnpairedPro1 is not null)
        {
            if (settings.ConnectionMode == ConnectionModePreference.Usb)
            {
                throw new IOException("Selected Switch Pro controller is Bluetooth, not Wired USB.");
            }
            return await PairAndConnectPro1Async(explicitUnpairedPro1, ct).ConfigureAwait(false);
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

            bool allowFallbackScan = ShouldFallbackToWirelessScanOnJoyCon2Failure(
                settings,
                explicitJoyCon2,
                addressesFromFreshScan);
            TimeSpan connectTimeout = allowFallbackScan
                ? TimeSpan.FromSeconds(6)
                : TimeSpan.FromSeconds(10);

            try
            {
                return await ConnectJoyCon2Async(
                    leftMac,
                    rightMac,
                    connectTimeout,
                    explicitJoyCon2.AllowCompanionHotJoin,
                    addressesFromFreshScan: addressesFromFreshScan,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (allowFallbackScan && ex is not BleScanException && !ct.IsCancellationRequested)
            {
                Log($"[JC2] Saved Joy-Con 2 address reconnect failed ({ex.Message}); checking paired controllers & scanning...");
                IControllerTransport? pro1BtFallback = await TryConnectAvailableBluetoothPro1Async(ct).ConfigureAwait(false);
                if (pro1BtFallback is not null)
                {
                    return pro1BtFallback;
                }

                return await DiscoverAndConnectWirelessAsync(ct).ConfigureAwait(false);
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
            return await ConnectPro1Async(chosen, ct).ConfigureAwait(false);
        }

        // 2. Wired USB-C discovery (always checked in Usb and Auto modes, even when a BLE address is remembered)
        if (settings.ConnectionMode is ConnectionModePreference.Auto or ConnectionModePreference.Usb)
        {
            if (preferredControllerKind == ControllerKind.Switch1Pro)
            {
                IReadOnlyList<PhysicalPro1Device> preferredPro1Usb = Pro1HidTransport.EnumerateDevices()
                    .Where(d => d.Bus == Pro1ConnectionBus.Usb)
                    .ToArray();
                if (preferredPro1Usb.Count > 0)
                {
                    return await ConnectPro1Async(preferredPro1Usb[0], ct).ConfigureAwait(false);
                }
            }

            IReadOnlyList<PhysicalPro2UsbDevice> pro2UsbList = Pro2UsbTransport.EnumerateDevices();
            if (pro2UsbList.Count > 0)
            {
                SetLifecycle(BridgeLifecycleState.Connecting, "Connecting Switch 2 Pro via USB-C...", null);
                var usb = new Pro2UsbTransport(_pro2Parser, _rumbleGain, Log);
                try
                {
                    await usb.ConnectAsync(pro2UsbList[0], ct).ConfigureAwait(false);
                    return usb;
                }
                catch
                {
                    await usb.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            IReadOnlyList<PhysicalPro1Device> pro1UsbList = Pro1HidTransport.EnumerateDevices()
                .Where(d => d.Bus == Pro1ConnectionBus.Usb)
                .ToArray();
            if (pro1UsbList.Count > 0)
            {
                return await ConnectPro1Async(pro1UsbList[0], ct).ConfigureAwait(false);
            }

            if (settings.ConnectionMode == ConnectionModePreference.Usb)
            {
                throw new IOException("No wired Switch 2 Pro or Switch Pro USB-C controller detected.");
            }
        }

        // 2b. When user explicitly targeted Switch 1 Pro (e.g. selected the Switch Pro card in Auto mode),
        // check paired Bluetooth Switch 1 Pro immediately and skip the 4s remembered Switch 2 BLE wait.
        if (explicitBleAddress is null && preferredControllerKind == ControllerKind.Switch1Pro)
        {
            IControllerTransport? pro1BtImmediate = await TryConnectAvailableBluetoothPro1Async(ct).ConfigureAwait(false);
            if (pro1BtImmediate is not null)
            {
                return pro1BtImmediate;
            }

            return await DiscoverAndConnectWirelessAsync(ct, preferredControllerKind).ConfigureAwait(false);
        }

        // 3. Wireless discovery: explicit or remembered preferred Switch 2 device first, then paired Switch 1 Pro BT, then wireless scan
        if (explicitBleAddress is null)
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
                            TimeSpan.FromSeconds(6),
                            allowCompanionHotJoin: true,
                            addressesFromFreshScan: false,
                            ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not BleScanException && !ct.IsCancellationRequested)
                    {
                        Log($"[JC2] Saved Joy-Con 2 address reconnect failed ({ex.Message}); checking paired controllers & scanning...");
                    }

                    IControllerTransport? fallbackPro1Bt = await TryConnectAvailableBluetoothPro1Async(ct).ConfigureAwait(false);
                    if (fallbackPro1Bt is not null)
                    {
                        return fallbackPro1Bt;
                    }

                    return await DiscoverAndConnectWirelessAsync(ct).ConfigureAwait(false);
                }
            }
        }

        string? addrStr = explicitBleAddress ?? settings.LastBleAddress;
        bool isRememberedFallback = explicitBleAddress is null ||
                                    string.Equals(explicitBleAddress, settings.LastBleAddress, StringComparison.OrdinalIgnoreCase);
        ulong? parsedAddr = null;
        if (!string.IsNullOrWhiteSpace(addrStr) && Pro2BleTransport.TryParseBluetoothAddress(addrStr, out ulong mac))
        {
            parsedAddr = mac;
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
                    skipAdvertisementWait: addressesFromFreshScan && explicitBleAddress is not null).ConfigureAwait(false);
                return directBle;
            }
            catch (Exception ex) when (isRememberedFallback && ex is not BleScanException && !ct.IsCancellationRequested)
            {
                Log($"[BLE] Saved address reconnect failed ({ex.Message}); checking paired Switch Pro & scanning...");
                await directBle.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                await directBle.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        if (isRememberedFallback)
        {
            IControllerTransport? pro1Bt = await TryConnectAvailableBluetoothPro1Async(ct).ConfigureAwait(false);
            if (pro1Bt is not null)
            {
                return pro1Bt;
            }
        }

        return await DiscoverAndConnectWirelessAsync(ct).ConfigureAwait(false);
    }

    private async Task<IControllerTransport?> TryConnectAvailableBluetoothPro1Async(CancellationToken ct)
    {
        IReadOnlyList<PhysicalPro1Device> pro1BtList = Pro1HidTransport.EnumerateDevices()
            .Where(d => d.Bus == Pro1ConnectionBus.Bluetooth)
            .ToArray();
        foreach (PhysicalPro1Device candidate in pro1BtList)
        {
            try
            {
                return await ConnectPro1Async(candidate, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log($"[PRO1] Skipping unreachable Bluetooth HID candidate {candidate.DisplayLabel}: {ex.Message}");
            }
        }
        return null;
    }

    private async Task<IControllerTransport?> WaitForAvailableBluetoothPro1Async(
        TimeSpan duration,
        Action onConnectAttempted,
        CancellationToken ct)
    {
        var failedBleHidPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var classicRetryAfterTicks = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long backoffTicks = (long)(System.Diagnostics.Stopwatch.Frequency * 2.0);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        while (!ct.IsCancellationRequested && sw.Elapsed < duration)
        {
            IReadOnlyList<PhysicalPro1Device> pro1BtList = Pro1HidTransport.EnumerateDevices()
                .Where(d => d.Bus == Pro1ConnectionBus.Bluetooth)
                .ToArray();

            long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (PhysicalPro1Device candidate in pro1BtList)
            {
                if (ct.IsCancellationRequested) return null;
                if (candidate.IsBleHid && failedBleHidPaths.Contains(candidate.HidPath))
                {
                    continue;
                }
                if (!candidate.IsBleHid &&
                    classicRetryAfterTicks.TryGetValue(candidate.HidPath, out long retryAfter) &&
                    nowTicks < retryAfter)
                {
                    continue;
                }

                onConnectAttempted();
                try
                {
                    IControllerTransport connected = await ConnectPro1Async(candidate, ct, updateStatus: false).ConfigureAwait(false);
                    SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting {candidate.DisplayLabel}...", null);
                    return connected;
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
                catch (Exception ex)
                {
                    if (candidate.IsBleHid)
                    {
                        failedBleHidPaths.Add(candidate.HidPath);
                    }
                    else
                    {
                        classicRetryAfterTicks[candidate.HidPath] = System.Diagnostics.Stopwatch.GetTimestamp() + backoffTicks;
                    }
                    Log($"[PRO1] Waiting for Bluetooth HID candidate {candidate.DisplayLabel}: {ex.Message}");
                }
            }

            try
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        return null;
    }

    private async Task<IControllerTransport> DiscoverAndConnectWirelessAsync(
        CancellationToken ct,
        ControllerKind? preferredControllerKind = null)
    {
        SetLifecycle(BridgeLifecycleState.Connecting, "Scanning for Switch Pro / Joy-Con 2...", null);
        TimeSpan scanWindow = TimeSpan.FromSeconds(12);
        using var bleSoftStopCts = new CancellationTokenSource();
        using var btScanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var pro1HidCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int bleHeardCount = 0;
        int pro1AttemptedConnect = 0;

        Task<IControllerTransport?> pro1HidTask = WaitForAvailableBluetoothPro1Async(
            scanWindow,
            () => Volatile.Write(ref pro1AttemptedConnect, 1),
            pro1HidCts.Token);
        Task<IReadOnlyList<BleScanCandidate>> bleScanTask = Pro2BleTransport.ScanAsync(
            scanWindow,
            Log,
            ct,
            stopEarlyOnExactMatch: true,
            onCandidateFound: _ => Interlocked.Increment(ref bleHeardCount),
            softStopToken: bleSoftStopCts.Token);
        Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> classicBtTask = Pro1BluetoothDiscovery.ScanUnpairedPro1Async(
            scanWindow,
            btScanCts.Token,
            Log,
            stopEarlyOnMatch: true);

        WirelessScanRaceResult race = await AwaitWirelessScanRaceAsync(
            pro1HidTask,
            bleScanTask,
            classicBtTask,
            pro1HidCts,
            bleSoftStopCts,
            btScanCts,
            preferredControllerKind,
            () => Volatile.Read(ref bleHeardCount) > 0,
            pro1PriorityGrace: TimeSpan.FromSeconds(4),
            blePriorityGrace: TimeSpan.FromSeconds(3),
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

            IReadOnlyList<BleScanCandidate> bleFound = race.BleCandidates;
            IReadOnlyList<ClassicBluetoothPro1Candidate> btFound = race.ClassicBtCandidates;
            Exception? bleError = race.BleError;

            WirelessScanWinner scanWinner = ResolveWirelessScanWinner(race, preferredControllerKind);
            if (scanWinner == WirelessScanWinner.ClassicPro1 && btFound.Count > 0)
            {
                return await PairAndConnectPro1Async(btFound[0], ct).ConfigureAwait(false);
            }

            if (bleFound.Count > 0)
            {
                // Reset shared stick normalizer if an aborted Pro 1 HID probe touched SPI calibration before BLE won.
                if (Volatile.Read(ref pro1AttemptedConnect) != 0)
                {
                    _stickNormalizer.ResetToDefaults();
                    _pro1Parser.ResetSession();
                }

                BleScanCandidate? jc2Left = bleFound.FirstOrDefault(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Left);
                BleScanCandidate? jc2Right = bleFound.FirstOrDefault(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Right);

                if (bleFound[0].DeviceKind == Switch2BleDeviceKind.Switch2Pro)
                {
                    BleScanCandidate pro2Cand = bleFound[0];
                    SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting BLE {pro2Cand.FormattedAddress}...", null);
                    var scanBle = new Pro2BleTransport(_pro2Parser, _rumbleGain, Log);
                    try
                    {
                        await scanBle.ConnectAsync(pro2Cand.Address, TimeSpan.FromSeconds(8), ct, skipAdvertisementWait: true).ConfigureAwait(false);
                        return scanBle;
                    }
                    catch
                    {
                        await scanBle.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }
                }

                if (jc2Left is not null || jc2Right is not null)
                {
                    return await ConnectJoyCon2Async(
                        jc2Left?.Address,
                        jc2Right?.Address,
                        TimeSpan.FromSeconds(10),
                        allowCompanionHotJoin: true,
                        addressesFromFreshScan: true,
                        ct).ConfigureAwait(false);
                }

                BleScanCandidate best = bleFound[0];
                SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting BLE {best.FormattedAddress}...", null);
                var fallbackBle = new Pro2BleTransport(_pro2Parser, _rumbleGain, Log);
                try
                {
                    await fallbackBle.ConnectAsync(best.Address, TimeSpan.FromSeconds(8), ct, skipAdvertisementWait: true).ConfigureAwait(false);
                    return fallbackBle;
                }
                catch
                {
                    await fallbackBle.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            if (btFound.Count > 0)
            {
                return await PairAndConnectPro1Async(btFound[0], ct).ConfigureAwait(false);
            }

            if (bleError is not null)
            {
                ExceptionDispatchInfo.Capture(bleError).Throw();
            }

            throw new TimeoutException(
                "No Switch Pro or Joy-Con 2 Bluetooth controller found. Long-press the sync button until the LEDs flash and retry.");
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
        TimeSpan timeout,
        bool allowCompanionHotJoin,
        bool addressesFromFreshScan,
        CancellationToken ct)
    {
        string sideTag = leftAddress.HasValue && rightAddress.HasValue
            ? "Joy-Con 2 (L + R)"
            : leftAddress.HasValue
                ? "Joy-Con 2 (L)"
                : rightAddress.HasValue
                    ? "Joy-Con 2 (R)"
                    : "Joy-Con 2";
        SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting {sideTag}...", null);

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
                timeout,
                ct,
                allowCompanionHotJoin: allowCompanionHotJoin,
                addressesFromFreshScan: addressesFromFreshScan).ConfigureAwait(false);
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
        CancellationToken ct)
    {
        SetLifecycle(BridgeLifecycleState.Connecting, "Pairing Switch Pro (Bluetooth)...", null);
        PhysicalPro1Device paired = await Pro1BluetoothDiscovery.PairAndAwaitHidDeviceAsync(candidate, ct, Log)
            .ConfigureAwait(false);
        return await ConnectPro1Async(paired, ct).ConfigureAwait(false);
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
        if (race.WakingPro1Transport is { IsConnected: true })
        {
            return WirelessScanWinner.WakingPro1;
        }

        if (preferredControllerKind == ControllerKind.Switch1Pro && race.ClassicBtCandidates.Count > 0)
        {
            return WirelessScanWinner.ClassicPro1;
        }

        if (race.BleCandidates.Count > 0)
        {
            return WirelessScanWinner.Ble;
        }

        if (race.ClassicBtCandidates.Count > 0)
        {
            return WirelessScanWinner.ClassicPro1;
        }

        return WirelessScanWinner.None;
    }

    public static async Task<WirelessScanRaceResult> AwaitWirelessScanRaceAsync(
        Task<IControllerTransport?> pro1HidTask,
        Task<IReadOnlyList<BleScanCandidate>> bleScanTask,
        Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> classicBtTask,
        CancellationTokenSource pro1HidCts,
        CancellationTokenSource bleSoftStopCts,
        CancellationTokenSource btScanCts,
        ControllerKind? preferredControllerKind,
        Func<bool> hasBleCandidateBeenHeard,
        TimeSpan pro1PriorityGrace,
        TimeSpan blePriorityGrace,
        Action<string>? log,
        CancellationToken ct)
    {
        var remaining = new List<Task> { pro1HidTask, bleScanTask, classicBtTask };
        bool bleGraceScheduled = false;
        bool pro1GraceScheduled = false;

        while (remaining.Count > 0)
        {
            Task finished = await Task.WhenAny(remaining).ConfigureAwait(false);
            remaining.Remove(finished);

            if (finished == pro1HidTask)
            {
                if (pro1HidTask.IsCompletedSuccessfully && pro1HidTask.Result is { IsConnected: true })
                {
                    bleSoftStopCts.Cancel();
                    btScanCts.Cancel();
                    break;
                }
            }
            else if (finished == bleScanTask)
            {
                if (bleScanTask.IsCanceled)
                {
                    if (ct.IsCancellationRequested)
                    {
                        pro1HidCts.Cancel();
                        btScanCts.Cancel();
                        break;
                    }
                }
                else if (bleScanTask.IsCompletedSuccessfully && bleScanTask.Result.Count > 0)
                {
                    if (preferredControllerKind == ControllerKind.Switch1Pro)
                    {
                        if (!pro1GraceScheduled)
                        {
                            pro1GraceScheduled = true;
                            log?.Invoke("[BRIDGE] Switch 2 BLE found while Switch Pro is targeted; prioritizing Switch Pro briefly...");
                            pro1HidCts.CancelAfter(pro1PriorityGrace);
                            btScanCts.CancelAfter(pro1PriorityGrace);
                        }
                    }
                    else
                    {
                        pro1HidCts.Cancel();
                        btScanCts.Cancel();
                        break;
                    }
                }
                else if (bleScanTask.IsFaulted)
                {
                    bool bleUnsupported = bleScanTask.Exception?.GetBaseException() is BleScanException bEx &&
                                          bEx.Reason == BleScanFailureReason.BluetoothLowEnergyUnsupported;
                    if (!bleUnsupported && preferredControllerKind != ControllerKind.Switch1Pro)
                    {
                        pro1HidCts.Cancel();
                        btScanCts.Cancel();
                        break;
                    }
                }
            }
            else if (finished == classicBtTask)
            {
                if (classicBtTask.IsCompletedSuccessfully && classicBtTask.Result.Count > 0)
                {
                    if (preferredControllerKind == ControllerKind.Switch1Pro)
                    {
                        bleSoftStopCts.Cancel();
                        pro1HidCts.Cancel();
                        break;
                    }
                    else if (!bleGraceScheduled && !hasBleCandidateBeenHeard())
                    {
                        bleGraceScheduled = true;
                        bleSoftStopCts.CancelAfter(blePriorityGrace);
                    }
                }
            }

            if (bleScanTask.IsCompleted && classicBtTask.IsCompleted &&
                !(preferredControllerKind == ControllerKind.Switch1Pro && pro1GraceScheduled))
            {
                pro1HidCts.Cancel();
                break;
            }
        }

        IControllerTransport? wakingPro1Transport = null;
        try
        {
            wakingPro1Transport = await pro1HidTask.ConfigureAwait(false);
        }
        catch { /* cancelled or non-fatal */ }

        IReadOnlyList<BleScanCandidate> bleFound = [];
        Exception? bleError = null;
        try
        {
            bleFound = await bleScanTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            btScanCts.Cancel();
            pro1HidCts.Cancel();
            try { await classicBtTask.ConfigureAwait(false); } catch { /* ignored */ }
            await DisposeUnusedTransportWithoutBluetoothSleepAsync(wakingPro1Transport).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException)
        {
            // Soft-stop cancellation when Switch 1 Pro won the race; not a scan failure.
        }
        catch (Exception ex)
        {
            bleError = ex;
        }

        IReadOnlyList<ClassicBluetoothPro1Candidate> btFound = [];
        try
        {
            btFound = await classicBtTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Stopped early because a waking Switch 1 Pro HID or Switch 2 BLE controller won the race.
        }

        if (wakingPro1Transport is not null && !wakingPro1Transport.IsConnected)
        {
            log?.Invoke("[PRO1] Waking Bluetooth Switch Pro disconnected during scan wind-down; discarding dead transport.");
            await DisposeUnusedTransportWithoutBluetoothSleepAsync(wakingPro1Transport).ConfigureAwait(false);
            wakingPro1Transport = null;
        }

        return new WirelessScanRaceResult(wakingPro1Transport, bleFound, btFound, bleError);
    }

    private static async Task DisposeUnusedTransportWithoutBluetoothSleepAsync(IControllerTransport? transport)
    {
        if (transport is null) return;
        if (transport is Pro1HidTransport pro1)
        {
            pro1.DisconnectBluetoothOnDispose = false;
        }
        try { await transport.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
    }

    private async Task<IControllerTransport> ConnectPro1Async(
        PhysicalPro1Device device,
        CancellationToken ct,
        bool updateStatus = true)
    {
        if (updateStatus)
        {
            SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting {device.DisplayLabel}...", null);
        }
        var pro1 = new Pro1HidTransport(_pro1Parser, _rumbleGain, Log);
        try
        {
            await pro1.ConnectAsync(device, ct).ConfigureAwait(false);
            return pro1;
        }
        catch
        {
            pro1.DisconnectBluetoothOnDispose = false;
            await pro1.DisposeAsync().ConfigureAwait(false);
            throw;
        }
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

    private async Task AttachVirtualOutputLockedAsync(
        IControllerTransport transport,
        VirtualOutputProfile effectiveOutput,
        CancellationToken ct)
    {
        UsbipWin2Client usbip = _usbip ?? throw new InvalidOperationException("USB/IP client is not initialized.");
        string targetVirtualName = effectiveOutput == VirtualOutputProfile.Xbox360
            ? "Xbox 360"
            : "Switch Pro";

        foreach (int stalePort in await usbip.FindAttachedPortsForLocalServerAsync(_activeTcpPort, ct).ConfigureAwait(false))
        {
            await usbip.DetachPortAsync(stalePort, ct).ConfigureAwait(false);
        }

        BackButtonMapping activeBackButtons;
        FaceButtonLayout activeFaceLayout;
        lock (_snapshotGate)
        {
            activeBackButtons = _backButtonMapping;
            activeFaceLayout = _faceButtonLayout;
        }

        IVirtualControllerDevice virtualDev = effectiveOutput == VirtualOutputProfile.Xbox360
            ? new VirtualXbox360Device(busId: VirtualBusId, devNum: 1, faceButtonLayout: activeFaceLayout, log: Log)
            : new VirtualSwitchPro1Device(busId: VirtualBusId, devNum: 1, log: Log);

        var pipeline = new ControllerBridgePipeline(
            transport,
            virtualDev,
            Log,
            activeBackButtons,
            activeFaceLayout);

        _virtualDevice = virtualDev;
        _pipeline = pipeline;

        var (server, boundPort) = await StartLocalServerWithFallbackAsync(virtualDev, _activeTcpPort, Log)
            .ConfigureAwait(false);
        _server = server;
        _activeTcpPort = boundPort;

        var (ok, vhciPort, output) = await usbip.AttachLocalAsync(_activeTcpPort, VirtualBusId, ct)
            .ConfigureAwait(false);
        if (!ok)
        {
            throw new IOException($"Failed to attach virtual {targetVirtualName} via usbip-win2: {output}");
        }

        _attachedVhciPort = vhciPort;
    }

    /// <summary>
    /// Starts the loopback USB/IP server on <paramref name="preferredTcpPort"/> and automatically falls back
    /// to an OS-assigned ephemeral loopback port (0) if the preferred port (e.g. 3240) is already occupied.
    /// </summary>
    public static async Task<(UsbipLocalServer Server, int BoundPort)> StartLocalServerWithFallbackAsync(
        IVirtualControllerDevice virtualDev,
        int preferredTcpPort,
        Action<string>? log = null)
    {
        var server = new UsbipLocalServer(virtualDev, preferredTcpPort, log);
        try
        {
            server.Start();
            return (server, server.Port);
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse && preferredTcpPort != 0)
        {
            try { await server.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
            log?.Invoke($"[USBIP] TCP port {preferredTcpPort} is already in use; retrying on an ephemeral loopback port...");

            var fallback = new UsbipLocalServer(virtualDev, 0, log);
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
        if (_usbip is not null)
        {
            try
            {
                using var detachCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (_attachedVhciPort.HasValue)
                {
                    await _usbip.DetachPortAsync(_attachedVhciPort.Value, detachCts.Token).ConfigureAwait(false);
                }
                else
                {
                    foreach (int p in await _usbip.FindAttachedPortsForLocalServerAsync(_activeTcpPort, detachCts.Token).ConfigureAwait(false))
                    {
                        await _usbip.DetachPortAsync(p, detachCts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"[USBIP] Detach cleanup warning: {ex.Message}");
            }
        }
        _attachedVhciPort = null;

        if (_pipeline is not null)
        {
            await _pipeline.DisposeAsync().ConfigureAwait(false);
            _pipeline = null;
        }

        if (_server is not null)
        {
            await _server.DisposeAsync().ConfigureAwait(false);
            _server = null;
        }

        _virtualDevice?.Dispose();
        _virtualDevice = null;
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
        if (_transport is JoyCon2PairBleTransport jc2 && _joyCon2MembershipHandler is not null)
        {
            jc2.PairMembershipChanged -= _joyCon2MembershipHandler;
            _joyCon2MembershipHandler = null;
        }

        await TeardownVirtualSideLockedAsync().ConfigureAwait(false);

        if (_transport is not null)
        {
            if (!disconnectBluetooth && _transport is Pro1HidTransport pro1)
            {
                pro1.DisconnectBluetoothOnDispose = false;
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
        string? pausedForProcess = null)
    {
        lock (_snapshotGate)
        {
            _lifecycle = state;
            _statusDetail = detail;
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
        _opGate.Dispose();
    }
}
