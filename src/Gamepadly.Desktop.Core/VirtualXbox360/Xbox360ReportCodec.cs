using System.Buffers.Binary;
using Gamepadly.Desktop.Core.Model;

namespace Gamepadly.Desktop.Core.VirtualXbox360;

public enum Xbox360OutputPacketKind
{
    Unknown = 0,
    Rumble = 1,
    PlayerLed = 2
}

public readonly record struct Xbox360OutputPacket(
    Xbox360OutputPacketKind Kind,
    byte LargeMotor = 0,
    byte SmallMotor = 0,
    byte RawLedPattern = 0,
    byte NormalizedLedMask = 0);

/// <summary>
/// Encodes normalized 12-bit <see cref="ControllerState"/> snapshots into 20-byte wired Xbox 360 XInput
/// Interrupt IN reports, and decodes host Interrupt OUT rumble (8B) and player LED (3B) reports.
/// </summary>
public static class Xbox360ReportCodec
{
    public const int InputReportLength = 20;
    public const int RumbleReportLength = 8;
    public const int LedReportLength = 3;

    /// <summary>
    /// Encodes a controller snapshot into a 20-byte Xbox 360 wired input report:
    /// [0x00, 0x14, buttonsLo, buttonsHi, leftTrigger(0/255), rightTrigger(0/255),
    ///  lx_i16_le, ly_i16_le, rx_i16_le, ry_i16_le, 0,0,0,0,0,0].
    /// </summary>
    public static byte[] BuildInputReport(ControllerState state, FaceButtonLayout layout = FaceButtonLayout.PositionalXbox)
    {
        byte[] report = new byte[InputReportLength];
        WriteInputReport(report, state, layout);
        return report;
    }

    public static void WriteInputReport(Span<byte> dest20, ControllerState state, FaceButtonLayout layout = FaceButtonLayout.PositionalXbox)
    {
        if (dest20.Length < InputReportLength)
        {
            throw new ArgumentException("Destination buffer must be at least 20 bytes.", nameof(dest20));
        }

        dest20.Slice(0, InputReportLength).Clear();
        dest20[0] = 0x00;
        dest20[1] = 0x14;

        ControllerButtons b = state.Buttons;

        byte buttonsLo = 0;
        if ((b & ControllerButtons.DPadUp) != 0) buttonsLo |= 0x01;
        if ((b & ControllerButtons.DPadDown) != 0) buttonsLo |= 0x02;
        if ((b & ControllerButtons.DPadLeft) != 0) buttonsLo |= 0x04;
        if ((b & ControllerButtons.DPadRight) != 0) buttonsLo |= 0x08;
        if ((b & ControllerButtons.Plus) != 0) buttonsLo |= 0x10;       // Start
        if ((b & ControllerButtons.Minus) != 0) buttonsLo |= 0x20;      // Back
        if ((b & ControllerButtons.LeftStick) != 0) buttonsLo |= 0x40;  // LS
        if ((b & ControllerButtons.RightStick) != 0) buttonsLo |= 0x80; // RS

        byte buttonsHi = 0;
        if ((b & ControllerButtons.L) != 0) buttonsHi |= 0x01;    // LB
        if ((b & ControllerButtons.R) != 0) buttonsHi |= 0x02;    // RB
        if ((b & ControllerButtons.Home) != 0) buttonsHi |= 0x04; // Guide

        if (layout == FaceButtonLayout.LiteralNintendo)
        {
            if ((b & ControllerButtons.A) != 0) buttonsHi |= 0x10; // Xbox A
            if ((b & ControllerButtons.B) != 0) buttonsHi |= 0x20; // Xbox B
            if ((b & ControllerButtons.X) != 0) buttonsHi |= 0x40; // Xbox X
            if ((b & ControllerButtons.Y) != 0) buttonsHi |= 0x80; // Xbox Y
        }
        else
        {
            // PositionalXbox (default): South B->A, East A->B, West Y->X, North X->Y
            if ((b & ControllerButtons.B) != 0) buttonsHi |= 0x10; // Xbox A (South)
            if ((b & ControllerButtons.A) != 0) buttonsHi |= 0x20; // Xbox B (East)
            if ((b & ControllerButtons.Y) != 0) buttonsHi |= 0x40; // Xbox X (West)
            if ((b & ControllerButtons.X) != 0) buttonsHi |= 0x80; // Xbox Y (North)
        }

        dest20[2] = buttonsLo;
        dest20[3] = buttonsHi;
        dest20[4] = (b & ControllerButtons.ZL) != 0 ? (byte)255 : (byte)0;
        dest20[5] = (b & ControllerButtons.ZR) != 0 ? (byte)255 : (byte)0;

        // Both Switch 12-bit sticks and XInput use +Y = Up, -Y = Down.
        BinaryPrimitives.WriteInt16LittleEndian(dest20.Slice(6, 2), Scale12BitToInt16(state.LeftX));
        BinaryPrimitives.WriteInt16LittleEndian(dest20.Slice(8, 2), Scale12BitToInt16(state.LeftY));
        BinaryPrimitives.WriteInt16LittleEndian(dest20.Slice(10, 2), Scale12BitToInt16(state.RightX));
        BinaryPrimitives.WriteInt16LittleEndian(dest20.Slice(12, 2), Scale12BitToInt16(state.RightY));
    }

    /// <summary>
    /// Linearly maps a 12-bit unsigned stick coordinate (0..4095, center 2048) to signed XInput Int16 (-32768..32767).
    /// </summary>
    public static short Scale12BitToInt16(ushort value12)
    {
        int clamped = Math.Clamp((int)value12, 0, ControllerState.AxisMax);
        int delta = clamped - ControllerState.AxisCenter;
        if (delta == 0)
        {
            return 0;
        }

        if (delta < 0)
        {
            double scaled = delta * (32768.0 / 2048.0);
            return (short)Math.Clamp((int)Math.Round(scaled, MidpointRounding.AwayFromZero), short.MinValue, 0);
        }
        else
        {
            double scaled = delta * (32767.0 / 2047.0);
            return (short)Math.Clamp((int)Math.Round(scaled, MidpointRounding.AwayFromZero), 0, short.MaxValue);
        }
    }

    /// <summary>
    /// Decodes a host EP 1 OUT packet:
    /// - Rumble (8B): [0x00, 0x08, 0x00, largeMotor, smallMotor, 0x00, 0x00, 0x00]
    /// - Player LED (3B): [0x01, 0x03, pattern]
    /// </summary>
    public static bool TryDecodeOutputReport(ReadOnlySpan<byte> data, out Xbox360OutputPacket packet)
    {
        packet = default;
        if (data.Length < 3)
        {
            return false;
        }

        if (data[0] == 0x00 && data[1] == 0x08 && data.Length >= 5)
        {
            packet = new Xbox360OutputPacket(
                Kind: Xbox360OutputPacketKind.Rumble,
                LargeMotor: data[3],
                SmallMotor: data[4]);
            return true;
        }

        if (data[0] == 0x01 && data[1] == 0x03)
        {
            byte pattern = data[2];
            packet = new Xbox360OutputPacket(
                Kind: Xbox360OutputPacketKind.PlayerLed,
                RawLedPattern: pattern,
                NormalizedLedMask: MapXboxLedPatternToPlayerMask(pattern));
            return true;
        }

        return false;
    }

    /// <summary>
    /// Maps Xbox 360 ring-of-light LED pattern codes (0x00..0x0D) to standard 4-LED player bitmask (0x00..0x0F).
    /// </summary>
    public static byte MapXboxLedPatternToPlayerMask(byte pattern) => pattern switch
    {
        0x00 => 0x00,             // All off
        0x01 => 0x0F,             // All blinking
        0x02 or 0x06 => 0x01,     // Player 1 (blink then on / solid on)
        0x03 or 0x07 => 0x03,     // Player 2 (2 LEDs lit for Switch Pro readability)
        0x04 or 0x08 => 0x07,     // Player 3 (3 LEDs lit)
        0x05 or 0x09 => 0x0F,     // Player 4 (4 LEDs lit)
        0x0A or 0x0B or 0x0C or 0x0D => 0x01, // Rotating / blinking / alternating -> default P1 indicator
        _ => 0x01
    };
}
