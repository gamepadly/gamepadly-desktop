namespace Gamepadly.Desktop.Core.Pro2;

/// <summary>
/// Encodes Switch 2 Pro HD Rumble 2 payloads for both BLE (33 bytes on RumbleUuid) and USB (64 bytes, Report ID 0x02),
/// including amplitude gain scaling and hardware-safe neutral stop packets.
/// </summary>
public static class Pro2RumbleEncoder
{
    public const int BlePacketSize = 33;
    public const int UsbReportSize = 64;
    public const int SingleSideBlockSize = 16;
    public const int JoyCon2LeftBlePacketSize = 21;
    public const int JoyCon2RightBlePacketSize = 17;

    /// <summary>
    /// Proportional headroom scale and hard 10-bit peak ceiling for Joy-Con 2's compact voice-coil LRAs.
    /// Keeps full dynamic tactile range across 0..100% while protecting the actuator even at elevated user gain.
    /// </summary>
    public const double JoyCon2AmplitudeScale = 0.62;
    public const ulong JoyCon2MaxSafeAmplitude10 = 640;

    private const ulong AmplitudeMask = (0x3FFUL << 10) | (0x3FFUL << 30);

    public static int GetJoyCon2BlePacketSize(bool isRightSide) =>
        isRightSide ? JoyCon2RightBlePacketSize : JoyCon2LeftBlePacketSize;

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
    /// Builds a hardware-safe neutral stop packet for one Joy-Con 2 side:
    /// Left (057E:2067, UUID 289326cb) uses 21 bytes ([0x00, block16, 4x 0x00]);
    /// Right (057E:2066, UUID fa19b0fb) uses 17 bytes ([0x00, block16]).
    /// </summary>
    public static byte[] BuildNeutralJoyCon2BlePacket(bool isRightSide, byte sequence)
    {
        byte[] packet = new byte[GetJoyCon2BlePacketSize(isRightSide)];
        WriteNeutralSingleSideBlock(packet.AsSpan(1, SingleSideBlockSize), sequence);
        return packet;
    }

    /// <summary>
    /// Extracts one side's 16-byte HD Rumble 2 block from a canonical 64-byte Switch 2 raw02 report
    /// (left = bytes 1..16 -> 21B BLE payload, right = bytes 17..32 -> 17B BLE payload),
    /// applying sequence numbering and amplitude gain scaling.
    /// </summary>
    public static bool TryEncodeJoyCon2SideBlePacket(
        ReadOnlySpan<byte> raw02Report,
        bool isRightSide,
        byte sequence,
        double gain,
        Span<byte> dest,
        out bool isActive)
    {
        isActive = false;
        int packetSize = GetJoyCon2BlePacketSize(isRightSide);
        if (raw02Report.Length < BlePacketSize || raw02Report[0] != 0x02 || dest.Length < packetSize)
        {
            return false;
        }

        int sourceOffset = isRightSide ? 17 : 1;
        ReadOnlySpan<byte> sourceBlock = raw02Report.Slice(sourceOffset, SingleSideBlockSize);
        if (!IsKnownBlockHeader(sourceBlock[0]))
        {
            return false;
        }

        dest.Slice(0, packetSize).Clear();
        Span<byte> destBlock = dest.Slice(1, SingleSideBlockSize);

        double clampedGain = double.IsFinite(gain) ? Math.Clamp(gain, 0.0, 2.0) : 1.0;
        if (clampedGain == 0.0)
        {
            WriteNeutralSingleSideBlock(destBlock, sequence);
            return true;
        }

        sourceBlock.CopyTo(destBlock);
        destBlock[0] = (byte)((destBlock[0] & 0xF0) | (sequence & 0x0F));

        // Always apply Joy-Con 2 LRA headroom scaling + hard ceiling (<= JoyCon2MaxSafeAmplitude10).
        ApplyGainToSingleBlock(destBlock, clampedGain * JoyCon2AmplitudeScale, JoyCon2MaxSafeAmplitude10);

        isActive = HasActiveEffectInBlock(destBlock);
        return true;
    }

    public static bool HasActiveEffectInBlock(ReadOnlySpan<byte> block16)
    {
        if (block16.Length < SingleSideBlockSize || !IsKnownBlockHeader(block16[0]))
        {
            return false;
        }

        int samples = SampleCount(block16[0]);
        for (int f = 0; f < samples; f++)
        {
            if ((ReadFrame40(block16.Slice(1 + f * 5, 5)) & AmplitudeMask) != 0)
            {
                return true;
            }
        }
        return false;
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
        ApplyGainToSingleBlock(packet.Slice(1, SingleSideBlockSize), gain);
        ApplyGainToSingleBlock(packet.Slice(17, SingleSideBlockSize), gain);
    }

    private static void ApplyGainToSingleBlock(Span<byte> block16, double gain, ulong maxAmplitude10 = 1023)
    {
        int samples = SampleCount(block16[0]);
        for (int f = 0; f < samples; f++)
        {
            Span<byte> frame = block16.Slice(1 + f * 5, 5);
            ulong packed = ReadFrame40(frame);
            ulong lowAmp = Scale10((packed >> 10) & 0x3FFUL, gain, maxAmplitude10);
            ulong highAmp = Scale10((packed >> 30) & 0x3FFUL, gain, maxAmplitude10);
            packed = (packed & ~AmplitudeMask) | (lowAmp << 10) | (highAmp << 30);
            WriteFrame40(frame, packed);
        }
    }

    private static void WriteNeutral(Span<byte> packet, byte sequence)
    {
        packet.Slice(0, BlePacketSize).Clear();
        WriteNeutralSingleSideBlock(packet.Slice(1, SingleSideBlockSize), sequence);
        WriteNeutralSingleSideBlock(packet.Slice(17, SingleSideBlockSize), sequence);
    }

    private static void WriteNeutralSingleSideBlock(Span<byte> block16, byte sequence)
    {
        block16.Clear();
        block16[0] = (byte)(0x50 | (sequence & 0x0F));
        // Neutral zero-amplitude frame with reference center frequencies (0x187 / 0x112)
        block16[1] = 0x87;
        block16[2] = 0x01;
        block16[3] = 0x20;
        block16[4] = 0x11;
        block16[5] = 0x00;
    }

    private static ulong Scale10(ulong value, double gain, ulong maxAmplitude10 = 1023) =>
        (ulong)Math.Clamp(Math.Round(value * gain, MidpointRounding.AwayFromZero), 0, maxAmplitude10);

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
