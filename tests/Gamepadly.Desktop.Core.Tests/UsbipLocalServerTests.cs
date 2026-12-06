using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro1;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class UsbipLocalServerTests
{
    [Fact]
    public async Task LoopbackUsbipSession_CompletesDevlistImportEnumerationHandshakeStreamingAndUnlink()
    {
        var virtualDev = new VirtualSwitchPro1Device(busId: "1-1");
        await using var server = new UsbipLocalServer(virtualDev, port: 0);
        server.Start();
        Assert.True(server.Port > 0);

        // 1. OP_REQ_DEVLIST
        using (var listClient = new TcpClient())
        {
            await listClient.ConnectAsync(IPAddress.Loopback, server.Port);
            NetworkStream s = listClient.GetStream();
            await s.WriteAsync(BuildControlOp(UsbipProtocol.OpReqDevlist));

            byte[] repHead = await ReadExactAsync(s, 12);
            Assert.Equal(UsbipProtocol.ProtocolVersion, BinaryPrimitives.ReadUInt16BigEndian(repHead.AsSpan(0, 2)));
            Assert.Equal(UsbipProtocol.OpRepDevlist, BinaryPrimitives.ReadUInt16BigEndian(repHead.AsSpan(2, 2)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(repHead.AsSpan(4, 4)));
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(repHead.AsSpan(8, 4)));

            byte[] devInfo = await ReadExactAsync(s, UsbipProtocol.DeviceHeaderSize + UsbipProtocol.InterfaceEntrySize);
            Assert.Equal("1-1", UsbipProtocol.ReadNullTerminatedAscii(devInfo.AsSpan(256, 32)));
            Assert.Equal(0x057E, BinaryPrimitives.ReadUInt16BigEndian(devInfo.AsSpan(300, 2)));
            Assert.Equal(0x2009, BinaryPrimitives.ReadUInt16BigEndian(devInfo.AsSpan(302, 2)));
            Assert.Equal(0x03, devInfo[312]); // HID class
        }

        // 2. OP_REQ_IMPORT + Full URB Lifecycle
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        NetworkStream stream = client.GetStream();

        byte[] importReq = new byte[40];
        BuildControlOp(UsbipProtocol.OpReqImport).CopyTo(importReq, 0);
        Encoding.ASCII.GetBytes("1-1").CopyTo(importReq, 8);
        await stream.WriteAsync(importReq);

        byte[] importRep = await ReadExactAsync(stream, 8 + UsbipProtocol.DeviceHeaderSize);
        Assert.Equal(UsbipProtocol.OpRepImport, BinaryPrimitives.ReadUInt16BigEndian(importRep.AsSpan(2, 2)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(importRep.AsSpan(4, 4)));
        Assert.True(server.IsHostAttached);

        // 3. Control Transfer: GET_DESCRIPTOR (Device)
        await stream.WriteAsync(BuildSubmitUrb(seq: 1, dir: UsbipProtocol.DirectionIn, ep: 0, len: 18,
            setup: [0x80, 0x06, 0x00, 0x01, 0x00, 0x00, 18, 0x00], payload: []));
        var (retSeq1, status1, data1) = await ReadRetSubmitAsync(stream, expectInPayload: true);
        Assert.Equal(1u, retSeq1);
        Assert.Equal(0, status1);
        Assert.Equal(18, data1.Length);
        Assert.Equal(0x057E, BinaryPrimitives.ReadUInt16LittleEndian(data1.AsSpan(8, 2)));

        // 4. Interrupt OUT: 0x80 0x02 Handshake, then Interrupt IN: receive 0x81 0x02
        await stream.WriteAsync(BuildSubmitUrb(seq: 2, dir: UsbipProtocol.DirectionOut, ep: 1, len: 2,
            setup: new byte[8], payload: [0x80, 0x02]));
        var (retSeq2, status2, _) = await ReadRetSubmitAsync(stream, expectInPayload: false);
        Assert.Equal(2u, retSeq2);
        Assert.Equal(0, status2);

        await stream.WriteAsync(BuildSubmitUrb(seq: 3, dir: UsbipProtocol.DirectionIn, ep: 1, len: 64,
            setup: new byte[8], payload: []));
        var (retSeq3, status3, data3) = await ReadRetSubmitAsync(stream, expectInPayload: true);
        Assert.Equal(3u, retSeq3);
        Assert.Equal(0, status3);
        Assert.Equal(0x81, data3[0]);
        Assert.Equal(0x02, data3[1]);

        // 5. Pending Interrupt IN + CMD_UNLINK cleanly cancels the pending URB without hanging
        await stream.WriteAsync(BuildSubmitUrb(seq: 4, dir: UsbipProtocol.DirectionIn, ep: 1, len: 64,
            setup: new byte[8], payload: []));
        await Task.Delay(30);
        await stream.WriteAsync(BuildUnlinkUrb(seq: 5, unlinkSeq: 4));

        byte[] unlinkRep = await ReadExactAsync(stream, UsbipProtocol.UrbHeaderSize);
        Assert.Equal(UsbipProtocol.RetUnlink, BinaryPrimitives.ReadUInt32BigEndian(unlinkRep.AsSpan(0, 4)));
        Assert.Equal(5u, BinaryPrimitives.ReadUInt32BigEndian(unlinkRep.AsSpan(4, 4)));
        Assert.Equal(UsbipProtocol.ErrConnReset, BinaryPrimitives.ReadInt32BigEndian(unlinkRep.AsSpan(20, 4)));

        // 6. Enable 0x30 streaming, push physical button A, and read 0x30 report over USB/IP
        await stream.WriteAsync(BuildSubmitUrb(seq: 6, dir: UsbipProtocol.DirectionOut, ep: 1, len: 2,
            setup: new byte[8], payload: [0x80, 0x04]));
        await ReadRetSubmitAsync(stream, expectInPayload: false);

        virtualDev.UpdateInputState(new ControllerState { Buttons = ControllerButtons.A, LeftX = 3000, LeftY = 1000 });
        await stream.WriteAsync(BuildSubmitUrb(seq: 7, dir: UsbipProtocol.DirectionIn, ep: 1, len: 64,
            setup: new byte[8], payload: []));
        var (retSeq7, status7, data7) = await ReadRetSubmitAsync(stream, expectInPayload: true);
        Assert.Equal(7u, retSeq7);
        Assert.Equal(0, status7);
        Assert.Equal(0x30, data7[0]);
        Assert.Equal(0x08, data7[3]); // A button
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
