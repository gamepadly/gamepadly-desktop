namespace Gamepadly.Desktop.Core.Model;

public readonly record struct StickDeadzoneConfig(double LeftPercent = 4.0, double RightPercent = 4.0)
{
    public static StickDeadzoneConfig Default => new(4.0, 4.0);
    public static StickDeadzoneConfig Zero => new(0.0, 0.0);

    public static double ClampPercent(double value) =>
        double.IsFinite(value) ? Math.Clamp(Math.Round(value, 1), 0.0, 20.0) : 4.0;

    public StickDeadzoneConfig Normalize() => new(ClampPercent(LeftPercent), ClampPercent(RightPercent));
}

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
    bool IsExplicit = false);

/// <summary>
/// Normalizes physical 12-bit Switch 2 Pro stick values into full 0..4095 (center 2048) range,
/// supporting automatic center learning on startup and configurable inner deadzone.
/// </summary>
public sealed class StickNormalizer
{
    private const int AutoCenterSamplesRequired = 20;
    private const int CenterLearnMaxDelta = 256;
    private const ushort DefaultDirectionalRange = 1600;

    private readonly object _gate = new();
    private StickDeadzoneConfig _deadzones = StickDeadzoneConfig.Default;
    private StickCalibrationProfile _profile = new();

    private int _autoSamples;
    private int _sumLx, _sumLy, _sumRx, _sumRy;
    private bool _autoCenterLearned;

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
        get { lock (_gate) return _autoCenterLearned; }
    }

    public void SetProfile(StickCalibrationProfile profile)
    {
        lock (_gate)
        {
            _profile = profile;
            _autoCenterLearned = profile.IsExplicit;
            _autoSamples = 0;
            _sumLx = _sumLy = _sumRx = _sumRy = 0;
        }
    }

    public void ResetAutoCenter()
    {
        lock (_gate)
        {
            _autoSamples = 0;
            _sumLx = _sumLy = _sumRx = _sumRy = 0;
            _autoCenterLearned = false;
            _profile = new StickCalibrationProfile();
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

            ushort lx = NormalizeAxis(rawLx, _profile.CenterLeftX, _profile.RangeLeftMinusX, _profile.RangeLeftPlusX, _deadzones.LeftPercent);
            ushort ly = NormalizeAxis(rawLy, _profile.CenterLeftY, _profile.RangeLeftMinusY, _profile.RangeLeftPlusY, _deadzones.LeftPercent);
            ushort rx = NormalizeAxis(rawRx, _profile.CenterRightX, _profile.RangeRightMinusX, _profile.RangeRightPlusX, _deadzones.RightPercent);
            ushort ry = NormalizeAxis(rawRy, _profile.CenterRightY, _profile.RangeRightMinusY, _profile.RangeRightPlusY, _deadzones.RightPercent);
            return (lx, ly, rx, ry);
        }
    }

    private void TryLearnCenter(ControllerButtons buttons, ushort lx, ushort ly, ushort rx, ushort ry)
    {
        if (_profile.IsExplicit || _autoCenterLearned)
        {
            return;
        }

        if (buttons != ControllerButtons.None)
        {
            return;
        }

        if (Math.Abs(lx - ControllerState.AxisCenter) > CenterLearnMaxDelta ||
            Math.Abs(ly - ControllerState.AxisCenter) > CenterLearnMaxDelta ||
            Math.Abs(rx - ControllerState.AxisCenter) > CenterLearnMaxDelta ||
            Math.Abs(ry - ControllerState.AxisCenter) > CenterLearnMaxDelta)
        {
            return;
        }

        _sumLx += lx;
        _sumLy += ly;
        _sumRx += rx;
        _sumRy += ry;
        _autoSamples++;

        if (_autoSamples >= AutoCenterSamplesRequired)
        {
            _profile = _profile with
            {
                CenterLeftX = (ushort)Math.Round(_sumLx / (double)_autoSamples),
                CenterLeftY = (ushort)Math.Round(_sumLy / (double)_autoSamples),
                CenterRightX = (ushort)Math.Round(_sumRx / (double)_autoSamples),
                CenterRightY = (ushort)Math.Round(_sumRy / (double)_autoSamples),
                RangeLeftMinusX = DefaultDirectionalRange,
                RangeLeftPlusX = DefaultDirectionalRange,
                RangeLeftMinusY = DefaultDirectionalRange,
                RangeLeftPlusY = DefaultDirectionalRange,
                RangeRightMinusX = DefaultDirectionalRange,
                RangeRightPlusX = DefaultDirectionalRange,
                RangeRightMinusY = DefaultDirectionalRange,
                RangeRightPlusY = DefaultDirectionalRange
            };
            _autoCenterLearned = true;
        }
    }

    private static ushort NormalizeAxis(ushort raw, ushort center, ushort minusRange, ushort plusRange, double deadzonePercent)
    {
        int delta = raw - center;
        double range = delta < 0 ? Math.Max(256, (int)minusRange) : Math.Max(256, (int)plusRange);
        double normalized = Math.Clamp(delta / range, -1.0, 1.0);

        double dz = deadzonePercent / 100.0;
        if (dz > 0.0)
        {
            double abs = Math.Abs(normalized);
            if (abs <= dz)
            {
                normalized = 0.0;
            }
            else
            {
                normalized = Math.CopySign(Math.Min(1.0, (abs - dz) / (1.0 - dz)), normalized);
            }
        }

        int mapped = (int)Math.Round(ControllerState.AxisCenter + normalized * (normalized < 0 ? 2048.0 : 2047.0));
        return (ushort)Math.Clamp(mapped, 0, ControllerState.AxisMax);
    }
}
