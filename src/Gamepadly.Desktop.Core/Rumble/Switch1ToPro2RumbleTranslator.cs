using System.Buffers.Binary;
using Gamepadly.Desktop.Core.Pro2;

namespace Gamepadly.Desktop.Core.Rumble;

/// <summary>
/// Translates Switch Pro 1 8-byte dual-motor HD Rumble packets (left 4B + right 4B)
/// into Switch 2 Pro 64-byte output report 0x02 payloads (up to 3 5-byte subframes per motor).
/// </summary>
public sealed class Switch1ToPro2RumbleTranslator
{
    // Switch Pro 1 LRA frequency centers and Switch 2 Pro 96-step/octave logarithmic pitch reference (110 Hz -> 333).
    private const double Pro1LowCenterHz = 160.0;
    private const double Pro1HighCenterHz = 320.0;
    private const double Pro2PitchRefHz = 110.0;
    private const double Pro2PitchRefCode = 333.0;
    private const double Pro2StepsPerOctave = 96.0;
    private const double MaxCombinedDuty = 0.98;

    private readonly SingleMotorSynthesizer _left = new();
    private readonly SingleMotorSynthesizer _right = new();

    public void Reset()
    {
        _left.Reset();
        _right.Reset();
    }

    /// <summary>
    /// Converts an 8-byte Switch Pro 1 HD Rumble block into a 64-byte Switch 2 Pro 0x02 report.
    /// Returns false when both motors carry empty format-0 no-op words.
    /// </summary>
    public bool TryTranslate(ReadOnlySpan<byte> pro1Rumble8, out byte[] raw02Report, out bool isActive)
    {
        raw02Report = [];
        isActive = false;
        if (pro1Rumble8.Length < 8)
        {
            return false;
        }

        byte[] report = new byte[Pro2RumbleEncoder.UsbReportSize];
        report[0] = 0x02;

        uint leftWord = BinaryPrimitives.ReadUInt32LittleEndian(pro1Rumble8.Slice(0, 4));
        uint rightWord = BinaryPrimitives.ReadUInt32LittleEndian(pro1Rumble8.Slice(4, 4));

        int leftSamples = _left.ProcessWord(leftWord, report.AsSpan(2, 15));
        int rightSamples = _right.ProcessWord(rightWord, report.AsSpan(18, 15));

        if (leftSamples == 0 && rightSamples == 0)
        {
            return false;
        }

        // Keep both sides aligned in subframe count when only one motor updates.
        if (leftSamples == 0)
        {
            leftSamples = _left.RepeatCurrent(report.AsSpan(2, 15), rightSamples);
        }
        else if (rightSamples == 0)
        {
            rightSamples = _right.RepeatCurrent(report.AsSpan(18, 15), leftSamples);
        }

        report[1] = (byte)(0x40 | (leftSamples << 4));
        report[17] = (byte)(0x40 | (rightSamples << 4));

        raw02Report = report;
        isActive = Pro2RumbleEncoder.HasActiveEffect(report);
        return true;
    }

    public static uint FrequencyHzToPro2Pitch(double hz)
    {
        double clampedHz = Math.Clamp(hz, 20.0, 2000.0);
        double code = Pro2PitchRefCode + Pro2StepsPerOctave * Math.Log2(clampedHz / Pro2PitchRefHz);
        return (uint)Math.Clamp(Math.Round(code, MidpointRounding.AwayFromZero), 0, 1023);
    }

    private sealed class SingleMotorSynthesizer
    {
        // Current oscillator state in 1/32-octave steps relative to nominal band center,
        // and logarithmic amplitude level (-256 = off, 0 = full scale, 32 steps per 6 dB).
        private int _lowPitchOffset;
        private int _lowLevel = -256;
        private int _highPitchOffset;
        private int _highLevel = -256;

        public void Reset()
        {
            _lowPitchOffset = 0;
            _lowLevel = -256;
            _highPitchOffset = 0;
            _highLevel = -256;
        }

        public int ProcessWord(uint packedWord, Span<byte> outputFrames)
        {
            int packetKind = (int)(packedWord >> 30);
            if (packetKind == 0)
            {
                return 0;
            }

            int emitted = 0;
            int totalSamples = packetKind;
            int deltaShift = 20;

            if (packetKind == 1 && (packedWord & 0xFFFFFu) != 0)
            {
                uint subMode = packedWord & 0x03u;
                if (subMode == 0)
                {
                    // Full 2-band absolute frame (standard PC/Steam/WebHID HD Rumble format)
                    _highPitchOffset = ExtractBits(packedWord, 2, 7) - 64;
                    _highLevel = DecodeAbsoluteAmplitudeCode(ExtractBits(packedWord, 9, 7));
                    _lowPitchOffset = ExtractBits(packedWord, 16, 7) - 64;
                    _lowLevel = DecodeAbsoluteAmplitudeCode(ExtractBits(packedWord, 23, 7));
                }
                else
                {
                    // Single-parameter absolute update followed by 2 relative delta subframes
                    bool targetHigh = (packedWord & 0x01u) != 0;
                    bool isPitch = (packedWord & 0x04u) != 0;
                    int rawVal = ExtractBits(packedWord, 23, 7);
                    ApplySingleAbsolute(targetHigh, isPitch, rawVal);
                    totalSamples = 3;
                    deltaShift = 13;
                }

                WriteSubframe(outputFrames.Slice(0, 5));
                emitted = 1;
            }
            else if (packetKind == 2 && (packedWord & 0x3FFu) != 0)
            {
                // One absolute band + one relative band, followed by 1 relative subframe
                bool highIsAbsolute = (packedWord & 0x01u) != 0;
                int absPitch = ExtractBits(packedWord, 1, 7) - 64;
                int absLevel = DecodeAbsoluteAmplitudeCode(ExtractBits(packedWord, 23, 7));
                int relOp = ExtractBits(packedWord, 18, 5);

                if (highIsAbsolute)
                {
                    _highPitchOffset = absPitch;
                    _highLevel = absLevel;
                    ApplyDeltaOpcode(ref _lowPitchOffset, ref _lowLevel, relOp);
                }
                else
                {
                    _lowPitchOffset = absPitch;
                    _lowLevel = absLevel;
                    ApplyDeltaOpcode(ref _highPitchOffset, ref _highLevel, relOp);
                }

                WriteSubframe(outputFrames.Slice(0, 5));
                emitted = 1;
                deltaShift = 8;
            }

            while (emitted < totalSamples)
            {
                int highOp = ExtractBits(packedWord, deltaShift, 5);
                int lowOp = ExtractBits(packedWord, deltaShift + 5, 5);
                ApplyDeltaOpcode(ref _highPitchOffset, ref _highLevel, highOp);
                ApplyDeltaOpcode(ref _lowPitchOffset, ref _lowLevel, lowOp);
                WriteSubframe(outputFrames.Slice(emitted * 5, 5));
                emitted++;
                deltaShift -= 10;
            }

            return totalSamples;
        }

        public int RepeatCurrent(Span<byte> outputFrames, int count)
        {
            for (int i = 0; i < count; i++)
            {
                WriteSubframe(outputFrames.Slice(i * 5, 5));
            }
            return count;
        }

        private void ApplySingleAbsolute(bool targetHigh, bool isPitch, int rawValue)
        {
            if (targetHigh)
            {
                if (isPitch) _highPitchOffset = rawValue - 64;
                else _highLevel = DecodeAbsoluteAmplitudeCode(rawValue);
            }
            else
            {
                if (isPitch) _lowPitchOffset = rawValue - 64;
                else _lowLevel = DecodeAbsoluteAmplitudeCode(rawValue);
            }
        }

        private static int DecodeAbsoluteAmplitudeCode(int code)
        {
            if (code <= 0) return -256;
            if (code < 16) return 8 * code - 248;
            if (code < 32) return 2 * code - 158;
            return code - 127;
        }

        private static void ApplyDeltaOpcode(ref int pitchOffset, ref int level, int op)
        {
            if (op == 0)
            {
                pitchOffset = 0;
                level = -256;
                return;
            }

            if (op < 12)
            {
                // Fixed amplitude attenuation presets
                level = -(op - 1) * 16;
                return;
            }

            if (op < 17)
            {
                // Fixed pitch offsets (-12, -6, 0, +6, +12 steps)
                pitchOffset = (op - 14) * 6;
                return;
            }

            // 5x3 relative amplitude/pitch adjustment grid
            int cell = op - 17;
            int ampStep = (cell / 3) switch
            {
                0 => 4,
                1 => 1,
                2 => 0,
                3 => -1,
                _ => -4
            };
            int pitchStep = 1 - (cell % 3);

            level = Math.Clamp(level + ampStep, -256, 0);
            pitchOffset = Math.Clamp(pitchOffset + pitchStep, -64, 64);
        }

        private void WriteSubframe(Span<byte> dest5)
        {
            double lowHz = Pro1LowCenterHz * Math.Pow(2.0, _lowPitchOffset / 32.0);
            double highHz = Pro1HighCenterHz * Math.Pow(2.0, _highPitchOffset / 32.0);

            double lowLinear = _lowLevel < -254 ? 0.0 : Math.Pow(2.0, _lowLevel / 32.0);
            double highLinear = _highLevel < -254 ? 0.0 : Math.Pow(2.0, _highLevel / 32.0);

            double headroom = (MaxCombinedDuty * 1023.0) / Math.Max(1.0, lowLinear + highLinear);
            ulong lowAmp10 = (ulong)Math.Clamp(Math.Round(lowLinear * headroom, MidpointRounding.AwayFromZero), 0, 1023);
            ulong highAmp10 = (ulong)Math.Clamp(Math.Round(highLinear * headroom, MidpointRounding.AwayFromZero), 0, 1023);

            uint lowPitch10 = FrequencyHzToPro2Pitch(lowHz);
            uint highPitch10 = FrequencyHzToPro2Pitch(highHz);

            ulong frame40 = lowPitch10
                | (lowAmp10 << 10)
                | ((ulong)highPitch10 << 20)
                | (highAmp10 << 30);

            BinaryPrimitives.WriteUInt32LittleEndian(dest5, (uint)frame40);
            dest5[4] = (byte)(frame40 >> 32);
        }

        private static int ExtractBits(uint word, int shift, int width) =>
            (int)((word >> shift) & ((1u << width) - 1u));
    }
}
