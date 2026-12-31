using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Platform.Transport;

namespace Gamepadly.Desktop.Windows.Service;

/// <summary>
/// Tracks the user's target separately from the device displayed during a live connection.
/// Scan results and the active HID are never sufficient to authorize a re-pair.
/// </summary>
public sealed class DeviceSelectionPolicy
{
    public ControllerKind? PreferredKind { get; private set; }
    public string? ExplicitHidPath { get; private set; }
    private ClassicBluetoothPro1Candidate? _classic;
    private string? _bleAddress;
    public JoyCon2ConnectTarget? ExplicitJoyCon2 { get; private set; }

    public void SelectModel(ControllerKind? kind)
    {
        PreferredKind = kind;
        ClearDeviceChoice();
    }

    public void ClearDeviceChoice()
    {
        ExplicitHidPath = null;
        _classic = null;
        _bleAddress = null;
        ExplicitJoyCon2 = null;
    }

    public void SelectDevice(
        string? hidPath = null,
        ClassicBluetoothPro1Candidate? classic = null,
        string? bleAddress = null,
        JoyCon2ConnectTarget? joyCon2 = null)
    {
        if (hidPath is not null || classic is not null) PreferredKind = ControllerKind.Switch1Pro;
        else if (bleAddress is not null) PreferredKind = ControllerKind.Switch2Pro;
        else if (joyCon2 is not null) PreferredKind = ControllerKind.JoyCon2Pair;
        ExplicitHidPath = hidPath;
        _classic = classic;
        _bleAddress = bleAddress;
        ExplicitJoyCon2 = joyCon2;
    }

    public bool IsUserSelected(
        string? hidPath = null,
        ClassicBluetoothPro1Candidate? classic = null,
        string? bleAddress = null,
        JoyCon2ConnectTarget? joyCon2 = null)
    {
        if (classic is not null)
        {
            return _classic is { } selected &&
                selected.IsPaired == classic.IsPaired && selected.NeedsRePair == classic.NeedsRePair &&
                Same(selected.DeviceId, classic.DeviceId) && Same(selected.Address, classic.Address);
        }
        if (joyCon2 is not null)
        {
            return MatchesJoyCon2(ExplicitJoyCon2, joyCon2);
        }
        return (hidPath is not null && Same(ExplicitHidPath, hidPath)) ||
               (bleAddress is not null && Same(_bleAddress, bleAddress));
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    public static bool MatchesJoyCon2(JoyCon2ConnectTarget? item, JoyCon2ConnectTarget? target) =>
        item is not null && target is not null &&
        Same(item.LeftAddress, target.LeftAddress) && Same(item.RightAddress, target.RightAddress);

    public JoyCon2ConnectTarget JoyCon2AfterDisconnect(JoyCon2ConnectTarget displayed, BridgeSettings settings)
    {
        if (ExplicitJoyCon2 is not null) return ExplicitJoyCon2;
        // The last membership event may have displayed only the side that powered off second.
        return settings.LastPreferredWirelessDevice == BridgeSettings.PreferredTargetJoyCon2Pair &&
            settings.LastJoyCon2LeftAddress is { } left && settings.LastJoyCon2RightAddress is { } right
            ? new(left, right, IsRememberedFallback: true)
            : displayed;
    }

    public static IReadOnlyList<JoyCon2ConnectTarget> JoyCon2Pairs(
        string? scannedLeft, string? scannedRight, BridgeSettings settings, JoyCon2ConnectTarget? selected)
    {
        var pairs = new List<JoyCon2ConnectTarget>();
        string? left = scannedLeft ?? settings.LastJoyCon2LeftAddress;
        string? right = scannedRight ?? settings.LastJoyCon2RightAddress;
        if (!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right))
        {
            pairs.Add(new(left, right, IsRememberedFallback: scannedLeft is null && scannedRight is null));
        }
        // Keep the exact selected pair available even when another same-side controller advertises first.
        if (selected is { LeftAddress: not null, RightAddress: not null } &&
            !pairs.Any(p => MatchesJoyCon2(p, selected)))
        {
            pairs.Add(selected);
        }
        return pairs;
    }

    public static string[] Pro1Labels(IReadOnlyList<(string Label, string? Address, bool RequiresSync)> devices)
    {
        string[] labels = devices.Select(d => d.Label).ToArray();
        foreach (var group in Enumerable.Range(0, devices.Count)
            .GroupBy(i => devices[i].Label, StringComparer.OrdinalIgnoreCase))
        {
            int ordinal = 0;
            foreach (int i in group)
            {
                ordinal++;
                string? address = devices[i].Address;
                if (group.Count() == 1 && (!devices[i].RequiresSync || address is not { Length: >= 5 })) continue;
                string suffix = address is { Length: >= 5 } &&
                    group.Count(j => devices[j].Address?.EndsWith(address[^5..], StringComparison.OrdinalIgnoreCase) == true) == 1
                    ? address[^5..] : $"#{ordinal}";
                labels[i] += $" · {suffix}";
            }
        }
        return labels;
    }

    public void Pro1Connected(string? activeHidPath)
    {
        // Remember a path only when the user actually selected it. A pairing choice is single-use.
        _classic = null;
        if (!Same(activeHidPath, ExplicitHidPath))
        {
            ExplicitHidPath = null;
        }
    }

    public string? WiredPreview(
        IReadOnlyList<PhysicalPro2UsbDevice> pro2Devices,
        IReadOnlyList<PhysicalPro1Device> pro1Devices)
    {
        if ((PreferredKind is null or ControllerKind.Switch2Pro) && pro2Devices.Count > 0)
        {
            return $"{pro2Devices[0].ProductName} (USB-C)";
        }
        return PreferredKind is null or ControllerKind.Switch1Pro
            ? pro1Devices.FirstOrDefault(d => d.Bus == Pro1ConnectionBus.Usb)?.DisplayLabel
            : null;
    }

    public readonly record struct ScanSelection(
        bool Found,
        string? BleAddress = null,
        string? JoyCon2Key = null,
        bool RequiresSyncSelection = false);

    public ScanSelection? ResolveScan(
        ControllerKind? requestedKind,
        BridgeControllerService.WirelessScanRaceResult race,
        IReadOnlyList<PhysicalPro1Device> detectedPro1,
        ConnectionModePreference mode,
        CancellationToken scanToken = default)
    {
        if (scanToken.IsCancellationRequested || requestedKind != PreferredKind) return null;

        // Manual Scan enumerates only metadata. Leave HID validation to Connect and never
        // pin an inactive BLE HID node or promote the first SYNC candidate to a user choice.
        bool acceptsPro1 = PreferredKind is null or ControllerKind.Switch1Pro;
        bool hasPro1Hid = acceptsPro1 && detectedPro1.Any(d =>
            !d.IsBleHid && (mode != ConnectionModePreference.Ble || d.Bus == Pro1ConnectionBus.Bluetooth));
        if (hasPro1Hid)
        {
            return new ScanSelection(true);
        }

        var winner = BridgeControllerService.ResolveWirelessScanWinner(race, PreferredKind);
        if (winner == BridgeControllerService.WirelessScanWinner.Ble)
        {
            var first = race.BleCandidates.First(c => BridgeControllerService.MatchesBleTarget(c, PreferredKind));
            if (!Pro2ProtocolConstants.IsJoyCon2(first.DeviceKind))
            {
                return new ScanSelection(true, BleAddress: first.FormattedAddress);
            }

            bool hasLeft = race.BleCandidates.Any(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Left);
            bool hasRight = race.BleCandidates.Any(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Right);
            return new ScanSelection(true, JoyCon2Key: hasLeft && hasRight
                ? BridgeSettings.PreferredTargetJoyCon2Pair
                : hasLeft ? BridgeSettings.PreferredTargetJoyCon2Left : BridgeSettings.PreferredTargetJoyCon2Right);
        }

        if (winner == BridgeControllerService.WirelessScanWinner.ClassicPro1)
        {
            return new ScanSelection(true, RequiresSyncSelection: race.ClassicBtCandidates.All(c => c.NeedsRePair || c.IsPaired));
        }
        return new ScanSelection(winner == BridgeControllerService.WirelessScanWinner.WakingPro1 ||
            (acceptsPro1 && detectedPro1.Any(d => d.IsBleHid)));
    }
}
