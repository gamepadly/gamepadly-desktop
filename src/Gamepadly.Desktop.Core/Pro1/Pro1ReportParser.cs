using System.Buffers.Binary;
using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;

namespace Gamepadly.Desktop.Core.Pro1;

public readonly record struct Pro1ImuCalibration(
    short AccelOriginX,
    short AccelOriginY,
    short AccelOriginZ,
    short GyroOriginX,
    short GyroOriginY,
    short GyroOriginZ,
    bool IsValid)
{
    public static Pro1ImuCalibration Empty => new(0, 0, 0, 0, 0, 0, false);
}

public readonly record struct Pro1StickCalibration(
    ushort CenterX,
    ushort CenterY,
    ushort RangeMinusX,
    ushort RangePlusX,
    ushort RangeMinusY,
    ushort RangePlusY);

/// <summary>
/// Parses Nintendo Switch Pro 1 (057E:2009) HID input reports over both USB-C (64B) and Classic Bluetooth (49B):
/// - Report 0x30 (standard 60Hz buttons, 12-bit sticks, battery/charging, and 3x 6-axis IMU frames)
/// - Report 0x21 (subcommand replies including read-only SPI 0x603D factory stick calibration,
///   0x8010 user stick calibration, and 0x6020 IMU calibration, with safe fallback when third-party
///   Switch-mode controllers omit SPI calibration tables)
/// - Report 0x3F (simple HID compatibility fallback)
/// </summary>
public sealed class Pro1ReportParser
{
    public const int StandardHeaderMinLength = 12;
    public const int StandardImuMinLength = 49;
    public const int SimpleReportMinLength = 12;
    public const ushort SpiUserStickCalAddress = 0x8010;
    public const byte SpiUserStickCalLength = 22;
    private const byte UserStickCalMagic0 = 0xB2;
    private const byte UserStickCalMagic1 = 0xA1;

    private readonly StickNormalizer _stickNormalizer;
    private readonly Pro2GyroCalibration _gyroCalibration;
    private readonly object _gate = new();

    private Pro1ImuCalibration _imuCalibration = Pro1ImuCalibration.Empty;
    private bool _hasFactoryStickCalibration;
    private Pro1StickCalibration? _leftUserStickCalibration;
    private Pro1StickCalibration? _rightUserStickCalibration;
    private ulong _sequence;

    public StickNormalizer StickNormalizer => _stickNormalizer;
    public Pro2GyroCalibration GyroCalibration => _gyroCalibration;

    public bool HasFactoryStickCalibration
    {
        get { lock (_gate) return _hasFactoryStickCalibration; }
    }

    public bool HasUserStickCalibration
    {
        get { lock (_gate) return _leftUserStickCalibration.HasValue || _rightUserStickCalibration.HasValue; }
    }

    public bool HasLeftUserStickCalibration
    {
        get { lock (_gate) return _leftUserStickCalibration.HasValue; }
    }

    public bool HasRightUserStickCalibration
    {
        get { lock (_gate) return _rightUserStickCalibration.HasValue; }
    }

    public Pro1ImuCalibration ImuCalibration
    {
        get { lock (_gate) return _imuCalibration; }
    }

    public Pro1ReportParser(StickNormalizer? stickNormalizer = null, Pro2GyroCalibration? gyroCalibration = null)
    {
        _stickNormalizer = stickNormalizer ?? new StickNormalizer();
        _gyroCalibration = gyroCalibration ?? new Pro2GyroCalibration();
    }

    public void ResetSession()
    {
        lock (_gate)
        {
            _hasFactoryStickCalibration = false;
            _leftUserStickCalibration = null;
            _rightUserStickCalibration = null;
            _imuCalibration = Pro1ImuCalibration.Empty;
            _sequence = 0;
        }
        _stickNormalizer.ResetToDefaults();
        _gyroCalibration.Reset();
    }

    /// <summary>
    /// Parses a Switch Pro 1 HID input report (with Report ID in byte 0: 0x30, 0x21, or 0x3F).
    /// </summary>
    public bool TryParseInputReport(ReadOnlySpan<byte> report, out ControllerState state, long? timestampTicks = null)
    {
        state = ControllerState.Neutral();
        if (report.Length < StandardHeaderMinLength)
        {
            return false;
        }

        byte reportId = report[0];
        if (reportId == Pro1ProtocolConstants.InputReportSubcommandReply)
        {
            TryParseSubcommandReply(report);
            return ParseStandardFrame(report, parseImu: false, out state, timestampTicks);
        }

        if (reportId == Pro1ProtocolConstants.InputReportStandardFull)
        {
            return ParseStandardFrame(report, parseImu: report.Length >= StandardImuMinLength, out state, timestampTicks);
        }

        if (reportId == Pro1ProtocolConstants.InputReportSimpleHid)
        {
            return ParseSimpleReport(report, out state, timestampTicks);
        }

        return false;
    }

    /// <summary>
    /// Decodes read-only SPI calibration replies embedded in Input Report 0x21.
    /// Safely ignores malformed or all-0xFF/0x00 blocks returned by third-party Switch-mode controllers.
    /// </summary>
    public bool TryParseSubcommandReply(ReadOnlySpan<byte> report21)
    {
        if (report21.Length < 20 || report21[0] != Pro1ProtocolConstants.InputReportSubcommandReply)
        {
            return false;
        }

        byte ack = report21[13];
        if ((ack & 0x80) == 0)
        {
            return false;
        }

        byte subcmd = report21[14];
        if (subcmd != Pro1ProtocolConstants.SubcmdSpiFlashRead)
        {
            return false;
        }

        uint address = BinaryPrimitives.ReadUInt32LittleEndian(report21.Slice(15, 4));
        byte len = report21[19];
        if (report21.Length < 20 + len)
        {
            return false;
        }

        ReadOnlySpan<byte> payload = report21.Slice(20, len);

        if (address == Pro1ProtocolConstants.SpiFactoryStickCalAddress &&
            len >= Pro1ProtocolConstants.SpiFactoryStickCalLength &&
            TryDecodeFactoryStickCalibration(payload, out StickCalibrationProfile? profile))
        {
            StickCalibrationProfile merged = profile!;
            lock (_gate)
            {
                merged = OverlayUserCalibration(merged, _leftUserStickCalibration, _rightUserStickCalibration);
                _hasFactoryStickCalibration = true;
            }
            _stickNormalizer.SetProfile(merged);
            return true;
        }

        if (address == SpiUserStickCalAddress &&
            len >= SpiUserStickCalLength)
        {
            return ApplyUserStickCalibration(payload);
        }

        if (address == Pro1ProtocolConstants.SpiFactoryImuCalAddress &&
            len >= Pro1ProtocolConstants.SpiFactoryImuCalLength &&
            TryDecodeFactoryImuCalibration(payload, out Pro1ImuCalibration imuCal))
        {
            lock (_gate) _imuCalibration = imuCal;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Parses read-only SPI 0x8010 user stick calibration (22 bytes):
    /// - Left stick: bytes 0..1 magic (0xB2, 0xA1), bytes 2..10 packed [maxAbove, center, minBelow]
    /// - Right stick: bytes 11..12 magic (0xB2, 0xA1), bytes 13..21 packed [center, minBelow, maxAbove]
    /// Each stick is decoded and validated independently.
    /// </summary>
    public static bool TryParseUserStickCalibration(
        ReadOnlySpan<byte> spi22,
        out Pro1StickCalibration? leftUser,
        out Pro1StickCalibration? rightUser)
    {
        leftUser = null;
        rightUser = null;
        if (spi22.Length < SpiUserStickCalLength)
        {
            return false;
        }

        if (spi22[0] == UserStickCalMagic0 && spi22[1] == UserStickCalMagic1)
        {
            ReadOnlySpan<byte> leftBytes = spi22.Slice(2, 9);
            if (!IsAllByte(leftBytes, 0xFF) && !IsAllByte(leftBytes, 0x00))
            {
                var (lxMax, lyMax) = Unpack12Pair(leftBytes.Slice(0, 3));
                var (lxCtr, lyCtr) = Unpack12Pair(leftBytes.Slice(3, 3));
                var (lxMin, lyMin) = Unpack12Pair(leftBytes.Slice(6, 3));
                if (IsPlausibleStickAxis(lxCtr, lxMin, lxMax) && IsPlausibleStickAxis(lyCtr, lyMin, lyMax))
                {
                    leftUser = new Pro1StickCalibration(lxCtr, lyCtr, lxMin, lxMax, lyMin, lyMax);
                }
            }
        }

        if (spi22[11] == UserStickCalMagic0 && spi22[12] == UserStickCalMagic1)
        {
            ReadOnlySpan<byte> rightBytes = spi22.Slice(13, 9);
            if (!IsAllByte(rightBytes, 0xFF) && !IsAllByte(rightBytes, 0x00))
            {
                var (rxCtr, ryCtr) = Unpack12Pair(rightBytes.Slice(0, 3));
                var (rxMin, ryMin) = Unpack12Pair(rightBytes.Slice(3, 3));
                var (rxMax, ryMax) = Unpack12Pair(rightBytes.Slice(6, 3));
                if (IsPlausibleStickAxis(rxCtr, rxMin, rxMax) && IsPlausibleStickAxis(ryCtr, ryMin, ryMax))
                {
                    rightUser = new Pro1StickCalibration(rxCtr, ryCtr, rxMin, rxMax, ryMin, ryMax);
                }
            }
        }

        return leftUser.HasValue || rightUser.HasValue;
    }

    /// <summary>
    /// Applies valid user stick calibration from SPI 0x8010 onto the active stick normalizer profile,
    /// overriding each stick independently while leaving the other stick's factory calibration untouched.
    /// </summary>
    public bool ApplyUserStickCalibration(ReadOnlySpan<byte> spi22)
    {
        if (!TryParseUserStickCalibration(spi22, out Pro1StickCalibration? leftUser, out Pro1StickCalibration? rightUser))
        {
            return false;
        }

        StickCalibrationProfile updated;
        lock (_gate)
        {
            if (leftUser.HasValue)
            {
                _leftUserStickCalibration = leftUser;
            }
            if (rightUser.HasValue)
            {
                _rightUserStickCalibration = rightUser;
            }
            updated = OverlayUserCalibration(_stickNormalizer.Profile, leftUser, rightUser);
        }

        _stickNormalizer.SetProfile(updated);
        return true;
    }

    private static StickCalibrationProfile OverlayUserCalibration(
        StickCalibrationProfile baseProfile,
        Pro1StickCalibration? leftUser,
        Pro1StickCalibration? rightUser)
    {
        StickCalibrationProfile result = baseProfile;
        if (leftUser is { } l)
        {
            result = result with
            {
                CenterLeftX = l.CenterX,
                CenterLeftY = l.CenterY,
                RangeLeftMinusX = l.RangeMinusX,
                RangeLeftPlusX = l.RangePlusX,
                RangeLeftMinusY = l.RangeMinusY,
                RangeLeftPlusY = l.RangePlusY,
                LeftExplicit = true,
                RightExplicit = result.IsRightExplicit,
                IsExplicit = true
            };
        }
        if (rightUser is { } r)
        {
            result = result with
            {
                CenterRightX = r.CenterX,
                CenterRightY = r.CenterY,
                RangeRightMinusX = r.RangeMinusX,
                RangeRightPlusX = r.RangePlusX,
                RangeRightMinusY = r.RangeMinusY,
                RangeRightPlusY = r.RangePlusY,
                LeftExplicit = result.IsLeftExplicit,
                RightExplicit = true,
                IsExplicit = true
            };
        }
        return result;
    }

    public static bool TryDecodeFactoryStickCalibration(ReadOnlySpan<byte> payload18, out StickCalibrationProfile? profile)
    {
        profile = null;
        if (payload18.Length < 18 || IsAllByte(payload18[..18], 0xFF) || IsAllByte(payload18[..18], 0x00))
        {
            return false;
        }

        // Left stick order at 0x603D: [max_above (0..2), center (3..5), min_below (6..8)]
        var (lxMax, lyMax) = Unpack12Pair(payload18.Slice(0, 3));
        var (lxCtr, lyCtr) = Unpack12Pair(payload18.Slice(3, 3));
        var (lxMin, lyMin) = Unpack12Pair(payload18.Slice(6, 3));

        // Right stick order at 0x6046: [center (9..11), min_below (12..14), max_above (15..17)]
        var (rxCtr, ryCtr) = Unpack12Pair(payload18.Slice(9, 3));
        var (rxMin, ryMin) = Unpack12Pair(payload18.Slice(12, 3));
        var (rxMax, ryMax) = Unpack12Pair(payload18.Slice(15, 3));

        bool leftValid = IsPlausibleStickAxis(lxCtr, lxMin, lxMax) && IsPlausibleStickAxis(lyCtr, lyMin, lyMax);
        bool rightValid = IsPlausibleStickAxis(rxCtr, rxMin, rxMax) && IsPlausibleStickAxis(ryCtr, ryMin, ryMax);
        if (!leftValid && !rightValid)
        {
            return false;
        }

        profile = new StickCalibrationProfile(
            CenterLeftX: leftValid ? lxCtr : ControllerState.AxisCenter,
            CenterLeftY: leftValid ? lyCtr : ControllerState.AxisCenter,
            CenterRightX: rightValid ? rxCtr : ControllerState.AxisCenter,
            CenterRightY: rightValid ? ryCtr : ControllerState.AxisCenter,
            RangeLeftMinusX: leftValid ? lxMin : (ushort)1600,
            RangeLeftPlusX: leftValid ? lxMax : (ushort)1600,
            RangeLeftMinusY: leftValid ? lyMin : (ushort)1600,
            RangeLeftPlusY: leftValid ? lyMax : (ushort)1600,
            RangeRightMinusX: rightValid ? rxMin : (ushort)1600,
            RangeRightPlusX: rightValid ? rxMax : (ushort)1600,
            RangeRightMinusY: rightValid ? ryMin : (ushort)1600,
            RangeRightPlusY: rightValid ? ryMax : (ushort)1600,
            IsExplicit: leftValid || rightValid,
            LeftExplicit: leftValid,
            RightExplicit: rightValid);

        return true;
    }

    public static bool TryDecodeFactoryImuCalibration(ReadOnlySpan<byte> payload24, out Pro1ImuCalibration cal)
    {
        cal = Pro1ImuCalibration.Empty;
        if (payload24.Length < 24 || IsAllByte(payload24[..24], 0xFF) || IsAllByte(payload24[..24], 0x00))
        {
            return false;
        }

        short ax0 = BinaryPrimitives.ReadInt16LittleEndian(payload24.Slice(0, 2));
        short ay0 = BinaryPrimitives.ReadInt16LittleEndian(payload24.Slice(2, 2));
        short az0 = BinaryPrimitives.ReadInt16LittleEndian(payload24.Slice(4, 2));
        short gx0 = BinaryPrimitives.ReadInt16LittleEndian(payload24.Slice(12, 2));
        short gy0 = BinaryPrimitives.ReadInt16LittleEndian(payload24.Slice(14, 2));
        short gz0 = BinaryPrimitives.ReadInt16LittleEndian(payload24.Slice(16, 2));

        // Guard against corrupt/uninitialized flash on third-party clones.
        // Accel origin on real hardware may hold up to ~1g (~4096), whereas resting gyro origin stays small.
        if (IsAllByte(payload24.Slice(12, 6), 0xFF) ||
            Math.Abs((int)ax0) > 6000 || Math.Abs((int)ay0) > 6000 || Math.Abs((int)az0) > 6000 ||
            Math.Abs((int)gx0) > 2000 || Math.Abs((int)gy0) > 2000 || Math.Abs((int)gz0) > 2000)
        {
            return false;
        }

        cal = new Pro1ImuCalibration(ax0, ay0, az0, gx0, gy0, gz0, IsValid: true);
        return true;
    }

    /// <summary>
    /// Decodes Switch Pro 1 byte 2 battery/connection nibble into unified <see cref="BatteryInfo"/>.
    /// High nibble: bits 7..5 = 0..4 bars (empty/critical/low/medium/full), bit 4 = charging flag;
    /// Low nibble: 0x01 indicates USB/external power.
    /// </summary>
    public static BatteryInfo DecodeBatteryByte(byte battByte)
    {
        int bars = Math.Min(4, (battByte >> 5) & 0x07);
        bool charging = (battByte & 0x10) != 0;
        bool externalPower = charging || (battByte & 0x0F) == 0x01;

        byte approxPct = (byte)(bars * 25);
        byte nineScale = bars switch
        {
            4 => 9,
            3 => 7,
            2 => 5,
            1 => 2,
            _ => 0
        };

        return new BatteryInfo(
            LevelNineScale: nineScale,
            ApproximatePercent: approxPct,
            PowerKnown: true,
            ExternalPower: externalPower,
            Charging: charging,
            VoltageMillivolts: 0);
    }

    public static ControllerButtons DecodeStandardButtons(ReadOnlySpan<byte> bytes3)
    {
        if (bytes3.Length < 3) return ControllerButtons.None;

        byte right = bytes3[0];
        byte shared = bytes3[1];
        byte left = bytes3[2];

        ControllerButtons b = ControllerButtons.None;
        if ((right & 0x01) != 0) b |= ControllerButtons.Y;
        if ((right & 0x02) != 0) b |= ControllerButtons.X;
        if ((right & 0x04) != 0) b |= ControllerButtons.B;
        if ((right & 0x08) != 0) b |= ControllerButtons.A;
        if ((right & 0x40) != 0) b |= ControllerButtons.R;
        if ((right & 0x80) != 0) b |= ControllerButtons.ZR;

        if ((shared & 0x01) != 0) b |= ControllerButtons.Minus;
        if ((shared & 0x02) != 0) b |= ControllerButtons.Plus;
        if ((shared & 0x04) != 0) b |= ControllerButtons.RightStick;
        if ((shared & 0x08) != 0) b |= ControllerButtons.LeftStick;
        if ((shared & 0x10) != 0) b |= ControllerButtons.Home;
        if ((shared & 0x20) != 0) b |= ControllerButtons.Capture;

        if ((left & 0x01) != 0) b |= ControllerButtons.DPadDown;
        if ((left & 0x02) != 0) b |= ControllerButtons.DPadUp;
        if ((left & 0x04) != 0) b |= ControllerButtons.DPadRight;
        if ((left & 0x08) != 0) b |= ControllerButtons.DPadLeft;
        if ((left & 0x40) != 0) b |= ControllerButtons.L;
        if ((left & 0x80) != 0) b |= ControllerButtons.ZL;

        return b;
    }

    /// <summary>
    /// Converts a Switch Pro 1 native hardware IMU sample (+X forward, +Y left, +Z up)
    /// into ControllerState's canonical body frame (+X right, +Y forward, +Z up) —
    /// the exact inverse of <see cref="VirtualPro1.SwitchPro1HidReport.ToPro1ImuFrame"/>.
    /// </summary>
    public static ImuSample FromPro1ImuFrame(ImuSample pro1) => new(
        AccelX: SafeNegate(pro1.AccelY),
        AccelY: pro1.AccelX,
        AccelZ: pro1.AccelZ,
        GyroX: SafeNegate(pro1.GyroY),
        GyroY: pro1.GyroX,
        GyroZ: pro1.GyroZ);

    private bool ParseStandardFrame(ReadOnlySpan<byte> report, bool parseImu, out ControllerState state, long? timestampTicks)
    {
        long now = timestampTicks ?? Stopwatch.GetTimestamp();
        BatteryInfo battery = DecodeBatteryByte(report[2]);
        ControllerButtons buttons = DecodeStandardButtons(report.Slice(3, 3));

        var (rawLx, rawLy) = Unpack12Pair(report.Slice(6, 3));
        var (rawRx, rawRy) = Unpack12Pair(report.Slice(9, 3));
        var (lx, ly, rx, ry) = _stickNormalizer.Process(buttons, rawLx, rawLy, rawRx, rawRy);

        ulong seq;
        Pro1ImuCalibration imuCal;
        lock (_gate)
        {
            seq = ++_sequence;
            imuCal = _imuCalibration;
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
            ReceivedTicks = now,
            Sequence = seq
        };

        if (parseImu && report.Length >= StandardImuMinLength)
        {
            int sumAx = 0, sumAy = 0, sumAz = 0;
            int sumGx = 0, sumGy = 0, sumGz = 0;
            for (int f = 0; f < 3; f++)
            {
                int baseOff = 13 + f * 12;
                sumAx += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(baseOff + 0, 2));
                sumAy += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(baseOff + 2, 2));
                sumAz += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(baseOff + 4, 2));
                sumGx += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(baseOff + 6, 2));
                sumGy += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(baseOff + 8, 2));
                sumGz += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(baseOff + 10, 2));
            }

            int avgAx = (int)Math.Round(sumAx / 3.0);
            int avgAy = (int)Math.Round(sumAy / 3.0);
            int avgAz = (int)Math.Round(sumAz / 3.0);
            int avgGx = (int)Math.Round(sumGx / 3.0);
            int avgGy = (int)Math.Round(sumGy / 3.0);
            int avgGz = (int)Math.Round(sumGz / 3.0);

            if (imuCal.IsValid)
            {
                // Per Switch Pro 1 SPI 0x6020 spec (hid-nintendo / SDL_hidapi_switch), only gyro origin
                // (bytes 12..17) is a rest zero-bias offset; accel origin is a sensitivity reference and
                // must NOT be subtracted or it corrupts the 1g gravity vector and resting gyro calibration.
                avgGx -= imuCal.GyroOriginX;
                avgGy -= imuCal.GyroOriginY;
                avgGz -= imuCal.GyroOriginZ;
            }

            var rawPro1 = new ImuSample(
                ClampInt16(avgAx),
                ClampInt16(avgAy),
                ClampInt16(avgAz),
                ClampInt16(avgGx),
                ClampInt16(avgGy),
                ClampInt16(avgGz));

            ImuSample bodyImu = FromPro1ImuFrame(rawPro1);
            state.ImuValid = true;
            state.Imu = _gyroCalibration.Apply(state, bodyImu, now);
        }

        return true;
    }

    private bool ParseSimpleReport(ReadOnlySpan<byte> report, out ControllerState state, long? timestampTicks)
    {
        state = ControllerState.Neutral();
        if (report.Length < SimpleReportMinLength)
        {
            return false;
        }

        long now = timestampTicks ?? Stopwatch.GetTimestamp();
        ushort rawBtn = BinaryPrimitives.ReadUInt16LittleEndian(report.Slice(1, 2));
        ControllerButtons b = ControllerButtons.None;
        if ((rawBtn & (1 << 0)) != 0) b |= ControllerButtons.B;
        if ((rawBtn & (1 << 1)) != 0) b |= ControllerButtons.A;
        if ((rawBtn & (1 << 2)) != 0) b |= ControllerButtons.Y;
        if ((rawBtn & (1 << 3)) != 0) b |= ControllerButtons.X;
        if ((rawBtn & (1 << 4)) != 0) b |= ControllerButtons.L;
        if ((rawBtn & (1 << 5)) != 0) b |= ControllerButtons.R;
        if ((rawBtn & (1 << 6)) != 0) b |= ControllerButtons.ZL;
        if ((rawBtn & (1 << 7)) != 0) b |= ControllerButtons.ZR;
        if ((rawBtn & (1 << 8)) != 0) b |= ControllerButtons.Minus;
        if ((rawBtn & (1 << 9)) != 0) b |= ControllerButtons.Plus;
        if ((rawBtn & (1 << 10)) != 0) b |= ControllerButtons.LeftStick;
        if ((rawBtn & (1 << 11)) != 0) b |= ControllerButtons.RightStick;
        if ((rawBtn & (1 << 12)) != 0) b |= ControllerButtons.Home;
        if ((rawBtn & (1 << 13)) != 0) b |= ControllerButtons.Capture;

        byte hat = (byte)(report[3] & 0x0F);
        b |= hat switch
        {
            0 => ControllerButtons.DPadUp,
            1 => ControllerButtons.DPadUp | ControllerButtons.DPadRight,
            2 => ControllerButtons.DPadRight,
            3 => ControllerButtons.DPadDown | ControllerButtons.DPadRight,
            4 => ControllerButtons.DPadDown,
            5 => ControllerButtons.DPadDown | ControllerButtons.DPadLeft,
            6 => ControllerButtons.DPadLeft,
            7 => ControllerButtons.DPadUp | ControllerButtons.DPadLeft,
            _ => ControllerButtons.None
        };

        // Simple 0x3F mode delivers firmware-calibrated 16-bit unsigned axes (center 32768, Y inverted: 0=up, 65535=down).
        // Normalize directly over 0..65535 instead of feeding through the 1600-range raw SPI normalizer so the outer 22% is not clipped.
        ushort u16Lx = BinaryPrimitives.ReadUInt16LittleEndian(report.Slice(4, 2));
        ushort u16Ly = BinaryPrimitives.ReadUInt16LittleEndian(report.Slice(6, 2));
        ushort u16Rx = BinaryPrimitives.ReadUInt16LittleEndian(report.Slice(8, 2));
        ushort u16Ry = BinaryPrimitives.ReadUInt16LittleEndian(report.Slice(10, 2));

        double normLx = NormalizeSimple16Axis(u16Lx, invert: false);
        double normLy = NormalizeSimple16Axis(u16Ly, invert: true);
        double normRx = NormalizeSimple16Axis(u16Rx, invert: false);
        double normRy = NormalizeSimple16Axis(u16Ry, invert: true);

        ushort rawLx = StickNormalizer.ApplyDeadzoneAndQuantize(normLx, 0.0);
        ushort rawLy = StickNormalizer.ApplyDeadzoneAndQuantize(normLy, 0.0);
        ushort rawRx = StickNormalizer.ApplyDeadzoneAndQuantize(normRx, 0.0);
        ushort rawRy = StickNormalizer.ApplyDeadzoneAndQuantize(normRy, 0.0);

        StickDeadzoneConfig dz = _stickNormalizer.Deadzones;
        ushort lx = StickNormalizer.ApplyDeadzoneAndQuantize(normLx, dz.LeftPercent);
        ushort ly = StickNormalizer.ApplyDeadzoneAndQuantize(normLy, dz.LeftPercent);
        ushort rx = StickNormalizer.ApplyDeadzoneAndQuantize(normRx, dz.RightPercent);
        ushort ry = StickNormalizer.ApplyDeadzoneAndQuantize(normRy, dz.RightPercent);

        ulong seq;
        lock (_gate) seq = ++_sequence;

        state = new ControllerState
        {
            Buttons = b,
            LeftX = lx,
            LeftY = ly,
            RightX = rx,
            RightY = ry,
            RawSticks = new RawStickAxes(rawLx, rawLy, rawRx, rawRy),
            ReceivedTicks = now,
            Sequence = seq
        };
        return true;
    }

    private static double NormalizeSimple16Axis(ushort raw16, bool invert)
    {
        double signed = raw16 < 32768
            ? (raw16 - 32768.0) / 32768.0
            : (raw16 - 32768.0) / 32767.0;
        return Math.Clamp(invert ? -signed : signed, -1.0, 1.0);
    }

    public static (ushort X, ushort Y) Unpack12Pair(ReadOnlySpan<byte> bytes3)
    {
        ushort x = (ushort)Math.Clamp(bytes3[0] | ((bytes3[1] & 0x0F) << 8), 0, ControllerState.AxisMax);
        ushort y = (ushort)Math.Clamp(((bytes3[1] >> 4) & 0x0F) | (bytes3[2] << 4), 0, ControllerState.AxisMax);
        return (x, y);
    }

    private static bool IsPlausibleStickAxis(ushort center, ushort minDelta, ushort maxDelta) =>
        center is >= 900 and <= 3200 &&
        minDelta is >= 400 and <= 2400 &&
        maxDelta is >= 400 and <= 2400;

    private static bool IsAllByte(ReadOnlySpan<byte> span, byte value)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] != value) return false;
        }
        return true;
    }

    private static short SafeNegate(short value) =>
        value == short.MinValue ? short.MaxValue : (short)(-value);

    private static short ClampInt16(int value) =>
        (short)Math.Clamp(value, short.MinValue, short.MaxValue);
}
