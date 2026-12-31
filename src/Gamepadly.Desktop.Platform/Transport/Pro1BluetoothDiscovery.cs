using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace Gamepadly.Desktop.Platform.Transport;

internal enum RePairPreflightStatus
{
    Unpaired,
    AlreadyConnectedOverHid,
    AlreadyConnectedOverAep,
    NotInSyncMode
}

internal readonly record struct RePairPreflightOutcome(
    RePairPreflightStatus Status,
    PhysicalPro1Device? LiveHidDevice = null);

public sealed record ClassicBluetoothPro1Candidate(
    string DeviceId,
    string Name,
    string Address,
    bool IsPaired,
    bool CanPair,
    bool NeedsRePair = false)
{
    internal bool CanPairAutomatically => !IsPaired && !NeedsRePair && CanPair;
}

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
    private static readonly TimeSpan PairedLiveSyncBackWindow = TimeSpan.FromSeconds(1);
    private const double InitialCacheBurstWindowMs = 600.0;
    private static readonly SemaphoreSlim Win32InquiryGate = new(1, 1);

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
        return fromLiveEventAfterEnumeration || elapsedSinceWatcherStartMs >= InitialCacheBurstWindowMs;
    }

    private static bool IsWithinFreshWindow(DateTimeOffset candidateUtc, DateTimeOffset windowStart, DateTimeOffset windowEnd) =>
        candidateUtc >= windowStart - FreshLastSeenBackWindow &&
        candidateUtc <= windowEnd + FreshLastSeenForwardSkew;

    // Only a new Added event can use the driver's missing-metadata fallback.
    // Updated events can describe cached endpoints even after enumeration completes.
    internal static bool HasUnpairedInquiryEvidence(
        bool isAdded,
        bool enumerationCompleted,
        int? eventRssi,
        DateTimeOffset? eventLastSeen,
        DateTimeOffset? baselineLastSeen,
        DateTimeOffset scanStartUtc,
        DateTimeOffset nowUtc,
        double elapsedMs) =>
        isAdded
            ? IsFreshClassicInquiry(enumerationCompleted, true, eventRssi, eventLastSeen, scanStartUtc, nowUtc, elapsedMs)
            : HasLivePairedSyncUpdateEvidence(eventRssi, eventLastSeen, baselineLastSeen, scanStartUtc, nowUtc);

    public static bool IsSwitchPro1ClassicNameOrId(string? name, string? deviceId)
    {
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

        return IsSwitchPro1ClassicNameOrId(name, deviceId);
    }

    /// <summary>
    /// Determines whether an already-paired, currently disconnected Switch 1 Pro actively answered a live
    /// over-the-air Classic Bluetooth inquiry during the current scan (i.e. the user is holding SYNC to re-pair,
    /// such as after pairing back from a Nintendo Switch console). Requires strict advancement past the pre-scan
    /// baseline timestamp to prevent false-positive unpairing after recent disconnects or timezone aliasing.
    /// </summary>
    public static bool IsPairedPro1LiveInquiryCandidate(
        string? name,
        bool isAuthenticated,
        bool isConnected,
        DateTime? lastSeenRaw,
        DateTime? baselineLastSeenRaw,
        DateTimeOffset scanStartUtc,
        DateTimeOffset nowUtc,
        TimeSpan? localUtcOffset = null)
    {
        if (!isAuthenticated || isConnected || !lastSeenRaw.HasValue)
        {
            return false;
        }

        if (!IsSwitchPro1ClassicNameOrId(name, deviceId: null))
        {
            return false;
        }

        if (baselineLastSeenRaw.HasValue && lastSeenRaw.Value <= baselineLastSeenRaw.Value)
        {
            return false;
        }

        return IsLiveInquiryTimestamp(lastSeenRaw.Value, scanStartUtc, nowUtc, localUtcOffset);
    }

    /// <summary>
    /// Strict validator used exclusively right before UnpairAsync() on an already-paired Switch 1 Pro.
    /// Unlike general discovery, this requires:
    /// 1. A known pre-probe baseline timestamp (never unpair if baseline cannot be established).
    /// 2. Strict advancement past that baseline.
    /// 3. Timestamp at or after <paramref name="probeStartUtc"/> with ZERO backward grace window,
    ///    preventing any cache update prior to the fresh inquiry from triggering unpair.
    /// </summary>
    internal static bool IsStrictPreUnpairLiveInquiryConfirmed(
        string? name,
        bool isAuthenticated,
        bool isConnected,
        DateTime? lastSeenRaw,
        DateTime? baselineLastSeenRaw,
        DateTimeOffset probeStartUtc,
        DateTimeOffset nowUtc,
        TimeSpan? localUtcOffset = null)
    {
        if (!isAuthenticated || isConnected || !lastSeenRaw.HasValue || !baselineLastSeenRaw.HasValue)
        {
            return false;
        }

        if (!IsSwitchPro1ClassicNameOrId(name, deviceId: null))
        {
            return false;
        }

        if (lastSeenRaw.Value <= baselineLastSeenRaw.Value || lastSeenRaw.Value.Year < 2000)
        {
            return false;
        }

        var asUtc = new DateTimeOffset(DateTime.SpecifyKind(lastSeenRaw.Value, DateTimeKind.Utc));
        if (asUtc >= probeStartUtc && asUtc <= nowUtc + FreshLastSeenForwardSkew)
        {
            return true;
        }

        // Windows bthprops may store local wall-clock time in BLUETOOTH_DEVICE_INFO.stLastSeen.
        TimeSpan offset = localUtcOffset ?? TimeZoneInfo.Local.GetUtcOffset(nowUtc);
        if (offset != TimeSpan.Zero)
        {
            DateTimeOffset shiftedStart = probeStartUtc + offset;
            DateTimeOffset shiftedEnd = nowUtc + offset;
            if (asUtc >= shiftedStart && asUtc <= shiftedEnd + FreshLastSeenForwardSkew)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsLiveInquiryTimestamp(
        DateTime rawTimestamp,
        DateTimeOffset scanStartUtc,
        DateTimeOffset nowUtc,
        TimeSpan? localUtcOffset = null)
    {
        if (rawTimestamp.Year < 2000)
        {
            return false;
        }

        var asUtc = new DateTimeOffset(DateTime.SpecifyKind(rawTimestamp, DateTimeKind.Utc));
        if (asUtc >= scanStartUtc - PairedLiveSyncBackWindow &&
            asUtc <= nowUtc + FreshLastSeenForwardSkew)
        {
            return true;
        }

        // Windows bthprops populates BLUETOOTH_DEVICE_INFO.stLastSeen using local wall-clock time on many builds.
        TimeSpan offset = localUtcOffset ?? TimeZoneInfo.Local.GetUtcOffset(nowUtc);
        if (offset != TimeSpan.Zero)
        {
            DateTimeOffset shiftedStart = scanStartUtc + offset;
            DateTimeOffset shiftedEnd = nowUtc + offset;
            if (asUtc >= shiftedStart - PairedLiveSyncBackWindow &&
                asUtc <= shiftedEnd + FreshLastSeenForwardSkew)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasLivePairedSyncUpdateEvidence(
        int? updateRssiDelta,
        DateTimeOffset? updateLastSeenDelta,
        DateTimeOffset? baselineLastSeen,
        DateTimeOffset scanStartUtc,
        DateTimeOffset nowUtc,
        TimeSpan? localUtcOffset = null)
    {
        // Only accept live signal/timestamp deltas carried by the current update event itself.
        // Never treat IsPresent alone or stale cached RSSI from merged AEP properties as SYNC proof.
        if (updateRssiDelta is < 0)
        {
            return true;
        }

        if (updateLastSeenDelta.HasValue &&
            IsLivePairedAepLastSeen(updateLastSeenDelta.Value, baselineLastSeen, scanStartUtc, nowUtc, localUtcOffset))
        {
            return true;
        }

        return false;
    }

    internal static bool IsLivePairedAepLastSeen(
        DateTimeOffset candidateUtc,
        DateTimeOffset? baselineUtc,
        DateTimeOffset scanStartUtc,
        DateTimeOffset nowUtc,
        TimeSpan? localUtcOffset = null)
    {
        if (baselineUtc.HasValue && candidateUtc <= baselineUtc.Value)
        {
            return false;
        }

        if (candidateUtc >= scanStartUtc - PairedLiveSyncBackWindow &&
            candidateUtc <= nowUtc + FreshLastSeenForwardSkew)
        {
            return true;
        }

        TimeSpan offset = localUtcOffset ?? TimeZoneInfo.Local.GetUtcOffset(nowUtc);
        if (offset != TimeSpan.Zero)
        {
            DateTimeOffset shiftedStart = scanStartUtc + offset;
            DateTimeOffset shiftedEnd = nowUtc + offset;
            if (candidateUtc >= shiftedStart - PairedLiveSyncBackWindow &&
                candidateUtc <= shiftedEnd + FreshLastSeenForwardSkew)
            {
                return true;
            }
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
        if (device.Bus != Pro1ConnectionBus.Bluetooth ||
            !Pro1HidTransport.TryParseBluetoothAddress(candidateAddress, out ulong target))
        {
            return false;
        }

        // An explicit device address takes precedence over incidental tokens in adapter paths.
        if (!string.IsNullOrWhiteSpace(device.BluetoothAddress))
        {
            return Pro1HidTransport.TryParseBluetoothAddress(device.BluetoothAddress, out ulong reported) &&
                   reported == target;
        }
        if (Pro1HidTransport.TryExtractBluetoothAddress(
                [device.PhysicalParentId, device.InstanceId, device.HidPath], null, out ulong inferred))
        {
            return inferred == target;
        }

        string compactMac = target.ToString("X12");
        return ContainsCompactToken(device.PhysicalParentId, compactMac) ||
               ContainsCompactToken(device.InstanceId, compactMac) ||
               ContainsCompactToken(device.HidPath, compactMac);
    }

    /// <summary>
    /// Runs an active WinRT Classic Bluetooth AssociationEndpoint scan for unpaired Switch 1 Pro controllers,
    /// plus a strictly-gated Win32 live inquiry check for already-paired Switch 1 Pro controllers actively
    /// holding SYNC (e.g., returning from a Nintendo Switch console).
    /// Never throws fatal errors if Bluetooth is off or unsupported; logs and returns an empty list instead.
    /// </summary>
    public static async Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> ScanUnpairedPro1Async(
        TimeSpan duration,
        CancellationToken ct,
        Action<string>? log = null,
        bool stopEarlyOnMatch = false,
        bool includePairedLiveSync = true,
        bool stopEarlyOnRePair = true)
    {
        log ??= _ => { };
        if (duration <= TimeSpan.Zero || ct.IsCancellationRequested)
        {
            return [];
        }

        var tracked = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);
        var initialLastSeen = new Dictionary<string, DateTimeOffset?>(StringComparer.OrdinalIgnoreCase);
        var liveUnpairedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new Dictionary<string, ClassicBluetoothPro1Candidate>(StringComparer.OrdinalIgnoreCase);
        var ignoredStale = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gate = new object();
        using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        DateTimeOffset scanStartUtc = DateTimeOffset.UtcNow;
        long watcherStartTicks = Stopwatch.GetTimestamp();
        bool enumerationCompleted = false;
        int earlyTriggered = 0;
        int stoppingIntentionally = 0;
        // Manual scans can show SYNC immediately. During Connect, leave the watcher open
        // for a newly pairable controller even if a paired one answered inquiry first.
        bool stopOnSync = stopEarlyOnMatch && stopEarlyOnRePair;

        Dictionary<string, DateTime?> preScanPairedLastSeen = includePairedLiveSync
            ? SnapshotPairedLastSeenByMac()
            : new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);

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

        void EvaluateDeviceLocked(
            DeviceInformation info,
            bool isAdded,
            int? updateRssiDelta,
            DateTimeOffset? updateLastSeenDelta)
        {
            bool isPaired = TryGetBoolProperty(info.Properties, "System.Devices.Aep.IsPaired", out bool propPaired)
                ? propPaired
                : (info.Pairing?.IsPaired ?? false);
            bool canPair = TryGetBoolProperty(info.Properties, "System.Devices.Aep.CanPair", out bool propCanPair)
                ? propCanPair
                : (info.Pairing?.CanPair ?? false);
            bool isConnected = TryGetBoolProperty(info.Properties, "System.Devices.Aep.IsConnected", out bool propConnected) && propConnected;
            bool isPresent = !TryGetBoolProperty(info.Properties, "System.Devices.Aep.IsPresent", out bool propPresent) || propPresent;

            string address = ResolveCandidateAddress(info);
            string dedupKey = !string.IsNullOrWhiteSpace(address) ? address : info.Id;
            initialLastSeen.TryGetValue(info.Id, out DateTimeOffset? baselineSeen);

            if (isPaired)
            {
                liveUnpairedIds.Remove(info.Id);
                if (candidates.TryGetValue(dedupKey, out var existingCand) && !existingCand.NeedsRePair)
                {
                    candidates.Remove(dedupKey);
                }
                // Only evict an existing Win32/WinRT NeedsRePair entry if the device actually connected or re-pair is disabled;
                // never evict on transient WinRT IsPresent=false churn during the early-stop window.
                if (!includePairedLiveSync || isConnected)
                {
                    candidates.Remove(dedupKey);
                    return;
                }

                // Never promote a paired AEP from initial onAdded cache replay, IsPresent churn, or stale merged RSSI;
                // require the current onUpdated delta itself to carry negative RSSI or strictly advancing LastSeenTime.
                if (isAdded || !isPresent || !IsSwitchPro1ClassicNameOrId(info.Name, info.Id) ||
                    !Pro1HidTransport.TryParseBluetoothAddress(address, out _) ||
                    !HasLivePairedSyncUpdateEvidence(updateRssiDelta, updateLastSeenDelta, baselineSeen, scanStartUtc, DateTimeOffset.UtcNow))
                {
                    return;
                }

                // Guard against normal wake races where HidBth is already bringing up the active HID interface.
                if (Pro1HidTransport.EnumerateDevices().Any(d => d.Bus == Pro1ConnectionBus.Bluetooth && MatchesHidDeviceMac(d, address)))
                {
                    candidates.Remove(dedupKey);
                    return;
                }

                string pairedName = string.IsNullOrWhiteSpace(info.Name) ? "Switch Pro" : info.Name.Trim();
                var rePairCandidate = new ClassicBluetoothPro1Candidate(
                    DeviceId: info.Id,
                    Name: pairedName,
                    Address: address,
                    IsPaired: true,
                    CanPair: canPair,
                    NeedsRePair: true);

                bool isNewRePair = !candidates.ContainsKey(dedupKey);
                candidates[dedupKey] = rePairCandidate;
                if (isNewRePair)
                {
                    log($"[BT] Found paired Switch Pro actively in SYNC mode {rePairCandidate.Address} name=\"{rePairCandidate.Name}\" rssi={updateRssiDelta?.ToString() ?? "n/a"}");
                }

                if (stopOnSync && Interlocked.Exchange(ref earlyTriggered, 1) == 0)
                {
                    try { scanCts.CancelAfter(TimeSpan.FromMilliseconds(400)); } catch { /* ignored */ }
                }
                return;
            }

            if (!isPresent || isConnected)
            {
                liveUnpairedIds.Remove(info.Id);
                candidates.Remove(dedupKey);
                return;
            }

            int? signalStrength = isAdded ? TryGetIntProperty(info.Properties, "System.Devices.Aep.SignalStrength") : updateRssiDelta;
            DateTimeOffset? lastSeenUtc = isAdded ? baselineSeen : updateLastSeenDelta;
            // Remember evidence within this scan so a later name/CanPair update can complete a genuine discovery.
            if (HasUnpairedInquiryEvidence(
                    isAdded, enumerationCompleted, signalStrength, lastSeenUtc, baselineSeen,
                    scanStartUtc, DateTimeOffset.UtcNow, Stopwatch.GetElapsedTime(watcherStartTicks).TotalMilliseconds))
            {
                liveUnpairedIds.Add(info.Id);
            }

            if (!IsSwitchPro1ClassicCandidate(info.Name, info.Id, isPaired, canPair))
            {
                candidates.Remove(dedupKey);
                return;
            }
            if (!liveUnpairedIds.Contains(info.Id))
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
                initialLastSeen[info.Id] = TryGetDateTimeOffsetProperty(info.Properties, "System.Devices.Aep.Bluetooth.LastSeenTime");
                EvaluateDeviceLocked(info, isAdded: true, updateRssiDelta: null, updateLastSeenDelta: null);
            }
        };

        TypedEventHandler<DeviceWatcher, DeviceInformationUpdate> onUpdated = (_, update) =>
        {
            lock (gate)
            {
                if (tracked.TryGetValue(update.Id, out DeviceInformation? existing))
                {
                    // Capture live delta properties BEFORE merging into existing so stale cached values
                    // (e.g., old RSSI or LastSeenTime) can never trigger paired re-pair on IsPresent churn.
                    string previousAddress = ResolveCandidateAddress(existing);
                    int? updateRssiDelta = TryGetIntProperty(update.Properties, "System.Devices.Aep.SignalStrength");
                    DateTimeOffset? updateLastSeenDelta = TryGetDateTimeOffsetProperty(update.Properties, "System.Devices.Aep.Bluetooth.LastSeenTime");
                    existing.Update(update);
                    if (!string.Equals(previousAddress, ResolveCandidateAddress(existing), StringComparison.OrdinalIgnoreCase))
                    {
                        // An address may arrive after Added. Do not leave the old ID-keyed entry selectable.
                        candidates.Remove(string.IsNullOrWhiteSpace(previousAddress) ? existing.Id : previousAddress);
                        if (!string.IsNullOrWhiteSpace(previousAddress)) liveUnpairedIds.Remove(existing.Id);
                    }
                    EvaluateDeviceLocked(
                        existing,
                        isAdded: false,
                        updateRssiDelta: updateRssiDelta,
                        updateLastSeenDelta: updateLastSeenDelta);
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
                    initialLastSeen.Remove(update.Id);
                    liveUnpairedIds.Remove(update.Id);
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

        // Run a parallel Win32 active Bluetooth inquiry to detect already-paired Switch 1 Pro controllers
        // actively in SYNC pairing mode (WinRT DeviceWatcher often omits inquiry RSSI/LastSeen updates for paired AEPs).
        if (includePairedLiveSync)
        {
            CancellationToken inquiryToken = scanCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await ProbePairedPro1LiveSyncLoopAsync(
                        scanStartUtc,
                        duration,
                        preScanPairedLastSeen,
                        tracked,
                        candidates,
                        gate,
                        () =>
                        {
                            if (!inquiryToken.IsCancellationRequested &&
                                stopOnSync &&
                                Interlocked.Exchange(ref earlyTriggered, 1) == 0)
                            {
                                try { scanCts.CancelAfter(TimeSpan.FromMilliseconds(250)); } catch { /* ignored */ }
                            }
                        },
                        log,
                        inquiryToken).ConfigureAwait(false);
                }
                catch { /* non-fatal best-effort re-pair probe */ }
            });
        }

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
            try { scanCts.Cancel(); } catch { /* ignored */ }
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
    public static Task<PhysicalPro1Device> PairAndAwaitHidDeviceAsync(
        ClassicBluetoothPro1Candidate candidate,
        CancellationToken ct,
        Action<string>? log = null) =>
        PairAndAwaitHidDeviceAsync(candidate, ct, log, verifyPairedSyncAsync: null);

    internal static async Task<PhysicalPro1Device> PairAndAwaitHidDeviceAsync(
        ClassicBluetoothPro1Candidate candidate,
        CancellationToken ct,
        Action<string>? log,
        Func<string, CancellationToken, Task<bool>>? verifyPairedSyncAsync)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ct.ThrowIfCancellationRequested();
        log ??= _ => { };

        // Before touching Windows pairing records on a NeedsRePair candidate, verify the controller has not
        // already reconnected normally over Bluetooth HID since the scan completed.
        if (candidate.NeedsRePair)
        {
            PhysicalPro1Device? alreadyLive = Pro1HidTransport.EnumerateDevices()
                .FirstOrDefault(d => d.Bus == Pro1ConnectionBus.Bluetooth && MatchesHidDeviceMac(d, candidate.Address));
            if (alreadyLive is not null)
            {
                log($"[BT] Switch Pro {candidate.Address} is already connected over Bluetooth HID; skipping unpair.");
                return alreadyLive;
            }
        }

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

        candidate = candidate with { Address = ConfirmPairingAddress(candidate, ResolveCandidateAddress(deviceInfo)) };
        bool alreadyPaired = deviceInfo.Pairing?.IsPaired == true;
        bool alreadyConnected = TryGetBoolProperty(deviceInfo.Properties, "System.Devices.Aep.IsConnected", out bool aepConnected) && aepConnected;
        if (alreadyPaired && candidate.NeedsRePair && !alreadyConnected)
        {
            // Mandatory fresh live-inquiry verification + post-inquiry cancellation, HID, and AEP re-checks
            // immediately before UnpairAsync so cancelling, reconnecting, or an offline controller can
            // never lose an existing Windows Bluetooth pairing.
            RePairPreflightOutcome preflight = await ExecuteRePairPreflightAndUnpairAsync(
                candidate.Address,
                verifyStillInSyncAsync: verifyPairedSyncAsync ?? ((mac, token) => VerifyPairedPro1StillInSyncModeAsync(mac, log, token)),
                findLiveBluetoothHid: () => Pro1HidTransport.EnumerateDevices()
                    .FirstOrDefault(d => d.Bus == Pro1ConnectionBus.Bluetooth && MatchesHidDeviceMac(d, candidate.Address)),
                refreshAepStatusAsync: async token =>
                {
                    DeviceInformation? latest = await DeviceInformation.CreateFromIdAsync(
                            candidate.DeviceId,
                            RequestedProperties,
                            DeviceInformationKind.AssociationEndpoint)
                        .AsTask(token).ConfigureAwait(false);
                    if (latest is null || latest.Pairing is null ||
                        !TryGetBoolProperty(latest.Properties, "System.Devices.Aep.IsConnected", out bool latestConnected))
                    {
                        throw new IOException("Could not verify the current Switch Pro Bluetooth state. Scan again.");
                    }
                    ConfirmPairingAddress(candidate, ResolveCandidateAddress(latest));
                    deviceInfo = latest;
                    return (latest.Pairing.IsPaired, latestConnected);
                },
                unpairAsync: async token =>
                {
                    token.ThrowIfCancellationRequested();
                    DeviceUnpairingResult res = await deviceInfo.Pairing!.UnpairAsync().AsTask(token).ConfigureAwait(false);
                    return res.Status;
                },
                log,
                ct).ConfigureAwait(false);

            if (preflight.Status == RePairPreflightStatus.AlreadyConnectedOverHid && preflight.LiveHidDevice is not null)
            {
                return preflight.LiveHidDevice;
            }

            if (preflight.Status == RePairPreflightStatus.AlreadyConnectedOverAep)
            {
                // Controller reconnected normally over Bluetooth while verification ran; await its HID interface without unpairing.
                return await WaitForMatchingHidAsync(
                    candidate.Address, Pro1HidTransport.EnumerateDevices, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false)
                    ?? throw new IOException(
                        "Switch Pro reconnected over Bluetooth while verifying pairing mode, but its HID interface did not become ready. Retry Connect.");
            }

            if (preflight.Status == RePairPreflightStatus.NotInSyncMode)
            {
                throw new IOException(
                    "Switch Pro is no longer in Bluetooth pairing mode; kept existing Windows pairing intact. " +
                    "Hold the top sync button until the LEDs flash and retry.");
            }

            // Give Windows Bluetooth stack a brief moment to refresh the AEP to unpaired + pairable state before re-pairing.
            // Windows may temporarily remove and recreate the AEP node after UnpairAsync, so tolerate transient lookup errors.
            bool readyToRePair = false;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                DeviceInformation? refreshed = null;
                try
                {
                    refreshed = await DeviceInformation.CreateFromIdAsync(
                            candidate.DeviceId,
                            RequestedProperties,
                            DeviceInformationKind.AssociationEndpoint)
                        .AsTask(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch { /* transient 0x80070490 while Windows rebuilds the AEP */ }

                if (refreshed is null)
                {
                    string? relocatedId = await TryResolveClassicAepDeviceIdByMacAsync(candidate.Address, ct).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(relocatedId))
                    {
                        try
                        {
                            refreshed = await DeviceInformation.CreateFromIdAsync(
                                    relocatedId,
                                    RequestedProperties,
                                    DeviceInformationKind.AssociationEndpoint)
                                .AsTask(ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { /* retry next tick */ }
                    }
                }

                if (refreshed is not null)
                {
                    string refreshedAddress = ResolveCandidateAddress(refreshed);
                    if (string.IsNullOrWhiteSpace(refreshedAddress)) continue;
                    ConfirmPairingAddress(candidate, refreshedAddress);
                    deviceInfo = refreshed;
                    alreadyPaired = deviceInfo.Pairing?.IsPaired == true;
                    if (!alreadyPaired && deviceInfo.Pairing?.CanPair == true)
                    {
                        readyToRePair = true;
                        break;
                    }
                }
            }

            if (!readyToRePair && alreadyPaired)
            {
                throw new IOException(
                    "Cleared stale Windows Bluetooth pairing for Switch Pro, but Windows did not finish resetting it in time. " +
                    "Hold the top sync button and click Connect again.");
            }
        }
        else if (alreadyPaired && candidate.NeedsRePair && alreadyConnected)
        {
            log($"[BT] Switch Pro {candidate.Address} reconnected normally before unpair; waiting for HID interface...");
        }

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
                ct.ThrowIfCancellationRequested();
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

        PhysicalPro1Device matched = await WaitForMatchingHidAsync(
            candidate.Address, Pro1HidTransport.EnumerateDevices, HidAwaitTimeout, ct).ConfigureAwait(false)
            ?? throw new IOException(
                "Switch Pro paired over Bluetooth, but Windows did not expose its HID gamepad interface in time. " +
                "Press a button on the controller and click Connect again, or check Windows Bluetooth Settings.");
        log($"[BT] Switch Pro HID interface ready: {matched.DisplayLabel}");
        return matched;
    }

    internal static string ConfirmPairingAddress(ClassicBluetoothPro1Candidate candidate, string currentAddress)
    {
        // A newly advertised endpoint can acquire its address after discovery. Re-pair must
        // always be bound to the exact address explicitly selected before verification.
        if (!Pro1HidTransport.TryParseBluetoothAddress(currentAddress, out ulong current) ||
            ((candidate.NeedsRePair || !string.IsNullOrWhiteSpace(candidate.Address)) &&
             (!Pro1HidTransport.TryParseBluetoothAddress(candidate.Address, out ulong expected) || current != expected)))
        {
            throw new IOException("Could not confirm the selected Switch Pro Bluetooth address. Scan again.");
        }
        return Pro1HidTransport.FormatBluetoothAddress(current);
    }

    internal static async Task<PhysicalPro1Device?> WaitForMatchingHidAsync(
        string targetAddress,
        Func<IReadOnlyList<PhysicalPro1Device>> enumerate,
        TimeSpan timeout,
        CancellationToken ct)
    {
        // Another paired controller may wake while Windows creates the target HID node.
        // A new parent ID alone cannot establish ownership of that node.
        Stopwatch sw = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            PhysicalPro1Device? matched = enumerate().FirstOrDefault(d => MatchesHidDeviceMac(d, targetAddress));
            ct.ThrowIfCancellationRequested();
            if (matched is not null || sw.Elapsed >= timeout) return matched;
            await Task.Delay(HidPollInterval, ct).ConfigureAwait(false);
        }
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

        string normalizedSource = source.Replace(":", string.Empty, StringComparison.Ordinal)
                                        .Replace("-", string.Empty, StringComparison.Ordinal);
        int start = 0;
        while ((start = normalizedSource.IndexOf(compactMac, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = start + compactMac.Length;
            if ((start == 0 || !Uri.IsHexDigit(normalizedSource[start - 1])) &&
                (end == normalizedSource.Length || !Uri.IsHexDigit(normalizedSource[end])))
            {
                return true;
            }
            start++;
        }
        return false;
    }

    private static async Task ProbePairedPro1LiveSyncLoopAsync(
        DateTimeOffset scanStartUtc,
        TimeSpan maxDuration,
        Dictionary<string, DateTime?> preScanPairedLastSeen,
        Dictionary<string, DeviceInformation> tracked,
        Dictionary<string, ClassicBluetoothPro1Candidate> candidates,
        object gate,
        Action onMatched,
        Action<string> log,
        CancellationToken ct)
    {
        Stopwatch elapsed = Stopwatch.StartNew();

        // Delay the first blocking Win32 inquiry briefly so fast Switch 2 BLE matches or waking Pro 1 HID
        // connections finish cleanly without radio contention from a Classic BT HCI inquiry.
        try
        {
            await Task.Delay(1000, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!ct.IsCancellationRequested && elapsed.Elapsed + TimeSpan.FromSeconds(3.5) < maxDuration)
        {
            if (!await Win32InquiryGate.WaitAsync(0, ct).ConfigureAwait(false))
            {
                try { await Task.Delay(350, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }

            IReadOnlyList<(string Address, string Name)> found;
            try
            {
                if (ct.IsCancellationRequested || elapsed.Elapsed + TimeSpan.FromSeconds(3.5) >= maxDuration)
                {
                    return;
                }

                found = FindPairedPro1AnsweringLiveInquiry(
                    scanStartUtc,
                    preScanPairedLastSeen,
                    timeoutMultiplier: 2);
            }
            finally
            {
                Win32InquiryGate.Release();
            }

            if (ct.IsCancellationRequested) return;

            if (found.Count > 0)
            {
                IReadOnlyList<PhysicalPro1Device> activeBtHids = Pro1HidTransport.EnumerateDevices()
                    .Where(d => d.Bus == Pro1ConnectionBus.Bluetooth)
                    .ToArray();

                bool addedAny = false;
                foreach (var (addr, name) in found)
                {
                    if (activeBtHids.Any(h => MatchesHidDeviceMac(h, addr)))
                    {
                        continue;
                    }

                    string? deviceId = null;
                    lock (gate)
                    {
                        foreach (DeviceInformation trackedInfo in tracked.Values)
                        {
                            if (string.Equals(ResolveCandidateAddress(trackedInfo), addr, StringComparison.OrdinalIgnoreCase))
                            {
                                deviceId = trackedInfo.Id;
                                break;
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(deviceId))
                    {
                        deviceId = await TryResolveClassicAepDeviceIdByMacAsync(addr, ct).ConfigureAwait(false);
                    }

                    if (string.IsNullOrEmpty(deviceId) || ct.IsCancellationRequested)
                    {
                        continue;
                    }

                    var candidate = new ClassicBluetoothPro1Candidate(
                        DeviceId: deviceId,
                        Name: string.IsNullOrWhiteSpace(name) ? "Switch Pro" : name.Trim(),
                        Address: addr,
                        IsPaired: true,
                        CanPair: true,
                        NeedsRePair: true);

                    lock (gate)
                    {
                        bool isNew = !candidates.ContainsKey(addr);
                        candidates[addr] = candidate;
                        if (isNew)
                        {
                            addedAny = true;
                            log($"[BT] Detected paired Switch Pro actively in SYNC mode via live inquiry: {addr} name=\"{candidate.Name}\"");
                        }
                    }
                }

                if (addedAny)
                {
                    onMatched();
                    return;
                }
            }

            try
            {
                await Task.Delay(350, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static Dictionary<string, DateTime?> SnapshotPairedLastSeenByMac()
    {
        var snapshot = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var search = new Win32BtNative.BluetoothDeviceSearchParams
            {
                Size = (uint)Marshal.SizeOf<Win32BtNative.BluetoothDeviceSearchParams>(),
                ReturnAuthenticated = true,
                ReturnRemembered = true,
                ReturnUnknown = false,
                ReturnConnected = true,
                IssueInquiry = false,
                TimeoutMultiplier = 0,
                RadioHandle = IntPtr.Zero
            };
            var info = new Win32BtNative.BluetoothDeviceInfo
            {
                Size = (uint)Marshal.SizeOf<Win32BtNative.BluetoothDeviceInfo>()
            };

            IntPtr findHandle = Win32BtNative.BluetoothFindFirstDevice(ref search, ref info);
            if (findHandle == IntPtr.Zero)
            {
                return snapshot;
            }

            try
            {
                do
                {
                    string mac = Pro1HidTransport.FormatBluetoothAddress(info.Address);
                    snapshot[mac] = info.LastSeen.ToDateTimeOrNull();
                    info.Size = (uint)Marshal.SizeOf<Win32BtNative.BluetoothDeviceInfo>();
                }
                while (Win32BtNative.BluetoothFindNextDevice(findHandle, ref info));
            }
            finally
            {
                Win32BtNative.BluetoothFindDeviceClose(findHandle);
            }
        }
        catch { /* best-effort snapshot */ }
        return snapshot;
    }

    private static async Task<string?> TryResolveClassicAepDeviceIdByMacAsync(string normalizedMac, CancellationToken ct)
    {
        try
        {
            DeviceInformationCollection all = await DeviceInformation.FindAllAsync(
                    ClassicBluetoothAqsFilter,
                    RequestedProperties,
                    DeviceInformationKind.AssociationEndpoint)
                .AsTask(ct).ConfigureAwait(false);
            foreach (DeviceInformation info in all)
            {
                if (string.Equals(ResolveCandidateAddress(info), normalizedMac, StringComparison.OrdinalIgnoreCase))
                {
                    return info.Id;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* non-fatal */ }
        return null;
    }

    internal static async Task<RePairPreflightOutcome> ExecuteRePairPreflightAndUnpairAsync(
        string candidateAddress,
        Func<string, CancellationToken, Task<bool>> verifyStillInSyncAsync,
        Func<PhysicalPro1Device?> findLiveBluetoothHid,
        Func<CancellationToken, Task<(bool IsPaired, bool IsConnected)>> refreshAepStatusAsync,
        Func<CancellationToken, Task<DeviceUnpairingResultStatus>> unpairAsync,
        Action<string> log,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (!Pro1HidTransport.TryParseBluetoothAddress(candidateAddress, out _))
        {
            throw new IOException("Could not confirm the selected Switch Pro Bluetooth address. Scan again.");
        }
        bool stillInSync = await verifyStillInSyncAsync(candidateAddress, ct).ConfigureAwait(false);

        // 1. Re-check cancellation immediately after verification (sync Win32 inquiry cannot abort mid-call).
        ct.ThrowIfCancellationRequested();

        // 2. Always check if the physical HID interface came online while verification ran.
        PhysicalPro1Device? reconnectedHid = findLiveBluetoothHid();
        ct.ThrowIfCancellationRequested();
        if (reconnectedHid is not null)
        {
            log($"[BT] Switch Pro {candidateAddress} reconnected over Bluetooth HID during pre-unpair check; skipping unpair.");
            return new RePairPreflightOutcome(RePairPreflightStatus.AlreadyConnectedOverHid, reconnectedHid);
        }

        // A successful reconnect is absent from the SYNC inquiry. Windows may expose its
        // connected AEP before the HID interface, so always refresh even on a negative result.
        var (stillPaired, nowConnected) = await refreshAepStatusAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        if (nowConnected)
        {
            log($"[BT] Switch Pro {candidateAddress} is now connected in Windows Bluetooth; skipping unpair.");
            return new RePairPreflightOutcome(RePairPreflightStatus.AlreadyConnectedOverAep);
        }

        // Final HID + cancellation check immediately before initiating UnpairAsync.
        reconnectedHid = findLiveBluetoothHid();
        ct.ThrowIfCancellationRequested();
        if (reconnectedHid is not null)
        {
            log($"[BT] Switch Pro {candidateAddress} appeared over Bluetooth HID right before unpair; skipping unpair.");
            return new RePairPreflightOutcome(RePairPreflightStatus.AlreadyConnectedOverHid, reconnectedHid);
        }

        if (!stillInSync)
        {
            log($"[BT] Aborting unpair for {candidateAddress}: controller did not answer live SYNC verification.");
            return new RePairPreflightOutcome(RePairPreflightStatus.NotInSyncMode);
        }
        if (!stillPaired)
        {
            return new RePairPreflightOutcome(RePairPreflightStatus.Unpaired);
        }

        log($"[BT] Switch Pro {candidateAddress} confirmed live in SYNC mode; clearing stale Windows pairing...");
        ct.ThrowIfCancellationRequested();
        DeviceUnpairingResultStatus unpairStatus = await unpairAsync(ct).ConfigureAwait(false);
        log($"[BT] Unpair completed with status: {unpairStatus}");
        if (unpairStatus is not (DeviceUnpairingResultStatus.Unpaired or DeviceUnpairingResultStatus.AlreadyUnpaired))
        {
            throw new IOException(
                $"Failed to clear stale Windows Bluetooth pairing for Switch Pro ({unpairStatus}). " +
                "Remove 'Pro Controller' in Windows Bluetooth Settings and retry.");
        }

        return new RePairPreflightOutcome(RePairPreflightStatus.Unpaired);
    }

    internal static async Task<bool> VerifyPairedPro1StillInSyncModeAsync(
        string normalizedMac,
        Action<string> log,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(normalizedMac))
        {
            return false;
        }

        if (Pro1HidTransport.EnumerateDevices().Any(d =>
                d.Bus == Pro1ConnectionBus.Bluetooth && MatchesHidDeviceMac(d, normalizedMac)))
        {
            return false;
        }

        await Win32InquiryGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            // Align just ahead of the next whole-second boundary (<= 1s) BEFORE snapshotting baseline + probeStartUtc
            // back-to-back, so (1) there is zero delay gap between baseline and probe start for cache updates to sneak in,
            // and (2) 1-second-truncated Windows stLastSeen values from real responses during the 2.56s inquiry land >= probeStartUtc.
            int ms = DateTimeOffset.UtcNow.Millisecond;
            int alignDelayMs = ms < 850 ? (880 - ms) : (1880 - ms);
            await Task.Delay(alignDelayMs, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            Dictionary<string, DateTime?> baseline = SnapshotPairedLastSeenByMac();
            DateTimeOffset probeStartUtc = DateTimeOffset.UtcNow;

            IReadOnlyList<(string Address, string Name)> live = await Task.Run(
                () => FindPairedPro1AnsweringLiveInquiry(probeStartUtc, baseline, timeoutMultiplier: 2, strictPreUnpair: true),
                ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            bool confirmed = live.Any(x => string.Equals(x.Address, normalizedMac, StringComparison.OrdinalIgnoreCase));
            log($"[BT] Pre-unpair live SYNC verification for {normalizedMac}: confirmed={confirmed}");
            return confirmed;
        }
        finally
        {
            Win32InquiryGate.Release();
        }
    }

    private static IReadOnlyList<(string Address, string Name)> FindPairedPro1AnsweringLiveInquiry(
        DateTimeOffset scanStartUtc,
        Dictionary<string, DateTime?> preScanPairedLastSeen,
        byte timeoutMultiplier,
        bool strictPreUnpair = false)
    {
        var results = new List<(string Address, string Name)>();
        try
        {
            var search = new Win32BtNative.BluetoothDeviceSearchParams
            {
                Size = (uint)Marshal.SizeOf<Win32BtNative.BluetoothDeviceSearchParams>(),
                ReturnAuthenticated = true,
                ReturnRemembered = false,
                ReturnUnknown = false,
                ReturnConnected = false,
                IssueInquiry = true,
                TimeoutMultiplier = timeoutMultiplier,
                RadioHandle = IntPtr.Zero
            };
            var info = new Win32BtNative.BluetoothDeviceInfo
            {
                Size = (uint)Marshal.SizeOf<Win32BtNative.BluetoothDeviceInfo>()
            };

            IntPtr findHandle = Win32BtNative.BluetoothFindFirstDevice(ref search, ref info);
            if (findHandle == IntPtr.Zero)
            {
                return results;
            }

            try
            {
                DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
                do
                {
                    string mac = Pro1HidTransport.FormatBluetoothAddress(info.Address);
                    DateTime? lastSeen = info.LastSeen.ToDateTimeOrNull();
                    preScanPairedLastSeen.TryGetValue(mac, out DateTime? baselineLastSeen);
                    bool matched = strictPreUnpair
                        ? IsStrictPreUnpairLiveInquiryConfirmed(
                            info.Name,
                            info.Authenticated,
                            info.Connected,
                            lastSeen,
                            baselineLastSeen,
                            scanStartUtc,
                            nowUtc)
                        : IsPairedPro1LiveInquiryCandidate(
                            info.Name,
                            info.Authenticated,
                            info.Connected,
                            lastSeen,
                            baselineLastSeen,
                            scanStartUtc,
                            nowUtc);
                    if (matched)
                    {
                        results.Add((mac, info.Name ?? "Pro Controller"));
                    }

                    info.Size = (uint)Marshal.SizeOf<Win32BtNative.BluetoothDeviceInfo>();
                }
                while (Win32BtNative.BluetoothFindNextDevice(findHandle, ref info));
            }
            finally
            {
                Win32BtNative.BluetoothFindDeviceClose(findHandle);
            }
        }
        catch { /* best-effort Win32 inquiry */ }
        return results;
    }

    internal static class Win32BtNative
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct SystemTime
        {
            public ushort Year;
            public ushort Month;
            public ushort DayOfWeek;
            public ushort Day;
            public ushort Hour;
            public ushort Minute;
            public ushort Second;
            public ushort Milliseconds;

            public DateTime? ToDateTimeOrNull()
            {
                if (Year < 2000 || Month is < 1 or > 12 || Day is < 1 or > 31 ||
                    Hour > 23 || Minute > 59 || Second > 59)
                {
                    return null;
                }

                try
                {
                    return new DateTime(Year, Month, Day, Hour, Minute, Second, Math.Min((int)Milliseconds, 999), DateTimeKind.Unspecified);
                }
                catch
                {
                    return null;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BluetoothDeviceSearchParams
        {
            public uint Size;
            [MarshalAs(UnmanagedType.Bool)] public bool ReturnAuthenticated;
            [MarshalAs(UnmanagedType.Bool)] public bool ReturnRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool ReturnUnknown;
            [MarshalAs(UnmanagedType.Bool)] public bool ReturnConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool IssueInquiry;
            public byte TimeoutMultiplier;
            public IntPtr RadioHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct BluetoothDeviceInfo
        {
            public uint Size;
            public ulong Address;
            public uint ClassOfDevice;
            [MarshalAs(UnmanagedType.Bool)] public bool Connected;
            [MarshalAs(UnmanagedType.Bool)] public bool Remembered;
            [MarshalAs(UnmanagedType.Bool)] public bool Authenticated;
            public SystemTime LastSeen;
            public SystemTime LastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string Name;
        }

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern IntPtr BluetoothFindFirstDevice(ref BluetoothDeviceSearchParams searchParams, ref BluetoothDeviceInfo deviceInfo);

        [DllImport("bthprops.cpl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BluetoothFindNextDevice(IntPtr findHandle, ref BluetoothDeviceInfo deviceInfo);

        [DllImport("bthprops.cpl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BluetoothFindDeviceClose(IntPtr findHandle);
    }
}
