using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Platform.Driver;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Platform.Transport;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class BridgeLifecycleTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);
    private static readonly BridgeSettings Settings = new() { UsbipTcpPort = 0, AntiCheatAutoPause = true };

    [Theory]
    [InlineData("missing-cli")]
    [InlineData("missing-service")]
    [InlineData("nonzero-exit")]
    [InlineData("cannot-start")]
    [InlineData("timeout")]
    public async Task DriverCheckRejectsIncompleteInstallBeforeOpeningPadAndAllowsRetry(string failure)
    {
        var driver = new FakeDriver();
        FakeDriver? candidate = driver;
        await using var service = new BridgeControllerService(() => candidate, () => null);
        await service.RefreshDriverStatusAsync();
        Assert.Equal("0.9.8.1", service.GetSnapshot().DriverVersion);

        int versionChecks = 0;
        if (failure == "missing-cli") candidate = null;
        driver.ControllerRegistered = failure != "missing-service";
        driver.VersionCommand = _ =>
        {
            versionChecks++;
            return failure switch
            {
                "timeout" => throw new OperationCanceledException(),
                "cannot-start" => throw new System.ComponentModel.Win32Exception(5),
                _ => Task.FromResult(new UsbipCommandResult(1, "invalid", "failed"))
            };
        };
        bool opened = false;
        await service.ConnectSessionAsync(Settings, true, _ =>
        {
            opened = true;
            return Task.FromResult<IControllerTransport>(new BluetoothPad());
        }, CancellationToken.None);
        Assert.False(opened);
        Assert.Equal(0, driver.Attempts);
        Assert.Equal(BridgeLifecycleState.Error, service.Lifecycle);
        Assert.False(service.GetSnapshot().DriverInstalled);
        Assert.Null(service.GetSnapshot().DriverVersion);
        await service.RefreshDriverStatusAsync();
        Assert.False(service.GetSnapshot().DriverInstalled);
        Assert.Equal(failure is "missing-cli" or "missing-service" ? 0 : 2, versionChecks);

        candidate = new FakeDriver();
        await service.RefreshDriverStatusAsync();
        Assert.Equal(BridgeLifecycleState.Disconnected, service.Lifecycle);
        Assert.Null(service.GetSnapshot().ErrorMessage);
        await ConnectAsync(service, new BluetoothPad());
        Assert.Equal(BridgeLifecycleState.Connected, service.Lifecycle);
        Assert.True(service.GetSnapshot().DriverInstalled);
        Assert.Equal("0.9.8.1", service.GetSnapshot().DriverVersion);
        Assert.Equal(1, candidate.Attempts);
    }

    [Fact]
    public async Task RefreshPreservesUnrelatedConnectionErrors()
    {
        await using var service = new BridgeControllerService(() => new FakeDriver(), () => null);
        await service.ConnectSessionAsync(Settings, true, _ => throw new IOException("pad offline"), CancellationToken.None);
        await service.RefreshDriverStatusAsync();
        Assert.True(service.GetSnapshot().DriverInstalled);
        Assert.Equal(BridgeLifecycleState.Error, service.Lifecycle);
        Assert.Equal("pad offline", service.GetSnapshot().ErrorMessage);
    }

    [Fact]
    public async Task ProtectionOrExitDuringVersionCheckPreventsOpeningThePhysicalPad()
    {
        foreach (bool exit in new[] { false, true })
        {
            var driver = new FakeDriver();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var version = new TaskCompletionSource<UsbipCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            driver.VersionCommand = _ => { started.TrySetResult(); return version.Task.WaitAsync(TestTimeout); };
            string? game = null;
            await using var service = new BridgeControllerService(() => driver, () => game);
            bool opened = false;
            Task connect = service.ConnectSessionAsync(Settings, true, _ =>
            {
                opened = true;
                return Task.FromResult<IControllerTransport>(new BluetoothPad());
            }, CancellationToken.None);
            await started.Task.WaitAsync(TestTimeout);
            Task shutdown = exit ? service.DisposeAsync().AsTask() : Task.CompletedTask;
            if (!exit) game = "VALORANT";
            version.SetResult(new(0, "0.9.8.1", ""));
            await Task.WhenAll(connect, shutdown).WaitAsync(TestTimeout);
            Assert.False(opened);
            Assert.Equal(0, driver.Attempts);
            Assert.Equal(BridgeLifecycleState.Disconnected, service.Lifecycle);
            Assert.Equal(game, service.GetSnapshot().PausedForProcess);
        }
    }

    [Fact]
    public async Task DriverDiagnosticsDistinguishEmptyPortsFromAFailedQuery()
    {
        var driver = new FakeDriver();
        var empty = await UsbipWin2Client.CheckDriverAsync(driver, CancellationToken.None, listPorts: true);
        Assert.True(empty.Ready);
        Assert.Equal("", empty.Ports);
        driver.PortCommand = _ => Task.FromResult(new UsbipCommandResult(5, "", "failed"));
        var failed = await UsbipWin2Client.CheckDriverAsync(driver, CancellationToken.None, listPorts: true);
        Assert.False(failed.Ready);
        Assert.Contains("exit 5", failed.Error);
        Assert.Null(failed.Ports);
        driver.PortCommand = _ => throw new OperationCanceledException();
        Assert.False((await UsbipWin2Client.CheckDriverAsync(driver, CancellationToken.None, listPorts: true)).Ready);
        Assert.True((await UsbipWin2Client.CheckDriverAsync(driver, CancellationToken.None)).Ready);
    }

    [Fact]
    public async Task CancelledDriverCheckDoesNotMarkAWorkingDriverAsMissing()
    {
        var driver = new FakeDriver();
        await using var service = new BridgeControllerService(() => driver, () => null);
        await service.RefreshDriverStatusAsync();
        using var stop = new CancellationTokenSource();
        driver.VersionCommand = ct =>
        {
            stop.Cancel();
            return Task.FromCanceled<UsbipCommandResult>(ct);
        };
        await service.ConnectSessionAsync(Settings, true, _ => throw new InvalidOperationException(), stop.Token);
        Assert.Equal(BridgeLifecycleState.Disconnected, service.Lifecycle);
        Assert.True(service.GetSnapshot().DriverInstalled);
        Assert.Null(service.GetSnapshot().ErrorMessage);
        Assert.Equal(0, driver.Attempts);
    }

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

    [Fact]
    public async Task SplitJoyCons_HotJoinDropAndRejoinDoNotReattachTheOtherSide()
    {
        var driver = new FakeDriver();
        var pair = new JoyConPair { Left = null };
        await using var service = new BridgeControllerService(() => driver, () => null);
        await ConnectAsync(service, pair);
        var initial = Assert.Single(driver.Attached);
        Assert.Equal("1-2", initial.Value.Bus);
        Assert.True(service.GetSnapshot().JoyCon2RightOutput);
        Assert.False(service.GetSnapshot().JoyCon2LeftOutput);
        pair.Left = new();
        pair.Notify();
        await WaitForAsync(() => service.GetSnapshot().JoyCon2LeftOutput);
        Assert.Equal(2, driver.Attached.Values.Select(port => port.Tcp).Distinct().Count());
        pair.Left = null;
        pair.Notify();
        await WaitForAsync(() => !service.GetSnapshot().JoyCon2LeftOutput && driver.Attached.Count == 1);
        Assert.Equal(initial, Assert.Single(driver.Attached));
        pair.Left = new();
        pair.Notify();
        await WaitForAsync(() => service.GetSnapshot().JoyCon2LeftOutput);
        Assert.Equal(initial.Value, driver.Attached[initial.Key]);
        Assert.Equal(3, driver.Attempts);
        await service.DisconnectAsync();
        Assert.Empty(driver.Attached);
        Assert.Single(pair.SleepFlags);
    }

    [Fact]
    public async Task JoyConRatesFollowThePhysicalSidesAcrossDropAndRejoin()
    {
        var pair = new JoyConPair { Left = new() { InputRateHz = 132.9 }, Right = new() { InputRateHz = 66.7 } };
        await using var service = new BridgeControllerService(() => new FakeDriver(), () => null);
        await ConnectAsync(service, pair);
        var both = service.GetSnapshot();
        Assert.Equal(new JoyCon2InputRates(132.9, 66.7), both.JoyCon2Rates);
        Assert.Equal("L 133  R 67 Hz", both.FormatInputRate());
        Assert.Equal("L 133  R 67", both.JoyCon2Rates.Format(includeUnit: false));

        // Membership notifications and virtual device detach can lag the physical disconnect.
        pair.Left.Drop();
        var single = service.GetSnapshot();
        Assert.False(single.JoyCon2LeftConnected);
        Assert.Null(single.JoyCon2Rates.LeftHz);
        Assert.Equal("R 67 Hz", single.FormatInputRate());
        pair.Left = new();
        Assert.Equal("L -  R 67 Hz", service.GetSnapshot().FormatInputRate());
        pair.Left.InputRateHz = 133.1;
        pair.Right.InputRateHz = 132.8;
        Assert.Equal("L 133  R 133 Hz", service.GetSnapshot().FormatInputRate());
        pair.Right = null;
        Assert.Equal("L 133 Hz", service.GetSnapshot().FormatInputRate());
        await service.DisconnectAsync();
        Assert.Equal(default, service.GetSnapshot().JoyCon2Rates);
    }

    [Fact]
    public async Task SplitJoyCons_SwitchAllProfilesAndRollBackPartialAttachment()
    {
        var driver = new FakeDriver();
        var pair = new JoyConPair { Left = new() { InputRateHz = 67 }, Right = new() { InputRateHz = 133 } };
        await using var service = new BridgeControllerService(() => driver, () => null);
        await ConnectAsync(service, pair);
        Assert.Equal(VirtualOutputProfile.JoyCon2, service.GetSnapshot().ActiveOutputProfile);
        Assert.Equal(2, driver.Attached.Count);
        foreach (var profile in new[] { VirtualOutputProfile.JoyCon1, VirtualOutputProfile.Switch2Pro, VirtualOutputProfile.SwitchPro1,
                     VirtualOutputProfile.Xbox360, VirtualOutputProfile.JoyCon2 })
        {
            Assert.True(await service.SwitchOutputProfileAsync(profile, checkAntiCheat: true));
            Assert.Equal(profile, service.GetSnapshot().ActiveOutputProfile);
            Assert.Equal("L 67  R 133 Hz", service.GetSnapshot().FormatInputRate());
            Assert.Equal(profile.IsSplit() ? 2 : 1, driver.Attached.Count);
        }
        int failure = driver.Attempts + 2;
        driver.OnAttach = _ => driver.Attempts == failure ? throw new IOException("Right side failed") : Task.CompletedTask;
        Assert.False(await service.SwitchOutputProfileAsync(VirtualOutputProfile.JoyCon1));
        Assert.Equal(VirtualOutputProfile.JoyCon2, service.GetSnapshot().ActiveOutputProfile);
        Assert.Equal("L 67  R 133 Hz", service.GetSnapshot().FormatInputRate());
        Assert.Equal(2, driver.Attached.Count);
        Assert.True(pair.IsConnected);
        Assert.Empty(pair.SleepFlags);
        await service.DisconnectAsync();
        Assert.Empty(driver.Attached);
    }

    [Theory]
    [InlineData(VirtualOutputProfile.JoyCon2)]
    [InlineData(VirtualOutputProfile.JoyCon1)]
    public async Task SplitJoyCons_RouteInputsRumbleAndPlayerLedsToOneSide(VirtualOutputProfile profile)
    {
        var pair = new JoyConPair();
        await using var outputs = new BridgeOutputs(profile, null, 0, _ => { });
        await outputs.AttachAsync(pair, BackButtonMapping.None, FaceButtonLayout.PositionalXbox, null, CancellationToken.None);
        var left = outputs.Slots.Single(s => s.Side == JoyCon2Side.Left).Pipeline;
        var right = outputs.Slots.Single(s => s.Side == JoyCon2Side.Right).Pipeline;
        pair.Left!.Press(ControllerButtons.LeftSL);
        pair.Right!.Press(ControllerButtons.RightSR);
        Assert.Equal(ControllerButtons.LeftSL, left.LatestState.Buttons);
        Assert.Equal(ControllerButtons.RightSR, right.LatestState.Buttons);
        if (profile == VirtualOutputProfile.JoyCon2)
        {
            right.VirtualDevice.HandleEndpointOut(1, [1, 0x50, 0, 4, .. new byte[13]]);
            left.VirtualDevice.HandleEndpointOut(2, [9, 0x91, 0, 7, 0, 1, 0, 0, 3]);
        }
        else
        {
            right.VirtualDevice.HandleEndpointOut(1, [0x10, 0, 0, 1, 0x40, 0x40, 0, 0x80, 0x40, 0x40]);
            left.VirtualDevice.HandleEndpointOut(1, [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x30, 3]);
        }
        Assert.True((await pair.Right.Feedback.Task.WaitAsync(TestTimeout)).IsActive);
        Assert.Equal(3, await pair.Left.Led.Task.WaitAsync(TestTimeout));
        Assert.False(pair.Left.Feedback.Task.IsCompleted);
        Assert.False(pair.Right.Led.Task.IsCompleted);
        Assert.False(pair.Feedback.Task.IsCompleted);
    }

    [Fact]
    public async Task JoyConsAsPro2_UseOneDeviceWithNativeCAndPairedFeedback()
    {
        var pair = new JoyConPair();
        await using var outputs = new BridgeOutputs(VirtualOutputProfile.Switch2Pro, null, 0, _ => { });
        await outputs.AttachAsync(pair, new(BackButtonTarget.None, BackButtonTarget.None, BackButtonTarget.Minus),
            FaceButtonLayout.PositionalXbox, null, CancellationToken.None);
        var pipeline = Assert.Single(outputs.Slots).Pipeline;
        Assert.Same(pair, pipeline.Transport);
        var pro = pipeline.VirtualDevice;
        Assert.Equal(0x2069, pro.Info.ProductId);
        pair.Press(ControllerButtons.DPadLeft | ControllerButtons.A | ControllerButtons.C);
        var report = pro.HandleControlTransfer(new(0xA1, 1, 0x109, 0, 64), []).Data;
        Assert.Equal(new byte[] { 2, 4, 16 }, report[3..6]);
        pro.HandleEndpointOut(1, [2, 0x50, 0, 4, .. new byte[13], 0x50, 0, 8, .. new byte[13]]);
        pro.HandleEndpointOut(2, [9, 0x91, 0, 7, 0, 1, 0, 0, 3]);
        var rumble = await pair.Feedback.Task.WaitAsync(TestTimeout);
        Assert.Equal(RumbleCommandKind.Pro2RawHdRumble, rumble.Kind);
        Assert.Equal(4, rumble.Pro2HdRumble.Span[3]);
        Assert.Equal(8, rumble.Pro2HdRumble.Span[19]);
        Assert.Equal(3, await pair.Led.Task.WaitAsync(TestTimeout));
    }

    [Fact]
    public async Task SplitJoyCons_FailedHotJoinKeepsWorkingSideAndCanRetry()
    {
        var driver = new FakeDriver();
        var pair = new JoyConPair { Right = null };
        await using var service = new BridgeControllerService(() => driver, () => null);
        await ConnectAsync(service, pair);
        var left = Assert.Single(driver.Attached);
        driver.OnAttach = _ => driver.Attempts == 2 ? throw new IOException("Unavailable") : Task.CompletedTask;
        pair.Right = new();
        pair.Notify();
        await WaitForAsync(() => service.GetSnapshot().ErrorMessage != null);
        Assert.Equal(BridgeLifecycleState.Connected, service.Lifecycle);
        Assert.Equal(left, Assert.Single(driver.Attached));
        pair.Notify();
        await WaitForAsync(() => service.GetSnapshot().JoyCon2RightOutput && service.GetSnapshot().ErrorMessage is null);
        Assert.Equal(2, driver.Attached.Count);
        Assert.Equal(left.Value, driver.Attached[left.Key]);
    }

    [Fact]
    public async Task SplitJoyCons_AutoPauseIsCheckedAgainBeforeAttachingCompanion()
    {
        var driver = new FakeDriver();
        var pair = new JoyConPair { Right = null };
        string? game = null;
        await using var service = new BridgeControllerService(() => driver, () => game);
        await ConnectAsync(service, pair);
        game = "VALORANT";
        pair.Right = new();
        pair.Notify();
        await WaitForAsync(() => service.GetSnapshot().PausedForProcess == game);
        Assert.Empty(driver.Attached);
        Assert.Equal(1, driver.Attempts);
    }

    private static async Task WaitForAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        while (!ready()) await Task.Delay(10, timeout.Token);
    }

    private sealed class JoyConPair : BluetoothPad, IJoyCon2Pair
    {
        public JoyConPair() { ControllerKind = ControllerKind.JoyCon2Pair; }
        public BluetoothPad? Left { get; set; } = new();
        public BluetoothPad? Right { get; set; } = new();
        public JoyCon2InputRates InputRates => JoyCon2InputRates.Read(Left, Right);
        public IControllerTransport? GetSide(JoyCon2Side side) => side == JoyCon2Side.Left ? Left : Right;
        public event Action<string?, string?>? PairMembershipChanged;
        public void Notify() => PairMembershipChanged?.Invoke(null, null);
    }

    private sealed class FakeDriver : IBridgeUsbipClient
    {
        public bool ControllerRegistered { get; set; } = true;
        public Func<CancellationToken, Task<UsbipCommandResult>> VersionCommand { get; set; } =
            _ => Task.FromResult(new UsbipCommandResult(0, "0.9.8.1\r\n", ""));
        public Task<UsbipCommandResult> GetVersionAsync(CancellationToken ct) => VersionCommand(ct);
        public Func<CancellationToken, Task<UsbipCommandResult>> PortCommand { get; set; } =
            _ => Task.FromResult(new UsbipCommandResult(0, "", ""));
        public Task<UsbipCommandResult> ListPortsAsync(CancellationToken ct) => PortCommand(ct);

        public System.Collections.Concurrent.ConcurrentDictionary<int, (int Tcp, string Bus)> Attached { get; } = new();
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
            Attached[Attempts] = (tcpPort, busId);
            return (true, Attempts, "");
        }

        public Task<UsbipCommandResult> DetachPortAsync(int vhciPort, CancellationToken ct)
        {
            Attached.TryRemove(vhciPort, out _);
            return Task.FromResult(new UsbipCommandResult(0, "", ""));
        }
    }

    private class BluetoothPad : IControllerTransport, IBluetoothDisconnectPolicy
    {
        public List<bool> SleepFlags { get; } = [];
        public bool DisconnectBluetoothOnDispose { get; set; } = true;
        public ControllerKind ControllerKind { get; init; } = ControllerKind.Switch1Pro;
        public ControllerCapabilities Capabilities => ControllerKind == ControllerKind.Switch2Pro
            ? ControllerCapabilities.Switch2Pro : ControllerCapabilities.Switch1Pro;
        public string TransportName => "Bluetooth";
        public string DeviceDescription => "Fake Switch Pro";
        public bool IsConnected { get; private set; } = true;
        public double InputRateHz { get; set; }
        public long RumblePacketsSent => 0;
        public double RumbleGain { get; set; }
        public event Action<ControllerState>? StateReceived;
        public event Action<string>? Disconnected;
        public void Press(ControllerButtons buttons) => StateReceived?.Invoke(new() { Buttons = buttons });
        public TaskCompletionSource<RumbleCommand> Feedback { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<byte> Led { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken)
        {
            Feedback.TrySetResult(command);
            return ValueTask.CompletedTask;
        }
        public ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken)
        {
            Led.TrySetResult(ledMask);
            return ValueTask.CompletedTask;
        }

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
