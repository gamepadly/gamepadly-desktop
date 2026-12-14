using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Transport;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace Gamepadly.Desktop.Windows.Transport;

public enum BleScanFailureReason
{
    NoBluetoothAdapter,
    BluetoothLowEnergyUnsupported,
    BluetoothRadioOff,
    BluetoothDisabledByPolicy,
    BluetoothWatcherError
}

public sealed class BleScanException : IOException
{
    public BleScanFailureReason Reason { get; }
    public BluetoothError? NativeError { get; }

    public BleScanException(BleScanFailureReason reason, string message, BluetoothError? nativeError = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Reason = reason;
        NativeError = nativeError;
    }
}

public sealed record BleAdapterStatus(
    bool AdapterPresent,
    bool LowEnergySupported,
    bool CentralRoleSupported,
    bool ExtendedAdvertisingSupported,
    bool? RadioOn,
    string Summary,
    bool ProbeFailed = false,
    bool AccessDenied = false);

public sealed record BleScanCandidate(
    ulong Address,
    string FormattedAddress,
    string Name,
    short Rssi,
    bool HasNintendoCompanyId,
    int Score);

/// <summary>
/// Pure user-mode Windows WinRT Bluetooth LE transport for Nintendo Switch 2 Pro Controller.
/// Uses native Windows BLE GATT APIs without driver replacement or controller Flash writes.
/// </summary>
public sealed class Pro2BleTransport : IPro2Transport
{
    private readonly Pro2ReportParser _parser;
    private readonly Switch1ToPro2RumbleTranslator _pro1RumbleTranslator = new();
    private double _rumbleGain;
    private readonly Action<string> _log;
    private readonly object _gate = new();

    private BluetoothLEDevice? _device;
    private GattSession? _gattSession;
    private BluetoothLEPreferredConnectionParametersRequest? _connParamsRequest;
    private readonly List<GattDeviceService> _services = [];

    private GattCharacteristic? _cmdChar;
    private GattCharacteristic? _ackChar;
    private GattCharacteristic? _fd2Char;
    private GattCharacteristic? _primaryChar;
    private GattCharacteristic? _rumbleChar;

    private TaskCompletionSource<byte[]>? _pendingAck;
    private CancellationTokenSource? _rumbleLoopCts;
    private Task? _rumbleLoopTask;
    private CancellationTokenSource? _watchdogCts;
    private Task? _watchdogTask;
    private readonly SemaphoreSlim _rumbleSignal = new(0, 1);
    private readonly SemaphoreSlim _cmdWriteGate = new(1, 1);

    private byte[]? _pendingRumblePacket;
    private bool _pendingRumbleIsStop;
    private byte _rumbleSeq;
    private long _rumblePacketsSent;

    private long _rateWindowStartTicks;
    private long _rateWindowCount;
    private long _lastFd2Ticks;
    private double _inputRateHz;
    private bool _isConnected;
    private bool _disposed;

    public ControllerKind ControllerKind => ControllerKind.Switch2Pro;
    public ControllerCapabilities Capabilities => ControllerCapabilities.Switch2Pro;
    public string TransportName => "BLE (WinRT)";
    public string DeviceDescription { get; private set; } = "Switch 2 Pro (BLE)";
    public string? ConnectedAddress { get; private set; }
    public string? ConnectedName { get; private set; }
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

    public Pro2BleTransport(Pro2ReportParser parser, double rumbleGain = 1.0, Action<string>? log = null)
    {
        _parser = parser;
        _rumbleGain = double.IsFinite(rumbleGain) ? Math.Clamp(rumbleGain, 0.0, 2.0) : 1.0;
        _log = log ?? (_ => { });
    }

    public static async Task<BleAdapterStatus> ProbeAdapterAsync(CancellationToken ct = default)
    {
        BluetoothAdapter? adapter;
        try
        {
            adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return new BleAdapterStatus(
                AdapterPresent: false,
                LowEnergySupported: false,
                CentralRoleSupported: false,
                ExtendedAdvertisingSupported: false,
                RadioOn: null,
                Summary: $"Bluetooth access denied: {ex.Message}",
                ProbeFailed: true,
                AccessDenied: true);
        }
        catch (Exception ex)
        {
            return new BleAdapterStatus(
                AdapterPresent: false,
                LowEnergySupported: false,
                CentralRoleSupported: false,
                ExtendedAdvertisingSupported: false,
                RadioOn: null,
                Summary: $"Bluetooth adapter probe warning (will try legacy BLE scan): {ex.Message}",
                ProbeFailed: true,
                AccessDenied: false);
        }

        if (adapter is null)
        {
            return new BleAdapterStatus(
                AdapterPresent: false,
                LowEnergySupported: false,
                CentralRoleSupported: false,
                ExtendedAdvertisingSupported: false,
                RadioOn: null,
                Summary: "No Bluetooth adapter detected");
        }

        bool leSupported;
        bool centralSupported;
        try
        {
            leSupported = adapter.IsLowEnergySupported;
            centralSupported = adapter.IsCentralRoleSupported;
        }
        catch (Exception ex)
        {
            return new BleAdapterStatus(
                AdapterPresent: true,
                LowEnergySupported: false,
                CentralRoleSupported: false,
                ExtendedAdvertisingSupported: false,
                RadioOn: null,
                Summary: $"Bluetooth adapter capability query warning (will try legacy BLE scan): {ex.Message}",
                ProbeFailed: true,
                AccessDenied: false);
        }

        bool extAdvSupported = false;
        try
        {
            extAdvSupported = adapter.IsExtendedAdvertisingSupported;
        }
        catch
        {
            extAdvSupported = false;
        }

        bool? radioOn = null;
        string radioStateLabel = "Unknown";
        try
        {
            Radio? radio = await adapter.GetRadioAsync().AsTask(ct).ConfigureAwait(false);
            if (radio is not null)
            {
                radioStateLabel = radio.State.ToString();
                radioOn = radio.State switch
                {
                    RadioState.On => true,
                    RadioState.Off or RadioState.Disabled => false,
                    _ => null
                };
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Radio query may be unavailable on some drivers/permissions even when BLE scan works.
        }

        return new BleAdapterStatus(
            AdapterPresent: true,
            LowEnergySupported: leSupported,
            CentralRoleSupported: centralSupported,
            ExtendedAdvertisingSupported: extAdvSupported,
            RadioOn: radioOn,
            Summary: $"BLE={leSupported}, Central={centralSupported}, ExtendedAdv={extAdvSupported}, Radio={radioStateLabel}");
    }

    public static void EnsureAdapterReadyForScan(BleAdapterStatus status)
    {
        if (status.AccessDenied)
        {
            throw new BleScanException(
                BleScanFailureReason.BluetoothDisabledByPolicy,
                "Bluetooth access is blocked by Windows privacy or system policy.");
        }

        // If probing failed transiently (e.g. Bluetooth service restarting), do not hard-block;
        // let the BLE watcher attempt a legacy scan and surface any real watcher error.
        if (status.ProbeFailed)
        {
            return;
        }

        if (!status.AdapterPresent)
        {
            throw new BleScanException(
                BleScanFailureReason.NoBluetoothAdapter,
                "No Bluetooth adapter detected. Turn on Bluetooth, plug in a Bluetooth LE adapter, or connect via USB-C.");
        }

        // Check radio power before capability flags because some Bluetooth drivers report
        // BLE capability flags as false while the radio is turned off.
        if (status.RadioOn == false)
        {
            throw new BleScanException(
                BleScanFailureReason.BluetoothRadioOff,
                "Windows Bluetooth is turned off. Enable Bluetooth in Windows Settings and retry.");
        }

        if (!status.LowEnergySupported || !status.CentralRoleSupported)
        {
            throw new BleScanException(
                BleScanFailureReason.BluetoothLowEnergyUnsupported,
                "This Bluetooth adapter does not support Bluetooth LE (BLE) scanning. Use a BLE-capable adapter or connect via USB-C.");
        }
    }

    public static bool ShouldFallbackFromExtendedAdvertising(BluetoothError error) =>
        error is BluetoothError.NotSupported or BluetoothError.TransportNotSupported or BluetoothError.OtherError;

    public static BleScanFailureReason ClassifyWatcherStoppedError(BluetoothError error) =>
        error switch
        {
            BluetoothError.RadioNotAvailable or BluetoothError.DisabledByUser => BleScanFailureReason.BluetoothRadioOff,
            BluetoothError.DisabledByPolicy or BluetoothError.ConsentRequired => BleScanFailureReason.BluetoothDisabledByPolicy,
            BluetoothError.NotSupported or BluetoothError.TransportNotSupported => BleScanFailureReason.BluetoothLowEnergyUnsupported,
            _ => BleScanFailureReason.BluetoothWatcherError
        };

    public static BleScanException CreateWatcherStoppedException(BluetoothError error)
    {
        BleScanFailureReason reason = ClassifyWatcherStoppedError(error);
        string message = reason switch
        {
            BleScanFailureReason.BluetoothRadioOff =>
                $"Windows Bluetooth is turned off or unavailable ({error}). Enable Bluetooth in Windows Settings and retry.",
            BleScanFailureReason.BluetoothDisabledByPolicy =>
                $"Bluetooth scanning is blocked by Windows privacy or system policy ({error}).",
            BleScanFailureReason.BluetoothLowEnergyUnsupported =>
                $"This Bluetooth adapter or driver does not support BLE scanning ({error}). Update the Bluetooth driver or connect via USB-C.",
            _ =>
                $"Bluetooth LE scan stopped unexpectedly ({error}). Check your Bluetooth adapter or retry."
        };
        return new BleScanException(reason, message, error);
    }

    public static async Task<IReadOnlyList<BleScanCandidate>> ScanAsync(
        TimeSpan duration,
        Action<string>? log = null,
        CancellationToken ct = default,
        bool stopEarlyOnExactMatch = false)
    {
        log ??= _ => { };
        BleAdapterStatus adapterStatus = await ProbeAdapterAsync(ct).ConfigureAwait(false);
        log($"[BLE] Adapter: {adapterStatus.Summary}");
        EnsureAdapterReadyForScan(adapterStatus);

        return await ScanWithFallbackAsync(
            duration,
            adapterStatus.ExtendedAdvertisingSupported,
            log,
            ct,
            stopEarlyOnExactMatch).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<BleScanCandidate>> ScanWithFallbackAsync(
        TimeSpan duration,
        bool preferExtendedAdvertising,
        Action<string> log,
        CancellationToken ct,
        bool stopEarlyOnExactMatch)
    {
        bool allowExtended = preferExtendedAdvertising;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                return await RunScanPassAsync(duration, allowExtended, log, ct, stopEarlyOnExactMatch)
                    .ConfigureAwait(false);
            }
            catch (BleScanException ex) when (
                allowExtended &&
                attempt == 0 &&
                ex.NativeError.HasValue &&
                ShouldFallbackFromExtendedAdvertising(ex.NativeError.Value))
            {
                log($"[BLE] Extended advertising scan failed ({ex.NativeError.Value}); retrying with legacy BLE scan...");
                allowExtended = false;
            }
            catch (Exception ex) when (
                allowExtended &&
                attempt == 0 &&
                ex is COMException or NotSupportedException or ArgumentException)
            {
                log($"[BLE] Extended advertising scan unavailable ({ex.Message}); retrying with legacy BLE scan...");
                allowExtended = false;
            }
        }

        return [];
    }

    private static async Task<IReadOnlyList<BleScanCandidate>> RunScanPassAsync(
        TimeSpan duration,
        bool allowExtended,
        Action<string> log,
        CancellationToken ct,
        bool stopEarlyOnExactMatch)
    {
        var found = new Dictionary<ulong, BleScanCandidate>();
        var gate = new object();
        using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int earlyTriggered = 0;
        int stoppingIntentionally = 0;
        int unexpectedStopError = -1;

        var watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active
        };
        if (allowExtended)
        {
            watcher.AllowExtendedAdvertisements = true;
        }

        TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementWatcherStoppedEventArgs> onStopped = (_, args) =>
        {
            if (Volatile.Read(ref stoppingIntentionally) != 0)
            {
                return;
            }

            if (args.Error != BluetoothError.Success)
            {
                Interlocked.CompareExchange(ref unexpectedStopError, (int)args.Error, -1);
                try { scanCts.Cancel(); } catch { /* ignored */ }
            }
        };

        TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementReceivedEventArgs> onReceived = (_, args) =>
        {
            string rawName = args.Advertisement.LocalName ?? "";
            bool hasNintendo = false;
            bool hasPro2Sig = false;
            foreach (BluetoothLEManufacturerData m in args.Advertisement.ManufacturerData)
            {
                if (m.CompanyId != Pro2ProtocolConstants.NintendoBleCompanyId) continue;
                hasNintendo = true;
                try
                {
                    byte[] payload = ReadIBuffer(m.Data);
                    if (Pro2ProtocolConstants.HasSwitch2ProManufacturerSignature(payload))
                    {
                        hasPro2Sig = true;
                    }
                }
                catch { /* ignore malformed mfg buffer */ }
            }

            int score = Pro2ProtocolConstants.ScoreAdvertisement(
                rawName,
                hasNintendo,
                args.Advertisement.ServiceUuids,
                hasPro2Sig);
            if (score <= 0) return;

            string displayName = !string.IsNullOrWhiteSpace(rawName)
                ? rawName
                : hasPro2Sig
                    ? "Switch 2 Pro"
                    : hasNintendo
                        ? "Nintendo BLE Controller"
                        : "(unnamed)";

            var candidate = new BleScanCandidate(
                args.BluetoothAddress,
                FormatBluetoothAddress(args.BluetoothAddress),
                displayName,
                args.RawSignalStrengthInDBm,
                hasNintendo,
                score);

            bool shouldStopEarly = false;
            lock (gate)
            {
                if (!found.TryGetValue(args.BluetoothAddress, out var prev) ||
                    candidate.Score > prev.Score ||
                    (candidate.Score == prev.Score && candidate.Rssi > prev.Rssi))
                {
                    found[args.BluetoothAddress] = candidate;
                    if (prev is null || candidate.Score > prev.Score)
                    {
                        log($"[BLE] Found candidate {candidate.FormattedAddress} name=\"{candidate.Name}\" rssi={candidate.Rssi} score={candidate.Score}");
                    }
                }

                if (stopEarlyOnExactMatch && candidate.Score >= 100 && Interlocked.Exchange(ref earlyTriggered, 1) == 0)
                {
                    shouldStopEarly = true;
                }
            }

            if (shouldStopEarly)
            {
                try { scanCts.CancelAfter(TimeSpan.FromMilliseconds(400)); } catch { /* ignored */ }
            }
        };

        watcher.Stopped += onStopped;
        watcher.Received += onReceived;

        try
        {
            watcher.Start();
            try
            {
                await Task.Delay(duration, scanCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Stopped early because an exact match was found or watcher.Stopped reported an error.
            }
        }
        finally
        {
            Volatile.Write(ref stoppingIntentionally, 1);
            try { watcher.Stop(); } catch { /* ignored */ }
            watcher.Stopped -= onStopped;
            watcher.Received -= onReceived;
        }

        BleScanCandidate[] results;
        lock (gate)
        {
            results = found.Values
                .OrderByDescending(c => c.Score)
                .ThenByDescending(c => c.Rssi)
                .ToArray();
        }

        int stopErr = Volatile.Read(ref unexpectedStopError);
        if (results.Length == 0 && stopErr >= 0)
        {
            throw CreateWatcherStoppedException((BluetoothError)stopErr);
        }

        return results;
    }

    private static async Task<bool> WaitForAdvertisementAsync(
        ulong targetAddress,
        TimeSpan timeout,
        bool preferExtendedAdvertising,
        Action<string> log,
        CancellationToken ct)
    {
        bool allowExtended = preferExtendedAdvertising;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var seenTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            int stoppingIntentionally = 0;
            int unexpectedStopError = -1;

            var watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active
            };

            TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementWatcherStoppedEventArgs> onStopped = (_, args) =>
            {
                if (Volatile.Read(ref stoppingIntentionally) != 0) return;
                if (args.Error != BluetoothError.Success)
                {
                    Interlocked.CompareExchange(ref unexpectedStopError, (int)args.Error, -1);
                    try { waitCts.Cancel(); } catch { /* ignored */ }
                }
            };

            TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementReceivedEventArgs> onReceived = (_, args) =>
            {
                if (args.BluetoothAddress == targetAddress)
                {
                    seenTcs.TrySetResult(true);
                }
            };

            watcher.Stopped += onStopped;
            watcher.Received += onReceived;

            bool started = false;
            try
            {
                if (allowExtended)
                {
                    watcher.AllowExtendedAdvertisements = true;
                }
                watcher.Start();
                started = true;
            }
            catch (Exception ex) when (
                allowExtended &&
                attempt == 0 &&
                ex is COMException or NotSupportedException or ArgumentException)
            {
                watcher.Stopped -= onStopped;
                watcher.Received -= onReceived;
                log($"[BLE] Extended advertising wait unavailable ({ex.Message}); retrying with legacy BLE scan...");
                allowExtended = false;
                continue;
            }
            catch
            {
                watcher.Stopped -= onStopped;
                watcher.Received -= onReceived;
                throw;
            }

            try
            {
                Task delayTask = Task.Delay(timeout, waitCts.Token);
                Task done = await Task.WhenAny(seenTcs.Task, delayTask).ConfigureAwait(false);
                if (done == seenTcs.Task)
                {
                    waitCts.Cancel();
                    return true;
                }

                ct.ThrowIfCancellationRequested();
                int stopErr = Volatile.Read(ref unexpectedStopError);
                if (stopErr >= 0)
                {
                    var nativeErr = (BluetoothError)stopErr;
                    if (allowExtended && attempt == 0 && ShouldFallbackFromExtendedAdvertising(nativeErr))
                    {
                        log($"[BLE] Extended advertising wait failed ({nativeErr}); retrying with legacy BLE scan...");
                        allowExtended = false;
                        continue;
                    }

                    BleScanException bleEx = CreateWatcherStoppedException(nativeErr);
                    if (bleEx.Reason == BleScanFailureReason.BluetoothWatcherError)
                    {
                        // Cache refresh is best-effort before direct GATT connect; do not abort on transient watcher busy errors.
                        log($"[BLE] Advertisement wait warning ({nativeErr}); continuing to direct GATT connect...");
                        return false;
                    }
                    throw bleEx;
                }
                return false;
            }
            finally
            {
                Volatile.Write(ref stoppingIntentionally, 1);
                if (started)
                {
                    try { watcher.Stop(); } catch { /* ignored */ }
                }
                watcher.Stopped -= onStopped;
                watcher.Received -= onReceived;
            }
        }

        return false;
    }

    public static bool TryParseBluetoothAddress(string text, out ulong address)
    {
        address = 0;
        string hex = text.Replace(":", "", StringComparison.Ordinal)
                         .Replace("-", "", StringComparison.Ordinal)
                         .Trim();
        return hex.Length == 12 && ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);
    }

    public static string FormatBluetoothAddress(ulong address)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, address);
        return string.Join(':', bytes[2..].ToArray().Select(b => b.ToString("X2")));
    }

    public async Task ConnectAsync(ulong? targetAddress, TimeSpan scanTimeout, CancellationToken ct)
    {
        BleAdapterStatus adapterStatus = await ProbeAdapterAsync(ct).ConfigureAwait(false);
        _log($"[BLE] Adapter: {adapterStatus.Summary}");
        EnsureAdapterReadyForScan(adapterStatus);

        ulong address;
        string? scannedName = null;
        if (targetAddress.HasValue)
        {
            address = targetAddress.Value;
            _log($"[BLE] Waiting for remembered Switch 2 Pro {FormatBluetoothAddress(address)}...");
            // Refresh Windows' unpaired BLE cache by briefly waiting for an advertisement from this MAC.
            bool heard = await WaitForAdvertisementAsync(
                address,
                TimeSpan.FromSeconds(Math.Min(6.0, Math.Max(2.0, scanTimeout.TotalSeconds))),
                adapterStatus.ExtendedAdvertisingSupported,
                _log,
                ct).ConfigureAwait(false);
            _log(heard
                ? $"[BLE] Heard advertisement from {FormatBluetoothAddress(address)}; opening GATT..."
                : $"[BLE] No advertisement heard yet for {FormatBluetoothAddress(address)}; attempting direct GATT connect...");
        }
        else
        {
            _log($"[BLE] Scanning for Switch 2 Pro ({scanTimeout.TotalSeconds:F0}s)... Press the sync button or wake the controller.");
            IReadOnlyList<BleScanCandidate> candidates = await ScanWithFallbackAsync(
                scanTimeout,
                adapterStatus.ExtendedAdvertisingSupported,
                _log,
                ct,
                stopEarlyOnExactMatch: true).ConfigureAwait(false);
            if (candidates.Count == 0)
            {
                throw new TimeoutException("No Switch 2 Pro BLE advertisement detected. Hold the top sync button (or press a face button) and retry.");
            }
            address = candidates[0].Address;
            scannedName = candidates[0].Name;
            _log($"[BLE] Selected {candidates[0].FormattedAddress} (name=\"{candidates[0].Name}\", rssi={candidates[0].Rssi}, score={candidates[0].Score})");
        }

        using var openCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        openCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(8.0, scanTimeout.TotalSeconds)));

        try
        {
            _device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(openCts.Token).ConfigureAwait(false)
                ?? throw new IOException($"Failed to open BLE device {FormatBluetoothAddress(address)}.");

            ConnectedAddress = FormatBluetoothAddress(address);
            string rawDevName = (_device.Name ?? "").Trim();
            bool isGenericBtName = string.IsNullOrWhiteSpace(rawDevName) ||
                                   rawDevName.Equals("DeviceName", StringComparison.OrdinalIgnoreCase) ||
                                   rawDevName.StartsWith("Bluetooth ", StringComparison.OrdinalIgnoreCase);
            ConnectedName = !isGenericBtName
                ? rawDevName
                : !string.IsNullOrWhiteSpace(scannedName) && scannedName != "(unnamed)"
                    ? scannedName
                    : "Switch 2 Pro";
            DeviceDescription = $"{ConnectedName} ({ConnectedAddress})";
            _device.ConnectionStatusChanged += OnDeviceConnectionStatusChanged;

            try
            {
                _gattSession = await GattSession.FromDeviceIdAsync(_device.BluetoothDeviceId).AsTask(openCts.Token).ConfigureAwait(false);
                if (_gattSession is not null)
                {
                    _gattSession.MaintainConnection = true;
                }
            }
            catch (Exception ex)
            {
                _log($"[BLE] GattSession.MaintainConnection warning: {ex.Message}");
            }

            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            {
                try
                {
                    _connParamsRequest = _device.RequestPreferredConnectionParameters(
                        BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
                    _log($"[BLE] Requested ThroughputOptimized connection parameters: {_connParamsRequest.Status}");
                }
                catch (Exception ex)
                {
                    _log($"[BLE] Connection parameter request skipped: {ex.Message}");
                }
            }

            await DiscoverCharacteristicsAsync(openCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Timed out connecting to Switch 2 Pro BLE device {FormatBluetoothAddress(address)}. Hold the top sync button (or wake the controller) and retry.");
        }

        if (_cmdChar is null || _ackChar is null || _fd2Char is null)
        {
            throw new IOException(
                $"Target BLE device {FormatBluetoothAddress(address)} is missing required Switch 2 Pro GATT characteristics " +
                $"(cmd={_cmdChar is not null}, ack={_ackChar is not null}, fd2={_fd2Char is not null}).");
        }

        _ackChar.ValueChanged += OnAckValueChanged;
        await WriteCccdWithRetryAsync(_ackChar, GattClientCharacteristicConfigurationDescriptorValue.Notify, "ack", ct)
            .ConfigureAwait(false);

        // Execute safe session initialization (zero pairing-commit / zero Flash writes)
        for (int i = 0; i < Pro2ProtocolConstants.SafeBleInitCommands.Length; i++)
        {
            byte[] cmd = Pro2ProtocolConstants.SafeBleInitCommands[i];
            await SendCommandWaitAckAsync(cmd, $"init-{i}", ct).ConfigureAwait(false);
        }

        // Capture a brief initial battery snapshot on primary characteristic, then verify CCCD is turned back off
        // so it cannot contend with the 133Hz FD2 input stream.
        await TryCaptureInitialBatteryAsync(ct).ConfigureAwait(false);

        // Request 133Hz FD2 report cadence via the custom report-rate descriptor if present.
        await TryConfigureFd2ReportRateAsync(ct).ConfigureAwait(false);

        _fd2Char.ValueChanged += OnFd2ValueChanged;
        await WriteCccdWithRetryAsync(_fd2Char, GattClientCharacteristicConfigurationDescriptorValue.Notify, "fd2", ct)
            .ConfigureAwait(false);

        long connectedNow = Stopwatch.GetTimestamp();
        _rateWindowStartTicks = connectedNow;
        Volatile.Write(ref _lastFd2Ticks, connectedNow);
        Volatile.Write(ref _isConnected, true);

        if (_rumbleChar is not null)
        {
            _rumbleLoopCts = new CancellationTokenSource();
            _rumbleLoopTask = Task.Run(() => RunRumbleWriterLoopAsync(_rumbleLoopCts.Token));
        }

        _watchdogCts = new CancellationTokenSource();
        _watchdogTask = Task.Run(() => RunUsbHandoffWatchdogAsync(_watchdogCts.Token));

        _log($"[BLE] Connected and streaming FD2 from {FormatBluetoothAddress(address)} (rumble={_rumbleChar is not null})");
    }

    private async Task DiscoverCharacteristicsAsync(CancellationToken ct)
    {
        GattDeviceServicesResult svcResult = await _device!.GetGattServicesAsync(BluetoothCacheMode.Uncached)
            .AsTask(ct).ConfigureAwait(false);
        if (svcResult.Status != GattCommunicationStatus.Success)
        {
            throw new IOException($"BLE GATT service discovery failed: {svcResult.Status}");
        }

        foreach (GattDeviceService service in svcResult.Services)
        {
            _services.Add(service);
            GattCharacteristicsResult charResult = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached)
                .AsTask(ct).ConfigureAwait(false);
            if (charResult.Status != GattCommunicationStatus.Success) continue;

            foreach (GattCharacteristic ch in charResult.Characteristics)
            {
                if (ch.Uuid == Pro2ProtocolConstants.CommandUuid) _cmdChar = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.AckUuid) _ackChar = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.NotifyFd2Uuid) _fd2Char = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.NotifyPrimaryUuid) _primaryChar = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.RumbleUuid) _rumbleChar = ch;
            }
        }
    }

    private async Task SendCommandWaitAckAsync(byte[] command, string label, CancellationToken ct)
    {
        var ackTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _pendingAck, ackTcs);

        try
        {
            GattWriteOption option = (_cmdChar!.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0
                ? GattWriteOption.WriteWithoutResponse
                : GattWriteOption.WriteWithResponse;

            GattCommunicationStatus status = await _cmdChar.WriteValueAsync(command.AsBuffer(), option)
                .AsTask(ct).ConfigureAwait(false);
            if (status != GattCommunicationStatus.Success)
            {
                throw new IOException($"BLE command '{label}' write failed: {status}");
            }

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task delayTask = Task.Delay(1200, delayCts.Token);
            Task finished = await Task.WhenAny(ackTcs.Task, delayTask).ConfigureAwait(false);
            if (finished == ackTcs.Task)
            {
                delayCts.Cancel();
            }
            else
            {
                _log($"[BLE] Command '{label}' ACK timed out; continuing cautiously.");
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _pendingAck, null, ackTcs);
        }
    }

    private async Task TryCaptureInitialBatteryAsync(CancellationToken ct)
    {
        GattCharacteristic? ch = _primaryChar;
        if (ch is null || (ch.CharacteristicProperties & GattCharacteristicProperties.Notify) == 0)
        {
            return;
        }

        var gotBattery = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            try
            {
                byte[] bytes = ReadIBuffer(args.CharacteristicValue);
                if (bytes.Length >= 11) gotBattery.TrySetResult(bytes);
            }
            catch { /* ignored */ }
        }

        ch.ValueChanged += Handler;
        try
        {
            GattCommunicationStatus sub = await ch.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct).ConfigureAwait(false);
            if (sub == GattCommunicationStatus.Success)
            {
                Task completed = await Task.WhenAny(gotBattery.Task, Task.Delay(1500, ct)).ConfigureAwait(false);
                if (completed == gotBattery.Task && _parser.TryUpdatePrimaryBattery(gotBattery.Task.Result, out BatteryInfo bat))
                {
                    _log($"[BLE] Initial battery snapshot: {bat.LevelNineScale}/9 (~{bat.ApproximatePercent}%), charging={bat.Charging}");
                }
            }
        }
        catch (Exception ex)
        {
            _log($"[BLE] Initial battery snapshot skipped: {ex.Message}");
        }
        finally
        {
            ch.ValueChanged -= Handler;
            try
            {
                await ch.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.None).AsTask(ct).ConfigureAwait(false);
            }
            catch { /* best effort */ }
        }
    }

    private async Task TryConfigureFd2ReportRateAsync(CancellationToken ct)
    {
        if (_fd2Char is null) return;
        try
        {
            GattDescriptorsResult descResult = await _fd2Char.GetDescriptorsAsync(BluetoothCacheMode.Uncached)
                .AsTask(ct).ConfigureAwait(false);
            if (descResult.Status != GattCommunicationStatus.Success) return;

            var candidates = descResult.Descriptors
                .Where(d => d.Uuid != Pro2ProtocolConstants.CccdUuid)
                .OrderBy(d => d.AttributeHandle)
                .ToList();

            int pref1 = _fd2Char.AttributeHandle + 3;
            int pref2 = _fd2Char.AttributeHandle + 2;
            GattDescriptor? target = candidates.FirstOrDefault(d => d.AttributeHandle == pref1)
                ?? candidates.FirstOrDefault(d => d.AttributeHandle == pref2)
                ?? (candidates.Count == 1 ? candidates[0] : null);

            if (target is null) return;

            byte[] req = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(req, Pro2ProtocolConstants.RequestedFd2ReportRateHz);
            GattCommunicationStatus st = await target.WriteValueAsync(req.AsBuffer()).AsTask(ct).ConfigureAwait(false);
            _log($"[BLE] Requested FD2 report rate {Pro2ProtocolConstants.RequestedFd2ReportRateHz}Hz on descriptor 0x{target.AttributeHandle:X4}: {st}");
        }
        catch (Exception ex)
        {
            _log($"[BLE] FD2 report rate descriptor write skipped: {ex.Message}");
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
            await Task.Delay(250 * attempt, ct).ConfigureAwait(false);
        }
        throw new IOException($"Failed to subscribe BLE characteristic '{label}': {lastStatus}");
    }

    private void OnAckValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        TaskCompletionSource<byte[]>? waiter = Volatile.Read(ref _pendingAck);
        if (waiter is null) return;
        try
        {
            waiter.TrySetResult(ReadIBuffer(args.CharacteristicValue));
        }
        catch { /* ignored */ }
    }

    private void OnFd2ValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        long now = Stopwatch.GetTimestamp();
        byte[] payload;
        try
        {
            payload = ReadIBuffer(args.CharacteristicValue);
        }
        catch
        {
            return;
        }

        if (!_parser.TryParseFd2Payload(payload, out ControllerState state, now))
        {
            return;
        }

        Volatile.Write(ref _lastFd2Ticks, now);
        UpdateRateCounter(now);
        StateReceived?.Invoke(state);
    }

    private void UpdateRateCounter(long nowTicks)
    {
        long count = Interlocked.Increment(ref _rateWindowCount);
        long start = Volatile.Read(ref _rateWindowStartTicks);
        double elapsed = Stopwatch.GetElapsedTime(start, nowTicks).TotalSeconds;
        if (elapsed >= 1.0)
        {
            if (Interlocked.CompareExchange(ref _rateWindowStartTicks, nowTicks, start) == start)
            {
                long delta = Interlocked.Exchange(ref _rateWindowCount, 0);
                Volatile.Write(ref _inputRateHz, delta / elapsed);
            }
        }
    }

    private async Task RunUsbHandoffWatchdogAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref _isConnected))
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                if (!Volatile.Read(ref _isConnected)) break;

                long last = Volatile.Read(ref _lastFd2Ticks);
                double silentSec = Stopwatch.GetElapsedTime(last).TotalSeconds;
                if (silentSec >= 2.5 && Pro2UsbTransport.EnumerateDevices().Count > 0)
                {
                    if (Volatile.Read(ref _isConnected))
                    {
                        Volatile.Write(ref _isConnected, false);
                        _log("[BLE] BLE FD2 stream paused while USB-C Switch 2 Pro is connected; releasing BLE link.");
                        Disconnected?.Invoke("Controller switched to USB-C");
                    }
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { /* non-fatal watchdog error */ }
    }

    private void OnDeviceConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected &&
            Volatile.Read(ref _isConnected))
        {
            Volatile.Write(ref _isConnected, false);
            _log("[BLE] Controller disconnected.");
            Disconnected?.Invoke("BLE link disconnected");
        }
    }

    public void ResetRumbleState()
    {
        lock (_gate)
        {
            _pro1RumbleTranslator.Reset();
        }
    }

    public ValueTask SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken)
    {
        switch (command.Kind)
        {
            case RumbleCommandKind.Neutral:
                // Route neutral stops through the serialized BLE writer queue (preserving _pendingRumbleIsStop)
                // instead of invoking WriteValueAsync concurrently with RunRumbleWriterLoopAsync.
                return SendRumbleAsync(Pro2RumbleEncoder.BuildNeutralUsbReport(0), isActive: false, cancellationToken);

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
                lock (_gate)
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

    public ValueTask SendRumbleAsync(ReadOnlyMemory<byte> raw02Report, bool isActive, CancellationToken cancellationToken)
    {
        if (!IsConnected || _rumbleChar is null) return ValueTask.CompletedTask;

        byte[] ble33 = new byte[Pro2RumbleEncoder.BlePacketSize];
        byte seq;
        lock (_gate)
        {
            seq = (byte)(_rumbleSeq++ & 0x0F);
        }

        if (!Pro2RumbleEncoder.TryEncodeBlePacket(raw02Report.Span, seq, RumbleGain, ble33, out bool encodedActive))
        {
            return ValueTask.CompletedTask;
        }

        lock (_gate)
        {
            // Never let a coalesced stale rumble overwrite a pending explicit stop packet unless new rumble is active.
            if (!_pendingRumbleIsStop || encodedActive)
            {
                _pendingRumblePacket = ble33;
                _pendingRumbleIsStop = !encodedActive;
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
        GattCharacteristic? ch = _rumbleChar;
        if (ch is null) return;

        byte seq;
        lock (_gate)
        {
            seq = (byte)(_rumbleSeq++ & 0x0F);
            _pendingRumblePacket = null;
            _pendingRumbleIsStop = false;
        }

        byte[] stop = Pro2RumbleEncoder.BuildNeutralBlePacket(seq);
        try
        {
            await WriteRumbleBufferAsync(ch, stop, cancellationToken).ConfigureAwait(false);
        }
        catch { /* best effort on shutdown */ }
    }

    public async ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken)
    {
        GattCharacteristic? ch = _cmdChar;
        if (!IsConnected || ch is null) return;

        byte[] cmd = Pro2ProtocolConstants.BuildBlePlayerLedCommand(ledMask);
        await _cmdWriteGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            GattWriteOption option = (ch.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0
                ? GattWriteOption.WriteWithoutResponse
                : GattWriteOption.WriteWithResponse;
            await ch.WriteValueAsync(cmd.AsBuffer(), option).AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log($"[BLE] Player LED write warning: {ex.Message}");
        }
        finally
        {
            _cmdWriteGate.Release();
        }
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

            byte[]? packet;
            lock (_gate)
            {
                packet = _pendingRumblePacket;
                _pendingRumblePacket = null;
                _pendingRumbleIsStop = false;
            }

            if (packet is null || _rumbleChar is null) continue;

            try
            {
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
            catch { /* transient BLE write error */ }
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

    private static byte[] ReadIBuffer(IBuffer buffer)
    {
        byte[] bytes = new byte[buffer.Length];
        using DataReader reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref _isConnected, false);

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

        using (var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
        {
            await SendNeutralRumbleAsync(stopCts.Token).ConfigureAwait(false);
        }

        if (_fd2Char is not null)
        {
            _fd2Char.ValueChanged -= OnFd2ValueChanged;
            try
            {
                using var unsubCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                await _fd2Char.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.None).AsTask(unsubCts.Token).ConfigureAwait(false);
            }
            catch { /* ignored */ }
        }

        if (_ackChar is not null)
        {
            _ackChar.ValueChanged -= OnAckValueChanged;
        }

        if (_device is not null)
        {
            _device.ConnectionStatusChanged -= OnDeviceConnectionStatusChanged;
        }

        _connParamsRequest?.Dispose();
        _gattSession?.Dispose();
        foreach (GattDeviceService s in _services) s.Dispose();
        _services.Clear();
        _device?.Dispose();
        _rumbleSignal.Dispose();
        _cmdWriteGate.Dispose();
    }
}
