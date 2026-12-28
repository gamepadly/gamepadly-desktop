namespace Gamepadly.Desktop.Core.Model;

public readonly record struct StickDeadzoneConfig(
    double LeftPercent = StickDeadzoneConfig.DefaultPercent,
    double RightPercent = StickDeadzoneConfig.DefaultPercent)
{
    public const double DefaultPercent = 0.0;

    public static StickDeadzoneConfig Default => new(DefaultPercent, DefaultPercent);
    public static StickDeadzoneConfig Zero => new(0.0, 0.0);

    public static double ClampPercent(double value) =>
        double.IsFinite(value) ? Math.Clamp(Math.Round(value, 1), 0.0, 20.0) : DefaultPercent;

    public StickDeadzoneConfig Normalize() => new(ClampPercent(LeftPercent), ClampPercent(RightPercent));
}

public readonly record struct SingleStickCalibration(
    ushort CenterX,
    ushort CenterY,
    ushort RangeMinusX,
    ushort RangePlusX,
    ushort RangeMinusY,
    ushort RangePlusY);

public sealed record StickCalibrationProfile(
    ushort CenterLeftX = ControllerState.AxisCenter,
    ushort CenterLeftY = ControllerState.AxisCenter,
    ushort CenterRightX = ControllerState.AxisCenter,
    ushort CenterRightY = ControllerState.AxisCenter,
    ushort RangeLeftMinusX = 1600,
    ushort RangeLeftPlusX = 1600,
    ushort RangeLeftMinusY = 1600,
    ushort RangeLeftPlusY = 1600,
    ushort RangeRightMinusX = 1600,
    ushort RangeRightPlusX = 1600,
    ushort RangeRightMinusY = 1600,
    ushort RangeRightPlusY = 1600,
    bool IsExplicit = false,
    bool? LeftExplicit = null,
    bool? RightExplicit = null)
{
    public bool IsLeftExplicit => LeftExplicit ?? IsExplicit;
    public bool IsRightExplicit => RightExplicit ?? IsExplicit;
    /// <summary>
    /// Decodes a 9-byte packed 12-bit Switch 2 SPI flash analog stick calibration block
    /// (format: centerX, centerY, maxDeltaX, maxDeltaY, minDeltaX, minDeltaY).
    /// Rejects uninitialized flash (0x000 / 0xFFF) or out-of-range values.
    /// </summary>
    public static bool TryParseSwitch2StickCalibration(ReadOnlySpan<byte> data9, out SingleStickCalibration calibration)
    {
        calibration = default;
        if (data9.Length < 9)
        {
            return false;
        }

        ushort centerX = (ushort)(data9[0] | ((data9[1] & 0x0F) << 8));
        ushort centerY = (ushort)((data9[1] >> 4) | (data9[2] << 4));
        ushort plusX = (ushort)(data9[3] | ((data9[4] & 0x0F) << 8));
        ushort plusY = (ushort)((data9[4] >> 4) | (data9[5] << 4));
        ushort minusX = (ushort)(data9[6] | ((data9[7] & 0x0F) << 8));
        ushort minusY = (ushort)((data9[7] >> 4) | (data9[8] << 4));

        if (centerX is < 1200 or > 2900 ||
            centerY is < 1200 or > 2900 ||
            plusX is < 500 or > 2047 ||
            plusY is < 500 or > 2047 ||
            minusX is < 500 or > 2047 ||
            minusY is < 500 or > 2047)
        {
            return false;
        }

        calibration = new SingleStickCalibration(centerX, centerY, minusX, plusX, minusY, plusY);
        return true;
    }

    /// <summary>
    /// Decodes an 11-byte Switch 2 SPI user stick calibration block prefixed with magic bytes 0xB2 0xA1.
    /// </summary>
    public static bool TryParseSwitch2UserStickCalibration(ReadOnlySpan<byte> data11, out SingleStickCalibration calibration)
    {
        calibration = default;
        if (data11.Length < 11 || data11[0] != 0xB2 || data11[1] != 0xA1)
        {
            return false;
        }

        return TryParseSwitch2StickCalibration(data11.Slice(2, 9), out calibration);
    }

    public StickCalibrationProfile WithLeftStick(SingleStickCalibration left, bool isExplicit = true) => this with
    {
        CenterLeftX = left.CenterX,
        CenterLeftY = left.CenterY,
        RangeLeftMinusX = left.RangeMinusX,
        RangeLeftPlusX = left.RangePlusX,
        RangeLeftMinusY = left.RangeMinusY,
        RangeLeftPlusY = left.RangePlusY,
        LeftExplicit = isExplicit,
        RightExplicit = IsRightExplicit,
        IsExplicit = isExplicit || IsRightExplicit
    };

    public StickCalibrationProfile WithRightStick(SingleStickCalibration right, bool isExplicit = true) => this with
    {
        CenterRightX = right.CenterX,
        CenterRightY = right.CenterY,
        RangeRightMinusX = right.RangeMinusX,
        RangeRightPlusX = right.RangePlusX,
        RangeRightMinusY = right.RangeMinusY,
        RangeRightPlusY = right.RangePlusY,
        LeftExplicit = IsLeftExplicit,
        RightExplicit = isExplicit,
        IsExplicit = IsLeftExplicit || isExplicit
    };
}

/// <summary>
/// Normalizes physical 12-bit Switch 2 Pro stick values into full 0..4095 (center 2048) range,
/// supporting automatic center learning on startup and configurable inner deadzone.
/// </summary>
public sealed class StickNormalizer
{
    public const ushort Pro2DefaultDirectionalRange = 1600;
    public const ushort JoyCon2DefaultDirectionalRange = 1200;

    private const int AutoCenterSamplesRequired = 20;
    private const int CenterLearnMaxDelta = 256;

    private readonly object _gate = new();
    private readonly ushort _defaultDirectionalRange;
    private StickDeadzoneConfig _deadzones = StickDeadzoneConfig.Default;
    private StickCalibrationProfile _profile;

    private int _leftAutoSamples;
    private int _rightAutoSamples;
    private int _sumLx, _sumLy, _sumRx, _sumRy;
    private bool _leftCenterLearned;
    private bool _rightCenterLearned;

    public StickNormalizer(ushort defaultDirectionalRange = Pro2DefaultDirectionalRange)
    {
        _defaultDirectionalRange = (ushort)Math.Clamp((int)defaultDirectionalRange, 256, 2047);
        _profile = CreateDefaultProfile(_defaultDirectionalRange);
    }

    private static StickCalibrationProfile CreateDefaultProfile(ushort range) => new(
        RangeLeftMinusX: range,
        RangeLeftPlusX: range,
        RangeLeftMinusY: range,
        RangeLeftPlusY: range,
        RangeRightMinusX: range,
        RangeRightPlusX: range,
        RangeRightMinusY: range,
        RangeRightPlusY: range);

    public StickDeadzoneConfig Deadzones
    {
        get { lock (_gate) return _deadzones; }
        set { lock (_gate) _deadzones = value.Normalize(); }
    }

    public StickCalibrationProfile Profile
    {
        get { lock (_gate) return _profile; }
    }

    public bool AutoCenterLearned
    {
        get { lock (_gate) return _leftCenterLearned && _rightCenterLearned; }
    }

    public bool LeftCenterLearned
    {
        get { lock (_gate) return _leftCenterLearned; }
    }

    public bool RightCenterLearned
    {
        get { lock (_gate) return _rightCenterLearned; }
    }

    public void SetProfile(StickCalibrationProfile profile)
    {
        lock (_gate)
        {
            _profile = profile;
            _leftCenterLearned = profile.IsLeftExplicit;
            _rightCenterLearned = profile.IsRightExplicit;
            _leftAutoSamples = 0;
            _rightAutoSamples = 0;
            _sumLx = _sumLy = _sumRx = _sumRy = 0;
        }
    }

    /// <summary>
    /// Resets center learning while preserving calibrated directional ranges (e.g. factory SPI ranges)
    /// for in-session "Reset Stick Center" adjustments.
    /// </summary>
    public void ResetAutoCenter()
    {
        lock (_gate)
        {
            _leftAutoSamples = 0;
            _rightAutoSamples = 0;
            _sumLx = _sumLy = _sumRx = _sumRy = 0;
            _leftCenterLearned = false;
            _rightCenterLearned = false;
            // Preserve calibrated directional ranges (e.g. factory SPI calibration) while re-learning resting center.
            _profile = _profile with
            {
                CenterLeftX = ControllerState.AxisCenter,
                CenterLeftY = ControllerState.AxisCenter,
                CenterRightX = ControllerState.AxisCenter,
                CenterRightY = ControllerState.AxisCenter,
                IsExplicit = false,
                LeftExplicit = false,
                RightExplicit = false
            };
        }
    }

    /// <summary>
    /// Resets both resting centers and directional ranges back to default baseline for a new physical controller session.
    /// </summary>
    public void ResetToDefaults()
    {
        lock (_gate)
        {
            _leftAutoSamples = 0;
            _rightAutoSamples = 0;
            _sumLx = _sumLy = _sumRx = _sumRy = 0;
            _leftCenterLearned = false;
            _rightCenterLearned = false;
            _profile = CreateDefaultProfile(_defaultDirectionalRange);
        }
    }

    public (ushort Lx, ushort Ly, ushort Rx, ushort Ry) Process(
        ControllerButtons buttons,
        ushort rawLx,
        ushort rawLy,
        ushort rawRx,
        ushort rawRy)
    {
        lock (_gate)
        {
            TryLearnCenter(buttons, rawLx, rawLy, rawRx, rawRy);

            double normLx = NormalizeRawAxis(rawLx, _profile.CenterLeftX, _profile.RangeLeftMinusX, _profile.RangeLeftPlusX);
            double normLy = NormalizeRawAxis(rawLy, _profile.CenterLeftY, _profile.RangeLeftMinusY, _profile.RangeLeftPlusY);
            double normRx = NormalizeRawAxis(rawRx, _profile.CenterRightX, _profile.RangeRightMinusX, _profile.RangeRightPlusX);
            double normRy = NormalizeRawAxis(rawRy, _profile.CenterRightY, _profile.RangeRightMinusY, _profile.RangeRightPlusY);

            var (lx, ly) = ApplyRadialDeadzoneAndQuantize(normLx, normLy, _deadzones.LeftPercent);
            var (rx, ry) = ApplyRadialDeadzoneAndQuantize(normRx, normRy, _deadzones.RightPercent);
            return (lx, ly, rx, ry);
        }
    }

    private void TryLearnCenter(ControllerButtons buttons, ushort lx, ushort ly, ushort rx, ushort ry)
    {
        bool needLeft = !_profile.IsLeftExplicit && !_leftCenterLearned;
        bool needRight = !_profile.IsRightExplicit && !_rightCenterLearned;
        if (!needLeft && !needRight)
        {
            return;
        }

        if (buttons != ControllerButtons.None)
        {
            return;
        }

        if (needLeft &&
            Math.Abs(lx - ControllerState.AxisCenter) <= CenterLearnMaxDelta &&
            Math.Abs(ly - ControllerState.AxisCenter) <= CenterLearnMaxDelta)
        {
            _sumLx += lx;
            _sumLy += ly;
            _leftAutoSamples++;

            if (_leftAutoSamples >= AutoCenterSamplesRequired)
            {
                _profile = _profile with
                {
                    CenterLeftX = (ushort)Math.Round(_sumLx / (double)_leftAutoSamples),
                    CenterLeftY = (ushort)Math.Round(_sumLy / (double)_leftAutoSamples)
                };
                _leftCenterLearned = true;
            }
        }

        if (needRight &&
            Math.Abs(rx - ControllerState.AxisCenter) <= CenterLearnMaxDelta &&
            Math.Abs(ry - ControllerState.AxisCenter) <= CenterLearnMaxDelta)
        {
            _sumRx += rx;
            _sumRy += ry;
            _rightAutoSamples++;

            if (_rightAutoSamples >= AutoCenterSamplesRequired)
            {
                _profile = _profile with
                {
                    CenterRightX = (ushort)Math.Round(_sumRx / (double)_rightAutoSamples),
                    CenterRightY = (ushort)Math.Round(_sumRy / (double)_rightAutoSamples)
                };
                _rightCenterLearned = true;
            }
        }
    }

    /// <summary>
    /// Applies a circular radial inner deadzone (avoiding axial/cardinal snapping) and quantizes
    /// both stick axes to 12-bit Switch coordinates (0..4095, center 2048).
    /// When deadzonePercent is 0, passes normalized coordinates through untouched.
    /// </summary>
    public static (ushort X, ushort Y) ApplyRadialDeadzoneAndQuantize(double normX, double normY, double deadzonePercent)
    {
        double x = Math.Clamp(normX, -1.0, 1.0);
        double y = Math.Clamp(normY, -1.0, 1.0);
        double dz = StickDeadzoneConfig.ClampPercent(deadzonePercent) / 100.0;

        if (dz > 0.0)
        {
            double r = Math.Sqrt(x * x + y * y);
            if (r <= dz)
            {
                x = 0.0;
                y = 0.0;
            }
            else if (r < 1.0)
            {
                double scale = ((r - dz) / (1.0 - dz)) / r;
                x *= scale;
                y *= scale;
            }
            // For r >= 1.0 (outer diagonal gate), scale = 1.0 maintains C0 continuity at r = 1.0
            // without shrinking or inflating hardware diagonal reach.
        }

        return (QuantizeNormalizedAxis(x), QuantizeNormalizedAxis(y));
    }

    public static ushort ApplyDeadzoneAndQuantize(double normalized, double deadzonePercent)
    {
        double clamped = Math.Clamp(normalized, -1.0, 1.0);
        double dz = StickDeadzoneConfig.ClampPercent(deadzonePercent) / 100.0;
        if (dz > 0.0)
        {
            double abs = Math.Abs(clamped);
            if (abs <= dz)
            {
                clamped = 0.0;
            }
            else
            {
                clamped = Math.CopySign(Math.Min(1.0, (abs - dz) / (1.0 - dz)), clamped);
            }
        }

        return QuantizeNormalizedAxis(clamped);
    }

    public static ushort QuantizeNormalizedAxis(double normalized)
    {
        double clamped = Math.Clamp(normalized, -1.0, 1.0);
        int mapped = (int)Math.Round(ControllerState.AxisCenter + clamped * (clamped < 0 ? 2048.0 : 2047.0));
        return (ushort)Math.Clamp(mapped, 0, ControllerState.AxisMax);
    }

    private static double NormalizeRawAxis(ushort raw, ushort center, ushort minusRange, ushort plusRange)
    {
        int delta = raw - center;
        double range = delta < 0 ? Math.Max(256, (int)minusRange) : Math.Max(256, (int)plusRange);
        return Math.Clamp(delta / range, -1.0, 1.0);
    }
}
