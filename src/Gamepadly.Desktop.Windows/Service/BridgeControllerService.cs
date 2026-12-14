using System.Runtime.ExceptionServices;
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
    bool IsDevVirtualUsbip = false);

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
    private IVirtualControllerDevice? _virtualDevice;
    private ControllerBridgePipeline? _pipeline;
    private UsbipLocalServer? _server;
    private UsbipWin2Client? _usbip;
    private int? _attachedVhciPort;
    private int _activeTcpPort = UsbipLocalServer.DefaultPort;
    private double _rumbleGain = 1.0;
    private BackButtonMapping _backButtonMapping = BackButtonMapping.None;
    private FaceButtonLayout _faceButtonLayout = FaceButtonLayout.PositionalXbox;

    public event Action? StateChanged;
    public event Action<string>? LogEmitted;
    public event Action<string, string>? BleDeviceConnected;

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
    /// Resolves the safe effective virtual output profile for a physical controller:
    /// Switch 2 Pro supports both Xbox 360 and Switch Pro 1; Switch 1 Pro defaults to Xbox 360
    /// unless Switch 1 -> Switch 1 redirection is explicitly requested.
    /// </summary>
    public static VirtualOutputProfile ResolveEffectiveOutputProfile(
        ControllerKind controllerKind,
        VirtualOutputProfile requested,
        bool allowPro1ToPro1 = false)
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
        _stickNormalizer.Deadzones = dz;
        _rumbleGain = double.IsFinite(rumbleGain) ? Math.Clamp(rumbleGain, 0.0, 2.0) : 1.0;

        IControllerTransport? active = _transport;
        if (active is not null)
        {
            active.RumbleGain = _rumbleGain;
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
        Log("[CAL] Stick center auto-calibration reset.");
    }

    public void RecalibrateGyro()
    {
        _gyroCalibration.Reset();
        Log("[CAL] Gyroscope zero-bias calibration reset; keep controller still for 2s.");
    }

    public Task<IReadOnlyList<BleScanCandidate>> ScanBleAsync(
        TimeSpan duration,
        CancellationToken ct = default,
        bool stopEarlyOnExactMatch = false) =>
        Pro2BleTransport.ScanAsync(duration, Log, ct, stopEarlyOnExactMatch);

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
        bool allowPro1ToPro1 = false,
        ClassicBluetoothPro1Candidate? explicitUnpairedPro1 = null)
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
                    ct).ConfigureAwait(false);
                _transport = transport;
                Action<string> disconnectHandler = reason => OnPhysicalDisconnected(transport, reason);
                _transportDisconnectHandler = disconnectHandler;
                transport.Disconnected += disconnectHandler;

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
                if (transport is Pro2BleTransport ble && !string.IsNullOrEmpty(ble.ConnectedAddress))
                {
                    BleDeviceConnected?.Invoke(ble.ConnectedAddress, ble.ConnectedName ?? "Switch 2 Pro");
                }

                SetLifecycle(BridgeLifecycleState.Connected, transport.DeviceDescription, null, pausedForProcess: null);
            }
            catch (OperationCanceledException)
            {
                await TeardownLockedAsync().ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Disconnected, "Cancelled", null);
            }
            catch (Exception ex)
            {
                Log($"[ERROR] {ex.Message}");
                await TeardownLockedAsync().ConfigureAwait(false);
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
        bool allowPro1ToPro1 = false,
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
                    await TeardownLockedAsync().ConfigureAwait(false);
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
                await TeardownLockedAsync().ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Disconnected, "Disconnected", null);
                return false;
            }

            string targetVirtualName = effectiveOutput == VirtualOutputProfile.Xbox360
                ? "Xbox 360"
                : "Switch Pro";

            try
            {
                await TeardownVirtualSideLockedAsync().ConfigureAwait(false);

                if (_disposed || _transport is null || !_transport.IsConnected)
                {
                    await TeardownLockedAsync().ConfigureAwait(false);
                    SetLifecycle(BridgeLifecycleState.Disconnected, "Disconnected", null);
                    return false;
                }

                await AttachVirtualOutputLockedAsync(_transport, effectiveOutput, ct).ConfigureAwait(false);
                Log($"[BRIDGE] Switched virtual output to {targetVirtualName} without disconnecting physical controller.");
                SetLifecycle(BridgeLifecycleState.Connected, _transport.DeviceDescription, null, pausedForProcess: null);
                return true;
            }
            catch (OperationCanceledException)
            {
                await TeardownLockedAsync().ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Disconnected, "Disconnected", null);
                return false;
            }
            catch (Exception ex)
            {
                Log($"[ERROR] Output switch failed: {ex.Message}");
                await TeardownLockedAsync().ConfigureAwait(false);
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
            await TeardownLockedAsync().ConfigureAwait(false);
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
            IsDevVirtualUsbip: (tr as Pro1HidTransport)?.IsDevVirtualUsbip ?? false);
    }

    private async Task<IControllerTransport> ConnectPhysicalTransportAsync(
        BridgeSettings settings,
        string? explicitBleAddress,
        string? explicitPro1HidPath,
        ClassicBluetoothPro1Candidate? explicitUnpairedPro1,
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

        // 3. Wireless discovery: explicit or remembered Switch 2 Pro BLE first, then paired Switch 1 Pro BT, then BLE scan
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
                await directBle.ConnectAsync(parsedAddr, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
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
            IReadOnlyList<PhysicalPro1Device> pro1BtList = Pro1HidTransport.EnumerateDevices()
                .Where(d => d.Bus == Pro1ConnectionBus.Bluetooth)
                .ToArray();
            if (pro1BtList.Count > 0)
            {
                return await ConnectPro1Async(pro1BtList[0], ct).ConfigureAwait(false);
            }
        }

        return await DiscoverAndConnectWirelessAsync(ct).ConfigureAwait(false);
    }

    private async Task<IControllerTransport> DiscoverAndConnectWirelessAsync(CancellationToken ct)
    {
        SetLifecycle(BridgeLifecycleState.Connecting, "Scanning for Switch 1 / 2 Pro...", null);
        TimeSpan scanWindow = TimeSpan.FromSeconds(10);
        using var bleScanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var btScanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        Task<IReadOnlyList<BleScanCandidate>> bleScanTask = Pro2BleTransport.ScanAsync(
            scanWindow,
            Log,
            bleScanCts.Token,
            stopEarlyOnExactMatch: true);
        Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> classicBtTask = Pro1BluetoothDiscovery.ScanUnpairedPro1Async(
            scanWindow,
            btScanCts.Token,
            Log,
            stopEarlyOnMatch: true);

        Task firstDone = await Task.WhenAny(bleScanTask, classicBtTask).ConfigureAwait(false);
        if (firstDone == bleScanTask)
        {
            if (bleScanTask.IsCompletedSuccessfully && bleScanTask.Result.Count > 0)
            {
                btScanCts.Cancel();
            }
            else if (bleScanTask.IsCanceled)
            {
                btScanCts.Cancel();
            }
            else if (bleScanTask.IsFaulted &&
                     !(bleScanTask.Exception?.GetBaseException() is BleScanException bEx &&
                       bEx.Reason == BleScanFailureReason.BluetoothLowEnergyUnsupported))
            {
                btScanCts.Cancel();
            }
        }
        else if (classicBtTask.IsCompletedSuccessfully && classicBtTask.Result.Count > 0)
        {
            bleScanCts.CancelAfter(TimeSpan.FromMilliseconds(500));
        }

        IReadOnlyList<BleScanCandidate> bleFound = [];
        Exception? bleError = null;
        try
        {
            bleFound = await bleScanTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Stopped early because Classic Bluetooth discovered an unpaired Switch 1 Pro.
        }
        catch (OperationCanceledException)
        {
            btScanCts.Cancel();
            try { await classicBtTask.ConfigureAwait(false); } catch { /* ignored */ }
            throw;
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
            // Stopped early because BLE discovered a Switch 2 Pro.
        }

        ct.ThrowIfCancellationRequested();

        if (bleFound.Count > 0)
        {
            BleScanCandidate best = bleFound[0];
            SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting BLE {best.FormattedAddress}...", null);
            var scanBle = new Pro2BleTransport(_pro2Parser, _rumbleGain, Log);
            try
            {
                await scanBle.ConnectAsync(best.Address, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
                return scanBle;
            }
            catch
            {
                await scanBle.DisposeAsync().ConfigureAwait(false);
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
            "No Switch 1 or Switch 2 Pro Bluetooth controller found. Hold the top sync button until the LEDs flash and retry.");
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

    private async Task<IControllerTransport> ConnectPro1Async(PhysicalPro1Device device, CancellationToken ct)
    {
        SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting {device.DisplayLabel}...", null);
        var pro1 = new Pro1HidTransport(_pro1Parser, _rumbleGain, Log);
        try
        {
            await pro1.ConnectAsync(device, ct).ConfigureAwait(false);
            return pro1;
        }
        catch
        {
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
                await TeardownLockedAsync().ConfigureAwait(false);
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
        _stickNormalizer.ResetAutoCenter();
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
        var server = new UsbipLocalServer(virtualDev, _activeTcpPort, Log);

        _virtualDevice = virtualDev;
        _pipeline = pipeline;
        _server = server;

        server.Start();

        var (ok, vhciPort, output) = await usbip.AttachLocalAsync(_activeTcpPort, VirtualBusId, ct)
            .ConfigureAwait(false);
        if (!ok)
        {
            throw new IOException($"Failed to attach virtual {targetVirtualName} via usbip-win2: {output}");
        }

        _attachedVhciPort = vhciPort;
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

    private async Task TeardownLockedAsync()
    {
        if (_transport is not null && _transportDisconnectHandler is not null)
        {
            _transport.Disconnected -= _transportDisconnectHandler;
            _transportDisconnectHandler = null;
        }

        await TeardownVirtualSideLockedAsync().ConfigureAwait(false);

        if (_transport is not null)
        {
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
