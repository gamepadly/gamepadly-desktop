using System.Diagnostics;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace Gamepadly.Desktop.Windows.Transport;

public sealed record ClassicBluetoothPro1Candidate(
    string DeviceId,
    string Name,
    string Address,
    bool IsPaired,
    bool CanPair);

/// <summary>
/// Pure user-mode WinRT Classic Bluetooth discovery and one-click pairing helper for
/// unpaired Nintendo Switch Pro Controller 1 (057E:2009) devices.
/// Strictly read-only with respect to controller firmware/SPI/NVRAM; uses standard Windows
/// AssociationEndpoint inquiry and custom pairing only.
/// </summary>
public static class Pro1BluetoothDiscovery
{
    private const string ClassicBluetoothAqsFilter =
        "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\")";

    private static readonly string[] RequestedProperties =
    [
        "System.Devices.Aep.DeviceAddress",
        "System.Devices.Aep.IsPaired",
        "System.Devices.Aep.IsConnected",
        "System.Devices.Aep.CanPair",
        "System.Devices.Aep.IsPresent",
        "System.Devices.Aep.SignalStrength",
        "System.Devices.Aep.Bluetooth.LastSeenTime"
    ];

    private static readonly TimeSpan HidAwaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HidPollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FreshLastSeenBackWindow = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan FreshLastSeenForwardSkew = TimeSpan.FromSeconds(15);
    private const double InitialCacheBurstWindowMs = 600.0;

    /// <summary>
    /// Distinguishes a live, actively advertising Classic Bluetooth inquiry result from a stale Windows AEP
    /// cache entry left over from an earlier powered-off Switch 1 Pro session (which Windows immediately replays
    /// on watcher start with SignalStrength=0 and an old LastSeenTime).
    /// </summary>
    public static bool IsFreshClassicInquiry(
        bool fromLiveEventAfterEnumeration,
        bool isPresent,
        int? signalStrength,
        DateTimeOffset? lastSeenUtc,
        DateTimeOffset scanStartUtc,
        DateTimeOffset nowUtc,
        double elapsedSinceWatcherStartMs = 0.0,
        TimeSpan? localUtcOffset = null)
    {
        if (!isPresent)
        {
            return false;
        }

        if (fromLiveEventAfterEnumeration)
        {
            return true;
        }

        // Live Bluetooth inquiry RSSI is negative dBm (e.g. -40..-90). Windows cached ghosts report 0 or null.
        if (signalStrength is < 0)
        {
            return true;
        }

        if (lastSeenUtc.HasValue)
        {
            if (IsWithinFreshWindow(lastSeenUtc.Value, scanStartUtc, nowUtc))
            {
                return true;
            }

            // Windows bthprops sometimes writes local wall-clock time into the UTC FILETIME slot of
            // System.Devices.Aep.Bluetooth.LastSeenTime (shifting it by the local timezone offset).
            TimeSpan offset = localUtcOffset ?? TimeZoneInfo.Local.GetUtcOffset(nowUtc);
            if (offset != TimeSpan.Zero &&
                IsWithinFreshWindow(lastSeenUtc.Value, scanStartUtc + offset, nowUtc + offset))
            {
                return true;
            }

            // Explicit stale LastSeenTime proves this entry is an old cache record.
            return false;
        }

        // Some Bluetooth drivers omit both RSSI and LastSeenTime for brand-new unpaired Classic BT inquiry results
        // that arrive before EnumerationCompleted finishes (~5-12s). Windows replays pre-existing cached AEPs
        // immediately (< 400ms), whereas live inquiry responses arrive after the initial cache burst.
        return elapsedSinceWatcherStartMs >= InitialCacheBurstWindowMs;
    }

    private static bool IsWithinFreshWindow(DateTimeOffset candidateUtc, DateTimeOffset windowStart, DateTimeOffset windowEnd) =>
        candidateUtc >= windowStart - FreshLastSeenBackWindow &&
        candidateUtc <= windowEnd + FreshLastSeenForwardSkew;

    /// <summary>
    /// Determines whether an AssociationEndpoint entry represents an unpaired Nintendo Switch Pro 1
    /// controller ready for Classic Bluetooth pairing.
    /// </summary>
    public static bool IsSwitchPro1ClassicCandidate(string? name, string? deviceId, bool isPaired, bool canPair)
    {
        if (isPaired || !canPair)
        {
            return false;
        }

        string trimmedName = (name ?? string.Empty).Trim();
        if (trimmedName.Equals("Pro Controller", StringComparison.OrdinalIgnoreCase) ||
            trimmedName.Contains("Switch Pro", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(deviceId) &&
            (deviceId.Contains("VID&0002057E_PID&2009", StringComparison.OrdinalIgnoreCase) ||
             deviceId.Contains("VID_057E&PID_2009", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    public static string NormalizeMacAddress(string? raw)
    {
        string compact = ExtractCompactMacHex(raw);
        if (compact.Length == 12)
        {
            return $"{compact[0..2]}:{compact[2..4]}:{compact[4..6]}:{compact[6..8]}:{compact[8..10]}:{compact[10..12]}";
        }

        return (raw ?? string.Empty).Trim().ToUpperInvariant();
    }

    public static string ExtractCompactMacHex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        Span<char> hex = stackalloc char[12];
        int count = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (ch is ':' or '-' or ' ' or '\t')
            {
                continue;
            }
            if (!Uri.IsHexDigit(ch) || count >= 12)
            {
                return string.Empty;
            }
            hex[count++] = char.ToUpperInvariant(ch);
        }

        return count == 12 ? new string(hex) : string.Empty;
    }

    public static bool MatchesHidDeviceMac(PhysicalPro1Device device, string? candidateAddress)
    {
        string compactMac = ExtractCompactMacHex(candidateAddress);
        if (compactMac.Length != 12)
        {
            return false;
        }

        return ContainsCompactToken(device.PhysicalParentId, compactMac) ||
               ContainsCompactToken(device.InstanceId, compactMac) ||
               ContainsCompactToken(device.HidPath, compactMac);
    }

    /// <summary>
    /// Runs an active WinRT Classic Bluetooth AssociationEndpoint scan for unpaired Switch 1 Pro controllers.
    /// Never throws fatal errors if Bluetooth is off or unsupported; logs and returns an empty list instead.
    /// </summary>
    public static async Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> ScanUnpairedPro1Async(
        TimeSpan duration,
        CancellationToken ct,
        Action<string>? log = null,
        bool stopEarlyOnMatch = false)
    {
        log ??= _ => { };
        if (duration <= TimeSpan.Zero || ct.IsCancellationRequested)
        {
            return [];
        }

        var tracked = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);
        var candidates = new Dictionary<string, ClassicBluetoothPro1Candidate>(StringComparer.OrdinalIgnoreCase);
        var ignoredStale = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gate = new object();
        using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        DateTimeOffset scanStartUtc = DateTimeOffset.UtcNow;
        long watcherStartTicks = Stopwatch.GetTimestamp();
        bool enumerationCompleted = false;
        int earlyTriggered = 0;
        int stoppingIntentionally = 0;

        DeviceWatcher watcher;
        try
        {
            watcher = DeviceInformation.CreateWatcher(
                ClassicBluetoothAqsFilter,
                RequestedProperties,
                DeviceInformationKind.AssociationEndpoint);
        }
        catch (Exception ex)
        {
            log($"[BT] Classic Bluetooth discovery unavailable: {ex.Message}");
            return [];
        }

        void EvaluateDeviceLocked(DeviceInformation info, bool isPositiveLiveUpdate)
        {
            bool isPaired = TryGetBoolProperty(info.Properties, "System.Devices.Aep.IsPaired", out bool propPaired)
                ? propPaired
                : (info.Pairing?.IsPaired ?? false);
            bool canPair = TryGetBoolProperty(info.Properties, "System.Devices.Aep.CanPair", out bool propCanPair)
                ? propCanPair
                : (info.Pairing?.CanPair ?? false);
            bool isPresent = !TryGetBoolProperty(info.Properties, "System.Devices.Aep.IsPresent", out bool propPresent) || propPresent;

            string address = ResolveCandidateAddress(info);
            string dedupKey = !string.IsNullOrWhiteSpace(address) ? address : info.Id;

            if (!IsSwitchPro1ClassicCandidate(info.Name, info.Id, isPaired, canPair) || !isPresent)
            {
                candidates.Remove(dedupKey);
                return;
            }

            int? signalStrength = TryGetIntProperty(info.Properties, "System.Devices.Aep.SignalStrength");
            DateTimeOffset? lastSeenUtc = TryGetDateTimeOffsetProperty(info.Properties, "System.Devices.Aep.Bluetooth.LastSeenTime");
            double elapsedMs = Stopwatch.GetElapsedTime(watcherStartTicks).TotalMilliseconds;
            bool fromLiveEvent = enumerationCompleted || isPositiveLiveUpdate;

            if (!IsFreshClassicInquiry(
                    fromLiveEvent,
                    isPresent,
                    signalStrength,
                    lastSeenUtc,
                    scanStartUtc,
                    DateTimeOffset.UtcNow,
                    elapsedMs))
            {
                if (ignoredStale.Add(dedupKey))
                {
                    string lastSeenTag = lastSeenUtc.HasValue ? lastSeenUtc.Value.ToString("u") : "none";
                    log($"[BT] Ignoring stale cached unpaired Switch Pro {address} (present={isPresent}, rssi={signalStrength?.ToString() ?? "null"}, lastSeen={lastSeenTag})");
                }
                return;
            }

            string displayName = string.IsNullOrWhiteSpace(info.Name) ? "Switch Pro" : info.Name.Trim();
            var candidate = new ClassicBluetoothPro1Candidate(
                DeviceId: info.Id,
                Name: displayName,
                Address: address,
                IsPaired: isPaired,
                CanPair: canPair);

            bool isNew = !candidates.ContainsKey(dedupKey);
            candidates[dedupKey] = candidate;
            if (isNew)
            {
                log($"[BT] Found live unpaired Switch Pro candidate {candidate.Address} name=\"{candidate.Name}\" rssi={signalStrength?.ToString() ?? "n/a"}");
            }

            if (stopEarlyOnMatch && Interlocked.Exchange(ref earlyTriggered, 1) == 0)
            {
                try { scanCts.CancelAfter(TimeSpan.FromMilliseconds(400)); } catch { /* ignored */ }
            }
        }

        TypedEventHandler<DeviceWatcher, DeviceInformation> onAdded = (_, info) =>
        {
            lock (gate)
            {
                tracked[info.Id] = info;
                EvaluateDeviceLocked(info, isPositiveLiveUpdate: false);
            }
        };

        TypedEventHandler<DeviceWatcher, DeviceInformationUpdate> onUpdated = (_, update) =>
        {
            lock (gate)
            {
                if (tracked.TryGetValue(update.Id, out DeviceInformation? existing))
                {
                    // Inspect update delta so metadata churn (e.g. IsPresent -> false or RSSI -> 0) never
                    // falsely promotes a cached powered-off device into a live inquiry match.
                    bool positiveUpdate =
                        (TryGetIntProperty(update.Properties, "System.Devices.Aep.SignalStrength") is < 0) ||
                        (TryGetBoolProperty(update.Properties, "System.Devices.Aep.IsPresent", out bool updatedPresent) && updatedPresent);

                    existing.Update(update);
                    EvaluateDeviceLocked(existing, isPositiveLiveUpdate: positiveUpdate);
                }
            }
        };

        TypedEventHandler<DeviceWatcher, DeviceInformationUpdate> onRemoved = (_, update) =>
        {
            lock (gate)
            {
                if (tracked.TryGetValue(update.Id, out DeviceInformation? removedInfo))
                {
                    string removedAddr = ResolveCandidateAddress(removedInfo);
                    string dedupKey = !string.IsNullOrWhiteSpace(removedAddr) ? removedAddr : removedInfo.Id;
                    candidates.Remove(dedupKey);
                    tracked.Remove(update.Id);
                }
            }
        };

        TypedEventHandler<DeviceWatcher, object> onEnumerationCompleted = (_, _) =>
        {
            lock (gate)
            {
                enumerationCompleted = true;
            }
        };

        TypedEventHandler<DeviceWatcher, object> onStopped = (_, _) =>
        {
            if (Volatile.Read(ref stoppingIntentionally) == 0)
            {
                try { scanCts.Cancel(); } catch { /* ignored */ }
            }
        };

        watcher.Added += onAdded;
        watcher.Updated += onUpdated;
        watcher.Removed += onRemoved;
        watcher.EnumerationCompleted += onEnumerationCompleted;
        watcher.Stopped += onStopped;

        try
        {
            watcher.Start();
            try
            {
                await Task.Delay(duration, scanCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopped early on match, watcher stop, or caller cancellation.
            }
        }
        catch (Exception ex)
        {
            log($"[BT] Classic Bluetooth scan warning: {ex.Message}");
            return [];
        }
        finally
        {
            Volatile.Write(ref stoppingIntentionally, 1);
            try
            {
                if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                {
                    watcher.Stop();
                }
            }
            catch { /* ignored */ }

            watcher.Added -= onAdded;
            watcher.Updated -= onUpdated;
            watcher.Removed -= onRemoved;
            watcher.EnumerationCompleted -= onEnumerationCompleted;
            watcher.Stopped -= onStopped;
        }

        lock (gate)
        {
            return candidates.Values.ToArray();
        }
    }

    /// <summary>
    /// Pairs an unpaired Classic Bluetooth Switch 1 Pro controller via WinRT custom pairing and waits
    /// until Windows exposes its HidBth gamepad interface.
    /// </summary>
    public static async Task<PhysicalPro1Device> PairAndAwaitHidDeviceAsync(
        ClassicBluetoothPro1Candidate candidate,
        CancellationToken ct,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        log ??= _ => { };

        var existingBtParents = Pro1HidTransport.EnumerateDevices()
            .Where(d => d.Bus == Pro1ConnectionBus.Bluetooth)
            .Select(d => d.PhysicalParentId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        log($"[BT] Resolving Switch Pro for pairing ({candidate.Name}, {candidate.Address})...");
        DeviceInformation? deviceInfo = await DeviceInformation.CreateFromIdAsync(
                candidate.DeviceId,
                RequestedProperties,
                DeviceInformationKind.AssociationEndpoint)
            .AsTask(ct).ConfigureAwait(false);
        if (deviceInfo is null)
        {
            throw new IOException(
                "Could not locate the selected Switch Pro Bluetooth device. " +
                "Hold the top sync button and scan again, or pair it in Windows Bluetooth Settings.");
        }

        bool alreadyPaired = deviceInfo.Pairing?.IsPaired == true;
        if (!alreadyPaired)
        {
            DeviceInformationCustomPairing custom = deviceInfo.Pairing?.Custom
                ?? throw new IOException(
                    "Windows Bluetooth pairing is unavailable for this Switch Pro. " +
                    "Pair 'Pro Controller' in Windows Bluetooth Settings and retry.");

            TypedEventHandler<DeviceInformationCustomPairing, DevicePairingRequestedEventArgs> onPairingRequested = (_, args) =>
            {
                log($"[BT] Pairing request kind={args.PairingKind}");
                switch (args.PairingKind)
                {
                    case DevicePairingKinds.ConfirmOnly:
                    case DevicePairingKinds.ConfirmPinMatch:
                        args.Accept();
                        break;
                    case DevicePairingKinds.ProvidePin:
                        args.Accept("0000");
                        break;
                }
            };

            custom.PairingRequested += onPairingRequested;
            DevicePairingResult result;
            try
            {
                result = await custom.PairAsync(
                        DevicePairingKinds.ConfirmOnly | DevicePairingKinds.ConfirmPinMatch | DevicePairingKinds.ProvidePin,
                        DevicePairingProtectionLevel.Default)
                    .AsTask(ct).ConfigureAwait(false);
            }
            finally
            {
                custom.PairingRequested -= onPairingRequested;
            }

            log($"[BT] Pairing completed with status: {result.Status}");
            if (result.Status is not (DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired))
            {
                throw new IOException(
                    $"Bluetooth pairing with Switch Pro failed ({result.Status}). " +
                    "Hold the top sync button and retry, or pair 'Pro Controller' in Windows Bluetooth Settings.");
            }
        }
        else
        {
            log("[BT] Switch Pro is already paired in Windows; waiting for HID interface...");
        }

        Stopwatch sw = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            IReadOnlyList<PhysicalPro1Device> btDevices = Pro1HidTransport.EnumerateDevices()
                .Where(d => d.Bus == Pro1ConnectionBus.Bluetooth)
                .ToArray();

            PhysicalPro1Device? matched = btDevices.FirstOrDefault(d => MatchesHidDeviceMac(d, candidate.Address))
                ?? btDevices.FirstOrDefault(d => !existingBtParents.Contains(d.PhysicalParentId))
                ?? (alreadyPaired && string.IsNullOrEmpty(ExtractCompactMacHex(candidate.Address))
                    ? btDevices.FirstOrDefault()
                    : null);

            if (matched is not null)
            {
                log($"[BT] Switch Pro HID interface ready: {matched.DisplayLabel}");
                return matched;
            }

            if (sw.Elapsed >= HidAwaitTimeout)
            {
                break;
            }

            await Task.Delay(HidPollInterval, ct).ConfigureAwait(false);
        }

        throw new IOException(
            "Switch Pro paired over Bluetooth, but Windows did not expose its HID gamepad interface in time. " +
            "Press a button on the controller and click Connect again, or check Windows Bluetooth Settings.");
    }

    private static string ResolveCandidateAddress(DeviceInformation info)
    {
        if (info.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out object? rawObj) &&
            rawObj is string rawAddr &&
            !string.IsNullOrWhiteSpace(rawAddr))
        {
            return NormalizeMacAddress(rawAddr);
        }

        int dashIdx = info.Id.LastIndexOf('-');
        if (dashIdx >= 0 && dashIdx + 1 < info.Id.Length)
        {
            string tail = info.Id[(dashIdx + 1)..];
            if (ExtractCompactMacHex(tail).Length == 12)
            {
                return NormalizeMacAddress(tail);
            }
        }

        return string.Empty;
    }

    private static bool TryGetBoolProperty(IReadOnlyDictionary<string, object> properties, string key, out bool value)
    {
        if (properties.TryGetValue(key, out object? raw) && raw is bool b)
        {
            value = b;
            return true;
        }
        value = false;
        return false;
    }

    private static int? TryGetIntProperty(IReadOnlyDictionary<string, object> properties, string key)
    {
        if (!properties.TryGetValue(key, out object? raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            int i => i,
            short s => s,
            sbyte sb => sb,
            long l => (int)Math.Clamp(l, int.MinValue, int.MaxValue),
            uint ui => ui <= int.MaxValue ? (int)ui : int.MaxValue,
            _ => null
        };
    }

    private static DateTimeOffset? TryGetDateTimeOffsetProperty(IReadOnlyDictionary<string, object> properties, string key)
    {
        if (!properties.TryGetValue(key, out object? raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            DateTimeOffset dto => dto.ToUniversalTime(),
            DateTime dt => new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt).ToUniversalTime(),
            _ => null
        };
    }

    private static bool ContainsCompactToken(string? source, string compactMac)
    {
        if (string.IsNullOrEmpty(source))
        {
            return false;
        }

        if (source.Contains(compactMac, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string normalizedSource = source.Replace(":", string.Empty, StringComparison.Ordinal)
                                        .Replace("-", string.Empty, StringComparison.Ordinal);
        return normalizedSource.Contains(compactMac, StringComparison.OrdinalIgnoreCase);
    }
}
