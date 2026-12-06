using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;

namespace Gamepadly.Desktop.Core.Pro2;

/// <summary>
/// Estimates 3-axis gyroscope resting zero-offset during an idle stationary window (2 seconds)
/// without modifying accelerometer readings or applying any gameplay gyro deadzone.
/// </summary>
public sealed class Pro2GyroCalibration
{
    private const int MinGravityRaw = 3600;       // ~0.88g at 4096 LSB/g
    private const int MaxGravityRaw = 4600;       // ~1.12g at 4096 LSB/g
    private const int MaxStillGyroMagnitude = 25; // raw LSB ceiling for resting sensor noise
    private const int MaxGyroSpan = 14;
    private const int MaxAccelSpan = 56;
    private const int MinSampleCount = 100;
    private const double RequiredStillSeconds = 2.0;
    private const double MaxSampleGapSeconds = 0.2;

    private readonly object _gate = new();
    private int _sampleCount;
    private long _windowStartTicks;
    private long _lastSampleTicks;

    private double _sumGx, _sumGy, _sumGz;
    private short _minGx, _maxGx, _minGy, _maxGy, _minGz, _maxGz;
    private short _minAx, _maxAx, _minAy, _maxAy, _minAz, _maxAz;

    private double _offsetX, _offsetY, _offsetZ;
    private bool _isCalibrated;

    public bool IsCalibrated { get { lock (_gate) return _isCalibrated; } }
    public (double X, double Y, double Z) Bias { get { lock (_gate) return (_offsetX, _offsetY, _offsetZ); } }

    public void Reset()
    {
        lock (_gate)
        {
            _isCalibrated = false;
            _offsetX = _offsetY = _offsetZ = 0;
            ClearWindowLocked();
        }
    }

    public ImuSample Apply(ControllerState state, ImuSample sample, long nowTicks)
    {
        lock (_gate)
        {
            if (!_isCalibrated)
            {
                AccumulateStationarySampleLocked(state, sample, nowTicks);
            }

            if (!_isCalibrated)
            {
                return sample;
            }

            return sample with
            {
                GyroX = ClampToInt16(sample.GyroX - _offsetX),
                GyroY = ClampToInt16(sample.GyroY - _offsetY),
                GyroZ = ClampToInt16(sample.GyroZ - _offsetZ)
            };
        }
    }

    private void AccumulateStationarySampleLocked(ControllerState state, ImuSample s, long nowTicks)
    {
        if (!IsControllerResting(state, s))
        {
            ClearWindowLocked();
            return;
        }

        if (_sampleCount > 0)
        {
            if (nowTicks <= _lastSampleTicks) return;
            if (Stopwatch.GetElapsedTime(_lastSampleTicks, nowTicks).TotalSeconds > MaxSampleGapSeconds)
            {
                ClearWindowLocked();
            }
        }

        if (_sampleCount == 0)
        {
            _windowStartTicks = nowTicks;
            _minGx = _maxGx = s.GyroX;
            _minGy = _maxGy = s.GyroY;
            _minGz = _maxGz = s.GyroZ;
            _minAx = _maxAx = s.AccelX;
            _minAy = _maxAy = s.AccelY;
            _minAz = _maxAz = s.AccelZ;
        }
        else
        {
            UpdateBounds(s.GyroX, ref _minGx, ref _maxGx);
            UpdateBounds(s.GyroY, ref _minGy, ref _maxGy);
            UpdateBounds(s.GyroZ, ref _minGz, ref _maxGz);
            UpdateBounds(s.AccelX, ref _minAx, ref _maxAx);
            UpdateBounds(s.AccelY, ref _minAy, ref _maxAy);
            UpdateBounds(s.AccelZ, ref _minAz, ref _maxAz);
        }

        if ((_maxGx - _minGx) > MaxGyroSpan ||
            (_maxGy - _minGy) > MaxGyroSpan ||
            (_maxGz - _minGz) > MaxGyroSpan ||
            (_maxAx - _minAx) > MaxAccelSpan ||
            (_maxAy - _minAy) > MaxAccelSpan ||
            (_maxAz - _minAz) > MaxAccelSpan)
        {
            ClearWindowLocked();
            return;
        }

        _sumGx += s.GyroX;
        _sumGy += s.GyroY;
        _sumGz += s.GyroZ;
        _lastSampleTicks = nowTicks;
        _sampleCount++;

        double elapsed = Stopwatch.GetElapsedTime(_windowStartTicks, _lastSampleTicks).TotalSeconds;
        if (_sampleCount >= MinSampleCount && elapsed >= RequiredStillSeconds)
        {
            _offsetX = _sumGx / _sampleCount;
            _offsetY = _sumGy / _sampleCount;
            _offsetZ = _sumGz / _sampleCount;
            _isCalibrated = true;
            ClearWindowLocked();
        }
    }

    private static bool IsControllerResting(ControllerState state, ImuSample s)
    {
        if (state.Buttons != ControllerButtons.None) return false;
        if (Math.Abs(state.LeftX - ControllerState.AxisCenter) > 128 ||
            Math.Abs(state.LeftY - ControllerState.AxisCenter) > 128 ||
            Math.Abs(state.RightX - ControllerState.AxisCenter) > 128 ||
            Math.Abs(state.RightY - ControllerState.AxisCenter) > 128)
        {
            return false;
        }

        if (Math.Abs(s.GyroX) > MaxStillGyroMagnitude ||
            Math.Abs(s.GyroY) > MaxStillGyroMagnitude ||
            Math.Abs(s.GyroZ) > MaxStillGyroMagnitude)
        {
            return false;
        }

        double accelNorm = Math.Sqrt((double)s.AccelX * s.AccelX + (double)s.AccelY * s.AccelY + (double)s.AccelZ * s.AccelZ);
        return accelNorm >= MinGravityRaw && accelNorm <= MaxGravityRaw;
    }

    private void ClearWindowLocked()
    {
        _sampleCount = 0;
        _windowStartTicks = 0;
        _lastSampleTicks = 0;
        _sumGx = _sumGy = _sumGz = 0;
    }

    private static void UpdateBounds(short value, ref short min, ref short max)
    {
        if (value < min) min = value;
        if (value > max) max = value;
    }

    private static short ClampToInt16(double value) =>
        (short)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), short.MinValue, short.MaxValue);
}
