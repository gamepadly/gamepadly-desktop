using System.Buffers.Binary;
using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;

namespace Gamepadly.Desktop.Core.Pro2;

/// <summary>
/// Parses Switch 2 Pro BLE FD2 notifications (60+ bytes), USB HID report 0x05 (1-byte report ID + FD2 payload),
/// and BLE Primary report 0x09 battery snapshots.
/// </summary>
public sealed class Pro2ReportParser
{
    public const int Fd2MinLength = 60;
    public const uint Fd2HeadsetPresentMask = 0x10000000u;
    private const uint Fd2ReservedButtonMask = 0xEC300020u;

    private readonly StickNormalizer _stickNormalizer;
    private readonly Pro2GyroCalibration _gyroCalibration;
    private readonly object _gate = new();

    private BatteryInfo _cachedBattery = BatteryInfo.Empty;
    private ulong _sequence;

    public StickNormalizer StickNormalizer => _stickNormalizer;
    public Pro2GyroCalibration GyroCalibration => _gyroCalibration;

    public Pro2ReportParser(StickNormalizer? stickNormalizer = null, Pro2GyroCalibration? gyroCalibration = null)
    {
        _stickNormalizer = stickNormalizer ?? new StickNormalizer();
        _gyroCalibration = gyroCalibration ?? new Pro2GyroCalibration();
    }

    public void ResetSession()
    {
        lock (_gate)
        {
            _cachedBattery = BatteryInfo.Empty;
            _sequence = 0;
        }
    }

    /// <summary>
    /// Decodes battery level (0..9 scale + charging/external power flags) from Switch 2 Pro primary characteristic (UUID 7492866c).
    /// </summary>
    public bool TryUpdatePrimaryBattery(ReadOnlySpan<byte> primaryPayload, out BatteryInfo battery)
    {
        battery = BatteryInfo.Empty;
        if (primaryPayload.Length < 11)
        {
            return false;
        }

        byte rawPower = primaryPayload[1];
        byte level = (byte)((rawPower >> 2) & 0x0F);
        bool hasLevel = level <= 9;
        bool external = (rawPower & 0x01) != 0;
        bool charging = (rawPower & 0x02) != 0;
        byte approxPct = hasLevel ? (byte)((level * 100 + 4) / 9) : BatteryInfo.Unknown;

        lock (_gate)
        {
            battery = _cachedBattery with
            {
                LevelNineScale = hasLevel ? level : BatteryInfo.Unknown,
                ApproximatePercent = approxPct,
                PowerKnown = true,
                ExternalPower = external,
                Charging = charging
            };
            _cachedBattery = battery;
        }
        return true;
    }

    /// <summary>
    /// Parses a Switch 2 Pro USB HID input report (Report ID 0x05 followed by 60+ byte FD2 payload).
    /// </summary>
    public bool TryParseUsbReport(ReadOnlySpan<byte> usbReport, out ControllerState state, long? timestampTicks = null)
    {
        state = ControllerState.Neutral();
        if (usbReport.Length < 1 + Fd2MinLength || usbReport[0] != 0x05)
        {
            return false;
        }

        return TryParseFd2Payload(usbReport[1..], out state, timestampTicks);
    }

    /// <summary>
    /// Parses a Switch 2 Pro raw FD2 notification payload (60+ bytes).
    /// </summary>
    public bool TryParseFd2Payload(ReadOnlySpan<byte> payload, out ControllerState state, long? timestampTicks = null)
    {
        state = ControllerState.Neutral();
        if (payload.Length < Fd2MinLength)
        {
            return false;
        }

        uint rawButtons = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
        if ((rawButtons & Fd2ReservedButtonMask) != 0)
        {
            return false;
        }

        long now = timestampTicks ?? Stopwatch.GetTimestamp();
        ControllerButtons buttons = DecodeFd2Buttons(rawButtons);

        ushort rawLx = Unpack12X(payload, 10);
        ushort rawLy = Unpack12Y(payload, 10);
        ushort rawRx = Unpack12X(payload, 13);
        ushort rawRy = Unpack12Y(payload, 13);

        var (lx, ly, rx, ry) = _stickNormalizer.Process(buttons, rawLx, rawLy, rawRx, rawRy);

        ushort voltageMv = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(31, 2));
        byte chargeCode = payload[0x21];
        bool chargeKnown = chargeCode == 0x00 || chargeCode == 0x20 || chargeCode is >= 0x30 and <= 0x3F;
        bool charging = chargeCode is >= 0x30 and <= 0x3F;
        bool externalPower = chargeCode == 0x20 || charging;

        BatteryInfo battery;
        ulong seq;
        lock (_gate)
        {
            battery = _cachedBattery with
            {
                VoltageMillivolts = voltageMv,
                PowerKnown = chargeKnown || _cachedBattery.PowerKnown,
                Charging = chargeKnown ? charging : _cachedBattery.Charging,
                ExternalPower = chargeKnown ? externalPower : _cachedBattery.ExternalPower
            };
            _cachedBattery = battery;
            seq = ++_sequence;
        }

        state = new ControllerState
        {
            Buttons = buttons,
            LeftX = lx,
            LeftY = ly,
            RightX = rx,
            RightY = ry,
            RawSticks = new RawStickAxes(rawLx, rawLy, rawRx, rawRy),
            Battery = battery,
            HeadsetPresent = (rawButtons & Fd2HeadsetPresentMask) != 0,
            MotionTimestampUs = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(42, 4)),
            ReceivedTicks = now,
            Sequence = seq
        };

        ReadOnlySpan<byte> imuSpan = payload.Slice(48, 12);
        var rawImu = new ImuSample(
            AccelX: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(0, 2)),
            AccelY: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(2, 2)),
            AccelZ: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(4, 2)),
            GyroX: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(6, 2)),
            GyroY: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(8, 2)),
            GyroZ: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(10, 2)));

        state.ImuValid = true;
        state.Imu = _gyroCalibration.Apply(state, rawImu, now);
        return true;
    }

    public static ControllerButtons DecodeFd2Buttons(uint raw)
    {
        ControllerButtons b = ControllerButtons.None;
        if ((raw & 0x00000001u) != 0) b |= ControllerButtons.Y;
        if ((raw & 0x00000002u) != 0) b |= ControllerButtons.X;
        if ((raw & 0x00000004u) != 0) b |= ControllerButtons.B;
        if ((raw & 0x00000008u) != 0) b |= ControllerButtons.A;
        if ((raw & 0x00000040u) != 0) b |= ControllerButtons.R;
        if ((raw & 0x00000080u) != 0) b |= ControllerButtons.ZR;

        if ((raw & 0x00000100u) != 0) b |= ControllerButtons.Minus;
        if ((raw & 0x00000200u) != 0) b |= ControllerButtons.Plus;
        if ((raw & 0x00000400u) != 0) b |= ControllerButtons.RightStick;
        if ((raw & 0x00000800u) != 0) b |= ControllerButtons.LeftStick;
        if ((raw & 0x00001000u) != 0) b |= ControllerButtons.Home;
        if ((raw & 0x00002000u) != 0) b |= ControllerButtons.Capture;
        if ((raw & 0x00004000u) != 0) b |= ControllerButtons.C;

        if ((raw & 0x00010000u) != 0) b |= ControllerButtons.DPadDown;
        if ((raw & 0x00020000u) != 0) b |= ControllerButtons.DPadUp;
        if ((raw & 0x00040000u) != 0) b |= ControllerButtons.DPadRight;
        if ((raw & 0x00080000u) != 0) b |= ControllerButtons.DPadLeft;
        if ((raw & 0x00400000u) != 0) b |= ControllerButtons.L;
        if ((raw & 0x00800000u) != 0) b |= ControllerButtons.ZL;

        if ((raw & 0x01000000u) != 0) b |= ControllerButtons.GripRight;
        if ((raw & 0x02000000u) != 0) b |= ControllerButtons.GripLeft;
        return b;
    }

    private static ushort Unpack12X(ReadOnlySpan<byte> data, int offset) =>
        (ushort)Math.Clamp(data[offset] | ((data[offset + 1] & 0x0F) << 8), 0, ControllerState.AxisMax);

    private static ushort Unpack12Y(ReadOnlySpan<byte> data, int offset) =>
        (ushort)Math.Clamp(((data[offset + 1] >> 4) & 0x0F) | (data[offset + 2] << 4), 0, ControllerState.AxisMax);
}
