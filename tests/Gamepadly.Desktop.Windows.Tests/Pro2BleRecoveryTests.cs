using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro1;
using Gamepadly.Desktop.Platform.Transport;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class Pro2BleRecoveryTests
{
    private static long Ms(int ms) => Stopwatch.Frequency * ms / 1000;

    private static byte[] HeldInput()
    {
        byte[] payload = new byte[63];
        payload[4] = 0x08; // A
        SwitchPro1HidReport.Pack12BitPair(payload.AsSpan(10), 3400, 2048);
        SwitchPro1HidReport.Pack12BitPair(payload.AsSpan(13), 2048, 500);
        return payload;
    }

    [Theory]
    [InlineData(VirtualOutputProfile.Switch2Pro, 0x09, 3, 6)]
    [InlineData(VirtualOutputProfile.Switch2Pro, 0x05, 5, 11)]
    [InlineData(VirtualOutputProfile.SwitchPro1, 0x30, 3, 6)]
    public async Task SilenceReleasesBothSticksAndButtonsOnceBeforeTeardown(
        VirtualOutputProfile profile, int id, int buttons, int sticks)
    {
        await using var ble = new Pro2BleTransport(new Pro2ReportParser());
        using var device = VirtualControllerFactory.Create(profile, "1-1", FaceButtonLayout.PositionalXbox);
        await using var bridge = new ControllerBridgePipeline(ble, device);
        byte[] ReadReport() => device.HandleControlTransfer(new(0xA1, 1, (ushort)(0x100 | id), 0, 64), []).Data;
        var disconnects = new List<string>();
        ble.Disconnected += reason =>
        {
            Assert.Equal(ControllerButtons.None, bridge.LatestState.Buttons);
            disconnects.Add(reason);
        };
        ble.BeginInput(0);
        ble.ProcessFd2Payload(HeldInput(), Ms(10));
        ble.CheckInputSilence(Ms(1009), () => false);
        var held = ReadReport();
        Assert.Equal(id, held[0]);
        Assert.NotEqual(0, held[buttons]);
        Assert.NotEqual(ControllerState.AxisCenter, bridge.LatestState.LeftX);

        ble.ProcessFd2Payload([1, 2], Ms(1009)); // Invalid notifications do not extend the deadline.
        ble.CheckInputSilence(Ms(1010), () => false);
        Assert.True(ble.IsConnected);
        var neutral = ReadReport();
        Assert.Equal(id, neutral[0]);
        Assert.Equal(new byte[3], neutral[buttons..(buttons + 3)]);
        Assert.Equal(new byte[] { 0, 8, 128, 0, 8, 128 }, neutral[sticks..(sticks + 6)]);

        ble.ProcessFd2Payload(HeldInput(), Ms(1008)); // Late callback from before neutralization.
        ble.CheckInputSilence(Ms(5009), () => false);
        Assert.Empty(disconnects);
        ble.CheckInputSilence(Ms(5010), () => false);
        ble.ProcessFd2Payload(HeldInput(), Ms(5011));
        ble.CheckInputSilence(Ms(6010), () => false);
        Assert.False(ble.IsConnected);
        Assert.Single(disconnects);
        Assert.Equal(2, bridge.ForwardedFrames);
    }

    [Fact]
    public async Task XboxOutputReturnsToNeutralAndResumesWithoutReattaching()
    {
        await using var ble = new Pro2BleTransport(new Pro2ReportParser());
        using var device = VirtualControllerFactory.Create(VirtualOutputProfile.Xbox360, "1-1", FaceButtonLayout.PositionalXbox);
        await using var bridge = new ControllerBridgePipeline(ble, device);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        device.OnHostAttached();
        ble.BeginInput(0);
        var neutral = await device.ReadEndpointInAsync(1, 32, timeout.Token);
        Assert.NotNull(neutral);
        ble.ProcessFd2Payload(HeldInput(), Ms(10));
        var held = await device.ReadEndpointInAsync(1, 32, timeout.Token);
        Assert.NotNull(held);
        Assert.NotEqual(neutral, held);
        ble.CheckInputSilence(Ms(1200), () => false);
        Assert.Equal(neutral, await device.ReadEndpointInAsync(1, 32, timeout.Token));
        ble.ProcessFd2Payload(HeldInput(), Ms(1300));
        Assert.Equal(held, await device.ReadEndpointInAsync(1, 32, timeout.Token));
    }

    [Fact]
    public async Task RecoveryDuringUsbProbeWinsAndRearmsTimeout()
    {
        await using var ble = new Pro2BleTransport(new Pro2ReportParser());
        var frames = new List<ControllerButtons>();
        ble.StateReceived += state => frames.Add(state.Buttons);
        ble.BeginInput(0);
        ble.ProcessFd2Payload(HeldInput(), Ms(1));
        ble.CheckInputSilence(Ms(5100), () =>
        {
            ble.ProcessFd2Payload(HeldInput(), Ms(5101));
            return true;
        });
        Assert.True(ble.IsConnected);
        Assert.Equal([ControllerButtons.A, ControllerButtons.None, ControllerButtons.A], frames);
        ble.CheckInputSilence(Ms(10101), () => throw new IOException("USB enumeration failed"));
        Assert.False(ble.IsConnected);
        Assert.Equal(ControllerButtons.None, frames[^1]);
    }

    [Fact]
    public async Task UsbHandoffRetainsItsOriginalDeadline()
    {
        await using var ble = new Pro2BleTransport(new Pro2ReportParser());
        string? reason = null;
        ble.Disconnected += message => reason = message;
        ble.BeginInput(0);
        ble.CheckInputSilence(Ms(2499), () => true);
        Assert.True(ble.IsConnected);
        ble.CheckInputSilence(Ms(2500), () => true);
        Assert.False(ble.IsConnected);
        Assert.Equal("Controller switched to USB-C", reason);
    }

    [Fact]
    public async Task SilentRateStaysZeroEvenWhenTheWindowContainsEarlyPackets()
    {
        await using var ble = new Pro2BleTransport(new Pro2ReportParser());
        ble.BeginInput(0);
        ble.ProcessFd2Payload(HeldInput(), Ms(5));
        ble.ProcessFd2Payload(HeldInput(), Ms(12));
        ble.CheckInputSilence(Ms(1012), () => false);
        var measured = ble.SampleInputRate(Ms(1013), null);
        Assert.True(measured.ParsedHz > 0); // Still available to diagnostics and interval selection.
        Assert.Equal(0, ble.InputRateHz);
        ble.ProcessFd2Payload(HeldInput(), Ms(1011));
        ble.ProcessFd2Payload([1], Ms(1100));
        Assert.Equal(0, ble.SampleInputRate(Ms(2013), null).ParsedHz);
        ble.ProcessFd2Payload(HeldInput(), Ms(2500));
        ble.CheckInputSilence(Ms(3013), () => false);
        Assert.Equal(1, ble.SampleInputRate(Ms(3013), null).ParsedHz);
        Assert.Equal(1, ble.InputRateHz);
    }

    [Theory]
    [InlineData(GattCommunicationStatus.AccessDenied)]
    [InlineData(GattCommunicationStatus.ProtocolError)]
    public void RestrictedServicesCannotHideASeparateLinkFailure(GattCommunicationStatus error)
    {
        const GattCommunicationStatus lost = GattCommunicationStatus.Unreachable;
        var first = Pro2BleLink.MergeDiscoveryStatus(GattCommunicationStatus.Success, error);
        Assert.Equal(error, first);
        Assert.Equal(error, Pro2BleLink.MergeDiscoveryStatus(first, GattCommunicationStatus.Success));
        Assert.Equal(lost, Pro2BleLink.MergeDiscoveryStatus(first, lost));
        Assert.Equal(lost, Pro2BleLink.MergeDiscoveryStatus(lost, error));
    }

    private sealed class TestClock : TimeProvider
    {
        public long Milliseconds { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    [Theory]
    [InlineData(14, 8, true, 2100, 8000, 5600)]
    [InlineData(14, 8, true, 7680, 8000, 0)]
    [InlineData(14, 8, true, 7700, 8000, 0)]
    [InlineData(14, 8, true, 8100, 8000, 0)]
    [InlineData(12, 6, true, 3200, 6000, 2500)]
    [InlineData(12, 6, true, 4700, 6000, 1000)]
    [InlineData(12, 6, true, 4701, 6000, 0)]
    [InlineData(12, 1, true, 5000, 5000, 0)]
    [InlineData(14, 20, true, 100, 8000, 7600)]
    [InlineData(14, 8, false, 14000, 14000, 14000)]
    [InlineData(12, 10, false, 12000, 12000, 12000)]
    [InlineData(14, 20, false, 20000, 20000, 20000)]
    public async Task OnlySilentRememberedProbesShareTimeAcrossAttempts(
        int minimum, int scan, bool brief, int elapsed, int firstMs, int retryMs)
    {
        var clock = new TestClock();
        var attempts = new List<(bool Fast, TimeSpan Timeout)>();
        using var link = new Pro2BleLink(_ => new MemoryStream(), _ => { });
        link.Start();
        var failure = new TimeoutException();
        var error = await Record.ExceptionAsync(() => Pro2BleLink.HandshakeAsync((fast, timeout) =>
        {
            attempts.Add((fast, timeout));
            clock.Milliseconds += elapsed;
            return fast ? Task.FromException(failure) : Task.CompletedTask;
        }, () => link, () => { link.Dispose(); clock.Milliseconds += 300; },
            CancellationToken.None, TimeSpan.FromSeconds(scan), minimum, brief, clock));

        Assert.Equal((true, TimeSpan.FromMilliseconds(firstMs)), attempts[0]);
        if (retryMs == 0)
        {
            Assert.Single(attempts);
            Assert.Same(failure, error);
        }
        else
        {
            Assert.Null(error);
            Assert.Equal(2, attempts.Count);
            Assert.Equal((false, TimeSpan.FromMilliseconds(retryMs)), attempts[1]);
        }
    }

    [Fact]
    public async Task CancellationDuringCleanupPreventsOpeningAnotherSession()
    {
        using var ct = new CancellationTokenSource();
        using var link = new Pro2BleLink(_ => new MemoryStream(), _ => { });
        link.Start();
        int attempts = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Pro2BleLink.HandshakeAsync((_, _) =>
        {
            attempts++;
            return Task.FromException(new TimeoutException());
        }, () => link, () => { link.Dispose(); ct.Cancel(); }, ct.Token, TimeSpan.FromSeconds(8), 14, briefProbe: true));
        Assert.Equal(1, attempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedFastHandshakeReleasesOnlyThatSideAndRetriesWithPreset(bool timeout)
    {
        using var companionLease = new MemoryStream();
        using var companion = new Pro2BleLink(_ => companionLease, _ => { });
        companion.Start();
        var requests = new List<bool>();
        using var first = new MemoryStream();
        using var preset = new MemoryStream();
        Pro2BleLink? link = null;
        await Pro2BleLink.HandshakeAsync((fast, _) =>
        {
            if (!fast) Assert.False(first.CanRead);
            link = new Pro2BleLink(requestFast =>
            {
                requests.Add(requestFast);
                return requestFast ? first : preset;
            }, _ => { });
            link.Start(fast);
            if (!fast) return Task.CompletedTask;
            return Task.FromException(timeout ? new TimeoutException() :
                Pro2BleLink.GattFailure(GattCommunicationStatus.Unreachable, "FD2 subscription"));
        }, () => link, () => link!.Dispose(), CancellationToken.None, TimeSpan.FromSeconds(8), 14);

        Assert.Equal([true, false], requests);
        Assert.Equal("ThroughputOptimized", link!.Preference);
        Assert.True(companionLease.CanRead);
        Assert.Equal("7.5ms", companion.Preference);
        link.Dispose();
        Assert.False(preset.CanRead);
    }

    [Theory]
    [InlineData("cancel", 1)]
    [InlineData("access", 1)]
    [InlineData("missing-characteristic", 1)]
    [InlineData("protocol", 1)]
    [InlineData("already-on-preset", 1)]
    [InlineData("no-interval-api", 1)]
    [InlineData("second-failure", 2)]
    public async Task OnlyRetryTransientFailureOfAnAcceptedFastRequest(string scenario, int expectedAttempts)
    {
        using var cancellation = new CancellationTokenSource();
        using var lease = new MemoryStream();
        using var link = new Pro2BleLink(_ => lease, _ => { });
        link.Start(scenario != "already-on-preset");
        int attempts = 0;
        var error = scenario switch
        {
            "access" => Pro2BleLink.GattFailure(GattCommunicationStatus.AccessDenied, "denied"),
            "protocol" => Pro2BleLink.GattFailure(GattCommunicationStatus.ProtocolError, "protocol"),
            "missing-characteristic" => Pro2BleLink.GattFailure(GattCommunicationStatus.Success, "missing"),
            _ => (Exception)new TimeoutException()
        };
        var thrown = await Record.ExceptionAsync(() => Pro2BleLink.HandshakeAsync((fast, _) =>
        {
            attempts++;
            if (scenario == "cancel") cancellation.Cancel();
            return Task.FromException(error);
        }, () => scenario == "no-interval-api" ? null : link, link.Dispose, cancellation.Token, TimeSpan.FromSeconds(8), 14));
        Assert.Same(error, thrown);
        Assert.Equal(expectedAttempts, attempts);
    }
}
