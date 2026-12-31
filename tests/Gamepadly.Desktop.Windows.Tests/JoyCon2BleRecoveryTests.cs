using System.Buffers.Binary;
using System.Diagnostics;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro1;
using Gamepadly.Desktop.Platform.Runtime;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Platform.Transport;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class JoyCon2BleRecoveryTests
{
    private static long Ms(int ms) => Stopwatch.Frequency * ms / 1000;

    [Theory]
    [InlineData(false, false, 12)]
    [InlineData(false, true, 12)]
    [InlineData(true, false, 6)]
    [InlineData(true, true, 12)]
    public async Task ShortProbeRequiresAutomaticReconnectAndNoAdvertisement(
        bool rememberedFallback, bool advertised, int expectedSeconds)
    {
        using var caller = new CancellationTokenSource();
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(caller.Token);
        var attempt = new JoyCon2ConnectAttempt(TimeSpan.FromSeconds(rememberedFallback ? 6 : 10),
            rememberedFallback, caller.Token, probe.Token);
        var budgets = new List<TimeSpan>();
        using var link = new Pro2BleLink(_ => new MemoryStream(), _ => { });
        link.Start();
        await attempt.HandshakeAsync(advertised, (fast, budget, _) =>
        {
            budgets.Add(budget);
            return fast ? Task.FromException(new TimeoutException()) : Task.CompletedTask;
        }, () => link, link.Dispose);

        Assert.Equal(2, budgets.Count);
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), budgets[0]);
        if (expectedSeconds == 12) Assert.Equal(budgets[0], budgets[1]);
        else Assert.InRange(budgets[1], TimeSpan.FromSeconds(1), budgets[0]);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    public async Task CompanionDeadlineOnlyStopsSilentSidesAndCallerCanAlwaysCancel(
        bool advertised, bool cancelCaller, bool expectRetry)
    {
        using var caller = new CancellationTokenSource();
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(caller.Token);
        var attempt = new JoyCon2ConnectAttempt(TimeSpan.FromSeconds(6), true, caller.Token, probe.Token);
        using var link = new Pro2BleLink(_ => new MemoryStream(), _ => { });
        link.Start();
        var requests = new List<bool>();
        var error = await Record.ExceptionAsync(() => attempt.HandshakeAsync(advertised, (fast, _, ct) =>
        {
            requests.Add(fast);
            if (cancelCaller) caller.Cancel();
            else probe.Cancel(); // The other side connected three seconds ago.
            ct.ThrowIfCancellationRequested();
            return fast ? Task.FromException(new TimeoutException()) : Task.CompletedTask;
        }, () => link, link.Dispose));

        if (expectRetry)
        {
            Assert.Null(error);
            Assert.Equal([true, false], requests);
        }
        else
        {
            Assert.IsAssignableFrom<OperationCanceledException>(error);
            Assert.Equal([true], requests);
        }
    }

    private static JoyCon2SideBleLink Attach(JoyCon2PairBleTransport pair, JoyCon2Side side)
    {
        var link = new JoyCon2SideBleLink(side, new JoyCon2ReportParser(side));
        link.BeginInput(0);
        Assert.True(pair.AttachSideLink(side, link, requireConnectedSession: false));
        return link;
    }

    private static byte[] Input(JoyCon2Side side, bool mouse = false)
    {
        var bytes = new byte[63];
        bool right = side == JoyCon2Side.Right;
        // Right A, left D-pad down. Mouse mode also holds R + ZR or L.
        bytes[right ? 4 : 6] = right ? (byte)(mouse ? 0xc8 : 8) : (byte)(mouse ? 0x41 : 1);
        SwitchPro1HidReport.Pack12BitPair(bytes.AsSpan(right ? 13 : 10), 3300, 2048);
        if (mouse)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 150);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(48), (short)(right ? 4096 : -4096));
        }
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(31), 3810);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(52), (short)(right ? 3900 : 4000));
        return bytes;
    }

    [Theory]
    [InlineData(VirtualOutputProfile.JoyCon2, JoyCon2Side.Left, 0x07, 3, 6)]
    [InlineData(VirtualOutputProfile.JoyCon2, JoyCon2Side.Right, 0x08, 3, 6)]
    [InlineData(VirtualOutputProfile.JoyCon2, JoyCon2Side.Left, 0x05, 7, 11)]
    [InlineData(VirtualOutputProfile.JoyCon2, JoyCon2Side.Right, 0x05, 5, 14)]
    [InlineData(VirtualOutputProfile.JoyCon1, JoyCon2Side.Left, 0x30, 5, 6)]
    [InlineData(VirtualOutputProfile.JoyCon1, JoyCon2Side.Right, 0x30, 3, 9)]
    public async Task SilentSideReleasesOnceAndResumesOnSameDevice(
        VirtualOutputProfile profile, JoyCon2Side side, int id, int button, int stick)
    {
        await using var pair = new JoyCon2PairBleTransport(mouseInjector: new Mouse());
        pair.SetOutputProfile(profile);
        var link = Attach(pair, side);
        using var device = VirtualControllerFactory.CreateJoyCon(profile, side);
        await using var pipeline = new ControllerBridgePipeline(link, device);
        byte[] Report() => device.HandleControlTransfer(new(0xA1, 1, (ushort)(0x100 | id), 0, 64), []).Data;
        var input = Input(side);
        link.ProcessFd2Payload(input, Ms(10));
        var held = Report();
        Assert.Equal(id, held[0]);
        Assert.NotEqual(0, held[button]);
        Assert.NotEqual(new byte[] { 0, 8, 128 }, held[stick..(stick + 3)]);
        link.ProcessFd2Payload([1, 2], Ms(1008));
        link.WatchdogTick(Ms(1009), null);
        Assert.Equal(1, pipeline.ForwardedFrames);
        link.WatchdogTick(Ms(1010), null);
        Assert.True(link.IsConnected);
        Assert.Equal(0, link.InputRateHz);
        var neutral = Report();
        Assert.Equal(id, neutral[0]);
        Assert.Equal(0, neutral[button]);
        Assert.Equal(new byte[] { 0, 8, 128 }, neutral[stick..(stick + 3)]);
        Assert.False(pipeline.LatestState.ImuValid);
        Assert.Equal(3810, pipeline.LatestState.Battery.VoltageMillivolts);

        link.ProcessFd2Payload(input, Ms(1009)); // Delayed callback started before release.
        link.WatchdogTick(Ms(2010), null);
        Assert.Equal(2, pipeline.ForwardedFrames);
        link.ProcessFd2Payload(input, Ms(2500));
        link.WatchdogTick(Ms(3010), null);
        Assert.Equal(1, link.InputRateHz);
        Assert.Equal(held[button], Report()[button]);
        Assert.Equal(3, pipeline.ForwardedFrames);
        Assert.Same(link, ((IJoyCon2Pair)pair).GetSide(side));
    }

    [Theory]
    [InlineData(VirtualOutputProfile.Switch2Pro)]
    [InlineData(VirtualOutputProfile.SwitchPro1)]
    [InlineData(VirtualOutputProfile.Xbox360)]
    public async Task CombinedModeKeepsLiveSideAndOrientationUntilActualDisconnect(VirtualOutputProfile profile)
    {
        await using var pair = new JoyCon2PairBleTransport(mouseInjector: new Mouse());
        pair.SetOutputProfile(profile);
        var left = Attach(pair, JoyCon2Side.Left);
        var right = Attach(pair, JoyCon2Side.Right);
        using var device = VirtualControllerFactory.Create(profile, "1-1", FaceButtonLayout.PositionalXbox);
        await using var bridge = new ControllerBridgePipeline(pair, device);
        int membershipChanges = 0;
        pair.PairMembershipChanged += (_, _) => membershipChanges++;
        right.ProcessFd2Payload(Input(right.Side), Ms(1));
        left.ProcessFd2Payload(Input(left.Side), Ms(990));
        Assert.Equal(ControllerButtons.A | ControllerButtons.DPadDown, bridge.LatestState.Buttons);
        Assert.Equal(3900, bridge.LatestState.Imu.AccelZ);

        right.WatchdogTick(Ms(1001), null);
        Assert.Equal(0, right.InputRateHz);
        Assert.Equal(ControllerButtons.DPadDown, bridge.LatestState.Buttons);
        Assert.Equal(ControllerState.AxisCenter, bridge.LatestState.RightX);
        Assert.NotEqual(ControllerState.AxisCenter, bridge.LatestState.LeftX);
        Assert.Equal(4000, bridge.LatestState.Imu.AccelZ);
        left.ProcessFd2Payload(Input(left.Side), Ms(4900));
        right.WatchdogTick(Ms(5000), null);
        Assert.True(pair.LeftConnected && pair.RightConnected);
        Assert.False(pair.IsSingleSideHorizontalActive);
        Assert.Equal(0, membershipChanges);
        Assert.Equal(ControllerButtons.DPadDown, bridge.LatestState.Buttons);

        right.WatchdogTick(Ms(5001), null);
        right.ProcessFd2Payload(Input(right.Side), Ms(5100));
        Assert.False(pair.RightConnected);
        Assert.True(pair.LeftConnected && pair.IsSingleSideHorizontalActive);
        Assert.Equal(1, membershipChanges);
    }

    [Theory]
    [InlineData(VirtualOutputProfile.JoyCon2)]
    [InlineData(VirtualOutputProfile.JoyCon1)]
    public async Task MixedReportRatesKeepMouseControlsSeparateFromBothGamepads(VirtualOutputProfile profile)
    {
        var mouse = new Mouse();
        await using var pair = new JoyCon2PairBleTransport(mouseInjector: mouse);
        pair.SetOutputProfile(profile);
        var left = Attach(pair, JoyCon2Side.Left);
        var right = Attach(pair, JoyCon2Side.Right);
        using var leftDevice = VirtualControllerFactory.CreateJoyCon(profile, left.Side);
        using var rightDevice = VirtualControllerFactory.CreateJoyCon(profile, right.Side);
        await using var leftPipe = new ControllerBridgePipeline(left, leftDevice);
        await using var rightPipe = new ControllerBridgePipeline(right, rightDevice);

        var l = Input(left.Side, mouse: true);
        var r = Input(right.Side, mouse: true);
        SwitchPro1HidReport.Pack12BitPair(l.AsSpan(10), ControllerState.AxisCenter, 0);
        SwitchPro1HidReport.Pack12BitPair(r.AsSpan(13), ControllerState.AxisCenter, 0);
        for (int i = 0; i <= 200; i++)
        {
            long ticks = i * Stopwatch.Frequency * 3 / 400;
            BinaryPrimitives.WriteInt16LittleEndian(l.AsSpan(16), (short)(2 * i));
            BinaryPrimitives.WriteInt16LittleEndian(r.AsSpan(16), (short)(2 * i));
            if (i % 2 == 0) left.ProcessFd2Payload(l, ticks);
            right.ProcessFd2Payload(r, ticks);
        }

        Assert.Equal(-2800, mouse.Wheel);
        Assert.Equal(60, mouse.Motion);
        Assert.Equal(OpticalMouseButtons.Left | OpticalMouseButtons.Right, mouse.Held);
        Assert.Equal(ControllerButtons.DPadDown, leftPipe.LatestState.Buttons);
        Assert.Equal(ControllerButtons.A, rightPipe.LatestState.Buttons);
        Assert.Equal(ControllerState.AxisCenter, leftPipe.LatestState.LeftY);
        Assert.Equal(ControllerState.AxisCenter, rightPipe.LatestState.RightY);
        Assert.Equal(ControllerButtons.DPadDown | ControllerButtons.A, pair.CurrentState.Buttons);
    }

    [Fact]
    public async Task SilentMouseReleasesOnlyItsOwnButtonsAndRestartsWithoutJumping()
    {
        var mouse = new Mouse();
        await using var pair = new JoyCon2PairBleTransport(mouseInjector: mouse);
        var left = Attach(pair, JoyCon2Side.Left);
        var right = Attach(pair, JoyCon2Side.Right);
        var data = Input(right.Side, mouse: true);
        right.ProcessFd2Payload(data, Ms(10));
        left.ProcessFd2Payload(Input(left.Side, mouse: true), Ms(880));
        Assert.Equal(OpticalMouseButtons.Left | OpticalMouseButtons.Right, mouse.Held);
        right.WatchdogTick(Ms(1010), null);
        Assert.Equal(OpticalMouseButtons.Left, mouse.Held);
        Assert.True(pair.IsMouseActiveOnSurface);
        left.WatchdogTick(Ms(1880), null);
        Assert.Equal(OpticalMouseButtons.None, mouse.Held);
        Assert.False(pair.IsMouseActiveOnSurface);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(16), 1200);
        right.ProcessFd2Payload(data, Ms(2000));
        Assert.Equal(OpticalMouseButtons.Left | OpticalMouseButtons.Right, mouse.Held);
        Assert.Equal(0, mouse.Motion);
    }

    private sealed class Mouse : IMouseInjector
    {
        public OpticalMouseButtons Held { get; private set; }
        public int Motion { get; private set; }
        public int Wheel { get; private set; }

        public void Apply(OpticalMouseOutput output)
        {
            Held = (Held | output.PressedButtons) & ~output.ReleasedButtons;
            Motion += Math.Abs(output.DeltaX) + Math.Abs(output.DeltaY);
            Wheel += output.WheelDelta;
        }

        public void ReleaseAllButtons() => Held = OpticalMouseButtons.None;
    }
}
