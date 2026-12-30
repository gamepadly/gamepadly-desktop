using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Windows.Driver;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Windows.Transport;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class BridgeLifecycleTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);
    private static readonly BridgeSettings Settings = new() { UsbipTcpPort = 0, AntiCheatAutoPause = true };

    [Theory]
    [InlineData(ControllerKind.Switch1Pro, false)]
    [InlineData(ControllerKind.Switch2Pro, true)]
    [InlineData(ControllerKind.JoyCon2Pair, true)]
    public async Task CachedSyncCannotAuthorizePairingThroughTheConnectionEntryPoint(ControllerKind target, bool selected)
    {
        var driver = new FakeDriver();
        await using var service = new BridgeControllerService(() => driver, () => null);
        var sync = new ClassicBluetoothPro1Candidate(
            "cached", "Pro Controller", "11:22:33:44:55:66", IsPaired: true, CanPair: true, NeedsRePair: true);
        await service.ConnectAsync(Settings, explicitUnpairedPro1: sync, preferredControllerKind: target,
            isUserSelectedDevice: selected);
        Assert.Equal(BridgeLifecycleState.Error, service.Lifecycle);
        Assert.Equal(target == ControllerKind.Switch1Pro
            ? BridgeControllerService.Pro1RePairSelectionRequiredMessage
            : "The selected Switch Pro does not match the connection target.", service.GetSnapshot().ErrorMessage);
        Assert.Equal(0, driver.Attempts);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("invalid", "11:22:33:44:55:66")]
    [InlineData("11:22:33:44:55:66", "invalid")]
    public async Task InvalidManualJoyConAddressDoesNotStartDiscovery(string? left, string? right)
    {
        var driver = new FakeDriver();
        await using var service = new BridgeControllerService(() => driver, () => null);
        await service.ConnectAsync(Settings, explicitJoyCon2: new(left, right), isUserSelectedDevice: true);
        Assert.Equal("Invalid Joy-Con 2 Bluetooth address.", service.GetSnapshot().ErrorMessage);
        Assert.Equal(0, driver.Attempts);
    }

    [Theory]
    [InlineData("before", false)]
    [InlineData("during", false)]
    [InlineData("rollback", false)]
    [InlineData("after", false)]
    [InlineData("before", true)]
    [InlineData("during", true)]
    [InlineData("rollback", true)]
    [InlineData("after", true)]
    public async Task ExplicitStopDuringSwitch_SleepsActiveControllerExactlyOnce(string stage, bool exit)
    {
        var driver = new FakeDriver();
        var pad = new BluetoothPad();
        await using var service = new BridgeControllerService(() => driver, () => null);
        await ConnectAsync(service, pad);

        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Block(CancellationToken ct)
        {
            reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct).WaitAsync(TestTimeout);
        }

        if (stage == "before") driver.BeforeAttach = Block;
        if (stage == "during") driver.OnAttach = Block;
        if (stage == "rollback")
        {
            driver.OnAttach = ct => driver.Attempts == 2 ? throw new IOException("Failed switch") : Block(ct);
        }

        Task<bool> switching = service.SwitchOutputProfileAsync(VirtualOutputProfile.Xbox360);
        if (stage == "after")
        {
            Assert.True(await switching.WaitAsync(TestTimeout));
        }
        else
        {
            await reached.Task.WaitAsync(TestTimeout);
        }

        await (exit ? service.DisposeAsync().AsTask() : service.DisconnectAsync()).WaitAsync(TestTimeout);
        Assert.Equal(stage == "after", await switching);
        Assert.Equal(BridgeLifecycleState.Disconnected, service.Lifecycle);
        Assert.True(Assert.Single(pad.SleepFlags));
        Assert.Null(service.GetSnapshot().ActiveOutputProfile);
    }

    [Fact]
    public async Task ExitAndManualDisconnectRacingLateAttach_TearDownOnlyOnce()
    {
        var driver = new FakeDriver();
        var pad = new BluetoothPad();
        await using var service = new BridgeControllerService(() => driver, () => null);
        await ConnectAsync(service, pad);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.OnAttach = _ =>
        {
            reached.TrySetResult();
            return release.Task.WaitAsync(TestTimeout);
        };
        Task<bool> switching = service.SwitchOutputProfileAsync(VirtualOutputProfile.Xbox360);
        await reached.Task.WaitAsync(TestTimeout);
        Task exiting = service.DisposeAsync().AsTask();
        Task disconnecting = service.DisconnectAsync();
        release.SetResult();
        await Task.WhenAll(switching, exiting, disconnecting).WaitAsync(TestTimeout);
        Assert.False(await switching);
        Assert.True(Assert.Single(pad.SleepFlags));
        Assert.Equal(BridgeLifecycleState.Disconnected, service.Lifecycle);
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("switch")]
    [InlineData("rollback")]
    public async Task NewGuardedGameAtAttachBoundary_PausesWithoutHotPlugOrSleep(string stage)
    {
        var driver = new FakeDriver();
        var pad = new BluetoothPad();
        string? runningGame = null;
        await using var service = new BridgeControllerService(() => driver, () => runningGame);
        if (stage != "initial") await ConnectAsync(service, pad);

        driver.BeforeAttach = _ =>
        {
            if (stage != "rollback" || driver.Attempts == 2) runningGame = "VALORANT";
            return Task.CompletedTask;
        };
        driver.OnAttach = _ => throw new IOException("Failed switch");

        if (stage == "initial")
        {
            await ConnectAsync(service, pad);
        }
        else
        {
            Assert.False(await service.SwitchOutputProfileAsync(VirtualOutputProfile.Xbox360, checkAntiCheat: true));
        }

        Assert.Equal(stage switch { "initial" => 0, "switch" => 1, _ => 2 }, driver.Attempts);
        Assert.Equal(BridgeLifecycleState.Disconnected, service.Lifecycle);
        Assert.Equal("VALORANT", service.GetSnapshot().PausedForProcess);
        Assert.Null(service.GetSnapshot().ActiveOutputProfile);
        Assert.False(Assert.Single(pad.SleepFlags));
    }

    [Fact]
    public async Task FailedSwitch_RestoresPreviousOutputWithoutDisposingController()
    {
        var driver = new FakeDriver();
        var pad = new BluetoothPad();
        await using var service = new BridgeControllerService(() => driver, () => null);
        await ConnectAsync(service, pad);
        driver.OnAttach = _ => driver.Attempts == 2 ? throw new IOException("Failed switch") : Task.CompletedTask;

        Assert.False(await service.SwitchOutputProfileAsync(VirtualOutputProfile.Xbox360, checkAntiCheat: true));

        Assert.Equal(3, driver.Attempts);
        Assert.Equal(VirtualOutputProfile.SwitchPro1, service.GetSnapshot().ActiveOutputProfile);
        Assert.Equal(BridgeLifecycleState.Connected, service.Lifecycle);
        Assert.Empty(pad.SleepFlags);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("drop")]
    [InlineData("initialFailure")]
    public async Task NonUserTeardown_DoesNotSleepController(string stage)
    {
        var driver = new FakeDriver();
        var pad = new BluetoothPad();
        await using var service = new BridgeControllerService(() => driver, () => null);
        if (stage == "initialFailure") driver.OnAttach = _ => throw new IOException("Failed attach");
        await ConnectAsync(service, pad);
        if (stage == "pause")
        {
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            driver.OnAttach = ct =>
            {
                reached.TrySetResult();
                return Task.Delay(Timeout.Infinite, ct).WaitAsync(TestTimeout);
            };
            Task<bool> switching = service.SwitchOutputProfileAsync(VirtualOutputProfile.Xbox360);
            await reached.Task.WaitAsync(TestTimeout);
            await service.CheckAntiCheatAutoPauseAsync(true, ["VALORANT-Win64-Shipping.exe"]).WaitAsync(TestTimeout);
            Assert.False(await switching);
            Assert.Equal("VALORANT", service.GetSnapshot().PausedForProcess);
        }
        else if (stage == "drop")
        {
            driver.OnAttach = _ => { pad.Drop(); return Task.CompletedTask; };
            Assert.False(await service.SwitchOutputProfileAsync(VirtualOutputProfile.Xbox360));
        }

        Assert.Equal(stage == "initialFailure" ? BridgeLifecycleState.Error : BridgeLifecycleState.Disconnected, service.Lifecycle);
        Assert.False(Assert.Single(pad.SleepFlags));
    }

    [Theory]
    [InlineData("enter")]
    [InlineData("guard")]
    [InlineData("physical")]
    public async Task CancellationInsideConnect_LeavesSessionReadyForRetry(string stage)
    {
        var driver = new FakeDriver();
        var pad = new BluetoothPad();
        using var cts = new CancellationTokenSource();
        bool cancel = true;
        await using var service = new BridgeControllerService(() => driver, () =>
        {
            if (cancel && stage == "guard") cts.Cancel();
            return null;
        });
        service.StateChanged += () =>
        {
            if (cancel && stage == "enter" && service.Lifecycle == BridgeLifecycleState.Connecting) cts.Cancel();
        };

        if (stage == "physical")
        {
            await service.ConnectSessionAsync(Settings, true, _ =>
            {
                cts.Cancel();
                return Task.FromResult<IControllerTransport>(pad);
            }, cts.Token);
            Assert.False(Assert.Single(pad.SleepFlags));
        }
        else
        {
            await service.ConnectAsync(Settings, ct: cts.Token);
        }

        Assert.True(cts.IsCancellationRequested);
        Assert.Equal(BridgeLifecycleState.Disconnected, service.Lifecycle);
        Assert.Equal(0, driver.Attempts);
        cancel = false;
        await ConnectAsync(service, new BluetoothPad());
        Assert.Equal(BridgeLifecycleState.Connected, service.Lifecycle);
    }

    [Fact]
    public async Task Switch2Pro_DefaultsToNativeAndHotSwapsWithoutDroppingThePhysicalPad()
    {
        var pad = new BluetoothPad { ControllerKind = ControllerKind.Switch2Pro };
        var driver = new FakeDriver();
        await using var service = new BridgeControllerService(() => driver, () => null);
        await ConnectAsync(service, pad);
        Assert.Equal(VirtualOutputProfile.Switch2Pro, service.GetSnapshot().ActiveOutputProfile);
        foreach (var output in new[] { VirtualOutputProfile.SwitchPro1, VirtualOutputProfile.Xbox360, VirtualOutputProfile.Switch2Pro })
        {
            Assert.True(await service.SwitchOutputProfileAsync(output, checkAntiCheat: true).WaitAsync(TestTimeout));
            Assert.Equal(output, service.GetSnapshot().ActiveOutputProfile);
        }
        driver.OnAttach = _ => driver.Attempts == 5 ? throw new IOException("Failed switch") : Task.CompletedTask;
        Assert.False(await service.SwitchOutputProfileAsync(VirtualOutputProfile.SwitchPro1).WaitAsync(TestTimeout));
        Assert.Equal(VirtualOutputProfile.Switch2Pro, service.GetSnapshot().ActiveOutputProfile);
        Assert.True(pad.IsConnected);
        Assert.Empty(pad.SleepFlags);
    }

    [Fact]
    public async Task CancelWhileWaitingForGate_DoesNotChangeRunningConnection()
    {
        var driver = new FakeDriver();
        var pad = new BluetoothPad();
        await using var service = new BridgeControllerService(() => driver, () => null);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource<IControllerTransport>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task first = service.ConnectSessionAsync(Settings, true, _ =>
        {
            entered.TrySetResult();
            return ready.Task.WaitAsync(TestTimeout);
        }, CancellationToken.None);
        await entered.Task.WaitAsync(TestTimeout);
        using var secondCts = new CancellationTokenSource();
        Task second = service.ConnectAsync(Settings, ct: secondCts.Token);
        secondCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.Equal(BridgeLifecycleState.Connecting, service.Lifecycle);
        ready.SetResult(pad);
        await first.WaitAsync(TestTimeout);
        Assert.Equal(BridgeLifecycleState.Connected, service.Lifecycle);
        Assert.Equal(1, driver.Attempts);
    }

    private static Task ConnectAsync(BridgeControllerService service, BluetoothPad pad) =>
        service.ConnectSessionAsync(Settings, true, _ => Task.FromResult<IControllerTransport>(pad), CancellationToken.None);

    private sealed class FakeDriver : IBridgeUsbipDriver
    {
        public int Attempts { get; private set; }
        public Func<CancellationToken, Task> BeforeAttach { get; set; } = _ => Task.CompletedTask;
        public Func<CancellationToken, Task> OnAttach { get; set; } = _ => Task.CompletedTask;

        public async Task<IReadOnlyList<int>> FindAttachedPortsForLocalServerAsync(int tcpPort, CancellationToken ct)
        {
            await BeforeAttach(ct);
            return [];
        }

        public async Task<(bool Success, int? VhciPort, string Output)> AttachLocalAsync(
            int tcpPort, string busId, CancellationToken ct)
        {
            Attempts++;
            await OnAttach(ct);
            return (true, 1, "");
        }

        public Task<UsbipCommandResult> DetachPortAsync(int vhciPort, CancellationToken ct) =>
            Task.FromResult(new UsbipCommandResult(0, "", ""));
    }

    private sealed class BluetoothPad : IControllerTransport, IBluetoothDisconnectPolicy
    {
        public List<bool> SleepFlags { get; } = [];
        public bool DisconnectBluetoothOnDispose { get; set; } = true;
        public ControllerKind ControllerKind { get; init; } = ControllerKind.Switch1Pro;
        public ControllerCapabilities Capabilities => ControllerKind == ControllerKind.Switch2Pro
            ? ControllerCapabilities.Switch2Pro : ControllerCapabilities.Switch1Pro;
        public string TransportName => "Bluetooth";
        public string DeviceDescription => "Fake Switch Pro";
        public bool IsConnected { get; private set; } = true;
        public double InputRateHz => 0;
        public long RumblePacketsSent => 0;
        public double RumbleGain { get; set; }
        public event Action<ControllerState>? StateReceived { add { } remove { } }
        public event Action<string>? Disconnected;
        public ValueTask SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public void Drop()
        {
            IsConnected = false;
            Disconnected?.Invoke("Lost");
        }

        public ValueTask DisposeAsync()
        {
            SleepFlags.Add(DisconnectBluetoothOnDispose);
            IsConnected = false;
            return ValueTask.CompletedTask;
        }
    }
}
