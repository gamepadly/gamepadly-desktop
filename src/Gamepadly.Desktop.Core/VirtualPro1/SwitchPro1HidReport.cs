using System.Buffers.Binary;
using Gamepadly.Desktop.Core.Model;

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
        ControllerState state)
    {
        report.Clear();
        report[0] = reportId;
        report[1] = timer;
        // High nibble: battery level + charging bit; low nibble: 0x01 indicates USB/external connection info for Pro Controller.
        report[2] = (byte)((state.Battery.ToPro1BatteryNibble() << 4) | 0x01);

        WriteStandardButtons(report.Slice(3, 3), state.Buttons);
        Pack12BitPair(report.Slice(6, 3), state.LeftX, state.LeftY);
        Pack12BitPair(report.Slice(9, 3), state.RightX, state.RightY);
        report[12] = 0x00; // Vibrator input report
    }

    public static byte[] BuildStandardReport(
        byte timer,
        ControllerState state,
        bool imuEnabled,
        ReadOnlySpan<ImuSample> recentImuSamples)
    {
        byte[] report = new byte[StandardReportLength];
        WriteStandardHeader(report, 0x30, timer, state);

        if (imuEnabled && state.ImuValid)
        {
            for (int i = 0; i < 3; i++)
            {
                ImuSample sample = i < recentImuSamples.Length ? recentImuSamples[i] : state.Imu;
                WriteImuSample(report.AsSpan(13 + i * 12, 12), sample);
            }
        }

        return report;
    }

    public static byte[] BuildSimpleReport(ControllerState state)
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

        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(1, 2), buttons);
        report[3] = EncodeHat(state.Buttons);

        // Simple HID mode expects 16-bit unsigned axes (Y inverted so up=0, down=65535 per HID GamePad convention).
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(4, 2), Scale12To16(state.LeftX));
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(6, 2), Scale12To16((ushort)(ControllerState.AxisMax - state.LeftY)));
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(8, 2), Scale12To16(state.RightX));
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(10, 2), Scale12To16((ushort)(ControllerState.AxisMax - state.RightY)));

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

    private static void WriteImuSample(Span<byte> dest, ImuSample s)
    {
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(0, 2), s.AccelX);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(2, 2), s.AccelY);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(4, 2), s.AccelZ);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(6, 2), s.GyroX);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(8, 2), s.GyroY);
        BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(10, 2), s.GyroZ);
    }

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

    private static ushort Scale12To16(ushort v12) => (ushort)((Math.Min(v12, ControllerState.AxisMax) * 65535u + 2047u) / 4095u);
}
