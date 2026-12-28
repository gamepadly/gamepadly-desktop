using System.Buffers.Binary;
using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro1;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class VirtualSwitchPro1DeviceTests
{
    [Fact]
    public void ControlTransfers_ReturnValidSwitchPro1DescriptorsAndAckSetIdle()
    {
        var dev = new VirtualSwitchPro1Device();

        // GET_DESCRIPTOR (Device)
        var devRes = dev.HandleControlTransfer(new UsbSetupPacket(0x80, 0x06, 0x0100, 0, 18), []);
        Assert.Equal(0, devRes.Status);
        Assert.Equal(18, devRes.Data.Length);
        Assert.Equal(0x057E, BinaryPrimitives.ReadUInt16LittleEndian(devRes.Data.AsSpan(8, 2)));
        Assert.Equal(0x2009, BinaryPrimitives.ReadUInt16LittleEndian(devRes.Data.AsSpan(10, 2)));

        // GET_DESCRIPTOR (Configuration) — verify embedded HID wDescriptorLength matches HidReportDescriptor
        var cfgRes = dev.HandleControlTransfer(new UsbSetupPacket(0x80, 0x06, 0x0200, 0, 41), []);
        Assert.Equal(0, cfgRes.Status);
        Assert.Equal(41, cfgRes.Data.Length);
        Assert.Equal(SwitchPro1Descriptors.HidReportDescriptor.Length, BinaryPrimitives.ReadUInt16LittleEndian(cfgRes.Data.AsSpan(25, 2)));

        // GET_DESCRIPTOR (HID) — verify standalone HID descriptor wDescriptorLength matches
        var hidDescRes = dev.HandleControlTransfer(new UsbSetupPacket(0x81, 0x06, 0x2100, 0, 9), []);
        Assert.Equal(0, hidDescRes.Status);
        Assert.Equal(9, hidDescRes.Data.Length);
        Assert.Equal(SwitchPro1Descriptors.HidReportDescriptor.Length, BinaryPrimitives.ReadUInt16LittleEndian(hidDescRes.Data.AsSpan(7, 2)));

        // GET_DESCRIPTOR (HID Report Descriptor)
        var hidRes = dev.HandleControlTransfer(new UsbSetupPacket(0x81, 0x06, 0x2200, 0, 512), []);
        Assert.Equal(0, hidRes.Status);
        Assert.Equal(SwitchPro1Descriptors.HidReportDescriptor.Length, hidRes.Data.Length);

        // SET_IDLE (Class request required by Windows hidusb.sys)
        var idleRes = dev.HandleControlTransfer(new UsbSetupPacket(0x21, 0x0A, 0, 0, 0), []);
        Assert.Equal(0, idleRes.Status);

        // BOS should cleanly STALL on USB 2.00 Full-Speed device
        var bosRes = dev.HandleControlTransfer(new UsbSetupPacket(0x80, 0x06, 0x0F00, 0, 5), []);
        Assert.Equal(UsbControlResult.ErrPipe, bosRes.Status);
    }

    [Fact]
    public async Task HandshakeSubcommandsAndStreamingReport_FollowSwitchPro1Protocol()
    {
        var dev = new VirtualSwitchPro1Device();
        dev.OnHostAttached();

        byte? observedLed = null;
        byte[]? observedRumble = null;
        dev.PlayerLedChanged += mask => observedLed = mask;
        dev.RumbleReceived += data => observedRumble = data.ToArray();

        // 1. USB Handshake 0x80 0x01 (MAC) & 0x80 0x02 (Handshake) & 0x80 0x04 (Enable stream)
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x01]));
        byte[]? macReply = await dev.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(macReply);
        Assert.Equal(0x81, macReply![0]);
        Assert.Equal(0x01, macReply[1]);
        Assert.Equal(0x03, macReply[3]); // Pro Controller type

        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x02]));
        byte[]? hsReply = await dev.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(hsReply);
        Assert.Equal(0x81, hsReply![0]);
        Assert.Equal(0x02, hsReply[1]);

        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x04]));
        Assert.True(dev.UsbStreamingEnabled);

        // 2. Subcommand 0x10: Read factory stick calibration at 0x603D (18 bytes)
        byte[] spiReq = new byte[16];
        spiReq[0] = 0x01;
        spiReq[10] = 0x10;
        BinaryPrimitives.WriteUInt32LittleEndian(spiReq.AsSpan(11, 4), 0x603Du);
        spiReq[15] = 18;
        Assert.Equal(0, dev.HandleEndpointOut(1, spiReq));

        byte[]? spiReply = await dev.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(spiReply);
        Assert.Equal(0x21, spiReply![0]);
        Assert.Equal(0x90, spiReply[13]);
        Assert.Equal(0x10, spiReply[14]);
        Assert.Equal(0x603Du, BinaryPrimitives.ReadUInt32LittleEndian(spiReply.AsSpan(15, 4)));
        Assert.Equal(18, spiReply[19]);
        // Left stick center at bytes 3..5 of payload (20 + 3 = 23) must unpack to (2048, 2048)
        int leftCenterX = spiReply[23] | ((spiReply[24] & 0x0F) << 8);
        int leftCenterY = ((spiReply[24] >> 4) & 0x0F) | (spiReply[25] << 4);
        Assert.Equal(2048, leftCenterX);
        Assert.Equal(2048, leftCenterY);

        // 3. Enable IMU (0x40) & Set Player LEDs (0x30)
        byte[] imuReq = new byte[12];
        imuReq[0] = 0x01; imuReq[10] = 0x40; imuReq[11] = 0x01;
        dev.HandleEndpointOut(1, imuReq);
        byte[]? imuAck = await dev.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.Equal(0x21, imuAck![0]);
        Assert.True(dev.ImuEnabled);

        byte[] ledReq = new byte[12];
        ledReq[0] = 0x01; ledReq[10] = 0x30; ledReq[11] = 0x03;
        dev.HandleEndpointOut(1, ledReq);
        byte[]? ledAck = await dev.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.Equal(0x21, ledAck![0]);
        Assert.Equal((byte)0x03, observedLed);

        // 4. Push physical state and verify standard 0x30 report
        dev.UpdateInputState(new ControllerState
        {
            Buttons = ControllerButtons.A | ControllerButtons.ZR | ControllerButtons.DPadRight,
            LeftX = 4095,
            LeftY = 0,
            RightX = 2048,
            RightY = 2048,
            ImuValid = true,
            Imu = new ImuSample(10, 20, 4096, 111, -222, 333)
        });

        byte[]? input30 = await dev.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(input30);
        Assert.Equal(0x30, input30![0]);
        Assert.Equal(0x88, input30[3]); // A (0x08) | ZR (0x80)
        Assert.Equal(0x04, input30[5]); // DPadRight (0x04)
        // Pro 2 body frame (Ax=10, Ay=20, Az=4096, Gx=111, Gy=-222, Gz=333)
        // -> Pro 1 wire frame (Ax=20, Ay=-10, Az=4096, Gx=-222, Gy=-111, Gz=333)
        Assert.Equal(20, BinaryPrimitives.ReadInt16LittleEndian(input30.AsSpan(13, 2)));
        Assert.Equal(-10, BinaryPrimitives.ReadInt16LittleEndian(input30.AsSpan(15, 2)));
        Assert.Equal(4096, BinaryPrimitives.ReadInt16LittleEndian(input30.AsSpan(17, 2)));
        Assert.Equal(-222, BinaryPrimitives.ReadInt16LittleEndian(input30.AsSpan(19, 2)));
        Assert.Equal(-111, BinaryPrimitives.ReadInt16LittleEndian(input30.AsSpan(21, 2)));
        Assert.Equal(333, BinaryPrimitives.ReadInt16LittleEndian(input30.AsSpan(23, 2)));

        // 5. Rumble-only report 0x10 triggers callback
        byte[] rumbleOut = [0x10, 0x01, 0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40];
        dev.HandleEndpointOut(1, rumbleOut);
        Assert.NotNull(observedRumble);
        Assert.Equal(8, observedRumble!.Length);
    }

    [Fact]
    public void ToPro1ImuFrame_RotatesSwitch2ProAxesToSwitchPro1AndClampsInt16Min()
    {
        // Resting Switch 2 Pro on a flat desk: ~0g left-right (X), ~-0.18g forward pitch (Y), +1g up (Z)
        var resting = SwitchPro1HidReport.ToPro1ImuFrame(new ImuSample(40, -740, 4096, 120, -250, 50));
        Assert.Equal(-740, resting.AccelX); // Pro 1 +X = forward
        Assert.Equal(-40, resting.AccelY);  // Pro 1 +Y = left (~0g roll when flat)
        Assert.Equal(4096, resting.AccelZ); // Pro 1 +Z = up
        Assert.Equal(-250, resting.GyroX);  // Pro 1 +Gx = roll
        Assert.Equal(-120, resting.GyroY);  // Pro 1 +Gy = pitch
        Assert.Equal(50, resting.GyroZ);    // Pro 1 +Gz = yaw

        // Safe negation for short.MinValue (-32768) must never overflow
        var extreme = SwitchPro1HidReport.ToPro1ImuFrame(new ImuSample(short.MinValue, 0, 0, short.MinValue, 0, 0));
        Assert.Equal(short.MaxValue, extreme.AccelY);
        Assert.Equal(short.MaxValue, extreme.GyroY);
    }

    [Fact]
    public async Task Subcommand0x48DisableVibration_EmitsNeutralStopRumble_AndGetReportHonorsSimple0x3fMode()
    {
        var dev = new VirtualSwitchPro1Device();
        dev.OnHostAttached();

        var receivedCommands = new List<Gamepadly.Desktop.Core.Rumble.RumbleCommand>();
        dev.RumbleCommandReceived += cmd => receivedCommands.Add(cmd);

        // In initial 0x3F simple mode, GET_REPORT with reportId=0x00 or 0x3F returns 12-byte 0x3F report
        var getDefault = dev.HandleControlTransfer(new UsbSetupPacket(0xA1, 0x01, 0x0100, 0, 64), []);
        Assert.Equal(0, getDefault.Status);
        Assert.Equal(SwitchPro1HidReport.SimpleReportLength, getDefault.Data.Length);
        Assert.Equal(0x3F, getDefault.Data[0]);

        var getExplicit3F = dev.HandleControlTransfer(new UsbSetupPacket(0xA1, 0x01, 0x013F, 0, 64), []);
        Assert.Equal(0, getExplicit3F.Status);
        Assert.Equal(SwitchPro1HidReport.SimpleReportLength, getExplicit3F.Data.Length);
        Assert.Equal(0x3F, getExplicit3F.Data[0]);

        // Explicit reportId=0x30 returns 64-byte standard report
        var getExplicit30 = dev.HandleControlTransfer(new UsbSetupPacket(0xA1, 0x01, 0x0130, 0, 64), []);
        Assert.Equal(0, getExplicit30.Status);
        Assert.Equal(SwitchPro1HidReport.StandardReportLength, getExplicit30.Data.Length);
        Assert.Equal(0x30, getExplicit30.Data[0]);

        // Switch to streaming 0x30 mode -> default GET_REPORT (0x00) now returns 64-byte 0x30,
        // while explicit 0x3F still returns 12-byte 0x3F
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x04]));
        var getStreamingDefault = dev.HandleControlTransfer(new UsbSetupPacket(0xA1, 0x01, 0x0100, 0, 64), []);
        Assert.Equal(SwitchPro1HidReport.StandardReportLength, getStreamingDefault.Data.Length);
        Assert.Equal(0x30, getStreamingDefault.Data[0]);

        var getStreaming3F = dev.HandleControlTransfer(new UsbSetupPacket(0xA1, 0x01, 0x013F, 0, 64), []);
        Assert.Equal(SwitchPro1HidReport.SimpleReportLength, getStreaming3F.Data.Length);
        Assert.Equal(0x3F, getStreaming3F.Data[0]);

        // Subcommand 0x48 [0x00] disables vibration and must emit RumbleCommand.Neutral to stop active motors
        byte[] disableVib = new byte[12];
        disableVib[0] = 0x01;
        disableVib[10] = 0x48;
        disableVib[11] = 0x00;
        Assert.Equal(0, dev.HandleEndpointOut(1, disableVib));
        Assert.False(dev.RumbleEnabled);
        Assert.Contains(receivedCommands, c => c.Kind == Gamepadly.Desktop.Core.Rumble.RumbleCommandKind.Neutral);

        byte[]? ack = await dev.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(ack);
        Assert.Equal(0x21, ack![0]);
        Assert.Equal(0x48, ack[14]);
    }

    [Fact]
    public void HidReportDescriptor_ResetsPhysicalBoundsAndUnitsBeforeStickAxes()
    {
        byte[] desc = SwitchPro1Descriptors.HidReportDescriptor;
        int i = 0;
        byte reportId = 0;
        ushort usagePage = 0;
        int logicalMin = 0;
        int logicalMax = 0;
        int physicalMin = 0;
        int physicalMax = 0;
        uint unit = 0;
        var localUsages = new List<uint>();

        bool sawHat = false;
        int sawStickAxes = 0;

        while (i < desc.Length)
        {
            byte prefix = desc[i++];
            int sizeCode = prefix & 0x03;
            int dataSize = sizeCode == 3 ? 4 : sizeCode;
            int itemType = (prefix >> 2) & 0x03; // 0=Main, 1=Global, 2=Local
            int tag = (prefix >> 4) & 0x0F;

            uint rawVal = 0;
            for (int b = 0; b < dataSize; b++)
            {
                rawVal |= (uint)desc[i++] << (8 * b);
            }

            int signedVal = dataSize switch
            {
                1 => unchecked((sbyte)rawVal),
                2 => unchecked((short)rawVal),
                4 => unchecked((int)rawVal),
                _ => 0
            };

            if (itemType == 1) // Global
            {
                switch (tag)
                {
                    case 0x0: usagePage = (ushort)rawVal; break;
                    case 0x1: logicalMin = signedVal; break;
                    case 0x2: logicalMax = signedVal; break;
                    case 0x3: physicalMin = signedVal; break;
                    case 0x4: physicalMax = signedVal; break;
                    case 0x6: unit = rawVal; break;
                    case 0x8: reportId = (byte)rawVal; break;
                }
            }
            else if (itemType == 2) // Local
            {
                if (tag == 0x0) localUsages.Add(rawVal);
            }
            else if (itemType == 0) // Main
            {
                if (tag == 0x8 && reportId == 0x3F && usagePage == 0x01) // Input
                {
                    if (localUsages.Contains(0x39))
                    {
                        sawHat = true;
                        Assert.Equal(0, logicalMin);
                        Assert.Equal(7, logicalMax);
                        Assert.Equal(0, physicalMin);
                        Assert.Equal(315, physicalMax);
                        Assert.Equal(0x14u, unit);
                    }
                    else if (localUsages.Contains(0x30))
                    {
                        sawStickAxes = localUsages.Count;
                        Assert.Equal([0x30u, 0x31u, 0x32u, 0x35u], localUsages);
                        Assert.Equal(0, logicalMin);
                        Assert.Equal(65535, logicalMax);
                        Assert.Equal(0, physicalMin);
                        Assert.Equal(0, physicalMax);
                        Assert.Equal(0u, unit);
                    }
                }
                else if (tag == 0x9) // Output
                {
                    Assert.Equal(0, physicalMin);
                    Assert.Equal(0, physicalMax);
                    Assert.Equal(0u, unit);
                }

                localUsages.Clear();
            }
        }

        Assert.True(sawHat);
        Assert.Equal(4, sawStickAxes);
    }

    [Fact]
    public void BuildSimpleReport_CentersNeutralSticksAtExact0x8000_AndPreservesExtrema()
    {
        byte[] neutral = SwitchPro1HidReport.BuildSimpleReport(ControllerState.Neutral());
        Assert.Equal(SwitchPro1HidReport.SimpleReportLength, neutral.Length);
        Assert.Equal(0x3F, neutral[0]);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(neutral.AsSpan(1, 2)));
        Assert.Equal((byte)8, neutral[3]); // Neutral hat
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(neutral.AsSpan(4, 2)));
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(neutral.AsSpan(6, 2)));
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(neutral.AsSpan(8, 2)));
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(neutral.AsSpan(10, 2)));

        byte[] extrema = SwitchPro1HidReport.BuildSimpleReport(new ControllerState
        {
            LeftX = 0,
            LeftY = ControllerState.AxisMax, // Up -> inverted 0
            RightX = ControllerState.AxisMax,
            RightY = 0 // Down -> inverted 65535
        });
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(extrema.AsSpan(4, 2)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(extrema.AsSpan(6, 2)));
        Assert.Equal((ushort)65535, BinaryPrimitives.ReadUInt16LittleEndian(extrema.AsSpan(8, 2)));
        Assert.Equal((ushort)65535, BinaryPrimitives.ReadUInt16LittleEndian(extrema.AsSpan(10, 2)));

        // Verify strict monotonicity across the full 12-bit domain (0..4095) plus out-of-range clamping.
        ushort prevX = 0;
        ushort prevY = ushort.MaxValue;
        for (ushort raw = 0; raw <= ControllerState.AxisMax; raw++)
        {
            byte[] rep = SwitchPro1HidReport.BuildSimpleReport(new ControllerState { LeftX = raw, LeftY = raw });
            ushort x16 = BinaryPrimitives.ReadUInt16LittleEndian(rep.AsSpan(4, 2));
            ushort y16 = BinaryPrimitives.ReadUInt16LittleEndian(rep.AsSpan(6, 2));
            if (raw > 0)
            {
                Assert.True(x16 > prevX, $"Expected strictly increasing X at raw={raw}: {prevX} -> {x16}");
                Assert.True(y16 < prevY, $"Expected strictly decreasing inverted Y at raw={raw}: {prevY} -> {y16}");
            }
            if (raw == ControllerState.AxisCenter)
            {
                Assert.Equal((ushort)32768, x16);
                Assert.Equal((ushort)32768, y16);
            }
            prevX = x16;
            prevY = y16;
        }

        byte[] clamped = SwitchPro1HidReport.BuildSimpleReport(new ControllerState { LeftX = ushort.MaxValue, LeftY = ushort.MaxValue });
        Assert.Equal((ushort)65535, BinaryPrimitives.ReadUInt16LittleEndian(clamped.AsSpan(4, 2)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(clamped.AsSpan(6, 2)));
    }

    [Fact]
    public async Task Simple0x3fMode_EmitsInitialCenteredReportOnSetConfiguration_ExactReturnToCenter_AndKeepalive()
    {
        using var dev = new VirtualSwitchPro1Device();
        dev.OnHostAttached();

        // SET_CONFIGURATION(1) must immediately queue a centered 0x3F report so Windows HID/DirectInput
        // receives neutral axes (32768) and neutral hat (8) before any stick input.
        var setCfg = dev.HandleControlTransfer(new UsbSetupPacket(0x00, 0x09, 0x0001, 0, 0), []);
        Assert.Equal(0, setCfg.Status);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        byte[]? initial = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.NotNull(initial);
        Assert.Equal(0x3F, initial![0]);
        Assert.Equal((byte)8, initial[3]);
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(initial.AsSpan(4, 2)));
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(initial.AsSpan(6, 2)));

        // Move left by 48 counts, partially return to 2033 (-15 from center), then return to exact center 2048 (delta=15 < 16).
        // Exact return to AxisCenter must still emit a centered 0x3F report instead of being swallowed by the jitter threshold.
        dev.UpdateInputState(new ControllerState { LeftX = 2000, LeftY = 2048 });
        byte[]? moved = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.NotNull(moved);
        Assert.Equal(0x3F, moved![0]);
        Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(moved.AsSpan(4, 2)) < 32768);

        dev.UpdateInputState(new ControllerState { LeftX = 2033, LeftY = 2048 });
        byte[]? nearCenter = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.NotNull(nearCenter);
        Assert.Equal(0x3F, nearCenter![0]);
        Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(nearCenter.AsSpan(4, 2)) < 32768);

        dev.UpdateInputState(new ControllerState { LeftX = ControllerState.AxisCenter, LeftY = ControllerState.AxisCenter });
        byte[]? recentered = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.NotNull(recentered);
        Assert.Equal(0x3F, recentered![0]);
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(recentered.AsSpan(4, 2)));

        // Periodic keepalive in configured 0x3F mode ensures DirectInput re-acquire after focus loss receives centered state.
        long startTick = Stopwatch.GetTimestamp();
        byte[]? keepalive = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        double elapsedMs = Stopwatch.GetElapsedTime(startTick).TotalMilliseconds;
        Assert.NotNull(keepalive);
        Assert.Equal(0x3F, keepalive![0]);
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(keepalive.AsSpan(4, 2)));
        Assert.True(elapsedMs >= 50, $"Expected ~100ms 0x3F keepalive pacing, got {elapsedMs:F1}ms");
    }

    [Fact]
    public async Task ModeTransitions_FlushNonNeutral0x3fBefore0x30_AndRestore0x3fOnSubcommandOr0x8005()
    {
        using var dev = new VirtualSwitchPro1Device();
        dev.OnHostAttached();
        dev.HandleControlTransfer(new UsbSetupPacket(0x00, 0x09, 0x0001, 0, 0), []);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        // Consume initial centered 0x3F
        byte[]? init = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x3F, init![0]);

        // Emit a non-neutral 0x3F report (stick pushed full left)
        dev.UpdateInputState(new ControllerState { Buttons = ControllerButtons.DPadLeft, LeftX = 400, LeftY = 2048 });
        byte[]? tilted = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x3F, tilted![0]);
        Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(tilted.AsSpan(4, 2)) < 10000);

        // Host switches to 0x30 via 0x80 0x04 while 0x3F was non-neutral -> must flush one neutral 0x3F before 0x30 streaming
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x04]));
        Assert.True(dev.UsbStreamingEnabled);
        Assert.Equal((byte)0x30, dev.ReportMode);

        byte[]? flushed = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.NotNull(flushed);
        Assert.Equal(0x3F, flushed![0]);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(flushed.AsSpan(1, 2)));
        Assert.Equal((byte)8, flushed[3]);
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(flushed.AsSpan(4, 2)));
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(flushed.AsSpan(6, 2)));

        // Subsequent report is standard 0x30 streaming
        dev.UpdateInputState(new ControllerState { Buttons = ControllerButtons.A, LeftX = 2048, LeftY = 2048 });
        byte[]? stream30 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x30, stream30![0]);
        Assert.Equal(0x08, stream30[3]); // A button

        // Subcommand 0x03 [0x3F] must actually leave USB streaming and emit 0x21 ACK followed by 0x3F
        byte[] to3f = new byte[12];
        to3f[0] = 0x01;
        to3f[10] = 0x03;
        to3f[11] = 0x3F;
        Assert.Equal(0, dev.HandleEndpointOut(1, to3f));
        Assert.False(dev.UsbStreamingEnabled);
        Assert.Equal((byte)0x3F, dev.ReportMode);

        byte[]? ack3f = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x21, ack3f![0]);
        Assert.Equal(0x03, ack3f[14]);

        byte[]? resumed3f = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x3F, resumed3f![0]);
        Assert.Equal(0x02, resumed3f[1] & 0x02); // A button bit 1 in simple report

        // Switch back to 0x30 via subcommand 0x03 [0x30] while A was held in 0x3F -> ACK, neutral 0x3F flush, then 0x30
        byte[] to30 = new byte[12];
        to30[0] = 0x01;
        to30[10] = 0x03;
        to30[11] = 0x30;
        Assert.Equal(0, dev.HandleEndpointOut(1, to30));
        Assert.True(dev.UsbStreamingEnabled);
        Assert.Equal((byte)0x30, dev.ReportMode);

        byte[]? ack30 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x21, ack30![0]);
        Assert.Equal(0x03, ack30[14]);

        byte[]? flushedAgain = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x3F, flushedAgain![0]);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(flushedAgain.AsSpan(1, 2)));

        byte[]? backTo30 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x30, backTo30![0]);

        // 0x80 0x05 (re-enable USB timeout) cleanly exits 0x30 streaming back to 0x3F
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x05]));
        Assert.False(dev.UsbStreamingEnabled);
        Assert.Equal((byte)0x3F, dev.ReportMode);

        byte[]? after05 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x3F, after05![0]);
    }

    [Fact]
    public async Task ModeTransitions_PreserveBaselineWhen0x8004PreemptsInitial0x3f_AndSurviveRapidToggleWithoutFlushLoss()
    {
        using var dev = new VirtualSwitchPro1Device();
        dev.OnHostAttached();
        dev.HandleControlTransfer(new UsbSetupPacket(0x00, 0x09, 0x0001, 0, 0), []);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        // 1. Host sends 0x80 0x01/0x02/0x04 immediately after SET_CONFIGURATION(1) before reading initial 0x3F.
        // Priority 0x81 replies arrive first, followed by ONE centered 0x3F baseline flush, then 0x30 streaming.
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x01]));
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x02]));
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x04]));

        byte[]? r1 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x81, r1![0]);
        Assert.Equal(0x01, r1[1]);

        byte[]? r2 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x81, r2![0]);
        Assert.Equal(0x02, r2[1]);

        byte[]? baseline3f = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x3F, baseline3f![0]);
        Assert.Equal((byte)8, baseline3f[3]);
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(baseline3f.AsSpan(4, 2)));

        // Duplicate 0x80 0x04 after baseline was already delivered must NOT emit a redundant 0x3F report.
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x04]));
        byte[]? stream30 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x30, stream30![0]);

        // 2. Switch to 0x3F, deliver non-neutral state, then rapidly toggle 0x80 0x04 -> 0x03 [0x3F] -> 0x80 0x04
        // BEFORE reading any reply. Must still emit 0x21 ACK followed by neutral 0x3F flush before 0x30.
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x05]));
        _ = await dev.ReadEndpointInAsync(1, 64, cts.Token); // initial 0x3F

        dev.UpdateInputState(new ControllerState { LeftX = 300, LeftY = 2048 });
        byte[]? tilted = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x3F, tilted![0]);
        Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(tilted.AsSpan(4, 2)) < 8000);

        byte[] to3f = new byte[12];
        to3f[0] = 0x01;
        to3f[10] = 0x03;
        to3f[11] = 0x3F;
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x04]));
        Assert.Equal(0, dev.HandleEndpointOut(1, to3f));
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x04]));

        byte[]? ack = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x21, ack![0]);
        Assert.Equal(0x03, ack[14]);

        byte[]? flushed = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x3F, flushed![0]);
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(flushed.AsSpan(4, 2)));

        byte[]? resumed30 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x30, resumed30![0]);
    }

    [Fact]
    public async Task Subcommand0x03_ValidatesReportModes_AndDeconfigureOrDetachResetsStreaming()
    {
        using var dev = new VirtualSwitchPro1Device();
        dev.OnHostAttached();
        dev.HandleControlTransfer(new UsbSetupPacket(0x00, 0x09, 0x0001, 0, 0), []);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        _ = await dev.ReadEndpointInAsync(1, 64, cts.Token); // consume initial 0x3F

        // Unsupported mode byte (0x00 / 0xFF) must NACK and leave 0x3F mode intact
        byte[] badMode = new byte[12];
        badMode[0] = 0x01;
        badMode[10] = 0x03;
        badMode[11] = 0x00;
        Assert.Equal(0, dev.HandleEndpointOut(1, badMode));
        Assert.Equal((byte)0x3F, dev.ReportMode);
        Assert.False(dev.UsbStreamingEnabled);

        byte[]? nack = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x21, nack![0]);
        Assert.Equal(0x00, nack[13]); // NACK
        Assert.Equal(0x03, nack[14]);

        // Standard mode 0x32 enters standard streaming cleanly
        byte[] mode32 = new byte[12];
        mode32[0] = 0x01;
        mode32[10] = 0x03;
        mode32[11] = 0x32;
        Assert.Equal(0, dev.HandleEndpointOut(1, mode32));
        Assert.Equal((byte)0x32, dev.ReportMode);
        Assert.True(dev.UsbStreamingEnabled);

        byte[]? ack32 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x21, ack32![0]);
        Assert.Equal(0x80, ack32[13]); // ACK

        byte[]? rep30 = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x30, rep30![0]);

        // SET_CONFIGURATION(0) resets streaming/report mode so a subsequent SET_CONFIGURATION(1) emits centered 0x3F
        dev.HandleControlTransfer(new UsbSetupPacket(0x00, 0x09, 0x0000, 0, 0), []);
        Assert.False(dev.UsbStreamingEnabled);
        Assert.Equal((byte)0x3F, dev.ReportMode);

        dev.HandleControlTransfer(new UsbSetupPacket(0x00, 0x09, 0x0001, 0, 0), []);
        byte[]? reconfig3f = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.Equal(0x3F, reconfig3f![0]);
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(reconfig3f.AsSpan(4, 2)));

        // OnHostDetached clears streaming & report mode cleanly
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x04]));
        Assert.True(dev.UsbStreamingEnabled);
        dev.OnHostDetached();
        Assert.False(dev.UsbStreamingEnabled);
        Assert.Equal((byte)0x3F, dev.ReportMode);
    }

    [Fact]
    public async Task Standard0x30Mode_KeepsIdleKeepaliveAbove67HzInterval_AndEmitsRealFramesImmediately()
    {
        using var dev = new VirtualSwitchPro1Device();
        dev.OnHostAttached();
        Assert.Equal(0, dev.HandleEndpointOut(1, [0x80, 0x04]));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        // 1. Real physical input frame must wake ReadEndpointInAsync immediately without waiting for keepalive.
        dev.UpdateInputState(new ControllerState { Buttons = ControllerButtons.A, LeftX = 2048, LeftY = 2048 });
        byte[]? first = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        Assert.NotNull(first);
        Assert.Equal(0x30, first![0]);
        Assert.Equal(0x08, first[3]);

        // 2. When no new physical frame arrives, idle keepalive must wait well past a ~15ms (67Hz) frame interval
        // so 60-67Hz Bluetooth controllers never receive interleaved synthetic duplicate packets.
        long startTick = Stopwatch.GetTimestamp();
        byte[]? keepalive = await dev.ReadEndpointInAsync(1, 64, cts.Token);
        double elapsedMs = Stopwatch.GetElapsedTime(startTick).TotalMilliseconds;
        Assert.NotNull(keepalive);
        Assert.Equal(0x30, keepalive![0]);
        Assert.True(elapsedMs >= 35, $"Expected >= 35ms idle keepalive interval to avoid 67Hz duplicates, got {elapsedMs:F1}ms");

        // 3. Subsequent real physical frame pushed while ReadEndpointInAsync is waiting wakes it immediately.
        Task<byte[]?> pendingRead = dev.ReadEndpointInAsync(1, 64, cts.Token).AsTask();
        dev.UpdateInputState(new ControllerState { Buttons = ControllerButtons.B, LeftX = 2048, LeftY = 2048 });
        byte[]? second = await pendingRead;
        Assert.NotNull(second);
        Assert.Equal(0x30, second![0]);
        Assert.Equal(0x04, second[3]); // B button
    }
}
