using System.Buffers.Binary;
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

        // GET_DESCRIPTOR (Configuration)
        var cfgRes = dev.HandleControlTransfer(new UsbSetupPacket(0x80, 0x06, 0x0200, 0, 41), []);
        Assert.Equal(0, cfgRes.Status);
        Assert.Equal(41, cfgRes.Data.Length);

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
        Assert.Equal(4096, BinaryPrimitives.ReadInt16LittleEndian(input30.AsSpan(17, 2)));
        Assert.Equal(111, BinaryPrimitives.ReadInt16LittleEndian(input30.AsSpan(19, 2)));

        // 5. Rumble-only report 0x10 triggers callback
        byte[] rumbleOut = [0x10, 0x01, 0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40];
        dev.HandleEndpointOut(1, rumbleOut);
        Assert.NotNull(observedRumble);
        Assert.Equal(8, observedRumble!.Length);
    }
}
