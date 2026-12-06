using System.Buffers.Binary;
using System.Text;

namespace Gamepadly.Desktop.Core.Usbip;

/// <summary>
/// Clean-room implementation of the open Linux USB/IP v1.1.1 wire protocol framing.
/// Reference: Linux kernel Documentation/usb/usbip_protocol.rst.
/// </summary>
public static class UsbipProtocol
{
    public const ushort ProtocolVersion = 0x0111;

    // Control phase opcodes (16-bit BE)
    public const ushort OpReqDevlist = 0x8005;
    public const ushort OpRepDevlist = 0x0005;
    public const ushort OpReqImport = 0x8003;
    public const ushort OpRepImport = 0x0003;

    // URB phase commands (32-bit BE)
    public const uint CmdSubmit = 0x00000001;
    public const uint CmdUnlink = 0x00000002;
    public const uint RetSubmit = 0x00000003;
    public const uint RetUnlink = 0x00000004;

    public const uint DirectionOut = 0;
    public const uint DirectionIn = 1;

    public const uint UsbSpeedFull = 2; // 12 Mbps Full-Speed

    public const int DeviceHeaderSize = 312;
    public const int InterfaceEntrySize = 4;
    public const int UrbHeaderSize = 48;

    public const int ErrConnReset = -104; // -ECONNRESET (URB unlinked)
    public const int ErrPipe = -32;       // -EPIPE (USB STALL)

    public readonly record struct UrbSubmitHeader(
        uint SeqNum,
        uint DevId,
        uint Direction,
        uint Endpoint,
        uint TransferFlags,
        int TransferBufferLength,
        int StartFrame,
        int NumberOfPackets,
        int Interval,
        UsbSetupPacket Setup);

    public readonly record struct UrbUnlinkHeader(
        uint SeqNum,
        uint DevId,
        uint Direction,
        uint Endpoint,
        uint UnlinkSeqNum);

    public static byte[] BuildDevlistReply(IReadOnlyList<UsbipDeviceInfo> devices)
    {
        int totalSize = 12;
        foreach (var d in devices)
        {
            totalSize += DeviceHeaderSize + d.Interfaces.Length * InterfaceEntrySize;
        }

        byte[] buf = new byte[totalSize];
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(0, 2), ProtocolVersion);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), OpRepDevlist);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4, 4), 0); // status = OK
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8, 4), (uint)devices.Count);

        int offset = 12;
        foreach (var d in devices)
        {
            WriteDeviceHeader(buf.AsSpan(offset, DeviceHeaderSize), d);
            offset += DeviceHeaderSize;
            foreach (var iface in d.Interfaces)
            {
                buf[offset + 0] = iface.InterfaceClass;
                buf[offset + 1] = iface.InterfaceSubClass;
                buf[offset + 2] = iface.InterfaceProtocol;
                buf[offset + 3] = 0;
                offset += InterfaceEntrySize;
            }
        }

        return buf;
    }

    public static byte[] BuildImportReply(UsbipDeviceInfo? device)
    {
        if (device is null)
        {
            byte[] err = new byte[8];
            BinaryPrimitives.WriteUInt16BigEndian(err.AsSpan(0, 2), ProtocolVersion);
            BinaryPrimitives.WriteUInt16BigEndian(err.AsSpan(2, 2), OpRepImport);
            BinaryPrimitives.WriteUInt32BigEndian(err.AsSpan(4, 4), 1); // status = error
            return err;
        }

        byte[] buf = new byte[8 + DeviceHeaderSize];
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(0, 2), ProtocolVersion);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), OpRepImport);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4, 4), 0); // status = OK
        WriteDeviceHeader(buf.AsSpan(8, DeviceHeaderSize), device);
        return buf;
    }

    public static void WriteDeviceHeader(Span<byte> dest, UsbipDeviceInfo d)
    {
        dest.Clear();
        WriteFixedAscii(dest.Slice(0, 256), d.Path);
        WriteFixedAscii(dest.Slice(256, 32), d.BusId);
        BinaryPrimitives.WriteUInt32BigEndian(dest.Slice(288, 4), d.BusNum);
        BinaryPrimitives.WriteUInt32BigEndian(dest.Slice(292, 4), d.DevNum);
        BinaryPrimitives.WriteUInt32BigEndian(dest.Slice(296, 4), d.Speed);
        BinaryPrimitives.WriteUInt16BigEndian(dest.Slice(300, 2), d.VendorId);
        BinaryPrimitives.WriteUInt16BigEndian(dest.Slice(302, 2), d.ProductId);
        BinaryPrimitives.WriteUInt16BigEndian(dest.Slice(304, 2), d.BcdDevice);
        dest[306] = d.DeviceClass;
        dest[307] = d.DeviceSubClass;
        dest[308] = d.DeviceProtocol;
        dest[309] = d.ConfigurationValue;
        dest[310] = d.NumConfigurations;
        dest[311] = d.NumInterfaces;
    }

    public static UrbSubmitHeader ParseSubmitHeader(ReadOnlySpan<byte> header48)
    {
        uint seqNum = BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(4, 4));
        uint devId = BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(8, 4));
        uint direction = BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(12, 4));
        uint ep = BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(16, 4));
        uint transferFlags = BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(20, 4));
        int transferLength = BinaryPrimitives.ReadInt32BigEndian(header48.Slice(24, 4));
        int startFrame = BinaryPrimitives.ReadInt32BigEndian(header48.Slice(28, 4));
        int numPackets = BinaryPrimitives.ReadInt32BigEndian(header48.Slice(32, 4));
        int interval = BinaryPrimitives.ReadInt32BigEndian(header48.Slice(36, 4));

        ReadOnlySpan<byte> s = header48.Slice(40, 8);
        var setup = new UsbSetupPacket(
            RequestType: s[0],
            Request: s[1],
            Value: BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(2, 2)),
            Index: BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(4, 2)),
            Length: BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(6, 2)));

        return new UrbSubmitHeader(seqNum, devId, direction, ep, transferFlags, transferLength, startFrame, numPackets, interval, setup);
    }

    public static UrbUnlinkHeader ParseUnlinkHeader(ReadOnlySpan<byte> header48)
    {
        return new UrbUnlinkHeader(
            SeqNum: BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(4, 4)),
            DevId: BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(8, 4)),
            Direction: BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(12, 4)),
            Endpoint: BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(16, 4)),
            UnlinkSeqNum: BinaryPrimitives.ReadUInt32BigEndian(header48.Slice(20, 4)));
    }

    public static byte[] BuildRetSubmit(uint seqNum, int status, int actualLength, ReadOnlySpan<byte> inPayload)
    {
        byte[] packet = new byte[UrbHeaderSize + inPayload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(0, 4), RetSubmit);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4, 4), seqNum);
        // devid, direction, ep are zeroed in RET_SUBMIT per USB/IP specification
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(20, 4), status);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(24, 4), actualLength);
        if (!inPayload.IsEmpty)
        {
            inPayload.CopyTo(packet.AsSpan(UrbHeaderSize));
        }
        return packet;
    }

    public static byte[] BuildRetUnlink(uint unlinkCmdSeqNum, int status)
    {
        byte[] packet = new byte[UrbHeaderSize];
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(0, 4), RetUnlink);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4, 4), unlinkCmdSeqNum);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(20, 4), status);
        return packet;
    }

    public static string ReadNullTerminatedAscii(ReadOnlySpan<byte> bytes)
    {
        int nul = bytes.IndexOf((byte)0);
        ReadOnlySpan<byte> slice = nul >= 0 ? bytes[..nul] : bytes;
        return Encoding.ASCII.GetString(slice);
    }

    private static void WriteFixedAscii(Span<byte> dest, string value)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        int len = Math.Min(bytes.Length, dest.Length - 1);
        bytes.AsSpan(0, len).CopyTo(dest);
    }
}
