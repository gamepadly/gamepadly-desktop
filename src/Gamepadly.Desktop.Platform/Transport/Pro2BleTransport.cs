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

namespace Gamepadly.Desktop.Platform.Transport;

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
    int Score,
    Switch2BleDeviceKind DeviceKind = Switch2BleDeviceKind.Switch2Pro,
    Switch2BleAdvertisementKind AdvertisementKind = Switch2BleAdvertisementKind.Unknown);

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
    public double InputRateHz => IsConnected ? Volatile.Read(ref _inputRateHz) : 0;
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

    public static string FormatGattFailureHint(
        GattCommunicationStatus status,
        bool isWindowsPaired,
        bool isJoyCon2)
    {
        if (isWindowsPaired)
        {
            return " (controller is paired in Windows Bluetooth Settings, which can block BLE GATT access; remove it in Windows Bluetooth Settings and reconnect directly here)";
        }

        if (status == GattCommunicationStatus.AccessDenied)
        {
            return " (Windows blocked BLE GATT access; check Bluetooth privacy permissions or remove any existing Windows Bluetooth pairing)";
        }

        if (status == GattCommunicationStatus.Unreachable)
        {
            return isJoyCon2
                ? " (hold the magnetic-rail sync button until LEDs flash; if it failed repeatedly, wait a moment for controller cooldown)"
                : " (controller may not be in sync mode, out of range, or in brief BLE cooldown)";
        }

        return string.Empty;
    }

    internal static bool TryCheckWindowsPaired(BluetoothLEDevice device)
    {
        try
        {
            return device.DeviceInformation?.Pairing?.IsPaired == true;
        }
        catch
        {
            return false;
        }
    }

    internal static async Task<string> ReadDisDiagnosticsAsync(
        GattCharacteristic? fwChar,
        GattCharacteristic? hwChar,
        GattCharacteristic? pnpChar,
        CancellationToken ct)
    {
        if (fwChar is null && hwChar is null && pnpChar is null)
        {
            return "none";
        }

        using var disCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        disCts.CancelAfter(TimeSpan.FromMilliseconds(600));
        CancellationToken dct = disCts.Token;

        var parts = new List<string>(3);
        if (pnpChar is not null && (pnpChar.CharacteristicProperties & GattCharacteristicProperties.Read) != 0)
        {
            try
            {
                GattReadResult res = await pnpChar.ReadValueAsync(BluetoothCacheMode.Cached).AsTask(dct).ConfigureAwait(false);
                if (res.Status == GattCommunicationStatus.Success && res.Value is not null)
                {
                    byte[] bytes = ReadIBuffer(res.Value);
                    if (Pro2ProtocolConstants.TryFormatBlePnpId(bytes, out string pnp))
                    {
                        parts.Add($"pnp={pnp}");
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* non-fatal diagnostic metadata */ }
        }

        if (fwChar is not null && (fwChar.CharacteristicProperties & GattCharacteristicProperties.Read) != 0)
        {
            try
            {
                GattReadResult res = await fwChar.ReadValueAsync(BluetoothCacheMode.Cached).AsTask(dct).ConfigureAwait(false);
                if (res.Status == GattCommunicationStatus.Success && res.Value is not null)
                {
                    string? fw = Pro2ProtocolConstants.SanitizeDiagnosticAscii(ReadIBuffer(res.Value));
                    if (!string.IsNullOrEmpty(fw))
                    {
                        parts.Add($"fw={fw}");
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* non-fatal diagnostic metadata */ }
        }

        if (hwChar is not null && (hwChar.CharacteristicProperties & GattCharacteristicProperties.Read) != 0)
        {
            try
            {
                GattReadResult res = await hwChar.ReadValueAsync(BluetoothCacheMode.Cached).AsTask(dct).ConfigureAwait(false);
                if (res.Status == GattCommunicationStatus.Success && res.Value is not null)
                {
                    string? hw = Pro2ProtocolConstants.SanitizeDiagnosticAscii(ReadIBuffer(res.Value));
                    if (!string.IsNullOrEmpty(hw))
                    {
                        parts.Add($"hw={hw}");
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* non-fatal diagnostic metadata */ }
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "none";
    }

    public static async Task<IReadOnlyList<BleScanCandidate>> ScanAsync(
        TimeSpan duration,
        Action<string>? log = null,
        CancellationToken ct = default,
        bool stopEarlyOnExactMatch = false,
        Switch2BleDeviceKind? filterKind = null,
        bool joyCon2Only = false,
        Action<BleScanCandidate>? onCandidateFound = null,
        CancellationToken softStopToken = default)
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
            stopEarlyOnExactMatch,
            filterKind,
            joyCon2Only,
            onCandidateFound,
            softStopToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<BleScanCandidate>> ScanWithFallbackAsync(
        TimeSpan duration,
        bool preferExtendedAdvertising,
        Action<string> log,
        CancellationToken ct,
        bool stopEarlyOnExactMatch,
        Switch2BleDeviceKind? filterKind = null,
        bool joyCon2Only = false,
        Action<BleScanCandidate>? onCandidateFound = null,
        CancellationToken softStopToken = default)
    {
        bool allowExtended = preferExtendedAdvertising;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                return await RunScanPassAsync(duration, allowExtended, log, ct, stopEarlyOnExactMatch, filterKind, joyCon2Only, onCandidateFound, softStopToken)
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
        bool stopEarlyOnExactMatch,
        Switch2BleDeviceKind? filterKind = null,
        bool joyCon2Only = false,
        Action<BleScanCandidate>? onCandidateFound = null,
        CancellationToken softStopToken = default)
    {
        var found = new Dictionary<ulong, BleScanCandidate>();
        var gate = new object();
        using var scanCts = softStopToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, softStopToken)
            : CancellationTokenSource.CreateLinkedTokenSource(ct);
        int fastStopTriggered = 0;
        int joyConGraceTriggered = 0;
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
            Switch2BleDeviceKind mfgKind = Switch2BleDeviceKind.Unknown;
            Switch2BleAdvertisementKind advKind = Switch2BleAdvertisementKind.Unknown;
            foreach (BluetoothLEManufacturerData m in args.Advertisement.ManufacturerData)
            {
                if (m.CompanyId != Pro2ProtocolConstants.NintendoBleCompanyId) continue;
                hasNintendo = true;
                try
                {
                    byte[] payload = ReadIBuffer(m.Data);
                    Switch2BleDeviceKind parsedKind = Pro2ProtocolConstants.IdentifyManufacturerSignature(payload);
                    if (parsedKind != Switch2BleDeviceKind.Unknown)
                    {
                        mfgKind = parsedKind;
                        Switch2BleAdvertisementKind parsedAdv = Pro2ProtocolConstants.IdentifyAdvertisementKind(payload);
                        if (parsedAdv != Switch2BleAdvertisementKind.Unknown)
                        {
                            advKind = parsedAdv;
                        }
                    }
                }
                catch { /* ignore malformed mfg buffer */ }
            }

            int score = Pro2ProtocolConstants.ScoreSwitch2Advertisement(
                rawName,
                hasNintendo,
                args.Advertisement.ServiceUuids,
                mfgKind,
                out Switch2BleDeviceKind resolvedKind);
            if (score <= 0) return;
            if (filterKind.HasValue && resolvedKind != filterKind.Value) return;
            if (joyCon2Only && !Pro2ProtocolConstants.IsJoyCon2(resolvedKind)) return;

            string displayName = !string.IsNullOrWhiteSpace(rawName)
                ? rawName
                : Pro2ProtocolConstants.GetDefaultDisplayName(resolvedKind);

            var candidate = new BleScanCandidate(
                args.BluetoothAddress,
                FormatBluetoothAddress(args.BluetoothAddress),
                displayName,
                args.RawSignalStrengthInDBm,
                hasNintendo,
                score,
                resolvedKind,
                advKind);

            bool shouldNotifyProgress = false;
            lock (gate)
            {
                if (!found.TryGetValue(args.BluetoothAddress, out var prev) ||
                    candidate.Score > prev.Score ||
                    (candidate.Score == prev.Score && candidate.Rssi > prev.Rssi) ||
                    (prev.AdvertisementKind == Switch2BleAdvertisementKind.Unknown && candidate.AdvertisementKind != Switch2BleAdvertisementKind.Unknown))
                {
                    found[args.BluetoothAddress] = candidate;
                    if (prev is null || candidate.Score > prev.Score)
                    {
                        shouldNotifyProgress = true;
                        log($"[BLE] Found candidate {candidate.FormattedAddress} kind={candidate.DeviceKind} adv={candidate.AdvertisementKind} name=\"{candidate.Name}\" rssi={candidate.Rssi} score={candidate.Score}");
                    }
                }

                if (stopEarlyOnExactMatch && candidate.Score >= 100 && fastStopTriggered == 0)
                {
                    bool hasLeftJc2 = found.Values.Any(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Left && c.Score >= 100);
                    bool hasRightJc2 = found.Values.Any(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Right && c.Score >= 100);
                    bool fastMatch = filterKind.HasValue ||
                                     (!joyCon2Only && candidate.DeviceKind == Switch2BleDeviceKind.Switch2Pro) ||
                                     (hasLeftJc2 && hasRightJc2);
                    if (fastMatch)
                    {
                        fastStopTriggered = 1;
                        try { scanCts.CancelAfter(TimeSpan.FromMilliseconds(400)); } catch { /* ignored */ }
                    }
                    else if (Pro2ProtocolConstants.IsJoyCon2(candidate.DeviceKind) && joyConGraceTriggered == 0)
                    {
                        joyConGraceTriggered = 1;
                        // Give the user enough time (~4s) to press SYNC on the companion Joy-Con 2 before finishing early.
                        try { scanCts.CancelAfter(TimeSpan.FromMilliseconds(4000)); } catch { /* ignored */ }
                    }
                }
            }

            if (shouldNotifyProgress && onCandidateFound is not null)
            {
                try { onCandidateFound(candidate); } catch { /* non-fatal UI callback */ }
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

    internal static async Task<bool> WaitForAdvertisementAsync(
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

    public Task ConnectAsync(ulong? targetAddress, TimeSpan scanTimeout, CancellationToken ct, bool skipAdvertisementWait = false) =>
        ConnectAsync(targetAddress, scanTimeout, ct, skipAdvertisementWait, isRememberedFallback: false);

    internal async Task ConnectAsync(ulong? targetAddress, TimeSpan scanTimeout, CancellationToken ct,
        bool skipAdvertisementWait, bool isRememberedFallback)
    {
        BleAdapterStatus adapterStatus = await ProbeAdapterAsync(ct).ConfigureAwait(false);
        _log($"[BLE] Adapter: {adapterStatus.Summary}");
        EnsureAdapterReadyForScan(adapterStatus);

        ulong address;
        string? scannedName = null;
        bool briefProbe = false;
        if (targetAddress.HasValue)
        {
            address = targetAddress.Value;
            if (skipAdvertisementWait)
            {
                _log($"[BLE] Opening GATT directly to freshly scanned Switch 2 Pro {FormatBluetoothAddress(address)}...");
            }
            else
            {
                _log($"[BLE] Waiting for remembered Switch 2 Pro {FormatBluetoothAddress(address)}...");
                // Refresh Windows' unpaired BLE cache by briefly waiting for an advertisement from this MAC.
                bool heard = await WaitForAdvertisementAsync(
                    address,
                    TimeSpan.FromSeconds(Math.Min(4.0, Math.Max(2.0, scanTimeout.TotalSeconds))),
                    adapterStatus.ExtendedAdvertisingSupported,
                    _log,
                    ct).ConfigureAwait(false);
                briefProbe = isRememberedFallback && !heard;
                _log(heard
                    ? $"[BLE] Heard advertisement from {FormatBluetoothAddress(address)}; opening GATT..."
                    : $"[BLE] No advertisement heard yet for {FormatBluetoothAddress(address)}; attempting direct GATT connect...");
            }
        }
        else
        {
            _log($"[BLE] Scanning for Switch 2 Pro ({scanTimeout.TotalSeconds:F0}s)... Press the sync button or wake the controller.");
            IReadOnlyList<BleScanCandidate> candidates = await ScanWithFallbackAsync(
                scanTimeout,
                adapterStatus.ExtendedAdvertisingSupported,
                _log,
                ct,
                stopEarlyOnExactMatch: true,
                filterKind: Switch2BleDeviceKind.Switch2Pro).ConfigureAwait(false);
            if (candidates.Count == 0)
            {
                throw new TimeoutException("No Switch 2 Pro BLE advertisement detected. Hold the top sync button (or press a face button) and retry.");
            }
            address = candidates[0].Address;
            scannedName = candidates[0].Name;
            _log($"[BLE] Selected {candidates[0].FormattedAddress} (name=\"{candidates[0].Name}\", rssi={candidates[0].Rssi}, score={candidates[0].Score})");
        }

        await Pro2BleLink.HandshakeAsync(
            (fast, timeout) => ConnectGattAsync(address, scannedName, timeout, fast, ct),
            () => _link, ReleaseGatt, ct, scanTimeout, minimumSeconds: 14, briefProbe: briefProbe).ConfigureAwait(false);
    }

    private async Task ConnectGattAsync(ulong address, string? scannedName, TimeSpan timeout, bool tryFast, CancellationToken ct)
    {
        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        handshakeCts.CancelAfter(timeout);
        CancellationToken hct = handshakeCts.Token;

        long gattMs = 0;
        int initAcked = 0;
        List<int>? initTimedOut = null;
        string spiCalSummary = "auto";
        string fd2RateSummary = "unchanged";
        string disSummary = "none";

        try
        {
            hct.ThrowIfCancellationRequested();
            _device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(hct).ConfigureAwait(false)
                ?? throw new IOException($"Failed to open BLE device {FormatBluetoothAddress(address)}.");

            _isWindowsPaired = TryCheckWindowsPaired(_device);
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
            _log($"[BLE] Opened {ConnectedAddress} (os={Environment.OSVersion.Version}, winPaired={_isWindowsPaired}, connStatus={_device.ConnectionStatus})");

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
                _log($"[BLE] GattSession.MaintainConnection warning: {ex.Message}");
            }

            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                _link = Pro2BleLink.Open(_device, _log, tryFast);

            long gattStart = Stopwatch.GetTimestamp();
            var discoveryStatus = await DiscoverCharacteristicsAsync(hct).ConfigureAwait(false);
            gattMs = (long)Math.Round(Stopwatch.GetElapsedTime(gattStart).TotalMilliseconds);

            if (_cmdChar is null || _ackChar is null || _fd2Char is null)
            {
                string pairedHint = _isWindowsPaired
                    ? FormatGattFailureHint(GattCommunicationStatus.Unreachable, isWindowsPaired: true, isJoyCon2: false)
                    : string.Empty;
                throw Pro2BleLink.GattFailure(discoveryStatus,
                    $"Target BLE device {FormatBluetoothAddress(address)} is missing required Switch 2 Pro GATT characteristics " +
                    $"(cmd={_cmdChar is not null}, ack={_ackChar is not null}, fd2={_fd2Char is not null}){pairedHint}.");
            }

            _ackChar.ValueChanged += OnAckValueChanged;
            await WriteCccdWithRetryAsync(_ackChar, GattClientCharacteristicConfigurationDescriptorValue.Notify, "ack", hct)
                .ConfigureAwait(false);

            // Execute safe session initialization (zero pairing-commit / zero Flash writes)
            for (int i = 0; i < Pro2ProtocolConstants.SafeBleInitCommands.Length; i++)
            {
                byte[] cmd = Pro2ProtocolConstants.SafeBleInitCommands[i];
                byte[]? ack = await SendCommandWaitAckAsync(cmd, $"init-{i}", hct).ConfigureAwait(false);
                if (ack is not null) initAcked++;
                else (initTimedOut ??= []).Add(i);
            }

            // Read factory + user SPI stick calibration (strictly read-only 0x02/0x04) for exact circularity.
            spiCalSummary = await TryLoadSpiStickCalibrationAsync(hct).ConfigureAwait(false);

            // Play Nintendo's soft click-click connection confirmation haptic pulse (best effort).
            await TryPlayConnectionChimeAsync(hct).ConfigureAwait(false);

            // Capture a brief initial battery snapshot on primary characteristic, then verify CCCD is turned back off
            // so it cannot contend with the 133Hz FD2 input stream.
            await TryCaptureInitialBatteryAsync(hct).ConfigureAwait(false);

            // Request 133Hz FD2 report cadence via the custom report-rate descriptor if present.
            fd2RateSummary = await TryConfigureFd2ReportRateAsync(hct).ConfigureAwait(false);

            // Best-effort read-only Bluetooth SIG Device Information metadata (non-PII: PnP/FW/HW).
            disSummary = await ReadDisDiagnosticsAsync(_disFwChar, _disHwChar, _disPnpChar, hct).ConfigureAwait(false);

            _fd2Char.ValueChanged += OnFd2ValueChanged;
            await WriteCccdWithRetryAsync(_fd2Char, GattClientCharacteristicConfigurationDescriptorValue.Notify, "fd2", hct)
                .ConfigureAwait(false);
            hct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            string pairedHint = _isWindowsPaired
                ? FormatGattFailureHint(GattCommunicationStatus.Unreachable, isWindowsPaired: true, isJoyCon2: false)
                : string.Empty;
            throw new TimeoutException(
                $"Timed out connecting to Switch 2 Pro BLE device {FormatBluetoothAddress(address)}{pairedHint}. Hold the top sync button (or wake the controller) and retry.");
        }

        BeginInput(Stopwatch.GetTimestamp());
        if (_device.ConnectionStatus != BluetoothConnectionStatus.Connected || !IsConnected)
        {
            Volatile.Write(ref _isConnected, false);
            throw Pro2BleLink.GattFailure(GattCommunicationStatus.Unreachable, "Switch 2 Pro BLE link dropped during handshake.");
        }

        _timerPolicy = Pro2BleTimerPolicy.Acquire();
        _log($"[BLE] Background timer preference: {(_timerPolicy is null ? "system" : "honor existing requests")}");

        if (_rumbleChar is not null)
        {
            _rumbleLoopCts = new CancellationTokenSource();
            _rumbleLoopTask = Task.Run(() => RunRumbleWriterLoopAsync(_rumbleLoopCts.Token));
        }

        _watchdogCts = new CancellationTokenSource();
        _watchdogTask = Task.Run(() => RunWatchdogAsync(_watchdogCts.Token));

        string timedOutTag = initTimedOut is not null ? $" (timedOut=[{string.Join(",", initTimedOut)}])" : string.Empty;
        string rumbleDesc = _rumbleChar is null
            ? "False"
            : (_rumbleChar.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0 ? "True(WNR)" : "True(WR)";
        _log($"[BLE] Connected {FormatBluetoothAddress(address)} | os={Environment.OSVersion.Version} winPaired={_isWindowsPaired} connParams={_link?.Preference ?? "system"} gattMs={gattMs} initAck={initAcked}/{Pro2ProtocolConstants.SafeBleInitCommands.Length}{timedOutTag} spiCal={spiCalSummary} fd2Rate={fd2RateSummary} rumble={rumbleDesc} dis=[{disSummary}]");
    }

    private async Task<GattCommunicationStatus> DiscoverCharacteristicsAsync(CancellationToken ct)
    {
        GattDeviceServicesResult svcResult = await _device!.GetGattServicesAsync(BluetoothCacheMode.Uncached)
            .AsTask(ct).ConfigureAwait(false);
        if (svcResult.Status != GattCommunicationStatus.Success)
        {
            string hint = FormatGattFailureHint(svcResult.Status, _isWindowsPaired, isJoyCon2: false);
            throw Pro2BleLink.GattFailure(svcResult.Status, $"BLE GATT service discovery failed: {svcResult.Status}{hint}");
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
                else if (ch.Uuid == Pro2ProtocolConstants.NotifyPrimaryUuid) _primaryChar = ch;
                else if (ch.Uuid == Pro2ProtocolConstants.RumbleUuid) _rumbleChar = ch;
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
                throw Pro2BleLink.GattFailure(status, $"BLE command '{label}' write failed: {status}");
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
            _log($"[BLE] Command '{label}' ACK timed out; continuing cautiously.");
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
            SingleStickCalibration? leftCal = await TryReadSpiStickCalibrationAsync(
                Pro2ProtocolConstants.SpiFactoryPrimaryStickAddress,
                Pro2ProtocolConstants.SpiStickCalibrationLength,
                isUserBlock: false,
                "spi-left-factory",
                ct).ConfigureAwait(false);

            SingleStickCalibration? leftUser = await TryReadSpiStickCalibrationAsync(
                Pro2ProtocolConstants.SpiUserPrimaryStickAddress,
                Pro2ProtocolConstants.SpiUserStickCalibrationLength,
                isUserBlock: true,
                "spi-left-user",
                ct).ConfigureAwait(false);
            if (leftUser.HasValue) leftCal = leftUser;

            SingleStickCalibration? rightCal = await TryReadSpiStickCalibrationAsync(
                Pro2ProtocolConstants.SpiFactorySecondaryStickAddress,
                Pro2ProtocolConstants.SpiStickCalibrationLength,
                isUserBlock: false,
                "spi-right-factory",
                ct).ConfigureAwait(false);

            // Read 0x2B (43) bytes from 0x1FC060 to cover both 0x1FC060 and 0x1FC080 user secondary stick offsets.
            byte[]? rightUserAck = await SendCommandWaitAckAsync(
                Pro2ProtocolConstants.BuildBleFlashReadCommand(Pro2ProtocolConstants.SpiUserSecondaryStickAddress, 0x2B),
                "spi-right-user",
                ct,
                timeoutMs: 500).ConfigureAwait(false);
            bool rightFromUser = TryParseSecondaryUserCalibrationAck(rightUserAck, out SingleStickCalibration parsedRightUser);
            if (rightFromUser)
            {
                rightCal = parsedRightUser;
            }

            if (leftCal.HasValue || rightCal.HasValue)
            {
                StickCalibrationProfile profile = _parser.StickNormalizer.Profile;
                if (leftCal.HasValue) profile = profile.WithLeftStick(leftCal.Value, isExplicit: true);
                if (rightCal.HasValue) profile = profile.WithRightStick(rightCal.Value, isExplicit: true);
                _parser.StickNormalizer.SetProfile(profile);
                string lSrc = leftUser.HasValue ? "user" : leftCal.HasValue ? "factory" : "auto";
                string rSrc = rightFromUser ? "user" : rightCal.HasValue ? "factory" : "auto";
                _log($"[BLE] Loaded SPI stick calibration (L={lSrc}, R={rSrc}).");
                return $"L:{lSrc}/R:{rSrc}";
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log($"[BLE] SPI stick calibration read skipped (falling back to auto-center): {ex.Message}");
        }
        return "auto";
    }

    private async Task<SingleStickCalibration?> TryReadSpiStickCalibrationAsync(
        uint address,
        byte length,
        bool isUserBlock,
        string label,
        CancellationToken ct)
    {
        byte[]? ack = await SendCommandWaitAckAsync(
            Pro2ProtocolConstants.BuildBleFlashReadCommand(address, length),
            label,
            ct,
            timeoutMs: 500).ConfigureAwait(false);
        return TryParseSingleStickCalibrationAck(ack, address, length, isUserBlock, out SingleStickCalibration cal)
            ? cal
            : null;
    }

    internal static bool TryParseSingleStickCalibrationAck(
        byte[]? ack,
        uint address,
        byte length,
        bool isUserBlock,
        out SingleStickCalibration calibration)
    {
        calibration = default;
        if (ack is null ||
            !Pro2ProtocolConstants.TryParseBleFlashReadResponse(ack, address, length, out ReadOnlySpan<byte> data))
        {
            return false;
        }

        return isUserBlock
            ? StickCalibrationProfile.TryParseSwitch2UserStickCalibration(data, out calibration)
            : StickCalibrationProfile.TryParseSwitch2StickCalibration(data, out calibration);
    }

    private static bool TryParseSecondaryUserCalibrationAck(byte[]? ack, out SingleStickCalibration calibration)
    {
        calibration = default;
        if (ack is null ||
            !Pro2ProtocolConstants.TryParseBleFlashReadResponse(
                ack,
                Pro2ProtocolConstants.SpiUserSecondaryStickAddress,
                0x2B,
                out ReadOnlySpan<byte> rightUserSpan))
        {
            return false;
        }

        return StickCalibrationProfile.TryParseSwitch2UserStickCalibration(rightUserSpan.Slice(0, 11), out calibration) ||
               StickCalibrationProfile.TryParseSwitch2UserStickCalibration(rightUserSpan.Slice(0x20, 11), out calibration);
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
        bool subscribed = false;
        try
        {
            GattCommunicationStatus sub = await ch.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct).ConfigureAwait(false);
            if (sub == GattCommunicationStatus.Success)
            {
                subscribed = true;
                using var snapCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                Task delayTask = Task.Delay(1500, snapCts.Token);
                Task completed = await Task.WhenAny(gotBattery.Task, delayTask).ConfigureAwait(false);
                if (completed == gotBattery.Task)
                {
                    snapCts.Cancel();
                    if (_parser.TryUpdatePrimaryBattery(gotBattery.Task.Result, out BatteryInfo bat))
                    {
                        _log($"[BLE] Initial battery snapshot: {bat.LevelNineScale}/9 (~{bat.ApproximatePercent}%), charging={bat.Charging}");
                    }
                }
                else
                {
                    ct.ThrowIfCancellationRequested();
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log($"[BLE] Initial battery snapshot skipped: {ex.Message}");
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
            _log($"[BLE] Requested FD2 report rate {Pro2ProtocolConstants.RequestedFd2ReportRateHz}Hz on descriptor 0x{target.AttributeHandle:X4}: {st}");
            return $"{Pro2ProtocolConstants.RequestedFd2ReportRateHz}Hz({st})";
        }
        catch (Exception ex)
        {
            _log($"[BLE] FD2 report rate descriptor write skipped: {ex.Message}");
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
        string hint = FormatGattFailureHint(lastStatus, _isWindowsPaired, isJoyCon2: false);
        throw Pro2BleLink.GattFailure(lastStatus, $"Failed to subscribe BLE characteristic '{label}': {lastStatus}{hint}");
    }

    private void OnAckValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        if (sender != _ackChar) return;
        PendingAckWaiter? waiter = Volatile.Read(ref _pendingAck);
        if (waiter is null) return;
        try
        {
            byte[] bytes = ReadIBuffer(args.CharacteristicValue);
            // Match Command ID (byte 0) and Subcommand ID (byte 3) so a late ACK from an earlier timed-out
            // command can never desynchronize subsequent SPI calibration reads.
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
            payload = ReadIBuffer(args.CharacteristicValue);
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
        // Serialize the last valid input with neutralization. An in-flight callback
        // must not re-press a button after the watchdog has released it.
        ControllerState state;
        lock (_inputGate)
        {
            if (!IsConnected || now < _lastFd2Ticks || now <= _neutralSince) return;
            if (!_parser.TryParseFd2Payload(payload, out state, now))
            {
                _rateMeter!.Record(now, null);
                return;
            }
            _lastFd2Ticks = now;
            _neutralSince = null;
            _rateMeter!.Record(now, state.MotionTimestampUs);
            StateReceived?.Invoke(state);
        }
        if (Volatile.Read(ref _firstSecondTelemetryLogged) == 0 && InputRateHz > 0 &&
            Interlocked.CompareExchange(ref _firstSecondTelemetryLogged, 1, 0) == 0)
        {
            _log($"[BLE] First-second telemetry: rate={InputRateHz:F1}Hz, fd2Len={payload.Length}, rawL=({state.RawSticks.LeftX},{state.RawSticks.LeftY}), rawR=({state.RawSticks.RightX},{state.RawSticks.RightY}), imuValid={state.ImuValid}, bat={state.Battery.ApproximatePercent}%");
        }
    }

    private async Task RunWatchdogAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref _isConnected))
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                CheckInputSilence(Stopwatch.GetTimestamp(), static () => Pro2UsbTransport.EnumerateDevices().Count > 0);
                if (ct.IsCancellationRequested || !IsConnected) break;

                var interval = Pro2BleLink.ReadInterval(_device);
                var sample = SampleInputRate(Stopwatch.GetTimestamp(), interval);
                if (ct.IsCancellationRequested || !IsConnected) break;
                _link?.Observe(sample);
            }
        }
        catch (OperationCanceledException) { }
        catch { /* non-fatal watchdog error */ }
    }

    internal Pro2BleWindow SampleInputRate(long now, ushort? interval)
    {
        var sample = _rateMeter!.SampleAndLog(now, interval, _link?.Preference ?? "system", _log);
        // The window can include packets received before the watchdog released the controls.
        lock (_inputGate)
            Volatile.Write(ref _inputRateHz, _neutralSince.HasValue ? 0 : sample.ParsedHz);
        return sample;
    }

    internal void CheckInputSilence(long now, Func<bool> usbConnected)
    {
        long last;
        double seconds;
        lock (_inputGate)
        {
            if (!IsConnected) return;
            last = _lastFd2Ticks;
            seconds = Stopwatch.GetElapsedTime(last, now).TotalSeconds;
            if (seconds < 1) return;
            NeutralizeLocked(now);
        }

        // Keep the original USB handoff delay. A missing USB device or enumeration
        // failure must not keep a dead BLE session alive indefinitely.
        if (seconds < 2.5) return;
        bool usb = false;
        try { usb = usbConnected(); }
        catch { /* Retry on the next tick until the silent-link deadline. */ }
        if (usb || seconds >= 5)
            EndInput(usb ? "Controller switched to USB-C" : "BLE input stream timed out", last);
    }

    private void NeutralizeLocked(long now)
    {
        if (_neutralSince.HasValue) return;
        _neutralSince = now;
        Volatile.Write(ref _inputRateHz, 0);
        StateReceived?.Invoke(ControllerState.Neutral());
    }

    private void EndInput(string reason, long? expectedLast = null)
    {
        lock (_inputGate)
        {
            // Input can resume while USB enumeration runs outside the lock.
            if (!IsConnected || (expectedLast.HasValue && expectedLast != _lastFd2Ticks)) return;
            Volatile.Write(ref _isConnected, false);
            NeutralizeLocked(Stopwatch.GetTimestamp());
        }
        _log($"[BLE] {reason}.");
        Disconnected?.Invoke(reason);
    }

    private void OnDeviceConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender == _device && sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
            EndInput("BLE link disconnected");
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

        lock (_gate)
        {
            _pendingRumblePacket = null;
            _pendingRumbleIsStop = false;
        }

        bool entered = false;
        try
        {
            await _rumbleWriteGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;

            byte seq;
            lock (_gate)
            {
                seq = (byte)(_rumbleSeq++ & 0x0F);
                _pendingRumblePacket = null;
                _pendingRumbleIsStop = false;
            }

            byte[] stop = Pro2RumbleEncoder.BuildNeutralBlePacket(seq);
            await WriteRumbleBufferAsync(ch, stop, cancellationToken).ConfigureAwait(false);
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

    public async ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken)
    {
        GattCharacteristic? ch = _cmdChar;
        if (!IsConnected || ch is null || Volatile.Read(ref _disposed)) return;

        byte[] cmd = Pro2ProtocolConstants.BuildBlePlayerLedCommand(ledMask);
        bool entered = false;
        try
        {
            await _cmdWriteGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;
            if (!IsConnected || Volatile.Read(ref _disposed)) return;
            GattWriteOption option = (ch.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0
                ? GattWriteOption.WriteWithoutResponse
                : GattWriteOption.WriteWithResponse;
            await ch.WriteValueAsync(cmd.AsBuffer(), option).AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) { /* disposed during concurrent LED sync */ }
        catch (OperationCanceledException) { /* cancelled during disconnect */ }
        catch (Exception ex)
        {
            _log($"[BLE] Player LED write warning: {ex.Message}");
        }
        finally
        {
            if (entered)
            {
                try { _cmdWriteGate.Release(); } catch (ObjectDisposedException) { }
            }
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
            catch (ObjectDisposedException)
            {
                break;
            }

            bool entered = false;
            try
            {
                await _rumbleWriteGate.WaitAsync(ct).ConfigureAwait(false);
                entered = true;

                byte[]? packet;
                lock (_gate)
                {
                    packet = _pendingRumblePacket;
                    _pendingRumblePacket = null;
                    _pendingRumbleIsStop = false;
                }

                GattCharacteristic? ch = _rumbleChar;
                if (packet is null || ch is null) continue;

                GattCommunicationStatus status = await WriteRumbleBufferAsync(ch, packet, ct).ConfigureAwait(false);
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

    internal static byte[] ReadIBuffer(IBuffer buffer)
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

        using (var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
        {
            await SendNeutralRumbleAsync(stopCts.Token).ConfigureAwait(false);
        }

        if (_fd2Char is not null)
        {
            try
            {
                using var unsubCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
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
