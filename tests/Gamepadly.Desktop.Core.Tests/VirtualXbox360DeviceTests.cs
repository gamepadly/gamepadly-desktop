using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualXbox360;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class VirtualXbox360DeviceTests
{
    [Fact]
    public void ControlTransfers_ReturnValidXbox360DescriptorsMsOsAndCapabilities()
    {
        using var dev = new VirtualXbox360Device();

        // 1. Device Descriptor (045E:028E, FF/FF/FF, bMaxPacketSize0=8)
        var devRes = dev.HandleControlTransfer(new UsbSetupPacket(0x80, 0x06, 0x0100, 0, 18), []);
        Assert.Equal(0, devRes.Status);
        Assert.Equal(18, devRes.Data.Length);
        Assert.Equal(0xFF, devRes.Data[4]);
        Assert.Equal(0x045E, BinaryPrimitives.ReadUInt16LittleEndian(devRes.Data.AsSpan(8, 2)));
        Assert.Equal(0x028E, BinaryPrimitives.ReadUInt16LittleEndian(devRes.Data.AsSpan(10, 2)));

        // 2. Configuration Descriptor (49B: Config 9 + IF0 9 + XUSB 17 + EP IN 7 + EP OUT 7)
        var cfgRes = dev.HandleControlTransfer(new UsbSetupPacket(0x80, 0x06, 0x0200, 0, 64), []);
        Assert.Equal(0, cfgRes.Status);
        Assert.Equal(49, cfgRes.Data.Length);
        Assert.Equal(49, BinaryPrimitives.ReadUInt16LittleEndian(cfgRes.Data.AsSpan(2, 2)));
        Assert.Equal(0xFF, cfgRes.Data[14]); // bInterfaceClass
        Assert.Equal(0x5D, cfgRes.Data[15]); // bInterfaceSubClass
        Assert.Equal(0x01, cfgRes.Data[16]); // bInterfaceProtocol
        Assert.Equal(0x11, cfgRes.Data[18]); // XUSB class-specific descriptor length (17)
        Assert.Equal(0x21, cfgRes.Data[19]); // XUSB class-specific descriptor type
        Assert.Equal(0x81, cfgRes.Data[37]); // EP 1 IN
        Assert.Equal(0x01, cfgRes.Data[44]); // EP 1 OUT

        // 3. MS OS String Descriptor (0xEE -> "MSFT100" + vendor code 0x20, isolated from XUSB 0x01)
        var msStr = dev.HandleControlTransfer(new UsbSetupPacket(0x80, 0x06, 0x03EE, 0, 18), []);
        Assert.Equal(0, msStr.Status);
        Assert.Equal(18, msStr.Data.Length);
        Assert.Equal("MSFT100", Encoding.Unicode.GetString(msStr.Data, 2, 14));
        Assert.Equal((byte)0x20, Xbox360Descriptors.MsOsVendorCode);
        Assert.Equal(Xbox360Descriptors.MsOsVendorCode, msStr.Data[16]);

        // 4. MS OS Extended Compat ID Descriptor (wValue = 0, wIndex = 0x0004 -> "XUSB10")
        var compatRes = dev.HandleControlTransfer(new UsbSetupPacket(0xC0, Xbox360Descriptors.MsOsVendorCode, 0, 0x0004, 40), []);
        Assert.Equal(0, compatRes.Status);
        Assert.Equal(40, compatRes.Data.Length);
        Assert.StartsWith("XUSB10", Encoding.ASCII.GetString(compatRes.Data, 18, 8));

        // 4b. MS OS Extended Properties (wIndex = 0x0005) & invalid wValue MUST STALL (never collide with XUSB 0x01)
        Assert.Equal(UsbControlResult.ErrPipe, dev.HandleControlTransfer(new UsbSetupPacket(0xC0, Xbox360Descriptors.MsOsVendorCode, 0, 0x0005, 10), []).Status);
        Assert.Equal(UsbControlResult.ErrPipe, dev.HandleControlTransfer(new UsbSetupPacket(0xC1, Xbox360Descriptors.MsOsVendorCode, 0, 0x0005, 10), []).Status);
        Assert.Equal(UsbControlResult.ErrPipe, dev.HandleControlTransfer(new UsbSetupPacket(0xC0, Xbox360Descriptors.MsOsVendorCode, 1, 0x0004, 40), []).Status);

        // 5. XUSB Vendor Capability Queries (strictly Interface recipient 0xC1, bRequest=0x01, wIndex=0)
        var inCap = dev.HandleControlTransfer(new UsbSetupPacket(0xC1, 0x01, 0x0100, 0, 20), []);
        Assert.Equal(0, inCap.Status);
        Assert.Equal(20, inCap.Data.Length);
        Assert.Equal(0x14, inCap.Data[1]);

        var outCap = dev.HandleControlTransfer(new UsbSetupPacket(0xC1, 0x01, 0x0000, 0, 8), []);
        Assert.Equal(0, outCap.Status);
        Assert.Equal(8, outCap.Data.Length);
        Assert.Equal(0x08, outCap.Data[1]);

        // Wrong recipient (Device 0xC0) or wrong wIndex MUST STALL
        Assert.Equal(UsbControlResult.ErrPipe, dev.HandleControlTransfer(new UsbSetupPacket(0xC0, 0x01, 0x0100, 0, 20), []).Status);
        Assert.Equal(UsbControlResult.ErrPipe, dev.HandleControlTransfer(new UsbSetupPacket(0xC1, 0x01, 0x0000, 1, 8), []).Status);
        Assert.Equal(UsbControlResult.ErrPipe, dev.HandleControlTransfer(new UsbSetupPacket(0xC1, 0x01, 0x0000, 0x0005, 10), []).Status);

        // 6. SET_CONFIGURATION & GET_CONFIGURATION
        Assert.Equal(0, dev.HandleControlTransfer(new UsbSetupPacket(0x00, 0x09, 1, 0, 0), []).Status);
        var getCfg = dev.HandleControlTransfer(new UsbSetupPacket(0x80, 0x08, 0, 0, 1), []);
        Assert.Equal(0, getCfg.Status);
        Assert.Equal((byte)1, getCfg.Data[0]);

        // 7. BOS descriptor stalls cleanly on Full-Speed USB 2.00
        Assert.Equal(UsbControlResult.ErrPipe, dev.HandleControlTransfer(new UsbSetupPacket(0x80, 0x06, 0x0F00, 0, 5), []).Status);
    }

    [Fact]
    public void ReportCodec_EncodesButtonsTriggersAxes_AndSwapsFaceButtonsByLayout()
    {
        var state = new ControllerState
        {
            Buttons = ControllerButtons.B | ControllerButtons.X | ControllerButtons.DPadUp |
                      ControllerButtons.Plus | ControllerButtons.L | ControllerButtons.ZL | ControllerButtons.Home,
            LeftX = 0,     // full left -> -32768
            LeftY = 4095,  // full up -> +32767 (XInput +Y is up)
            RightX = 2048, // center -> 0
            RightY = 0     // full down -> -32768
        };

        // PositionalXbox: Nintendo B (South) -> Xbox A (0x10), Nintendo X (North) -> Xbox Y (0x80)
        byte[] pos = Xbox360ReportCodec.BuildInputReport(state, FaceButtonLayout.PositionalXbox);
        Assert.Equal(20, pos.Length);
        Assert.Equal(0x00, pos[0]);
        Assert.Equal(0x14, pos[1]);
        Assert.Equal(0x01 | 0x10, pos[2]); // DPadUp | Start
        Assert.Equal(0x01 | 0x04 | 0x10 | 0x80, pos[3]); // LB | Guide | Xbox A | Xbox Y
        Assert.Equal(255, pos[4]); // LT (ZL)
        Assert.Equal(0, pos[5]);   // RT (ZR released)
        Assert.Equal(short.MinValue, BinaryPrimitives.ReadInt16LittleEndian(pos.AsSpan(6, 2)));
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(pos.AsSpan(8, 2)));
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(pos.AsSpan(10, 2)));
        Assert.Equal(short.MinValue, BinaryPrimitives.ReadInt16LittleEndian(pos.AsSpan(12, 2)));

        // LiteralNintendo: Nintendo B -> Xbox B (0x20), Nintendo X -> Xbox X (0x40)
        byte[] lit = Xbox360ReportCodec.BuildInputReport(state, FaceButtonLayout.LiteralNintendo);
        Assert.Equal(0x01 | 0x04 | 0x20 | 0x40, lit[3]); // LB | Guide | Xbox B | Xbox X
    }

    [Fact]
    public void ReportCodec_EncodesRemainingButtonsAndFullLedPatternTable()
    {
        var state = new ControllerState
        {
            Buttons = ControllerButtons.A | ControllerButtons.Y | ControllerButtons.R | ControllerButtons.ZR |
                      ControllerButtons.Minus | ControllerButtons.LeftStick | ControllerButtons.RightStick |
                      ControllerButtons.DPadDown | ControllerButtons.DPadLeft | ControllerButtons.DPadRight
        };

        // PositionalXbox: Nintendo A (East) -> Xbox B (0x20), Nintendo Y (West) -> Xbox X (0x40)
        byte[] pos = Xbox360ReportCodec.BuildInputReport(state, FaceButtonLayout.PositionalXbox);
        Assert.Equal(0x02 | 0x04 | 0x08 | 0x20 | 0x40 | 0x80, pos[2]); // Down|Left|Right|Back|L3|R3
        Assert.Equal(0x02 | 0x20 | 0x40, pos[3]); // RB | Xbox B | Xbox X
        Assert.Equal(0, pos[4]);   // LT
        Assert.Equal(255, pos[5]); // RT (ZR)

        // LiteralNintendo: Nintendo A -> Xbox A (0x10), Nintendo Y -> Xbox Y (0x80)
        byte[] lit = Xbox360ReportCodec.BuildInputReport(state, FaceButtonLayout.LiteralNintendo);
        Assert.Equal(0x02 | 0x10 | 0x80, lit[3]); // RB | Xbox A | Xbox Y

        // Verify full Xbox 360 LED pattern table (0x00..0x0D)
        Assert.Equal((byte)0x00, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x00));
        Assert.Equal((byte)0x0F, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x01));
        Assert.Equal((byte)0x01, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x02));
        Assert.Equal((byte)0x03, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x03));
        Assert.Equal((byte)0x07, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x04));
        Assert.Equal((byte)0x0F, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x05));
        Assert.Equal((byte)0x01, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x06));
        Assert.Equal((byte)0x03, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x07));
        Assert.Equal((byte)0x07, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x08));
        Assert.Equal((byte)0x0F, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(0x09));
        for (byte p = 0x0A; p <= 0x0D; p++)
        {
            Assert.Equal((byte)0x01, Xbox360ReportCodec.MapXboxLedPatternToPlayerMask(p));
        }
    }

    [Fact]
    public async Task VirtualXbox360Device_DeduplicatesUnchangedStates_AndOnlyEmitsOnDelta()
    {
        using var dev = new VirtualXbox360Device();
        dev.OnHostAttached();

        // Drain initial neutral report
        byte[]? initial = await dev.ReadEndpointInAsync(1, 32, CancellationToken.None);
        Assert.NotNull(initial);

        var pressedA = new ControllerState { Buttons = ControllerButtons.B }; // Positional Xbox A
        dev.UpdateInputState(pressedA);
        dev.UpdateInputState(pressedA); // Identical duplicate must be deduplicated

        byte[]? first = await dev.ReadEndpointInAsync(1, 32, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Equal(0x10, first![3]);

        // Next read should remain pending until state actually changes (cancelling throws OperationCanceledException)
        using var waitCts = new CancellationTokenSource(40);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => dev.ReadEndpointInAsync(1, 32, waitCts.Token).AsTask());

        // Changing state immediately wakes the pending read
        dev.UpdateInputState(ControllerState.Neutral());
        byte[]? released = await dev.ReadEndpointInAsync(1, 32, CancellationToken.None);
        Assert.NotNull(released);
        Assert.Equal(0x00, released![3]);
    }

    [Fact]
    public void OutputReports_DecodeRumbleAndPlayerLed_AndRaiseDeviceEvents()
    {
        using var dev = new VirtualXbox360Device();
        RumbleCommand? observedRumble = null;
        byte? observedLed = null;
        dev.RumbleCommandReceived += cmd => observedRumble = cmd;
        dev.PlayerLedChanged += mask => observedLed = mask;

        // 8-byte rumble packet: large=200, small=90
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x00, 0x08, 0x00, 200, 90, 0x00, 0x00, 0x00]));
        Assert.True(observedRumble.HasValue);
        Assert.Equal(RumbleCommandKind.DualMotor, observedRumble!.Value.Kind);
        Assert.Equal((byte)200, observedRumble.Value.LargeMotor);
        Assert.Equal((byte)90, observedRumble.Value.SmallMotor);

        // Zero rumble -> Neutral
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x00, 0x08, 0x00, 0, 0, 0x00, 0x00, 0x00]));
        Assert.Equal(RumbleCommandKind.Neutral, observedRumble!.Value.Kind);

        // 3-byte Player 2 solid LED (0x07 -> mask 0x03)
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x01, 0x03, 0x07]));
        Assert.Equal((byte)0x03, observedLed);
        Assert.Equal((byte)0x03, dev.PlayerLedMask);
    }

    [Fact]
    public async Task LoopbackUsbipServer_WithVirtualXbox360_CompletesEnumerationInputRumbleAndUnlink()
    {
        using var virtualDev = new VirtualXbox360Device(busId: "1-1", faceButtonLayout: FaceButtonLayout.PositionalXbox);
        await using var server = new UsbipLocalServer(virtualDev, port: 0);
        server.Start();

        RumbleCommand? capturedRumble = null;
        virtualDev.RumbleCommandReceived += cmd => capturedRumble = cmd;

        // 1. OP_REQ_DEVLIST reports 045E:028E with class 0xFF / 0x5D / 0x01
        using (var listClient = new TcpClient())
        {
            await listClient.ConnectAsync(IPAddress.Loopback, server.Port);
            NetworkStream ls = listClient.GetStream();
            await ls.WriteAsync(BuildControlOp(UsbipProtocol.OpReqDevlist));

            byte[] head = await ReadExactAsync(ls, 12);
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(8, 4)));

            byte[] devInfo = await ReadExactAsync(ls, UsbipProtocol.DeviceHeaderSize + UsbipProtocol.InterfaceEntrySize);
            Assert.Equal(0x045E, BinaryPrimitives.ReadUInt16BigEndian(devInfo.AsSpan(300, 2)));
            Assert.Equal(0x028E, BinaryPrimitives.ReadUInt16BigEndian(devInfo.AsSpan(302, 2)));
            Assert.Equal(0xFF, devInfo[312]);
            Assert.Equal(0x5D, devInfo[313]);
            Assert.Equal(0x01, devInfo[314]);
        }

        // 2. OP_REQ_IMPORT
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        NetworkStream stream = client.GetStream();

        byte[] importReq = new byte[40];
        BuildControlOp(UsbipProtocol.OpReqImport).CopyTo(importReq, 0);
        Encoding.ASCII.GetBytes("1-1").CopyTo(importReq, 8);
        await stream.WriteAsync(importReq);
        byte[] importRep = await ReadExactAsync(stream, 8 + UsbipProtocol.DeviceHeaderSize);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(importRep.AsSpan(4, 4)));
        Assert.True(server.IsHostAttached);

        // 3. Control Transfer: MS OS Compat ID ("XUSB10") using vendor code 0x20
        await stream.WriteAsync(BuildSubmitUrb(1, UsbipProtocol.DirectionIn, 0, 40,
            [0xC0, Xbox360Descriptors.MsOsVendorCode, 0x00, 0x00, 0x04, 0x00, 40, 0x00], []));
        var (seq1, st1, data1) = await ReadRetSubmitAsync(stream, expectInPayload: true);
        Assert.Equal(1u, seq1);
        Assert.Equal(0, st1);
        Assert.Equal(40, data1.Length);
        Assert.StartsWith("XUSB10", Encoding.ASCII.GetString(data1, 18, 8));

        // 4. First Interrupt IN returns initial 20B neutral report
        await stream.WriteAsync(BuildSubmitUrb(2, UsbipProtocol.DirectionIn, 1, 32, new byte[8], []));
        var (seq2, st2, data2) = await ReadRetSubmitAsync(stream, expectInPayload: true);
        Assert.Equal(2u, seq2);
        Assert.Equal(0, st2);
        Assert.Equal(20, data2.Length);
        Assert.Equal(0x14, data2[1]);

        // 5. Pending Interrupt IN + CMD_UNLINK cleanly cancels without hanging
        await stream.WriteAsync(BuildSubmitUrb(3, UsbipProtocol.DirectionIn, 1, 32, new byte[8], []));
        await Task.Delay(30);
        await stream.WriteAsync(BuildUnlinkUrb(4, unlinkSeq: 3));
        byte[] unlinkRep = await ReadExactAsync(stream, UsbipProtocol.UrbHeaderSize);
        Assert.Equal(UsbipProtocol.RetUnlink, BinaryPrimitives.ReadUInt32BigEndian(unlinkRep.AsSpan(0, 4)));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32BigEndian(unlinkRep.AsSpan(4, 4)));
        Assert.Equal(UsbipProtocol.ErrConnReset, BinaryPrimitives.ReadInt32BigEndian(unlinkRep.AsSpan(20, 4)));

        // 6. Push physical Nintendo B -> read Xbox A (0x10) over USB/IP
        virtualDev.UpdateInputState(new ControllerState { Buttons = ControllerButtons.B, LeftX = 4095, LeftY = 2048 });
        await stream.WriteAsync(BuildSubmitUrb(5, UsbipProtocol.DirectionIn, 1, 32, new byte[8], []));
        var (seq5, st5, data5) = await ReadRetSubmitAsync(stream, expectInPayload: true);
        Assert.Equal(5u, seq5);
        Assert.Equal(0, st5);
        Assert.Equal(0x10, data5[3]); // Xbox A
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(data5.AsSpan(6, 2)));

        // 7. Interrupt OUT rumble packet reaches VirtualXbox360Device
        await stream.WriteAsync(BuildSubmitUrb(6, UsbipProtocol.DirectionOut, 1, 8, new byte[8], [0x00, 0x08, 0x00, 180, 64, 0, 0, 0]));
        var (seq6, st6, _) = await ReadRetSubmitAsync(stream, expectInPayload: false);
        Assert.Equal(6u, seq6);
        Assert.Equal(0, st6);
        Assert.True(capturedRumble.HasValue);
        Assert.Equal((byte)180, capturedRumble!.Value.LargeMotor);
        Assert.Equal((byte)64, capturedRumble.Value.SmallMotor);
    }

    [Fact]
    public async Task ControllerBridgePipeline_LiveSwapsFaceLayout_ForwardsBackButtonsAndRumble_AndStopsOnDispose()
    {
        var fakeTransport = new FakeGenericTransport(ControllerKind.Switch2Pro, ControllerCapabilities.Switch2Pro);
        using var virtualXbox = new VirtualXbox360Device();
        virtualXbox.OnHostAttached();

        // Drain initial neutral report
        _ = await virtualXbox.ReadEndpointInAsync(1, 32, CancellationToken.None);

        var pipeline = new ControllerBridgePipeline(
            fakeTransport,
            virtualXbox,
            initialBackButtonMapping: new BackButtonMapping(BackButtonTarget.A, BackButtonTarget.None),
            initialFaceButtonLayout: FaceButtonLayout.PositionalXbox);

        // Press GL (mapped to Nintendo A) -> in PositionalXbox, Nintendo A becomes Xbox B (0x20)
        fakeTransport.EmitState(new ControllerState { Buttons = ControllerButtons.GripLeft });
        byte[]? repPos = await virtualXbox.ReadEndpointInAsync(1, 32, CancellationToken.None);
        Assert.NotNull(repPos);
        Assert.Equal(0x20, repPos![3]); // Xbox B

        // Live swap to LiteralNintendo while GL stays held -> Nintendo A immediately becomes Xbox A (0x10)
        pipeline.SetFaceButtonLayout(FaceButtonLayout.LiteralNintendo);
        byte[]? repLit = await virtualXbox.ReadEndpointInAsync(1, 32, CancellationToken.None);
        Assert.NotNull(repLit);
        Assert.Equal(0x10, repLit![3]); // Xbox A

        // Host rumble reaches transport as DualMotor command
        virtualXbox.HandleEndpointOut(1, [0x00, 0x08, 0x00, 220, 110, 0, 0, 0]);
        await Task.Delay(25);
        Assert.Equal(1, pipeline.TranslatedRumbles);
        Assert.Equal(RumbleCommandKind.DualMotor, fakeTransport.LastRumbleCommand?.Kind);
        Assert.Equal((byte)220, fakeTransport.LastRumbleCommand?.LargeMotor);

        // Dispose must emit neutral stop rumble
        await pipeline.DisposeAsync();
        Assert.True(fakeTransport.NeutralSentCount >= 1);
    }

    [Fact]
    public async Task ControllerBridgePipeline_AllowsCAloneAndRemapsHeldCWithoutAnotherInputFrame()
    {
        var transport = new FakeGenericTransport(ControllerKind.Switch2Pro, ControllerCapabilities.Switch2Pro);
        using var xbox = new VirtualXbox360Device();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        xbox.OnHostAttached();
        _ = await xbox.ReadEndpointInAsync(1, 32, timeout.Token);
        await using var pipeline = new ControllerBridgePipeline(transport, xbox,
            initialBackButtonMapping: new BackButtonMapping(CButton: BackButtonTarget.R3));

        transport.EmitState(new ControllerState { Buttons = ControllerButtons.C });
        byte[]? pressed = await xbox.ReadEndpointInAsync(1, 32, timeout.Token);
        Assert.Equal(0x80, pressed![2]); // RS
        Assert.Equal(ControllerButtons.C, pipeline.LatestState.Buttons);

        pipeline.SetBackButtonMapping(new BackButtonMapping(CButton: BackButtonTarget.A));
        byte[]? remapped = await xbox.ReadEndpointInAsync(1, 32, timeout.Token);
        Assert.Equal(0, remapped![2]);
        Assert.Equal(0x20, remapped[3]); // Nintendo A is Xbox B in the default positional layout.

        pipeline.SetBackButtonMapping(BackButtonMapping.None);
        byte[]? cleared = await xbox.ReadEndpointInAsync(1, 32, timeout.Token);
        Assert.Equal(0, cleared![3]);
        Assert.Equal(ControllerButtons.C, pipeline.LatestState.Buttons);
    }

    [Fact]
    public async Task ControllerBridgePipeline_DoesNotApplySwitch2ProCMappingToJoyCon2()
    {
        var transport = new FakeGenericTransport(ControllerKind.JoyCon2Pair, ControllerCapabilities.JoyCon2Pair);
        using var xbox = new VirtualXbox360Device();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        xbox.OnHostAttached();
        _ = await xbox.ReadEndpointInAsync(1, 32, timeout.Token);
        await using var pipeline = new ControllerBridgePipeline(transport, xbox,
            initialBackButtonMapping: new BackButtonMapping(CButton: BackButtonTarget.R3));

        transport.EmitState(new ControllerState { Buttons = ControllerButtons.C | ControllerButtons.Minus });
        byte[]? report = await xbox.ReadEndpointInAsync(1, 32, timeout.Token);
        Assert.Equal(0x20, report![2]); // Back only
    }

    [Fact]
    public async Task ControllerBridgePipeline_IgnoresBackButtonsWhenUnsupported_AndSerializesActiveThenStopRumbleWithoutRace()
    {
        var fakeTransport = new FakeGenericTransport(ControllerKind.Switch1Pro, ControllerCapabilities.Switch1Pro)
        {
            SendRumbleDelayMs = 25
        };
        using var virtualXbox = new VirtualXbox360Device();
        virtualXbox.OnHostAttached();

        // Drain initial neutral report
        _ = await virtualXbox.ReadEndpointInAsync(1, 32, CancellationToken.None);

        var pipeline = new ControllerBridgePipeline(
            fakeTransport,
            virtualXbox,
            initialBackButtonMapping: new BackButtonMapping(BackButtonTarget.A, BackButtonTarget.B),
            initialFaceButtonLayout: FaceButtonLayout.PositionalXbox);

        // Switch 1 Pro has HasBackButtons=false, so GL/GR bits must NOT trigger mapped A/B buttons
        fakeTransport.EmitState(new ControllerState
        {
            Buttons = ControllerButtons.GripLeft | ControllerButtons.GripRight | ControllerButtons.L
        });
        byte[]? rep = await virtualXbox.ReadEndpointInAsync(1, 32, CancellationToken.None);
        Assert.NotNull(rep);
        Assert.Equal(0x01, rep![3]); // Only LB (0x01); no Xbox A (0x10) or Xbox B (0x20)

        // Rapid burst: Active rumble followed immediately by Zero/Stop rumble, then Dispose.
        // Serialized worker MUST preserve ordering so the final delivered packet is Neutral, never Active!
        virtualXbox.HandleEndpointOut(1, [0x00, 0x08, 0x00, 240, 120, 0, 0, 0]);
        virtualXbox.HandleEndpointOut(1, [0x00, 0x08, 0x00, 0, 0, 0, 0, 0]);

        await pipeline.DisposeAsync();

        Assert.True(fakeTransport.NeutralSentCount >= 1);
        Assert.NotEmpty(fakeTransport.RumbleLog);
        Assert.Equal("Neutral", fakeTransport.RumbleLog[^1]);
    }

    private sealed class FakeGenericTransport(ControllerKind kind, ControllerCapabilities caps) : IControllerTransport
    {
        public ControllerKind ControllerKind { get; } = kind;
        public ControllerCapabilities Capabilities { get; } = caps;
        public string TransportName => "Fake";
        public string DeviceDescription => "Fake Controller";
        public bool IsConnected => true;
        public double InputRateHz => 120.0;
        public long RumblePacketsSent { get; private set; }
        public double RumbleGain { get; set; } = 1.0;
        public int SendRumbleDelayMs { get; set; }

        public RumbleCommand? LastRumbleCommand { get; private set; }
        public int NeutralSentCount { get; private set; }
        public List<string> RumbleLog { get; } = [];

        public event Action<ControllerState>? StateReceived;
        public event Action<string>? Disconnected { add { } remove { } }

        public void EmitState(ControllerState state) => StateReceived?.Invoke(state);

        public async ValueTask SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken)
        {
            if (SendRumbleDelayMs > 0)
            {
                await Task.Delay(SendRumbleDelayMs, cancellationToken).ConfigureAwait(false);
            }
            LastRumbleCommand = command;
            RumblePacketsSent++;
            lock (RumbleLog)
            {
                RumbleLog.Add(command.Kind == RumbleCommandKind.Neutral ? "Neutral" : $"Active({command.LargeMotor},{command.SmallMotor})");
            }
        }

        public ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken)
        {
            NeutralSentCount++;
            lock (RumbleLog)
            {
                RumbleLog.Add("Neutral");
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static byte[] BuildControlOp(ushort code)
    {
        byte[] buf = new byte[8];
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(0, 2), UsbipProtocol.ProtocolVersion);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), code);
        return buf;
    }

    private static byte[] BuildSubmitUrb(uint seq, uint dir, uint ep, int len, byte[] setup, byte[] payload)
    {
        byte[] buf = new byte[UsbipProtocol.UrbHeaderSize + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0, 4), UsbipProtocol.CmdSubmit);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4, 4), seq);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8, 4), 0x00010001u);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(12, 4), dir);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(16, 4), ep);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(24, 4), len);
        setup.CopyTo(buf, 40);
        payload.CopyTo(buf, UsbipProtocol.UrbHeaderSize);
        return buf;
    }

    private static byte[] BuildUnlinkUrb(uint seq, uint unlinkSeq)
    {
        byte[] buf = new byte[UsbipProtocol.UrbHeaderSize];
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0, 4), UsbipProtocol.CmdUnlink);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4, 4), seq);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(20, 4), unlinkSeq);
        return buf;
    }

    private static async Task<(uint Seq, int Status, byte[] Payload)> ReadRetSubmitAsync(NetworkStream s, bool expectInPayload)
    {
        byte[] head = await ReadExactAsync(s, UsbipProtocol.UrbHeaderSize);
        Assert.Equal(UsbipProtocol.RetSubmit, BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(0, 4)));
        uint seq = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(4, 4));
        int status = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(20, 4));
        int actualLen = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(24, 4));
        byte[] payload = expectInPayload && actualLen > 0 ? await ReadExactAsync(s, actualLen) : [];
        return (seq, status, payload);
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream s, int count)
    {
        byte[] buf = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int n = await s.ReadAsync(buf.AsMemory(offset, count - offset));
            if (n == 0) throw new EndOfStreamException();
            offset += n;
        }
        return buf;
    }
}
