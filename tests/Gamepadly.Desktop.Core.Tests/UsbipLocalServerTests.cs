using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro1;
using Gamepadly.Desktop.Core.VirtualPro2;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class UsbipLocalServerTests
{
    [Theory]
    [InlineData(JoyCon2Side.Left, 0x07)]
    [InlineData(JoyCon2Side.Right, 0x08)]
    public async Task JoyCon2_TraceIncludesCommandRepliesButOmitsStreamingInput(JoyCon2Side side, byte reportId)
    {
        using var device = new VirtualSwitch2ProDevice(side: side);
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var server = new UsbipLocalServer(device, port: 0, log: log.Enqueue, trace: true);
        server.Start();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = cts.Token;
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, server.Port, ct);
        var stream = client.GetStream();
        byte[] request = new byte[40];
        BuildControlOp(UsbipProtocol.OpReqImport).CopyTo(request, 0);
        Encoding.ASCII.GetBytes(device.Info.BusId).CopyTo(request, 8);
        await stream.WriteAsync(request, ct);
        await ReadExactAsync(stream, 8 + UsbipProtocol.DeviceHeaderSize, ct);

        byte[] start = [3, 0x91, 0, 0x0D, 0, 8, 0, 0, 1, 0, 255, 255, 255, 255, 255, 255];
        await stream.WriteAsync(BuildSubmitUrb(1, UsbipProtocol.DirectionOut, 2, start.Length, new byte[8], start), ct);
        Assert.Equal(0, (await ReadRetSubmitAsync(stream, false, ct)).Status);
        await stream.WriteAsync(BuildSubmitUrb(2, UsbipProtocol.DirectionIn, 2, 64, new byte[8], []), ct);
        Assert.Equal(0, (await ReadRetSubmitAsync(stream, true, ct)).Status);
        await stream.WriteAsync(BuildSubmitUrb(3, UsbipProtocol.DirectionIn, 1, 64, new byte[8], []), ct);
        Assert.Equal(reportId, (await ReadRetSubmitAsync(stream, true, ct)).Payload[0]);
        Assert.Contains(log, s => s.Contains("[TRACE IN] seq=2 ep=2"));
        Assert.DoesNotContain(log, s => s.Contains("[TRACE IN] seq=3 ep=1"));
    }

    [Fact]
    public async Task Switch2Pro_PendingHidReadsDoNotBlockBulkHandshakeAndSplitCalibration()
    {
        using var device = new VirtualSwitch2ProDevice();
        await using var server = new UsbipLocalServer(device, port: 0);
        server.Start();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = cts.Token;
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, server.Port, ct);
        NetworkStream stream = client.GetStream();
        byte[] request = new byte[40];
        BuildControlOp(UsbipProtocol.OpReqImport).CopyTo(request, 0);
        Encoding.ASCII.GetBytes("1-1").CopyTo(request, 8);
        await stream.WriteAsync(request, ct);
        var imported = await ReadExactAsync(stream, 8 + UsbipProtocol.DeviceHeaderSize, ct);
        Assert.Equal(2, imported[^1]);

        await stream.WriteAsync(BuildSubmitUrb(1, UsbipProtocol.DirectionIn, 1, 64, new byte[8], []), ct);
        byte[] flash = [2, 0x91, 0, 1, 0, 8, 0, 0, 0, 0, 0, 0, 0x80, 0x30, 1, 0];
        await stream.WriteAsync(BuildSubmitUrb(2, UsbipProtocol.DirectionOut, 2, flash.Length, new byte[8], flash), ct);
        Assert.Equal(0, (await ReadRetSubmitAsync(stream, false, ct)).Status);
        await stream.WriteAsync(BuildSubmitUrb(3, UsbipProtocol.DirectionIn, 2, 64, new byte[8], []), ct);
        await stream.WriteAsync(BuildSubmitUrb(4, UsbipProtocol.DirectionIn, 2, 16, new byte[8], []), ct);
        var first = await ReadRetSubmitAsync(stream, true, ct);
        var last = await ReadRetSubmitAsync(stream, true, ct);
        Assert.Equal(3u, first.Seq);
        Assert.Equal(4u, last.Seq);
        Assert.Equal(64, first.Payload.Length);
        Assert.Equal(16, last.Payload.Length);
        Assert.Equal("000880FFF77F000880", Convert.ToHexString([.. first.Payload[56..], last.Payload[0]]));

        device.UpdateInputState(new() { Buttons = ControllerButtons.C | ControllerButtons.GripRight });
        byte[] start = [3, 0x91, 0, 0x0D, 0, 8, 0, 0, 1, 0, 255, 255, 255, 255, 255, 255];
        await stream.WriteAsync(BuildSubmitUrb(5, UsbipProtocol.DirectionOut, 2, start.Length, new byte[8], start), ct);
        Assert.Equal(5u, (await ReadRetSubmitAsync(stream, false, ct)).Seq);
        var input = await ReadRetSubmitAsync(stream, true, ct);
        Assert.Equal(1u, input.Seq);
        Assert.Equal(9, input.Payload[0]);
        Assert.Equal(0x14, input.Payload[5]);
    }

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

    [Fact]
    public async Task LoopbackUsbipSession_SetConfigurationEmitsCentered0x3f_AndModeTransitionsStayClean()
    {
        using var virtualDev = new VirtualSwitchPro1Device(busId: "1-1");
        await using var server = new UsbipLocalServer(virtualDev, port: 0);
        server.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
        NetworkStream stream = client.GetStream();

        byte[] importReq = new byte[40];
        BuildControlOp(UsbipProtocol.OpReqImport).CopyTo(importReq, 0);
        Encoding.ASCII.GetBytes("1-1").CopyTo(importReq, 8);
        await stream.WriteAsync(importReq, cts.Token);
        _ = await ReadExactAsync(stream, 8 + UsbipProtocol.DeviceHeaderSize, cts.Token);

        // 1. SET_CONFIGURATION(1) queues an initial centered 0x3F report on Interrupt IN
        await stream.WriteAsync(BuildSubmitUrb(seq: 1, dir: UsbipProtocol.DirectionOut, ep: 0, len: 0,
            setup: [0x00, 0x09, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00], payload: []), cts.Token);
        var (_, cfgStatus, _) = await ReadRetSubmitAsync(stream, expectInPayload: false, cts.Token);
        Assert.Equal(0, cfgStatus);

        await stream.WriteAsync(BuildSubmitUrb(seq: 2, dir: UsbipProtocol.DirectionIn, ep: 1, len: 64,
            setup: new byte[8], payload: []), cts.Token);
        var (retSeq2, status2, data2) = await ReadRetSubmitAsync(stream, expectInPayload: true, cts.Token);
        Assert.Equal(2u, retSeq2);
        Assert.Equal(0, status2);
        Assert.Equal(0x3F, data2[0]);
        Assert.Equal((byte)8, data2[3]);
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(data2.AsSpan(4, 2)));
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(data2.AsSpan(6, 2)));

        // 2. Tilt stick left in 0x3F mode, then switch to 0x30 via 0x80 0x04 -> server flushes neutral 0x3F first
        virtualDev.UpdateInputState(new ControllerState { LeftX = 200, LeftY = 2048 });
        await stream.WriteAsync(BuildSubmitUrb(seq: 3, dir: UsbipProtocol.DirectionIn, ep: 1, len: 64,
            setup: new byte[8], payload: []), cts.Token);
        var (_, _, left3f) = await ReadRetSubmitAsync(stream, expectInPayload: true, cts.Token);
        Assert.Equal(0x3F, left3f[0]);
        Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(left3f.AsSpan(4, 2)) < 5000);

        await stream.WriteAsync(BuildSubmitUrb(seq: 4, dir: UsbipProtocol.DirectionOut, ep: 1, len: 2,
            setup: new byte[8], payload: [0x80, 0x04]), cts.Token);
        await ReadRetSubmitAsync(stream, expectInPayload: false, cts.Token);

        await stream.WriteAsync(BuildSubmitUrb(seq: 5, dir: UsbipProtocol.DirectionIn, ep: 1, len: 64,
            setup: new byte[8], payload: []), cts.Token);
        var (_, _, flush3f) = await ReadRetSubmitAsync(stream, expectInPayload: true, cts.Token);
        Assert.Equal(0x3F, flush3f[0]);
        Assert.Equal((ushort)32768, BinaryPrimitives.ReadUInt16LittleEndian(flush3f.AsSpan(4, 2)));

        // 3. Switch back to 0x3F via subcommand 0x03 [0x3F] -> receives 0x21 ACK then 0x3F report
        byte[] to3f = new byte[12];
        to3f[0] = 0x01;
        to3f[10] = 0x03;
        to3f[11] = 0x3F;
        await stream.WriteAsync(BuildSubmitUrb(seq: 6, dir: UsbipProtocol.DirectionOut, ep: 1, len: to3f.Length,
            setup: new byte[8], payload: to3f), cts.Token);
        await ReadRetSubmitAsync(stream, expectInPayload: false, cts.Token);

        await stream.WriteAsync(BuildSubmitUrb(seq: 7, dir: UsbipProtocol.DirectionIn, ep: 1, len: 64,
            setup: new byte[8], payload: []), cts.Token);
        var (_, _, ack) = await ReadRetSubmitAsync(stream, expectInPayload: true, cts.Token);
        Assert.Equal(0x21, ack[0]);
        Assert.Equal(0x03, ack[14]);

        await stream.WriteAsync(BuildSubmitUrb(seq: 8, dir: UsbipProtocol.DirectionIn, ep: 1, len: 64,
            setup: new byte[8], payload: []), cts.Token);
        var (_, _, back3f) = await ReadRetSubmitAsync(stream, expectInPayload: true, cts.Token);
        Assert.Equal(0x3F, back3f[0]);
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

    private static async Task<(uint Seq, int Status, byte[] Payload)> ReadRetSubmitAsync(NetworkStream s, bool expectInPayload, CancellationToken cancellationToken = default)
    {
        byte[] head = await ReadExactAsync(s, UsbipProtocol.UrbHeaderSize, cancellationToken);
        Assert.Equal(UsbipProtocol.RetSubmit, BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(0, 4)));
        uint seq = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(4, 4));
        int status = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(20, 4));
        int actualLen = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(24, 4));
        byte[] payload = expectInPayload && actualLen > 0 ? await ReadExactAsync(s, actualLen, cancellationToken) : [];
        return (seq, status, payload);
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream s, int count, CancellationToken cancellationToken = default)
    {
        byte[] buf = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int n = await s.ReadAsync(buf.AsMemory(offset, count - offset), cancellationToken);
            if (n == 0) throw new EndOfStreamException();
            offset += n;
        }
        return buf;
    }
}
