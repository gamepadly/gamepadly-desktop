using System.Buffers.Binary;
using System.Numerics;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.VirtualPro1;
using static Gamepadly.Desktop.Core.Model.ControllerButtons;

namespace Gamepadly.Desktop.Core.VirtualPro2;

/// <summary>USB report clock and motion history for one host session.</summary>
internal sealed class Switch2ProReport
{
    private uint _frame;
    private int _sample;
    private OpticalMouseSample _lastOptical;
    private Quaternion _orientation = Quaternion.Identity;

    public byte[] Build(ControllerState state, byte id, byte features, bool advance)
    {
        byte[] report = new byte[64];
        report[0] = id;
        if (advance) _frame++;
        bool motion = (features & 4) != 0 && state.ImuValid;
        ControllerButtons b = state.Buttons;
        BatteryInfo battery = state.Battery;
        if (id == 0x05)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(report.AsSpan(1), _frame * 4);
            report[5] = Bits(b, Y, X, B, A, RightSR, RightSL, R, ZR);
            report[6] = Bits(b, Minus, Plus, RightStick, LeftStick, Home, Capture, C);
            report[7] = Bits(b, DPadDown, DPadUp, DPadRight, DPadLeft, LeftSR, LeftSL, L, ZL);
            report[8] = Bits(b, GripRight, GripLeft);
            if ((features & 0x10) != 0 && state.Optical.Valid)
            {
                var o = state.Optical;
                BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(17), o.RawX);
                BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(19), o.RawY);
                BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(21), o.Quality);
                BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(23), o.Distance);
            }
            BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(32), battery.VoltageMillivolts);
            report[34] = (byte)(battery.Charging ? 0x30 : battery.ExternalPower ? 0x20 : 0);
            if (motion)
            {
                report[42] = 1;
                BinaryPrimitives.WriteUInt32LittleEndian(report.AsSpan(43), 1 + _frame * 4000);
                var m = state.Imu;
                Span<short> axes = [m.AccelX, m.AccelY, m.AccelZ, m.GyroX, m.GyroY, m.GyroZ];
                for (int i = 0; i < axes.Length; i++)
                    BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(49 + 2 * i), axes[i]);
            }
        }
        else
        {
            report[1] = (byte)_frame;
            // Only 0..9 are levels. Preserve unknown when USB supplies voltage alone.
            report[2] = (byte)(((battery.HasLevel ? battery.LevelNineScale : 0x0F) << 2) |
                (battery.Charging ? 2 : 0) | (battery.ExternalPower ? 1 : 0));
            if (id is 7 or 8)
            {
                bool right = id == 8;
                report[3] = right
                    ? Bits(b, B, A, Y, X, R, ZR, Plus, RightStick)
                    : Bits(b, DPadDown, DPadRight, DPadLeft, DPadUp, L, ZL, Minus, LeftStick);
                report[4] = right
                    ? Bits(b, Home, None, None, None, C, None, RightSR, RightSL)
                    : Bits(b, Capture, None, None, None, None, None, LeftSR, LeftSL);
                report[5] = 7;
                SwitchPro1HidReport.Pack12BitPair(report.AsSpan(6),
                    right ? state.RightX : state.LeftX, right ? state.RightY : state.LeftY);
                report[9] = (byte)((features & 0x20) != 0 ? 0x38 : 0x30);
                WriteRelativeMouse(report.AsSpan(10), state.Optical, features, advance);
                if (motion)
                {
                    // The right side reserves an extra byte for NFC status.
                    int lengthOffset = right ? 16 : 15;
                    report[lengthOffset] = 30;
                    WriteMotion(report.AsSpan(lengthOffset + 1, 30), state.Imu, advance);
                }
                return report;
            }
            report[3] = Bits(b, B, A, Y, X, R, ZR, Plus, RightStick);
            report[4] = Bits(b, DPadDown, DPadRight, DPadLeft, DPadUp, L, ZL, Minus, LeftStick);
            report[5] = Bits(b, Home, Capture, GripRight, GripLeft, C);
            report[12] = (byte)((features & 0x20) != 0 ? 0x38 : 0x30);
            if (motion)
            {
                report[15] = 30;
                WriteMotion(report.AsSpan(16, 30), state.Imu, advance);
            }
        }

        int sticks = id == 0x05 ? 11 : 6;
        SwitchPro1HidReport.Pack12BitPair(report.AsSpan(sticks), state.LeftX, state.LeftY);
        SwitchPro1HidReport.Pack12BitPair(report.AsSpan(sticks + 3), state.RightX, state.RightY);
        return report;
    }

    private void WriteRelativeMouse(Span<byte> data, OpticalMouseSample sample, byte features, bool advance)
    {
        if ((features & 0x10) == 0 || !sample.Valid)
        {
            if (advance) _lastOptical = default;
            return;
        }
        if (_lastOptical.Valid)
        {
            BinaryPrimitives.WriteInt16LittleEndian(data, unchecked((short)(sample.RawX - _lastOptical.RawX)));
            BinaryPrimitives.WriteInt16LittleEndian(data[2..], unchecked((short)(sample.RawY - _lastOptical.RawY)));
        }
        data[4] = (byte)Math.Min((int)sample.Distance, 255);
        if (advance) _lastOptical = sample;
    }

    private static byte Bits(ControllerButtons buttons, params ReadOnlySpan<ControllerButtons> order)
    {
        byte value = 0;
        for (int i = 0; i < order.Length; i++)
            if ((buttons & order[i]) != 0) value |= (byte)(1 << i);
        return value;
    }

    // The model-specific report carries orientation instead of gyro counts. The host recovers angular
    // velocity from successive rotations at 800 sensor samples per 250 USB reports.
    private void WriteMotion(Span<byte> data, ImuSample m, bool advance)
    {
        int delta = _frame % 5 == 0 ? 4 : 3;
        if (advance)
        {
            _sample = (_sample + delta) & 0xFFF;
            Vector3 rotation = new Vector3(-m.GyroZ, -m.GyroY, m.GyroX) * (34.8f / short.MaxValue * delta / 800);
            float angle = rotation.Length();
            if (angle > 0)
            {
                Quaternion step = Quaternion.CreateFromAxisAngle(rotation / angle, angle);
                _orientation = Quaternion.Normalize(step * _orientation);
            }
        }
        SwitchPro1HidReport.Pack12BitPair(data, (ushort)_sample, (ushort)delta);

        // Omit the largest component. Store the other three as unsigned 25-bit ratios
        // relative to it, in cyclic order, at bit offsets 9, 40 and 71.
        Span<float> q = [_orientation.W, _orientation.X, _orientation.Y, _orientation.Z];
        int largest = 0;
        for (int i = 1; i < 4; i++)
            if (MathF.Abs(q[i]) > MathF.Abs(q[largest])) largest = i;
        data[4] = (byte)((largest + 3) % 4);
        for (int i = 1; i <= 3; i++)
        {
            double ratio = q[(largest + i) % 4] / q[largest];
            uint packed = (uint)Math.Round((ratio + 1) * 0x1FFFFFF / 2);
            int bit = 9 + (i - 1) * 31;
            Span<byte> field = data.Slice(4 + bit / 8, 4);
            BinaryPrimitives.WriteUInt32LittleEndian(field, BinaryPrimitives.ReadUInt32LittleEndian(field) | (packed << (bit % 8)));
        }
        BinaryPrimitives.WriteInt32LittleEndian(data[16..], m.AccelX << 16);
        BinaryPrimitives.WriteInt32LittleEndian(data[20..], m.AccelY << 16);
        BinaryPrimitives.WriteInt32LittleEndian(data[24..], m.AccelZ << 16);
    }
}
