using System.Buffers.Binary;
using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;

namespace Gamepadly.Desktop.Core.JoyCon2;

/// <summary>
/// Parses Nintendo Switch 2 Joy-Con 2 BLE FD2 input notifications (63 bytes) for either
/// Left (057E:2067) or Right (057E:2066).
/// Unlike Switch 2 Pro, Joy-Con 2 FD2 packets keep upper status bits 0xE0000000 set at rest,
/// expose rail SL/SR buttons and optical mouse sensor telemetry (bytes 16..23), and report
/// smaller physical stick excursions (~700..3300 around 2048).
/// </summary>
public sealed class JoyCon2ReportParser
{
    public const int Fd2MinLength = 60;

    // Piecewise-linear Li-ion open-circuit voltage table for Joy-Con 2 single-cell battery (mV -> %).
    private static readonly (ushort Millivolts, byte Percent)[] BatteryVoltageCurve =
    [
        (3300, 0),
        (3450, 10),
        (3560, 22),
        (3640, 35),
        (3700, 45),
        (3770, 55),
        (3840, 65),
        (3920, 75),
        (4020, 88),
        (4120, 100)
    ];

    private readonly JoyCon2Side _side;
    private readonly StickNormalizer _stickNormalizer;
    private readonly Pro2GyroCalibration _gyroCalibration;
    private readonly int _warmupButtonFrames;
    private readonly object _gate = new();

    private BatteryInfo _cachedBattery = BatteryInfo.Empty;
    private bool _hasPrimaryBatterySnapshot;
    private int _smoothedVoltageMv;
    private int _sessionFramesSeen;

    public JoyCon2Side Side => _side;
    public StickNormalizer StickNormalizer => _stickNormalizer;
    public Pro2GyroCalibration GyroCalibration => _gyroCalibration;

    public JoyCon2ReportParser(
        JoyCon2Side side,
        StickNormalizer? stickNormalizer = null,
        Pro2GyroCalibration? gyroCalibration = null,
        int warmupButtonFrames = 0)
    {
        _side = side;
        _stickNormalizer = stickNormalizer ?? new StickNormalizer(StickNormalizer.JoyCon2DefaultDirectionalRange);
        _gyroCalibration = gyroCalibration ?? new Pro2GyroCalibration();
        _warmupButtonFrames = Math.Clamp(warmupButtonFrames, 0, 60);
    }

    public void ResetSession()
    {
        lock (_gate)
        {
            _cachedBattery = BatteryInfo.Empty;
            _hasPrimaryBatterySnapshot = false;
            _smoothedVoltageMv = 0;
            _sessionFramesSeen = 0;
        }
    }

    /// <summary>
    /// Decodes native Nintendo 0..9 fuel-gauge battery level and charging state from Joy-Con 2 primary
    /// Input Report 0x07 (Left, cc1bbbb5) or 0x08 (Right, d5a9e01e), byte offset 1.
    /// </summary>
    public bool TryUpdatePrimaryBattery(ReadOnlySpan<byte> primaryPayload, out BatteryInfo battery)
    {
        battery = BatteryInfo.Empty;
        if (primaryPayload.Length < 8)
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
                LevelNineScale = hasLevel ? level : _cachedBattery.LevelNineScale,
                ApproximatePercent = hasLevel ? approxPct : _cachedBattery.ApproximatePercent,
                PowerKnown = true,
                ExternalPower = external,
                Charging = charging
            };
            _cachedBattery = battery;
            if (hasLevel)
            {
                _hasPrimaryBatterySnapshot = true;
            }
        }
        return hasLevel;
    }

    public bool TryParseFd2Payload(ReadOnlySpan<byte> payload, out JoyCon2SideFrame frame, long? timestampTicks = null)
    {
        frame = default;
        if (payload.Length < Fd2MinLength)
        {
            return false;
        }

        long now = timestampTicks ?? Stopwatch.GetTimestamp();
        uint rawButtons = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
        bool suppressWarmupButtons;
        lock (_gate)
        {
            _sessionFramesSeen++;
            suppressWarmupButtons = _sessionFramesSeen <= _warmupButtonFrames;
        }
        ControllerButtons buttons = suppressWarmupButtons
            ? ControllerButtons.None
            : DecodeSideButtons(_side, rawButtons);

        ushort rawStickX;
        ushort rawStickY;
        ushort normStickX;
        ushort normStickY;

        if (_side == JoyCon2Side.Left)
        {
            rawStickX = Unpack12X(payload, 10);
            rawStickY = Unpack12Y(payload, 10);
            var (lx, ly, _, _) = _stickNormalizer.Process(
                buttons,
                rawStickX,
                rawStickY,
                ControllerState.AxisCenter,
                ControllerState.AxisCenter);
            normStickX = lx;
            normStickY = ly;
        }
        else
        {
            rawStickX = Unpack12X(payload, 13);
            rawStickY = Unpack12Y(payload, 13);
            var (_, _, rx, ry) = _stickNormalizer.Process(
                buttons,
                ControllerState.AxisCenter,
                ControllerState.AxisCenter,
                rawStickX,
                rawStickY);
            normStickX = rx;
            normStickY = ry;
        }

        short optRawX = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(16, 2));
        short optRawY = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(18, 2));
        ushort optQual = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(20, 2));
        ushort optDist = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(22, 2));
        bool optValid = optRawX != 0 || optRawY != 0 || optQual != 0 || optDist != 0;

        var optical = new OpticalMouseSample(
            RawX: optRawX,
            RawY: optRawY,
            Quality: optQual,
            Distance: optDist,
            Valid: optValid);

        ushort voltageMv = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(31, 2));
        byte chargeCode = payload[33];
        bool chargeKnown = chargeCode == 0x00 || chargeCode == 0x20 || chargeCode is >= 0x30 and <= 0x3F;
        bool charging = chargeCode is >= 0x30 and <= 0x3F;
        bool externalPower = chargeCode == 0x20 || charging;

        BatteryInfo battery;
        lock (_gate)
        {
            if (voltageMv is >= 2800 and <= 4500)
            {
                _smoothedVoltageMv = _smoothedVoltageMv == 0
                    ? voltageMv
                    : (_smoothedVoltageMv * 7 + voltageMv + 4) / 8;
            }

            ushort effectiveMv = _smoothedVoltageMv > 0 ? (ushort)_smoothedVoltageMv : voltageMv;
            byte voltagePct = EstimatePercentFromMillivolts(effectiveMv);
            byte voltageLevelNine = voltagePct <= 100
                ? (byte)Math.Clamp((voltagePct * 9 + 50) / 100, 0, 9)
                : BatteryInfo.Unknown;

            // Prefer native 0..9 fuel-gauge level captured from primary report 0x07/0x08 when present,
            // while allowing critically low live voltage (< 3500mV) to lower stale cached estimates during long sessions.
            byte levelNine = _hasPrimaryBatterySnapshot && _cachedBattery.HasLevel
                ? _cachedBattery.LevelNineScale
                : voltageLevelNine;
            byte approxPct = _hasPrimaryBatterySnapshot && _cachedBattery.HasLevel
                ? _cachedBattery.ApproximatePercent
                : voltagePct;

            if (_hasPrimaryBatterySnapshot && effectiveMv is >= 2800 and < 3500 && voltagePct <= 100 && voltagePct < approxPct)
            {
                approxPct = voltagePct;
                levelNine = voltageLevelNine;
            }

            battery = new BatteryInfo(
                LevelNineScale: levelNine,
                ApproximatePercent: approxPct,
                PowerKnown: chargeKnown || _cachedBattery.PowerKnown,
                ExternalPower: chargeKnown ? externalPower : _cachedBattery.ExternalPower,
                Charging: chargeKnown ? charging : _cachedBattery.Charging,
                VoltageMillivolts: effectiveMv);
            _cachedBattery = battery;
        }

        uint motionTsUs = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(42, 4));
        ReadOnlySpan<byte> imuSpan = payload.Slice(48, 12);
        var rawImu = new ImuSample(
            AccelX: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(0, 2)),
            AccelY: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(2, 2)),
            AccelZ: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(4, 2)),
            GyroX: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(6, 2)),
            GyroY: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(8, 2)),
            GyroZ: BinaryPrimitives.ReadInt16LittleEndian(imuSpan.Slice(10, 2)));

        bool imuValid = rawImu.AccelX != 0 || rawImu.AccelY != 0 || rawImu.AccelZ != 0 ||
                        rawImu.GyroX != 0 || rawImu.GyroY != 0 || rawImu.GyroZ != 0;

        ImuSample calibratedImu = rawImu;
        if (imuValid)
        {
            var probeState = new ControllerState
            {
                Buttons = buttons,
                LeftX = _side == JoyCon2Side.Left ? normStickX : ControllerState.AxisCenter,
                LeftY = _side == JoyCon2Side.Left ? normStickY : ControllerState.AxisCenter,
                RightX = _side == JoyCon2Side.Right ? normStickX : ControllerState.AxisCenter,
                RightY = _side == JoyCon2Side.Right ? normStickY : ControllerState.AxisCenter
            };
            calibratedImu = _gyroCalibration.Apply(probeState, rawImu, now);
        }

        frame = new JoyCon2SideFrame(
            Side: _side,
            Buttons: buttons,
            StickX: normStickX,
            StickY: normStickY,
            RawStickX: rawStickX,
            RawStickY: rawStickY,
            ImuValid: imuValid,
            Imu: calibratedImu,
            MotionTimestampUs: motionTsUs,
            Battery: battery,
            Optical: optical,
            ReceivedTicks: now);
        return true;
    }

    public static ControllerButtons DecodeSideButtons(JoyCon2Side side, uint raw)
    {
        ControllerButtons b = ControllerButtons.None;
        if (side == JoyCon2Side.Left)
        {
            if ((raw & 0x00010000u) != 0) b |= ControllerButtons.DPadDown;
            if ((raw & 0x00020000u) != 0) b |= ControllerButtons.DPadUp;
            if ((raw & 0x00040000u) != 0) b |= ControllerButtons.DPadRight;
            if ((raw & 0x00080000u) != 0) b |= ControllerButtons.DPadLeft;
            if ((raw & 0x00100000u) != 0) b |= ControllerButtons.LeftSR;
            if ((raw & 0x00200000u) != 0) b |= ControllerButtons.LeftSL;
            if ((raw & 0x00400000u) != 0) b |= ControllerButtons.L;
            if ((raw & 0x00800000u) != 0) b |= ControllerButtons.ZL;
            if ((raw & 0x00000100u) != 0) b |= ControllerButtons.Minus;
            if ((raw & 0x00000800u) != 0) b |= ControllerButtons.LeftStick;
            if ((raw & 0x00002000u) != 0) b |= ControllerButtons.Capture;
        }
        else
        {
            if ((raw & 0x00000001u) != 0) b |= ControllerButtons.Y;
            if ((raw & 0x00000002u) != 0) b |= ControllerButtons.X;
            if ((raw & 0x00000004u) != 0) b |= ControllerButtons.B;
            if ((raw & 0x00000008u) != 0) b |= ControllerButtons.A;
            if ((raw & 0x00000010u) != 0) b |= ControllerButtons.RightSR;
            if ((raw & 0x00000020u) != 0) b |= ControllerButtons.RightSL;
            if ((raw & 0x00000040u) != 0) b |= ControllerButtons.R;
            if ((raw & 0x00000080u) != 0) b |= ControllerButtons.ZR;
            if ((raw & 0x00000200u) != 0) b |= ControllerButtons.Plus;
            if ((raw & 0x00000400u) != 0) b |= ControllerButtons.RightStick;
            if ((raw & 0x00001000u) != 0) b |= ControllerButtons.Home;
            if ((raw & 0x00004000u) != 0) b |= ControllerButtons.C;
        }
        return b;
    }

    public static byte EstimatePercentFromMillivolts(ushort voltageMv)
    {
        if (voltageMv is < 2800 or > 4500)
        {
            return BatteryInfo.Unknown;
        }

        if (voltageMv <= BatteryVoltageCurve[0].Millivolts)
        {
            return 0;
        }

        for (int i = 1; i < BatteryVoltageCurve.Length; i++)
        {
            var (v0, p0) = BatteryVoltageCurve[i - 1];
            var (v1, p1) = BatteryVoltageCurve[i];
            if (voltageMv <= v1)
            {
                double t = (voltageMv - v0) / (double)(v1 - v0);
                return (byte)Math.Clamp((int)Math.Round(p0 + t * (p1 - p0)), 0, 100);
            }
        }

        return 100;
    }

    private static ushort Unpack12X(ReadOnlySpan<byte> data, int offset) =>
        (ushort)Math.Clamp(data[offset] | ((data[offset + 1] & 0x0F) << 8), 0, ControllerState.AxisMax);

    private static ushort Unpack12Y(ReadOnlySpan<byte> data, int offset) =>
        (ushort)Math.Clamp(((data[offset + 1] >> 4) & 0x0F) | (data[offset + 2] << 4), 0, ControllerState.AxisMax);
}
