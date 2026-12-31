using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Platform.Transport;
using static Gamepadly.Desktop.Windows.Service.BridgeControllerService;
using FakePad = Gamepadly.Desktop.Windows.Tests.WindowsRuntimeTests.FakeControllerTransport;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class WirelessDiscoveryTests
{
    private static readonly BleScanCandidate Pro2 =
        new(0x112233445566, "11:22:33:44:55:66", "Switch 2 Pro", -40, true, 120);
    private static readonly ClassicBluetoothPro1Candidate Sync =
        new("classic", "Pro Controller", "AA:BB:CC:DD:EE:FF", IsPaired: true, CanPair: true, NeedsRePair: true);
    private static readonly ClassicBluetoothPro1Candidate Fresh =
        new("new", "Pro Controller", "11:22:33:44:55:77", IsPaired: false, CanPair: true);
    private static readonly PhysicalPro1Device Sleeping =
        new("hid-a", "a", "a", Pro1ConnectionBus.Bluetooth, 49, 49, "A", IsBleHid: true);

    [Theory]
    [InlineData(null, null)]
    [InlineData(ControllerKind.Switch1Pro, "Switch Pro")]
    [InlineData(ControllerKind.Switch2Pro, "Switch 2 Pro")]
    [InlineData(ControllerKind.JoyCon2Pair, "Joy-Con 2")]
    public void ScanMessagesIdentifyOnlyTheRequestedModel(ControllerKind? kind, string? model)
    {
        var target = new WirelessScanTarget(kind);
        var error = new ControllerNotFoundException(target);

        Assert.Equal(model, target.ModelName);
        Assert.Equal($"Scanning for {model ?? "Switch Pro / Joy-Con 2"}...", target.Status);
        Assert.Equal(target, error.Target);
        Assert.StartsWith($"No {model ?? "Switch Pro or Joy-Con 2"} ", error.Message);
    }

    [Theory]
    [InlineData(BleScanFailureReason.NoBluetoothAdapter, false)]
    [InlineData(BleScanFailureReason.BluetoothRadioOff, false)]
    [InlineData(BleScanFailureReason.BluetoothDisabledByPolicy, false)]
    [InlineData(BleScanFailureReason.NoBluetoothAdapter, true)]
    [InlineData(BleScanFailureReason.BluetoothRadioOff, true)]
    [InlineData(BleScanFailureReason.BluetoothDisabledByPolicy, true)]
    public async Task UnavailableBluetoothStopsWaitingAndPreservesTheError(BleScanFailureReason reason, bool manualScan)
    {
        using var hid = new CancellationTokenSource();
        using var ble = new CancellationTokenSource();
        using var bt = new CancellationTokenSource();
        var error = new BleScanException(reason, "Bluetooth unavailable");
        var pendingHid = new TaskCompletionSource<IControllerTransport?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingClassic = new TaskCompletionSource<IReadOnlyList<ClassicBluetoothPro1Candidate>>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Connect has a pending HID poll even if Classic has already returned an empty list.
        // Manual Scan has no HID task but may still have a pending Classic watcher.
        if (manualScan) pendingHid.SetResult(null);
        else pendingClassic.SetResult([]);
        var race = await AwaitWirelessScanRaceAsync(
            pendingHid.Task.WaitAsync(hid.Token), Task.FromException<IReadOnlyList<BleScanCandidate>>(error),
            pendingClassic.Task.WaitAsync(bt.Token), hid, ble, bt, null, null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Same(error, race.BleError);
        Assert.True(manualScan ? bt.IsCancellationRequested : hid.IsCancellationRequested);
    }

    [Theory]
    [InlineData(BleScanFailureReason.BluetoothLowEnergyUnsupported)]
    [InlineData(BleScanFailureReason.BluetoothWatcherError)]
    public async Task BleOnlyFailureStillAllowsClassicDiscovery(BleScanFailureReason reason)
    {
        using var hid = new CancellationTokenSource();
        using var ble = new CancellationTokenSource();
        using var bt = new CancellationTokenSource();
        var pending = new TaskCompletionSource<IReadOnlyList<ClassicBluetoothPro1Candidate>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var race = AwaitWirelessScanRaceAsync(
            Task.FromResult<IControllerTransport?>(null),
            Task.FromException<IReadOnlyList<BleScanCandidate>>(new BleScanException(reason, "BLE unavailable")),
            pending.Task.WaitAsync(bt.Token), hid, ble, bt, null, null, CancellationToken.None);
        Assert.False(bt.IsCancellationRequested);
        Assert.False(hid.IsCancellationRequested);
        pending.SetResult([Fresh]);
        Assert.Equal(Fresh, Assert.Single((await race).ClassicBtCandidates));
    }

    [Theory]
    [InlineData(ControllerKind.Switch1Pro)]
    [InlineData(null)]
    public async Task SyncOnlyDoesNotPreventTheNextHidPoll(ControllerKind? target)
    {
        using var hid = new CancellationTokenSource();
        using var ble = new CancellationTokenSource();
        using var bt = new CancellationTokenSource();
        var live = new FakePad(ControllerKind.Switch1Pro);
        int polls = 0;
        var probe = Pro1BluetoothConnector.ProbeAsync(
            () => ++polls == 1 ? [] : [Sleeping with { HidPath = "hid-b" }],
            (_, _) => Task.FromResult<IControllerTransport>(live),
            TimeSpan.FromSeconds(3), TimeSpan.Zero, _ => { }, CancellationToken.None, hid.Token);
        var race = await AwaitWirelessScanRaceAsync(probe,
            Task.FromResult<IReadOnlyList<BleScanCandidate>>([]),
            Task.FromResult<IReadOnlyList<ClassicBluetoothPro1Candidate>>([Sync]),
            hid, ble, bt, target, null, CancellationToken.None);
        Assert.Equal(2, polls);
        Assert.Same(live, race.WakingPro1Transport);
        Assert.Equal(WirelessScanWinner.WakingPro1, ResolveWirelessScanWinner(race, target));
    }

    [Fact]
    public async Task SyncHintRemainsAvailableIfNoOtherControllerWakes()
    {
        using var hid = new CancellationTokenSource();
        using var ble = new CancellationTokenSource();
        using var bt = new CancellationTokenSource();
        var endOfWindow = new TaskCompletionSource<IControllerTransport?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = AwaitWirelessScanRaceAsync(endOfWindow.Task.WaitAsync(hid.Token),
            Task.FromResult<IReadOnlyList<BleScanCandidate>>([]),
            Task.FromResult<IReadOnlyList<ClassicBluetoothPro1Candidate>>([Sync]),
            hid, ble, bt, ControllerKind.Switch1Pro, null, CancellationToken.None);
        Assert.False(hid.IsCancellationRequested);
        endOfWindow.SetResult(null);
        var result = await pending;
        Assert.Equal(WirelessScanWinner.ClassicPro1, ResolveWirelessScanWinner(result, ControllerKind.Switch1Pro));
        var candidate = Assert.Single(result.ClassicBtCandidates);
        var ex = Assert.Throws<IOException>(() => EnsurePairingAllowed(candidate, isUserSelectedDevice: false));
        Assert.Equal(Pro1RePairSelectionRequiredMessage, ex.Message);
    }

    [Theory]
    [InlineData(ControllerKind.Switch2Pro)]
    [InlineData(ControllerKind.JoyCon2Pair)]
    public void OtherModelsNeverFallBackToSync(ControllerKind target)
    {
        var race = new WirelessScanRaceResult(null, [], [Sync], null);
        Assert.Equal(WirelessScanWinner.None, ResolveWirelessScanWinner(race, target));
        // A generic scan may display SYNC, but cannot authorize re-pairing.
        Assert.Equal(WirelessScanWinner.ClassicPro1, ResolveWirelessScanWinner(race, null));
        var ex = Assert.Throws<IOException>(() => EnsurePairingAllowed(Sync, isUserSelectedDevice: false));
        Assert.Equal(Pro1RePairSelectionRequiredMessage, ex.Message);
        Assert.Throws<IOException>(() => EnsurePairingAllowed(Sync with { IsPaired = false }, false));
        EnsurePairingAllowed(Sync, isUserSelectedDevice: true);
        EnsurePairingAllowed(Sync with { NeedsRePair = false, IsPaired = false }, false);
    }

    [Fact]
    public void OtherModelsCannotOverrideAnExplicitTarget()
    {
        var race = new WirelessScanRaceResult(null, [Pro2], [], null);
        Assert.Equal(WirelessScanWinner.None, ResolveWirelessScanWinner(race, ControllerKind.Switch1Pro));
        Assert.Equal(WirelessScanWinner.None, ResolveWirelessScanWinner(race, ControllerKind.JoyCon2Pair));
        Assert.Equal(WirelessScanWinner.Ble, ResolveWirelessScanWinner(race, ControllerKind.Switch2Pro));
        var left = Pro2 with { DeviceKind = Switch2BleDeviceKind.JoyCon2Left };
        race = race with { BleCandidates = [left] };
        Assert.Equal(WirelessScanWinner.None, ResolveWirelessScanWinner(race, ControllerKind.Switch2Pro));
        Assert.Equal(WirelessScanWinner.Ble, ResolveWirelessScanWinner(race, ControllerKind.JoyCon2Pair));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClassicFirstDoesNotInterruptLatePro2OrJoyConCompanion(bool joyConPair)
    {
        using var hid = new CancellationTokenSource();
        using var ble = new CancellationTokenSource();
        using var bt = new CancellationTokenSource();
        var left = Pro2 with { DeviceKind = Switch2BleDeviceKind.JoyCon2Left };
        var right = Pro2 with { DeviceKind = Switch2BleDeviceKind.JoyCon2Right, Address = 2 };
        async Task<IReadOnlyList<BleScanCandidate>> DelayedBle()
        {
            // The BLE watcher returns either a late Pro 2 or the pair once the companion arrives.
            await Task.Delay(3200, ble.Token);
            return joyConPair ? [left, right] : [Pro2];
        }

        var race = await AwaitWirelessScanRaceAsync(
            Task.FromResult<IControllerTransport?>(null), DelayedBle(),
            Task.FromResult<IReadOnlyList<ClassicBluetoothPro1Candidate>>([Fresh]),
            hid, ble, bt, null, null, CancellationToken.None);
        Assert.False(ble.IsCancellationRequested);
        Assert.Equal(joyConPair ? new[] { left, right } : new[] { Pro2 }, race.BleCandidates);
        Assert.Equal(WirelessScanWinner.Ble, ResolveWirelessScanWinner(race, null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscardedLiveHidDoesNotSleepWhenCancelledOrTargetingPro2(bool cancel)
    {
        var live = new FakePad(ControllerKind.Switch1Pro);
        using var caller = new CancellationTokenSource();
        using var hid = new CancellationTokenSource();
        using var ble = new CancellationTokenSource();
        using var bt = new CancellationTokenSource();
        if (cancel) caller.Cancel();
        var pending = AwaitWirelessScanRaceAsync(
            Task.FromResult<IControllerTransport?>(live),
            Task.FromResult<IReadOnlyList<BleScanCandidate>>([Pro2]),
            Task.FromResult<IReadOnlyList<ClassicBluetoothPro1Candidate>>([]),
            hid, ble, bt, cancel ? null : ControllerKind.Switch2Pro, null, caller.Token);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        else Assert.Null((await pending).WakingPro1Transport);
        Assert.True(live.Disposed);
        Assert.False(live.DisconnectBluetoothOnDispose);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LocalTimeoutSkipsOnlyTheUnresponsiveDevice(bool monitor)
    {
        var second = Sleeping with { HidPath = "hid-b" };
        var live = new FakePad(ControllerKind.Switch1Pro);
        var attempts = new List<string>();
        var result = await Pro1BluetoothConnector.ProbeAsync(
            () => [Sleeping, second],
            (device, _) =>
            {
                attempts.Add(device.HidPath);
                return device == Sleeping
                    ? Task.FromCanceled<IControllerTransport>(new CancellationToken(true))
                    : Task.FromResult<IControllerTransport>(live);
            }, monitor ? TimeSpan.FromSeconds(2) : TimeSpan.Zero,
            TimeSpan.FromSeconds(2), _ => { }, CancellationToken.None);
        Assert.Same(live, result);
        Assert.Equal(new[] { "hid-a", "hid-b" }, attempts);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ClassicDiscoveryLetsTheCurrentHidBatchFinish(bool firstTimesOut, bool hasFresh)
    {
        using var hid = new CancellationTokenSource();
        using var ble = new CancellationTokenSource();
        using var bt = new CancellationTokenSource();
        var live = new FakePad(ControllerKind.Switch1Pro);
        var handshake = new TaskCompletionSource<IControllerTransport>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<IControllerTransport?> probe = Pro1BluetoothConnector.ProbeAsync(
            () => [Sleeping, Sleeping with { HidPath = "hid-b", IsBleHid = false }],
            (device, token) => device == Sleeping
                ? handshake.Task.WaitAsync(token)
                : Task.FromResult<IControllerTransport>(live),
            TimeSpan.FromSeconds(3), TimeSpan.Zero, _ => { }, CancellationToken.None, hid.Token);
        var race = AwaitWirelessScanRaceAsync(probe,
            Task.FromResult<IReadOnlyList<BleScanCandidate>>([]),
            Task.FromResult<IReadOnlyList<ClassicBluetoothPro1Candidate>>(hasFresh ? [Sync, Fresh] : [Sync]),
            hid, ble, bt, ControllerKind.Switch1Pro, null, CancellationToken.None);
        Assert.Equal(hasFresh, hid.IsCancellationRequested);
        if (firstTimesOut) handshake.SetException(new TimeoutException("asleep"));
        else handshake.SetResult(live);
        var result = await race;
        Assert.Same(live, result.WakingPro1Transport);
        Assert.Equal(WirelessScanWinner.WakingPro1, ResolveWirelessScanWinner(result, ControllerKind.Switch1Pro));
    }

    [Fact]
    public async Task SleepingBleHidCanWakeWithoutChangingItsPath()
    {
        var live = new FakePad(ControllerKind.Switch1Pro);
        int attempts = 0;
        var result = await Pro1BluetoothConnector.ProbeAsync(
            () => [Sleeping],
            (_, _) => ++attempts == 1 ? throw new IOException("asleep") : Task.FromResult<IControllerTransport>(live),
            TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(100), _ => { }, CancellationToken.None);
        Assert.Same(live, result);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task CallerCancellationNeverProbesTheNextController()
    {
        using var cts = new CancellationTokenSource();
        int attempts = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Pro1BluetoothConnector.ProbeAsync(
            () => [Sleeping, Sleeping with { HidPath = "hid-b" }],
            (_, token) =>
            {
                attempts++;
                cts.Cancel();
                return Task.FromCanceled<IControllerTransport>(token);
            }, TimeSpan.FromSeconds(2), TimeSpan.Zero, _ => { }, cts.Token));
        Assert.Equal(1, attempts);
    }
}
