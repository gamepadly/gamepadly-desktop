using System.Buffers.Binary;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.JoyCon2;

namespace Gamepadly.Desktop.Core.VirtualPro1;

/// <summary>
/// Encodes normalized controller state into Switch Pro 1 HID input reports (0x30 standard, 0x21 reply header, 0x3F simple).
/// </summary>
public static class SwitchPro1HidReport
{
    public const int StandardReportLength = 64;
    public const int SimpleReportLength = 12;

    public static void WriteStandardHeader(
        Span<byte> report,
        byte reportId,
        byte timer,
        ControllerState state,
        JoyCon2Side? side = null)
    {
        report.Clear();
        report[0] = reportId;
        report[1] = timer;
        // High nibble: battery level + charging bit; low nibble: 0x01 indicates USB/external connection info for Pro Controller.
        report[2] = (byte)((state.Battery.ToPro1BatteryNibble() << 4) | 0x01);

        WriteStandardButtons(report.Slice(3, 3), state.Buttons);
        if (side.HasValue)
        {
            bool right = side == JoyCon2Side.Right;
            int bank = right ? 3 : 5;
            if (state.IsPressed(right ? ControllerButtons.RightSR : ControllerButtons.LeftSR)) report[bank] |= 0x10;
            if (state.IsPressed(right ? ControllerButtons.RightSL : ControllerButtons.LeftSL)) report[bank] |= 0x20;
        }
        Pack12BitPair(report.Slice(6, 3), state.LeftX, state.LeftY);
        Pack12BitPair(report.Slice(9, 3), state.RightX, state.RightY);
        report[12] = 0x00; // Vibrator input report
    }

    public static byte[] BuildStandardReport(
        byte timer,
        ControllerState state,
        bool imuEnabled,
        ReadOnlySpan<ImuSample> recentImuSamples,
        JoyCon2Side? side = null)
    {
        byte[] report = new byte[StandardReportLength];
        WriteStandardHeader(report, 0x30, timer, state, side);

        if (imuEnabled && state.ImuValid)
        {
            for (int i = 0; i < 3; i++)
            {
                ImuSample sample = i < recentImuSamples.Length ? recentImuSamples[i] : state.Imu;
                WriteImuSample(report.AsSpan(13 + i * 12, 12), sample, side == JoyCon2Side.Right);
            }
        }

        return report;
    }

    public static byte[] BuildSimpleReport(ControllerState state, JoyCon2Side? side = null)
    {
        byte[] report = new byte[SimpleReportLength];
        report[0] = 0x3F;

        ushort buttons = 0;
        if (state.IsPressed(ControllerButtons.B)) buttons |= 1 << 0;
        if (state.IsPressed(ControllerButtons.A)) buttons |= 1 << 1;
        if (state.IsPressed(ControllerButtons.Y)) buttons |= 1 << 2;
        if (state.IsPressed(ControllerButtons.X)) buttons |= 1 << 3;
        if (state.IsPressed(ControllerButtons.L)) buttons |= 1 << 4;
        if (state.IsPressed(ControllerButtons.R)) buttons |= 1 << 5;
        if (state.IsPressed(ControllerButtons.ZL)) buttons |= 1 << 6;
        if (state.IsPressed(ControllerButtons.ZR)) buttons |= 1 << 7;
        if (state.IsPressed(ControllerButtons.Minus)) buttons |= 1 << 8;
        if (state.IsPressed(ControllerButtons.Plus)) buttons |= 1 << 9;
        if (state.IsPressed(ControllerButtons.LeftStick)) buttons |= 1 << 10;
        if (state.IsPressed(ControllerButtons.RightStick)) buttons |= 1 << 11;
        if (state.IsPressed(ControllerButtons.Home)) buttons |= 1 << 12;
        if (state.IsPressed(ControllerButtons.Capture)) buttons |= 1 << 13;

        if (side.HasValue)
        {
            bool right = side == JoyCon2Side.Right;
            if (state.IsPressed(right ? ControllerButtons.RightSL : ControllerButtons.LeftSL)) buttons |= 1 << 14;
            if (state.IsPressed(right ? ControllerButtons.RightSR : ControllerButtons.LeftSR)) buttons |= 1 << 15;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(1, 2), buttons);
        report[3] = EncodeHat(state.Buttons);

        // Simple HID mode expects 16-bit unsigned axes (center=32768 / 0x8000; Y inverted so up=0, down=65535 per HID GamePad convention).
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(4, 2), Scale12To16(state.LeftX));
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(6, 2), Scale12To16Inverted(state.LeftY));
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(8, 2), Scale12To16(state.RightX));
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(10, 2), Scale12To16Inverted(state.RightY));

        return report;
    }

    public static void WriteStandardButtons(Span<byte> dest, ControllerButtons buttons)
    {
        byte right = 0;
        if ((buttons & ControllerButtons.Y) != 0) right |= 0x01;
        if ((buttons & ControllerButtons.X) != 0) right |= 0x02;
        if ((buttons & ControllerButtons.B) != 0) right |= 0x04;
        if ((buttons & ControllerButtons.A) != 0) right |= 0x08;
        if ((buttons & ControllerButtons.R) != 0) right |= 0x40;
        if ((buttons & ControllerButtons.ZR) != 0) right |= 0x80;

        byte shared = 0;
        if ((buttons & ControllerButtons.Minus) != 0) shared |= 0x01;
        if ((buttons & ControllerButtons.Plus) != 0) shared |= 0x02;
        if ((buttons & ControllerButtons.RightStick) != 0) shared |= 0x04;
        if ((buttons & ControllerButtons.LeftStick) != 0) shared |= 0x08;
        if ((buttons & ControllerButtons.Home) != 0) shared |= 0x10;
        if ((buttons & ControllerButtons.Capture) != 0) shared |= 0x20;

        byte left = 0;
        if ((buttons & ControllerButtons.DPadDown) != 0) left |= 0x01;
        if ((buttons & ControllerButtons.DPadUp) != 0) left |= 0x02;
        if ((buttons & ControllerButtons.DPadRight) != 0) left |= 0x04;
        if ((buttons & ControllerButtons.DPadLeft) != 0) left |= 0x08;
        if ((buttons & ControllerButtons.L) != 0) left |= 0x40;
        if ((buttons & ControllerButtons.ZL) != 0) left |= 0x80;

        dest[0] = right;
        dest[1] = shared;
        dest[2] = left;
    }

    public static void Pack12BitPair(Span<byte> dest, ushort x, ushort y)
    {
        ushort cx = Math.Min(x, ControllerState.AxisMax);
        ushort cy = Math.Min(y, ControllerState.AxisMax);
        dest[0] = (byte)(cx & 0xFF);
        dest[1] = (byte)(((cx >> 8) & 0x0F) | ((cy & 0x0F) << 4));
        dest[2] = (byte)((cy >> 4) & 0xFF);
    }

    /// <summary>
    /// Rotates a Switch 2 Pro body-frame IMU sample (+X right, +Y forward, +Z up)
    /// into the native Switch Pro 1 (057E:2009) hardware IMU frame (+X forward, +Y left, +Z up).
    /// This is a proper right-handed 90-degree rotation around +Z (det = +1), so both
    /// accelerometer and gyroscope vectors share the exact same transform:
    /// Pro1.X = +Pro2.Y, Pro1.Y = -Pro2.X, Pro1.Z = +Pro2.Z.
    /// </summary>
    public static ImuSample ToPro1ImuFrame(ImuSample body) => new(
        AccelX: body.AccelY,
        AccelY: SafeNegate(body.AccelX),
        AccelZ: body.AccelZ,
        GyroX: body.GyroY,
        GyroY: SafeNegate(body.GyroX),
        GyroZ: body.GyroZ);

    private static void WriteImuSample(Span<byte> dest, ImuSample s, bool rightJoyCon)
    {
        // The original right Joy-Con sensor is mounted with Y and Z reversed.
        ImuSample pro1 = rightJoyCon
            ? new(s.AccelY, s.AccelX, SafeNegate(s.AccelZ), s.GyroY, s.GyroX, SafeNegate(s.GyroZ))
            : ToPro1ImuFrame(s);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(0, 2), pro1.AccelX);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(2, 2), pro1.AccelY);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(4, 2), pro1.AccelZ);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(6, 2), pro1.GyroX);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(8, 2), pro1.GyroY);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(10, 2), pro1.GyroZ);
    }

    private static short SafeNegate(short value) =>
        value == short.MinValue ? short.MaxValue : (short)(-value);

    private static byte EncodeHat(ControllerButtons b)
    {
        bool up = (b & ControllerButtons.DPadUp) != 0;
        bool down = (b & ControllerButtons.DPadDown) != 0;
        bool left = (b & ControllerButtons.DPadLeft) != 0;
        bool right = (b & ControllerButtons.DPadRight) != 0;

        return (up, right, down, left) switch
        {
            (true, false, false, false) => 0,
            (true, true, false, false) => 1,
            (false, true, false, false) => 2,
            (false, true, true, false) => 3,
            (false, false, true, false) => 4,
            (false, false, true, true) => 5,
            (false, false, false, true) => 6,
            (true, false, false, true) => 7,
            _ => 8 // Neutral (outside logical 0..7)
        };
    }

    /// <summary>
    /// Maps a 12-bit stick axis (0..4095, center 2048) to unsigned 16-bit HID range (0..65535)
    /// while preserving exact center (2048 -> 32768 / 0x8000) for zero-bias DirectInput centering.
    /// </summary>
    internal static ushort Scale12To16(ushort v12)
    {
        ushort clamped = Math.Min(v12, ControllerState.AxisMax);
        if (clamped == ControllerState.AxisCenter)
        {
            return 32768;
        }
        if (clamped < ControllerState.AxisCenter)
        {
            return (ushort)(clamped * 16);
        }
        int mapped = 32768 + (int)Math.Round((clamped - ControllerState.AxisCenter) * (32767.0 / 2047.0));
        return (ushort)Math.Clamp(mapped, 32768, ushort.MaxValue);
    }

    /// <summary>
    /// Inverted 12-bit to 16-bit HID Y-axis mapping (up=4095 -> 0, center=2048 -> 32768, down=0 -> 65535).
    /// </summary>
    internal static ushort Scale12To16Inverted(ushort v12)
    {
        ushort clamped = Math.Min(v12, ControllerState.AxisMax);
        if (clamped == ControllerState.AxisCenter)
        {
            return 32768;
        }
        if (clamped > ControllerState.AxisCenter)
        {
            int mapped = 32768 - (int)Math.Round((clamped - ControllerState.AxisCenter) * (32768.0 / 2047.0));
            return (ushort)Math.Clamp(mapped, 0, 32768);
        }
        int downMapped = 32768 + (int)Math.Round((ControllerState.AxisCenter - clamped) * (32767.0 / 2048.0));
        return (ushort)Math.Clamp(downMapped, 32768, ushort.MaxValue);
    }
}
