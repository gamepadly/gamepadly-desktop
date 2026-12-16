using System.Buffers.Binary;
using Gamepadly.Desktop.Core.Pro2;

namespace Gamepadly.Desktop.Core.Rumble;

/// <summary>
/// Synthesizes Xbox 360 dual-motor rumble (large low-frequency motor + small high-frequency motor)
/// into dual-band Nintendo Switch Pro 1 (8-byte LRA) and Switch 2 Pro (64-byte report 0x02) HD Rumble payloads.
/// Enforces hardware protection: Switch Pro 1 LRA amplitude is hard-clamped to <= 0.85,
/// and zero-intensity input always produces exact neutral stop packets.
/// </summary>
public static class XboxRumbleToHdRumbleSynthesizer
{
    public const double LowBandFrequencyHz = 150.0;
    public const double HighBandFrequencyHz = 310.0;
    public const double Pro1MaxSafeAmplitude = 0.85;
    public const double CrossMotorBleedFactor = 0.35;
    private const double MinAudibleAmplitude = 0.01;

    /// <summary>
    /// Standard 4-byte Switch Pro 1 neutral stop-rumble payload for one LRA side.
    /// </summary>
    public static ReadOnlySpan<byte> Pro1NeutralSide => [0x00, 0x01, 0x40, 0x40];

    /// <summary>
    /// Standard 8-byte Switch Pro 1 neutral stop-rumble payload for both LRA sides.
    /// </summary>
    public static ReadOnlySpan<byte> Pro1NeutralPair => [0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40];

    /// <summary>
    /// Encodes Xbox 360 dual-motor strengths (0..255) into an 8-byte Switch Pro 1 HD Rumble block
    /// (bytes 0..3 = left LRA, bytes 4..7 = right LRA), applying gain and hard LRA safety clamping (<= 0.85).
    /// </summary>
    public static byte[] EncodeToPro1HdRumble(byte largeMotor, byte smallMotor, double gain = 1.0)
    {
        byte[] result = new byte[8];
        WritePro1HdRumble(largeMotor, smallMotor, gain, result);
        return result;
    }

    public static bool WritePro1HdRumble(byte largeMotor, byte smallMotor, double gain, Span<byte> dest8)
    {
        if (dest8.Length < 8)
        {
            throw new ArgumentException("Destination span must be at least 8 bytes.", nameof(dest8));
        }

        double clampedGain = double.IsFinite(gain) ? Math.Clamp(gain, 0.0, 2.0) : 1.0;
        if ((largeMotor == 0 && smallMotor == 0) || clampedGain <= 0.0)
        {
            Pro1NeutralPair.CopyTo(dest8);
            return false;
        }

        double largeNorm = (largeMotor / 255.0) * clampedGain;
        double smallNorm = (smallMotor / 255.0) * clampedGain;

        // Left grip carries heavy low-band motor primarily + light high-band resonance;
        // Right grip carries crisp high-band motor primarily + light low-band resonance.
        double leftLow = Math.Min(Pro1MaxSafeAmplitude, largeNorm);
        double leftHigh = Math.Min(Pro1MaxSafeAmplitude, smallNorm * CrossMotorBleedFactor);
        double rightLow = Math.Min(Pro1MaxSafeAmplitude, largeNorm * CrossMotorBleedFactor);
        double rightHigh = Math.Min(Pro1MaxSafeAmplitude, smallNorm);

        EncodePro1Side(HighBandFrequencyHz, leftHigh, LowBandFrequencyHz, leftLow, dest8.Slice(0, 4));
        EncodePro1Side(HighBandFrequencyHz, rightHigh, LowBandFrequencyHz, rightLow, dest8.Slice(4, 4));
        return leftLow > MinAudibleAmplitude || leftHigh > MinAudibleAmplitude ||
               rightLow > MinAudibleAmplitude || rightHigh > MinAudibleAmplitude;
    }

    /// <summary>
    /// Encodes one Switch Pro 1 LRA side (4 bytes) using the standard Nintendo logarithmic frequency/amplitude curve,
    /// enforcing hard LRA amplitude clamping at <= 0.85 and returning neutral [0x00, 0x01, 0x40, 0x40] when silent.
    /// </summary>
    public static void EncodePro1Side(
        double highFreqHz,
        double highAmp,
        double lowFreqHz,
        double lowAmp,
        Span<byte> dest4)
    {
        if (dest4.Length < 4)
        {
            throw new ArgumentException("Destination span must be at least 4 bytes.", nameof(dest4));
        }

        double safeHighAmp = double.IsFinite(highAmp) ? Math.Clamp(highAmp, 0.0, Pro1MaxSafeAmplitude) : 0.0;
        double safeLowAmp = double.IsFinite(lowAmp) ? Math.Clamp(lowAmp, 0.0, Pro1MaxSafeAmplitude) : 0.0;

        if (safeHighAmp <= MinAudibleAmplitude && safeLowAmp <= MinAudibleAmplitude)
        {
            Pro1NeutralSide.CopyTo(dest4);
            return;
        }

        double clampedHf = Math.Clamp(double.IsFinite(highFreqHz) ? highFreqHz : HighBandFrequencyHz, 81.75, 1252.6);
        double clampedLf = Math.Clamp(double.IsFinite(lowFreqHz) ? lowFreqHz : LowBandFrequencyHz, 40.88, 626.3);

        int encodedHf = (int)Math.Round(Math.Log2(clampedHf / 10.0) * 32.0, MidpointRounding.AwayFromZero);
        int encodedLf = (int)Math.Round(Math.Log2(clampedLf / 10.0) * 32.0, MidpointRounding.AwayFromZero);

        int hf = Math.Clamp((encodedHf - 0x60) * 4, 0, 0x01FC);
        int lf = Math.Clamp(encodedLf - 0x40, 0x01, 0x7F);

        int hfStep = EncodePro1AmplitudeStep(safeHighAmp);
        int lfStep = EncodePro1AmplitudeStep(safeLowAmp);

        int hfAmpByte = Math.Min(0xC8, hfStep * 2);
        int lfAmpParity = (lfStep & 1) != 0 ? 0x80 : 0x00;
        int lfAmpLo = Math.Min(0x72, (lfStep >> 1) + 0x40);

        dest4[0] = (byte)(hf & 0xFF);
        dest4[1] = (byte)((hfAmpByte + ((hf >> 8) & 0x01)) & 0xFF);
        dest4[2] = (byte)((lf | lfAmpParity) & 0xFF);
        dest4[3] = (byte)(lfAmpLo & 0xFF);
    }

    /// <summary>
    /// Decodes the normalized high/low band amplitudes (0..1) from an encoded 4-byte Switch Pro 1 LRA block.
    /// Useful for hardware-safety verification and amplitude-capped passthrough.
    /// </summary>
    public static (double HighAmp, double LowAmp) DecodePro1SideAmplitudes(ReadOnlySpan<byte> side4)
    {
        if (side4.Length < 4) return (0.0, 0.0);

        int hfStep = (side4[1] & 0xFE) / 2;
        int lfLo = Math.Max(0, side4[3] - 0x40);
        int lfParity = (side4[2] & 0x80) != 0 ? 1 : 0;
        int lfStep = (lfLo << 1) | lfParity;

        return (DecodePro1AmplitudeStep(hfStep), DecodePro1AmplitudeStep(lfStep));
    }

    /// <summary>
    /// Ensures an arbitrary host-supplied 8-byte Switch Pro 1 HD Rumble block respects gain scaling
    /// and never exceeds the 0.85 LRA safety ceiling.
    /// </summary>
    public static byte[] ClampAndScalePro1HdRumble(ReadOnlySpan<byte> raw8, double gain = 1.0)
    {
        byte[] output = new byte[8];
        double clampedGain = double.IsFinite(gain) ? Math.Clamp(gain, 0.0, 2.0) : 1.0;
        if (raw8.Length < 8 || clampedGain <= 0.0)
        {
            Pro1NeutralPair.CopyTo(output);
            return output;
        }

        ClampAndScaleSide(raw8.Slice(0, 4), clampedGain, output.AsSpan(0, 4));
        ClampAndScaleSide(raw8.Slice(4, 4), clampedGain, output.AsSpan(4, 4));
        return output;
    }

    /// <summary>
    /// Encodes Xbox 360 dual-motor strengths (0..255) directly into a canonical 64-byte Switch 2 Pro report 0x02.
    /// User RumbleGain scaling is applied downstream by <see cref="Pro2RumbleEncoder"/>.
    /// </summary>
    public static bool TryEncodeToPro2Raw02(byte largeMotor, byte smallMotor, out byte[] raw02Report, out bool isActive)
    {
        if (largeMotor == 0 && smallMotor == 0)
        {
            raw02Report = Pro2RumbleEncoder.BuildNeutralUsbReport(0);
            isActive = false;
            return true;
        }

        byte[] report = new byte[Pro2RumbleEncoder.UsbReportSize];
        report[0] = 0x02;
        report[1] = 0x50;  // 1 subframe on left motor
        report[17] = 0x50; // 1 subframe on right motor

        double largeNorm = largeMotor / 255.0;
        double smallNorm = smallMotor / 255.0;

        uint lowPitch10 = Switch1ToPro2RumbleTranslator.FrequencyHzToPro2Pitch(LowBandFrequencyHz);
        uint highPitch10 = Switch1ToPro2RumbleTranslator.FrequencyHzToPro2Pitch(HighBandFrequencyHz);

        WritePro2Frame(report.AsSpan(2, 5), lowPitch10, largeNorm, highPitch10, smallNorm * CrossMotorBleedFactor);
        WritePro2Frame(report.AsSpan(18, 5), lowPitch10, largeNorm * CrossMotorBleedFactor, highPitch10, smallNorm);

        raw02Report = report;
        isActive = Pro2RumbleEncoder.HasActiveEffect(report);
        return true;
    }

    public static int EncodePro1AmplitudeStep(double rawAmp)
    {
        if (!double.IsFinite(rawAmp) || rawAmp <= MinAudibleAmplitude) return 0;
        double amp = Math.Clamp(rawAmp, 0.0, Pro1MaxSafeAmplitude);
        if (amp >= 0.23)
        {
            return Math.Min(100, (int)Math.Round(Math.Log2(amp * 8.7) * 32.0, MidpointRounding.AwayFromZero));
        }
        if (amp >= 0.12)
        {
            return (int)Math.Round(Math.Log2(amp * 17.0) * 16.0, MidpointRounding.AwayFromZero);
        }
        return Math.Max(1, (int)Math.Round((amp / 0.12) * 16.0, MidpointRounding.AwayFromZero));
    }

    private static double DecodePro1AmplitudeStep(int step)
    {
        if (step <= 0) return 0.0;
        if (step >= 32) return Math.Min(1.0, Math.Pow(2.0, step / 32.0) / 8.7);
        if (step >= 16) return Math.Pow(2.0, step / 16.0) / 17.0;
        return (step / 16.0) * 0.12;
    }

    internal static void ClampAndScaleSide(ReadOnlySpan<byte> side4, double gain, Span<byte> dest4)
    {
        // Fast-path neutral silence
        if (side4[0] == 0x00 && side4[1] == 0x01 && side4[2] == 0x40 && side4[3] == 0x40)
        {
            Pro1NeutralSide.CopyTo(dest4);
            return;
        }

        // Preserve packetKind == 0 hold/no-op words (e.g. [0x00, 0x00, 0x00, 0x00]) verbatim so
        // single-side updates do not actively mute the opposite LRA motor.
        if ((side4[3] & 0xC0) == 0x00)
        {
            side4.CopyTo(dest4);
            return;
        }

        // Only format-1 submode-0 absolute 2-band frames ((byte3 & 0xC0) == 0x40 && (byte0 & 0x03) == 0 && low20 != 0)
        // have direct absolute frequency/amplitude fields. Non-format-1/compressed packets are never
        // misinterpreted as format-1 bytes (which could overdrive LRAs); fall back safely to neutral in stateless mode.
        uint word = BinaryPrimitives.ReadUInt32LittleEndian(side4);
        bool isFormat1Absolute = (side4[3] & 0xC0) == 0x40 && (side4[0] & 0x03) == 0 && (word & 0xFFFFFu) != 0;
        if (!isFormat1Absolute)
        {
            Pro1NeutralSide.CopyTo(dest4);
            return;
        }

        // Preserve original frequency fields while clamping/scaling amplitude steps safely to <= 0.85
        int maxSafeStep = EncodePro1AmplitudeStep(Pro1MaxSafeAmplitude);
        var (hfAmp, lfAmp) = DecodePro1SideAmplitudes(side4);
        double scaledHf = Math.Min(Pro1MaxSafeAmplitude, hfAmp * gain);
        double scaledLf = Math.Min(Pro1MaxSafeAmplitude, lfAmp * gain);

        if (scaledHf <= MinAudibleAmplitude && scaledLf <= MinAudibleAmplitude)
        {
            Pro1NeutralSide.CopyTo(dest4);
            return;
        }

        int hfStep = Math.Min(maxSafeStep, EncodePro1AmplitudeStep(scaledHf));
        int lfStep = Math.Min(maxSafeStep, EncodePro1AmplitudeStep(scaledLf));

        int hfBit8 = side4[1] & 0x01;
        int lfFreq = side4[2] & 0x7F;

        dest4[0] = side4[0];
        dest4[1] = (byte)(Math.Min(0xC8, hfStep * 2) | hfBit8);
        dest4[2] = (byte)(lfFreq | ((lfStep & 1) != 0 ? 0x80 : 0x00));
        dest4[3] = (byte)Math.Min(0x72, (lfStep >> 1) + 0x40);
    }

    private static void WritePro2Frame(
        Span<byte> dest5,
        uint lowPitch10,
        double lowNorm,
        uint highPitch10,
        double highNorm)
    {
        const double maxCombinedDuty = 0.96;
        double lowClamped = Math.Clamp(lowNorm, 0.0, 1.0);
        double highClamped = Math.Clamp(highNorm, 0.0, 1.0);
        double headroom = (maxCombinedDuty * 1023.0) / Math.Max(1.0, lowClamped + highClamped);

        ulong lowAmp10 = (ulong)Math.Clamp(Math.Round(lowClamped * headroom, MidpointRounding.AwayFromZero), 0, 1023);
        ulong highAmp10 = (ulong)Math.Clamp(Math.Round(highClamped * headroom, MidpointRounding.AwayFromZero), 0, 1023);

        ulong frame40 = lowPitch10
            | (lowAmp10 << 10)
            | ((ulong)highPitch10 << 20)
            | (highAmp10 << 30);

        BinaryPrimitives.WriteUInt32LittleEndian(dest5, (uint)frame40);
        dest5[4] = (byte)(frame40 >> 32);
    }
}
