namespace Gamepadly.Desktop.Core.Pro2;

/// <summary>
/// Encodes Switch 2 Pro HD Rumble 2 payloads for both BLE (33 bytes on RumbleUuid) and USB (64 bytes, Report ID 0x02),
/// including amplitude gain scaling and hardware-safe neutral stop packets.
/// </summary>
public static class Pro2RumbleEncoder
{
    public const int BlePacketSize = 33;
    public const int UsbReportSize = 64;
    private const ulong AmplitudeMask = (0x3FFUL << 10) | (0x3FFUL << 30);

    public static bool IsKnownBlockHeader(byte header) => (header >> 4) is >= 5 and <= 7;
    public static int SampleCount(byte header) => (header >> 4) - 4;

    public static bool HasKnownBlocks(ReadOnlySpan<byte> report) =>
        report.Length >= BlePacketSize && IsKnownBlockHeader(report[1]) && IsKnownBlockHeader(report[17]);

    public static bool HasActiveEffect(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < BlePacketSize) return false;
        for (int side = 1; side <= 17; side += 16)
        {
            if (!IsKnownBlockHeader(packet[side])) return false;
            int samples = SampleCount(packet[side]);
            for (int f = 0; f < samples; f++)
            {
                if ((ReadFrame40(packet.Slice(side + 1 + f * 5, 5)) & AmplitudeMask) != 0)
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static byte[] BuildNeutralBlePacket(byte sequence)
    {
        byte[] packet = new byte[BlePacketSize];
        WriteNeutral(packet, sequence);
        return packet;
    }

    public static byte[] BuildNeutralUsbReport(byte sequence)
    {
        byte[] report = new byte[UsbReportSize];
        WriteNeutral(report, sequence);
        report[0] = 0x02;
        return report;
    }

    /// <summary>
    /// Converts a canonical 64-byte Pro 2 raw02 rumble report into a 33-byte BLE write payload with sequence ID and gain scaling.
    /// </summary>
    public static bool TryEncodeBlePacket(
        ReadOnlySpan<byte> raw02Report,
        byte sequence,
        double gain,
        Span<byte> destBle33,
        out bool isActive)
    {
        isActive = false;
        if (raw02Report.Length < BlePacketSize || raw02Report[0] != 0x02 || destBle33.Length < BlePacketSize)
        {
            return false;
        }

        if (!HasKnownBlocks(raw02Report))
        {
            return false;
        }

        double clampedGain = double.IsFinite(gain) ? Math.Clamp(gain, 0.0, 2.0) : 1.0;
        raw02Report.Slice(0, BlePacketSize).CopyTo(destBle33);
        destBle33[0] = 0x00;

        byte seqNibble = (byte)(sequence & 0x0F);
        destBle33[1] = (byte)((destBle33[1] & 0xF0) | seqNibble);
        destBle33[17] = (byte)((destBle33[17] & 0xF0) | seqNibble);

        if (clampedGain == 0.0)
        {
            WriteNeutral(destBle33, sequence);
            return true;
        }

        if (Math.Abs(clampedGain - 1.0) > 1e-6)
        {
            ApplyGainToBothSides(destBle33, clampedGain);
        }

        isActive = HasActiveEffect(destBle33);
        return true;
    }

    /// <summary>
    /// Converts a canonical 64-byte Pro 2 raw02 rumble report into a 64-byte USB Output Report 0x02 with sequence ID and gain scaling.
    /// </summary>
    public static bool TryEncodeUsbReport(
        ReadOnlySpan<byte> raw02Report,
        byte sequence,
        double gain,
        Span<byte> destUsb64,
        out bool isActive)
    {
        isActive = false;
        if (destUsb64.Length < UsbReportSize) return false;
        destUsb64.Clear();
        if (!TryEncodeBlePacket(raw02Report, sequence, gain, destUsb64, out isActive))
        {
            return false;
        }
        destUsb64[0] = 0x02;
        return true;
    }

    private static void ApplyGainToBothSides(Span<byte> packet, double gain)
    {
        for (int side = 1; side <= 17; side += 16)
        {
            int samples = SampleCount(packet[side]);
            for (int f = 0; f < samples; f++)
            {
                Span<byte> frame = packet.Slice(side + 1 + f * 5, 5);
                ulong packed = ReadFrame40(frame);
                ulong lowAmp = Scale10((packed >> 10) & 0x3FFUL, gain);
                ulong highAmp = Scale10((packed >> 30) & 0x3FFUL, gain);
                packed = (packed & ~AmplitudeMask) | (lowAmp << 10) | (highAmp << 30);
                WriteFrame40(frame, packed);
            }
        }
    }

    private static void WriteNeutral(Span<byte> packet, byte sequence)
    {
        packet.Slice(0, BlePacketSize).Clear();
        byte seq = (byte)(sequence & 0x0F);
        for (int side = 1; side <= 17; side += 16)
        {
            packet[side] = (byte)(0x50 | seq);
            // Neutral zero-amplitude frame with reference center frequencies (0x187 / 0x112)
            packet[side + 1] = 0x87;
            packet[side + 2] = 0x01;
            packet[side + 3] = 0x20;
            packet[side + 4] = 0x11;
            packet[side + 5] = 0x00;
        }
    }

    private static ulong Scale10(ulong value, double gain) =>
        (ulong)Math.Clamp(Math.Round(value * gain, MidpointRounding.AwayFromZero), 0, 1023);

    private static ulong ReadFrame40(ReadOnlySpan<byte> frame) =>
        (ulong)frame[0] |
        ((ulong)frame[1] << 8) |
        ((ulong)frame[2] << 16) |
        ((ulong)frame[3] << 24) |
        ((ulong)frame[4] << 32);

    private static void WriteFrame40(Span<byte> frame, ulong packed)
    {
        frame[0] = (byte)packed;
        frame[1] = (byte)(packed >> 8);
        frame[2] = (byte)(packed >> 16);
        frame[3] = (byte)(packed >> 24);
        frame[4] = (byte)(packed >> 32);
    }
}
