using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro1;
using Gamepadly.Desktop.Windows.Driver;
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
    BleScanFailureReason? ErrorReason = null);

/// <summary>
/// Thread-safe session controller shared by desktop UI hosts to connect, monitor, tune, and cleanly disconnect
/// a physical Switch 2 Pro controller bridged to a virtual Switch Pro 1 controller via usbip-win2.
/// </summary>
public sealed class BridgeControllerService : IAsyncDisposable
{
    private const string VirtualBusId = "1-1";

    private readonly SemaphoreSlim _opGate = new(1, 1);
    private readonly object _snapshotGate = new();
    private readonly StickNormalizer _stickNormalizer = new();
    private readonly Pro2GyroCalibration _gyroCalibration = new();
    private readonly Pro2ReportParser _parser;

    private BridgeLifecycleState _lifecycle = BridgeLifecycleState.Disconnected;
    private string _statusDetail = "";
    private string? _errorMessage;
    private BleScanFailureReason? _errorReason;
    private bool _driverInstalled;
    private string? _driverVersion;
    private volatile bool _disposed;

    private IPro2Transport? _transport;
    private VirtualSwitchPro1Device? _virtualDevice;
    private Switch2ToPro1Pipeline? _pipeline;
    private UsbipLocalServer? _server;
    private UsbipWin2Client? _usbip;
    private int? _attachedVhciPort;
    private int _activeTcpPort = UsbipLocalServer.DefaultPort;
    private double _rumbleGain = 1.0;
    private BackButtonMapping _backButtonMapping = BackButtonMapping.None;

    public event Action? StateChanged;
    public event Action<string>? LogEmitted;
    public event Action<string, string>? BleDeviceConnected;

    public BridgeLifecycleState Lifecycle
    {
        get { lock (_snapshotGate) return _lifecycle; }
    }

    public BridgeControllerService()
    {
        _parser = new Pro2ReportParser(_stickNormalizer, _gyroCalibration);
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

        IPro2Transport? active = _transport;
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

        Switch2ToPro1Pipeline? activePipeline = _pipeline;
        activePipeline?.SetBackButtonMapping(clean);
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

    public IReadOnlyList<PhysicalPro2UsbDevice> GetConnectedUsbDevices() =>
        Pro2UsbTransport.EnumerateDevices();

    public async Task ConnectAsync(BridgeSettings settings, string? explicitBleAddress = null, CancellationToken ct = default)
    {
        BridgeSettings clean = settings.Sanitize();
        await _opGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_lifecycle is BridgeLifecycleState.Connected or BridgeLifecycleState.Connecting)
            {
                return;
            }

            SetLifecycle(BridgeLifecycleState.Connecting, "Checking virtual USB driver...", null);

            UsbipWin2Client? usbip = UsbipWin2Client.TryLocate();
            _usbip = usbip;
            if (usbip is null)
            {
                lock (_snapshotGate) _driverInstalled = false;
                SetLifecycle(BridgeLifecycleState.Error, "Driver missing", "usbip-win2 driver is not installed.");
                return;
            }

            lock (_snapshotGate) _driverInstalled = true;
            ApplyTuning(clean.StickDeadzonePercent, clean.RumbleGain);
            ApplyBackButtonMapping(clean.GetBackButtonMapping());
            _activeTcpPort = clean.UsbipTcpPort;

            try
            {
                IPro2Transport transport = await ConnectPhysicalTransportAsync(clean, explicitBleAddress, ct)
                    .ConfigureAwait(false);
                _transport = transport;
                transport.Disconnected += OnPhysicalDisconnected;

                SetLifecycle(BridgeLifecycleState.Connecting, "Attaching virtual Switch Pro 1...", null);

                foreach (int stalePort in await usbip.FindAttachedPortsForLocalServerAsync(_activeTcpPort, ct).ConfigureAwait(false))
                {
                    await usbip.DetachPortAsync(stalePort, ct).ConfigureAwait(false);
                }

                BackButtonMapping activeBackButtons;
                lock (_snapshotGate) activeBackButtons = _backButtonMapping;
                var virtualDev = new VirtualSwitchPro1Device(busId: VirtualBusId, devNum: 1, log: Log);
                var pipeline = new Switch2ToPro1Pipeline(transport, virtualDev, Log, activeBackButtons);
                var server = new UsbipLocalServer(virtualDev, _activeTcpPort, Log);

                _virtualDevice = virtualDev;
                _pipeline = pipeline;
                _server = server;

                server.Start();

                var (ok, vhciPort, output) = await usbip.AttachLocalAsync(_activeTcpPort, VirtualBusId, ct)
                    .ConfigureAwait(false);
                if (!ok)
                {
                    throw new IOException($"Failed to attach virtual Switch Pro 1 via usbip-win2: {output}");
                }

                _attachedVhciPort = vhciPort;
                if (transport is Pro2BleTransport ble && !string.IsNullOrEmpty(ble.ConnectedAddress))
                {
                    BleDeviceConnected?.Invoke(ble.ConnectedAddress, ble.ConnectedName ?? "Switch 2 Pro");
                }

                SetLifecycle(BridgeLifecycleState.Connected, transport.DeviceDescription, null);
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

    public async Task DisconnectAsync()
    {
        await _opGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_lifecycle == BridgeLifecycleState.Disconnected && _transport is null && _server is null)
            {
                return;
            }

            SetLifecycle(BridgeLifecycleState.Disconnecting, "Disconnecting...", null);
            await TeardownLockedAsync().ConfigureAwait(false);
            SetLifecycle(BridgeLifecycleState.Disconnected, "Disconnected", null);
        }
        finally
        {
            _opGate.Release();
        }
    }

    public BridgeStatusSnapshot GetSnapshot()
    {
        IPro2Transport? tr = _transport;
        VirtualSwitchPro1Device? vd = _virtualDevice;
        Switch2ToPro1Pipeline? pipe = _pipeline;
        UsbipLocalServer? srv = _server;

        BridgeLifecycleState lifecycle;
        string detail;
        string? error;
        BleScanFailureReason? errorReason;
        bool driverInstalled;
        string? driverVersion;
        lock (_snapshotGate)
        {
            lifecycle = _lifecycle;
            detail = _statusDetail;
            error = _errorMessage;
            errorReason = _errorReason;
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
            VirtualReportMode: vd?.ReportMode ?? 0x3F,
            ImuEnabled: vd?.ImuEnabled ?? false,
            PlayerLedMask: vd?.PlayerLedMask ?? 0x01,
            InputRateHz: tr?.InputRateHz ?? 0.0,
            TranslatedRumbles: pipe?.TranslatedRumbles ?? 0,
            LatestState: pipe?.LatestState ?? ControllerState.Neutral(),
            ErrorReason: errorReason);
    }

    private async Task<IPro2Transport> ConnectPhysicalTransportAsync(
        BridgeSettings settings,
        string? explicitBleAddress,
        CancellationToken ct)
    {
        if (settings.ConnectionMode is ConnectionModePreference.Auto or ConnectionModePreference.Usb)
        {
            IReadOnlyList<PhysicalPro2UsbDevice> usbList = Pro2UsbTransport.EnumerateDevices();
            if (usbList.Count > 0)
            {
                SetLifecycle(BridgeLifecycleState.Connecting, "Connecting via USB-C...", null);
                var usb = new Pro2UsbTransport(_parser, _rumbleGain, Log);
                try
                {
                    await usb.ConnectAsync(usbList[0], ct).ConfigureAwait(false);
                    return usb;
                }
                catch
                {
                    await usb.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            if (settings.ConnectionMode == ConnectionModePreference.Usb)
            {
                throw new IOException("No Switch 2 Pro USB-C controller detected.");
            }
        }

        string? addrStr = explicitBleAddress ?? settings.LastBleAddress;
        ulong? parsedAddr = null;
        if (!string.IsNullOrWhiteSpace(addrStr) && Pro2BleTransport.TryParseBluetoothAddress(addrStr, out ulong mac))
        {
            parsedAddr = mac;
        }

        if (parsedAddr.HasValue)
        {
            SetLifecycle(BridgeLifecycleState.Connecting, $"Connecting BLE {Pro2BleTransport.FormatBluetoothAddress(parsedAddr.Value)}...", null);
            var directBle = new Pro2BleTransport(_parser, _rumbleGain, Log);
            try
            {
                await directBle.ConnectAsync(parsedAddr, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
                return directBle;
            }
            catch (Exception ex) when (explicitBleAddress is null && ex is not BleScanException && !ct.IsCancellationRequested)
            {
                Log($"[BLE] Saved address reconnect failed ({ex.Message}); scanning for controller...");
                await directBle.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                await directBle.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        SetLifecycle(BridgeLifecycleState.Connecting, "Scanning BLE for Switch 2 Pro...", null);
        var scanBle = new Pro2BleTransport(_parser, _rumbleGain, Log);
        try
        {
            await scanBle.ConnectAsync(null, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            return scanBle;
        }
        catch
        {
            await scanBle.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private void OnPhysicalDisconnected(string reason)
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
                if (_disposed) return;
                await TeardownLockedAsync().ConfigureAwait(false);
                SetLifecycle(BridgeLifecycleState.Disconnected, reason, null);
            }
            finally
            {
                try { _opGate.Release(); } catch (ObjectDisposedException) { }
            }
        });
    }

    private async Task TeardownLockedAsync()
    {
        if (_transport is not null)
        {
            _transport.Disconnected -= OnPhysicalDisconnected;
        }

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

        if (_transport is not null)
        {
            await _transport.DisposeAsync().ConfigureAwait(false);
            _transport = null;
        }

        _virtualDevice?.Dispose();
        _virtualDevice = null;
    }

    private void SetLifecycle(BridgeLifecycleState state, string detail, string? error, BleScanFailureReason? errorReason = null)
    {
        lock (_snapshotGate)
        {
            _lifecycle = state;
            _statusDetail = detail;
            _errorMessage = error;
            _errorReason = errorReason;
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
