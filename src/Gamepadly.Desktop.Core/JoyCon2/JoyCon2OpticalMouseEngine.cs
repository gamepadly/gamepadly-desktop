using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;

namespace Gamepadly.Desktop.Core.JoyCon2;

/// <summary>
/// Pure-core Joy-Con 2 optical mouse decoder with double-locked surface proximity + magnetic-rail gravity gating.
/// Prevents accidental cursor movement when fingers touch the sensor while holding the controller as a gamepad,
/// handles 16-bit cumulative counter wraparound cleanly, and guarantees button-up release on lift-off or disconnect.
/// </summary>
public sealed class JoyCon2OpticalMouseEngine
{
    public const double MinSensitivity = 0.3;
    public const double MaxSensitivity = 3.0;
    public const double DefaultSensitivity = 1.0;

    // Hardware-verified Joy-Con 2 optical thresholds:
    // On desk: dist ~125-180, rail gravity: Left AccelX ~ -4100, Right AccelX ~ +4100 (4096 LSB = 1g).
    // In air / hand: dist ~400-3230, face-up AccelZ ~ +4050 & AccelX ~ 0.
    public const ushort EnterSurfaceMaxDistance = 350;
    public const ushort ExitSurfaceMaxDistance = 520;
    public const short EnterRailGravityMinAbs = 2600;
    public const short ExitRailGravityMinAbs = 1900;

    // Measured native CPI: ~13 raw counts per standard Windows pixel at 1.0x sensitivity.
    // Raw sensor noise of +/-2 counts (~0.15px) is suppressed so a resting hand never jitters the cursor.
    private const double BaseRawCountsPerPixel = 13.0;
    private const int RawMicroJitterDeadzone = 2;
    private const int MaxPlausibleSingleFrameDelta = 2800;

    // Smooth vertical scroll wheel parameters (120 = 1 standard Windows detent; 40 = 1/3 smooth step).
    private const double ScrollStickDeadzone = 0.28;
    private const double WheelUnitsPerMsAtFullTilt = 14.0 / 15.0;
    private const double MaxScrollIntervalMs = 30.0;
    private const int WheelEmitQuantum = 40;

    private readonly object _gate = new();
    private readonly SideTracker _left = new();
    private readonly SideTracker _right = new();

    private bool _enabled = true;
    private double _sensitivity = DefaultSensitivity;
    private OpticalMouseButtons _effectiveHeldButtons;

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
        set { lock (_gate) _enabled = value; }
    }

    public double Sensitivity
    {
        get { lock (_gate) return _sensitivity; }
        set { lock (_gate) _sensitivity = SanitizeSensitivity(value); }
    }

    public bool IsAnySideActiveOnSurface
    {
        get { lock (_gate) return _enabled && (_left.OnSurface || _right.OnSurface); }
    }

    public bool IsSideActiveOnSurface(JoyCon2Side side)
    {
        lock (_gate)
        {
            return _enabled && (side == JoyCon2Side.Left ? _left.OnSurface : _right.OnSurface);
        }
    }

    public static double SanitizeSensitivity(double value) =>
        double.IsFinite(value) ? Math.Clamp(Math.Round(value, 2), MinSensitivity, MaxSensitivity) : DefaultSensitivity;

    public OpticalMouseOutput ProcessFrame(JoyCon2SideFrame frame)
    {
        lock (_gate)
        {
            SideTracker tracker = frame.Side == JoyCon2Side.Left ? _left : _right;
            if (!_enabled || !frame.Optical.Valid)
            {
                return DeactivateTrackerLocked(tracker);
            }

            bool railPostureEnter = frame.ImuValid && IsRailGravityAligned(frame.Side, frame.Imu.AccelX, EnterRailGravityMinAbs);
            bool railPostureStay = frame.ImuValid && IsRailGravityAligned(frame.Side, frame.Imu.AccelX, ExitRailGravityMinAbs);

            bool distancePositive = frame.Optical.Distance > 0;
            bool shouldBeActive = tracker.OnSurface
                ? distancePositive && frame.Optical.Distance <= ExitSurfaceMaxDistance && railPostureStay
                : distancePositive && frame.Optical.Distance <= EnterSurfaceMaxDistance && railPostureEnter;

            if (!shouldBeActive)
            {
                return DeactivateTrackerLocked(tracker);
            }

            int emitDx = 0;
            int emitDy = 0;
            bool hasRawMotion = false;

            if (!tracker.OnSurface)
            {
                // First frame touching down: seed reference counters without emitting a jump delta.
                tracker.OnSurface = true;
                tracker.LastReportTicks = frame.ReceivedTicks;
                tracker.AnchorX = frame.Optical.RawX;
                tracker.AnchorY = frame.Optical.RawY;
                tracker.AccumX = 0.0;
                tracker.AccumY = 0.0;
                tracker.AccumWheel = 0.0;
            }
            else
            {
                int rawDx = ReadMotion(ref tracker.AnchorX, frame.Optical.RawX);
                int rawDy = ReadMotion(ref tracker.AnchorY, frame.Optical.RawY);

                if (Math.Abs(rawDx) <= MaxPlausibleSingleFrameDelta &&
                    Math.Abs(rawDy) <= MaxPlausibleSingleFrameDelta &&
                    (rawDx != 0 || rawDy != 0))
                {
                    hasRawMotion = true;
                    double scale = _sensitivity / BaseRawCountsPerPixel;
                    tracker.AccumX += rawDx * scale;
                    tracker.AccumY += rawDy * scale;

                    emitDx = (int)Math.Truncate(tracker.AccumX);
                    emitDy = (int)Math.Truncate(tracker.AccumY);
                    tracker.AccumX -= emitDx;
                    tracker.AccumY -= emitDy;
                }
            }

            // Mouse click buttons while on surface: L/R = Left Click, ZL/ZR = Right Click, Stick Click = Middle Click.
            tracker.HeldButtons = ReadMouseButtons(frame.Side, frame.Buttons);
            var (pressed, released) = RecomputeEffectiveButtonsLocked();

            // Integrate each side's elapsed time, including when the radio switches intervals.
            // Keep the baseline current at rest and bound any catch-up after a delayed notification.
            long now = Math.Max(frame.ReceivedTicks, tracker.LastReportTicks);
            double elapsedMs = Stopwatch.GetElapsedTime(tracker.LastReportTicks, now).TotalMilliseconds;
            tracker.LastReportTicks = now;
            int wheelDelta = 0;
            double stickYNorm = (frame.StickY - ControllerState.AxisCenter) / 2048.0;
            double absY = Math.Abs(stickYNorm);
            if (absY > ScrollStickDeadzone)
            {
                double effective = (absY - ScrollStickDeadzone) / (1.0 - ScrollStickDeadzone);
                double units = effective * WheelUnitsPerMsAtFullTilt * Math.Min(elapsedMs, MaxScrollIntervalMs);
                tracker.AccumWheel += Math.CopySign(units, stickYNorm);
                if (Math.Abs(tracker.AccumWheel) >= WheelEmitQuantum)
                {
                    int steps = (int)Math.Truncate(tracker.AccumWheel / WheelEmitQuantum);
                    wheelDelta = steps * WheelEmitQuantum;
                    tracker.AccumWheel -= wheelDelta;
                }
            }
            else
            {
                tracker.AccumWheel = 0.0;
            }

            return new OpticalMouseOutput(
                DeltaX: emitDx,
                DeltaY: emitDy,
                WheelDelta: wheelDelta,
                PressedButtons: pressed,
                ReleasedButtons: released,
                IsSideActiveOnSurface: true,
                HasRawMotion: hasRawMotion);
        }
    }

    /// <summary>
    /// Releases any held mouse buttons and clears surface state for a single Joy-Con 2 side (e.g. on disconnect).
    /// </summary>
    public OpticalMouseOutput ReleaseSide(JoyCon2Side side)
    {
        lock (_gate)
        {
            return DeactivateTrackerLocked(side == JoyCon2Side.Left ? _left : _right);
        }
    }

    /// <summary>
    /// Releases all held mouse buttons and clears surface state for both sides (e.g. when toggled off or shutting down).
    /// </summary>
    public OpticalMouseOutput ReleaseAll()
    {
        lock (_gate)
        {
            ClearTrackerLocked(_left);
            ClearTrackerLocked(_right);
            var (_, released) = RecomputeEffectiveButtonsLocked();
            return new OpticalMouseOutput(
                DeltaX: 0,
                DeltaY: 0,
                WheelDelta: 0,
                PressedButtons: OpticalMouseButtons.None,
                ReleasedButtons: released,
                IsSideActiveOnSurface: false);
        }
    }

    private OpticalMouseOutput DeactivateTrackerLocked(SideTracker tracker)
    {
        ClearTrackerLocked(tracker);
        var (_, released) = RecomputeEffectiveButtonsLocked();
        return new OpticalMouseOutput(
            DeltaX: 0,
            DeltaY: 0,
            WheelDelta: 0,
            PressedButtons: OpticalMouseButtons.None,
            ReleasedButtons: released,
            IsSideActiveOnSurface: false);
    }

    private static void ClearTrackerLocked(SideTracker tracker)
    {
        tracker.OnSurface = false;
        tracker.HeldButtons = OpticalMouseButtons.None;
        tracker.AccumX = 0.0;
        tracker.AccumY = 0.0;
        tracker.AccumWheel = 0.0;
    }

    private (OpticalMouseButtons Pressed, OpticalMouseButtons Released) RecomputeEffectiveButtonsLocked()
    {
        OpticalMouseButtons combined = _left.HeldButtons | _right.HeldButtons;
        OpticalMouseButtons pressed = combined & ~_effectiveHeldButtons;
        OpticalMouseButtons released = _effectiveHeldButtons & ~combined;
        _effectiveHeldButtons = combined;
        return (pressed, released);
    }

    private static int ReadMotion(ref short anchor, short position)
    {
        // Each cumulative counter can wrap. Keep its anchor through small oscillations so
        // consecutive 1-2 count movements still cross the noise threshold at high rates.
        int delta = unchecked((short)(position - anchor));
        if (Math.Abs(delta) <= RawMicroJitterDeadzone) return 0;
        anchor = position;
        return delta;
    }

    private static bool IsRailGravityAligned(JoyCon2Side side, short accelX, short minAbsGravity) =>
        side == JoyCon2Side.Left
            ? accelX <= -minAbsGravity
            : accelX >= minAbsGravity;

    private static OpticalMouseButtons ReadMouseButtons(JoyCon2Side side, ControllerButtons buttons)
    {
        OpticalMouseButtons m = OpticalMouseButtons.None;
        if (side == JoyCon2Side.Left)
        {
            if ((buttons & ControllerButtons.L) != 0) m |= OpticalMouseButtons.Left;
            if ((buttons & ControllerButtons.ZL) != 0) m |= OpticalMouseButtons.Right;
            if ((buttons & ControllerButtons.LeftStick) != 0) m |= OpticalMouseButtons.Middle;
        }
        else
        {
            if ((buttons & ControllerButtons.R) != 0) m |= OpticalMouseButtons.Left;
            if ((buttons & ControllerButtons.ZR) != 0) m |= OpticalMouseButtons.Right;
            if ((buttons & ControllerButtons.RightStick) != 0) m |= OpticalMouseButtons.Middle;
        }
        return m;
    }

    private sealed class SideTracker
    {
        public bool OnSurface;
        public long LastReportTicks;
        public short AnchorX;
        public short AnchorY;
        public double AccumX;
        public double AccumY;
        public double AccumWheel;
        public OpticalMouseButtons HeldButtons;
    }
}
