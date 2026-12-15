namespace Gamepadly.Desktop.Core.JoyCon2;

/// <summary>
/// Pure-core sub-frame optical mouse motion distributor that smooths ~67Hz BLE optical deltas
/// across high-refresh sub-ticks (~200Hz / 5ms) with exact integer delta conservation and
/// zero stop-inertia (any zero-motion packet, lift-off, or disconnect cancels pending ticks immediately).
/// </summary>
public sealed class OpticalMouseInterpolator
{
    public const double DefaultTickMs = 5.0;
    public const int MaxSubTicksPerReport = 5;

    private readonly object _gate = new();
    private readonly double _tickMs;

    private double _stepX;
    private double _stepY;
    private double _accumX;
    private double _accumY;
    private int _remainX;
    private int _remainY;
    private int _ticksLeft;

    public OpticalMouseInterpolator(double tickMs = DefaultTickMs)
    {
        _tickMs = double.IsFinite(tickMs) && tickMs >= 1.0 ? tickMs : DefaultTickMs;
    }

    public bool HasPendingMotion
    {
        get { lock (_gate) return _ticksLeft > 0 || _remainX != 0 || _remainY != 0; }
    }

    /// <summary>
    /// Feeds a new BLE report's pixel delta and measured report interval.
    /// When (dx, dy) == (0, 0), cancels any remaining ticks immediately to eliminate cursor float/inertia.
    /// When non-zero, outputs any unemitted previous remainder above a small carry threshold via
    /// <paramref name="flushDx"/>/<paramref name="flushDy"/> so fast flicks never drop pixels even under coarse OS timers,
    /// then distributes the new delta evenly across sub-ticks while conserving exact total pixels.
    /// </summary>
    public void EnqueueReport(int dx, int dy, double reportIntervalMs, out int flushDx, out int flushDy)
    {
        lock (_gate)
        {
            flushDx = 0;
            flushDy = 0;

            if (dx == 0 && dy == 0)
            {
                ClearLocked();
                return;
            }

            // If previous ticks did not finish draining (e.g. coarse 15.6ms OS timer during a fast flick),
            // emit the excess remainder immediately while carrying at most +/-4px smoothly into the new segment.
            int carryX = Math.Clamp(_remainX, -4, 4);
            int carryY = Math.Clamp(_remainY, -4, 4);
            flushDx = _remainX - carryX;
            flushDy = _remainY - carryY;

            int totalX = dx + carryX;
            int totalY = dy + carryY;

            double safeInterval = double.IsFinite(reportIntervalMs) ? Math.Clamp(reportIntervalMs, _tickMs, 30.0) : 15.0;
            int desiredTicks = Math.Clamp((int)Math.Round(safeInterval / _tickMs), 1, MaxSubTicksPerReport);

            // Never use more ticks than total pixel travel so micro-moves stay crisp and responsive.
            int maxTravel = Math.Max(Math.Abs(totalX), Math.Abs(totalY));
            int ticks = Math.Clamp(desiredTicks, 1, Math.Max(1, maxTravel));

            _remainX = totalX;
            _remainY = totalY;
            _ticksLeft = ticks;
            _stepX = totalX / (double)ticks;
            _stepY = totalY / (double)ticks;
            _accumX = 0.0;
            _accumY = 0.0;
        }
    }

    public void EnqueueReport(int dx, int dy, double reportIntervalMs = 15.0) =>
        EnqueueReport(dx, dy, reportIntervalMs, out _, out _);

    /// <summary>
    /// Advances one interpolation tick and outputs the integer relative delta to inject.
    /// On the final tick, emits the exact remaining integer balance so sum(steps) == total delta.
    /// </summary>
    public bool TryStep(out int dx, out int dy)
    {
        lock (_gate)
        {
            if (_ticksLeft <= 0)
            {
                dx = 0;
                dy = 0;
                return false;
            }

            if (_ticksLeft == 1)
            {
                dx = _remainX;
                dy = _remainY;
                ClearLocked();
                return dx != 0 || dy != 0;
            }

            _accumX += _stepX;
            _accumY += _stepY;

            int emitX = (int)Math.Truncate(_accumX);
            int emitY = (int)Math.Truncate(_accumY);

            // Guard against overshooting remain in either direction
            if (Math.Abs(emitX) > Math.Abs(_remainX)) emitX = _remainX;
            if (Math.Abs(emitY) > Math.Abs(_remainY)) emitY = _remainY;

            _accumX -= emitX;
            _accumY -= emitY;
            _remainX -= emitX;
            _remainY -= emitY;
            _ticksLeft--;

            dx = emitX;
            dy = emitY;
            return dx != 0 || dy != 0;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            ClearLocked();
        }
    }

    private void ClearLocked()
    {
        _stepX = 0.0;
        _stepY = 0.0;
        _accumX = 0.0;
        _accumY = 0.0;
        _remainX = 0;
        _remainY = 0;
        _ticksLeft = 0;
    }
}
