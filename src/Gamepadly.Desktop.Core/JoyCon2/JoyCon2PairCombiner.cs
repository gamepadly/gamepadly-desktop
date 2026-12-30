using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;

namespace Gamepadly.Desktop.Core.JoyCon2;

/// <summary>
/// Thread-safe state combiner that merges Left (057E:2067) and Right (057E:2066) Joy-Con 2 frames
/// into a single <see cref="ControllerState"/> for Switch 2 Pro, Switch Pro or Xbox 360 output.
/// Supports both paired (L + R) mode and single-side horizontal (sideways) mode with +/-90 deg stick rotation.
/// </summary>
public sealed class JoyCon2PairCombiner
{
    private const ControllerButtons LeftMouseActionButtons =
        ControllerButtons.L | ControllerButtons.ZL | ControllerButtons.LeftStick;

    private const ControllerButtons RightMouseActionButtons =
        ControllerButtons.R | ControllerButtons.ZR | ControllerButtons.RightStick;

    private readonly object _gate = new();

    private bool _leftConnected;
    private bool _rightConnected;
    private JoyCon2SideFrame _leftFrame;
    private JoyCon2SideFrame _rightFrame;
    private bool _hasLeftFrame;
    private bool _hasRightFrame;
    private bool _leftMouseSuppressed;
    private bool _rightMouseSuppressed;
    private bool _singleSideHorizontalMode = true;
    private VirtualOutputProfile _outputProfile = VirtualOutputProfile.SwitchPro1;
    private ulong _sequence;

    public bool SingleSideHorizontalMode
    {
        get { lock (_gate) return _singleSideHorizontalMode; }
        set { lock (_gate) _singleSideHorizontalMode = value; }
    }

    public bool LeftConnected { get { lock (_gate) return _leftConnected; } }
    public bool RightConnected { get { lock (_gate) return _rightConnected; } }

    private bool UseSideways => !_outputProfile.IsSplit() && _singleSideHorizontalMode && (_leftConnected ^ _rightConnected);

    public bool IsSingleSideHorizontalActive { get { lock (_gate) return UseSideways; } }

    public ControllerState SetOutputProfile(VirtualOutputProfile profile)
    {
        lock (_gate)
        {
            _outputProfile = profile;
            return BuildCombinedLocked(Stopwatch.GetTimestamp());
        }
    }

    public BatteryInfo? LeftBattery
    {
        get { lock (_gate) return _leftConnected && _hasLeftFrame ? _leftFrame.Battery : null; }
    }

    public BatteryInfo? RightBattery
    {
        get { lock (_gate) return _rightConnected && _hasRightFrame ? _rightFrame.Battery : null; }
    }

    public ControllerState SetSideConnected(JoyCon2Side side, bool connected)
    {
        lock (_gate)
        {
            if (side == JoyCon2Side.Left)
            {
                _leftConnected = connected;
                if (!connected)
                {
                    _hasLeftFrame = false;
                    _leftFrame = default;
                    _leftMouseSuppressed = false;
                }
            }
            else
            {
                _rightConnected = connected;
                if (!connected)
                {
                    _hasRightFrame = false;
                    _rightFrame = default;
                    _rightMouseSuppressed = false;
                }
            }

            return BuildCombinedLocked(Stopwatch.GetTimestamp());
        }
    }

    public ControllerState UpdateSideFrame(JoyCon2SideFrame frame, bool suppressMouseActionButtons = false)
    {
        lock (_gate)
        {
            if (frame.Side == JoyCon2Side.Left)
            {
                _leftConnected = true;
                _leftFrame = frame;
                _hasLeftFrame = true;
                _leftMouseSuppressed = suppressMouseActionButtons;
            }
            else
            {
                _rightConnected = true;
                _rightFrame = frame;
                _hasRightFrame = true;
                _rightMouseSuppressed = suppressMouseActionButtons;
            }

            return BuildCombinedLocked(frame.ReceivedTicks);
        }
    }

    public ControllerState GetCurrentCombinedState()
    {
        lock (_gate)
        {
            return BuildCombinedLocked(Stopwatch.GetTimestamp());
        }
    }

    /// <summary>Preserve the vertical single-side controls and IMU regardless of companion presence.</summary>
    public static ControllerState BuildSideState(JoyCon2SideFrame frame, bool suppressMouseActionButtons)
    {
        bool right = frame.Side == JoyCon2Side.Right;
        var suppressed = right ? RightMouseActionButtons : LeftMouseActionButtons;
        ushort center = ControllerState.AxisCenter;
        return new ControllerState
        {
            Buttons = suppressMouseActionButtons ? frame.Buttons & ~suppressed : frame.Buttons,
            LeftX = right || suppressMouseActionButtons ? center : frame.StickX,
            LeftY = right || suppressMouseActionButtons ? center : frame.StickY,
            RightX = !right || suppressMouseActionButtons ? center : frame.StickX,
            RightY = !right || suppressMouseActionButtons ? center : frame.StickY,
            RawSticks = right ? new(center, center, frame.RawStickX, frame.RawStickY)
                              : new(frame.RawStickX, frame.RawStickY, center, center),
            ImuValid = frame.ImuValid,
            Imu = frame.Imu,
            MotionTimestampUs = frame.MotionTimestampUs,
            Optical = frame.Optical,
            Battery = frame.Battery,
            ReceivedTicks = frame.ReceivedTicks
        };
    }

    private ControllerState BuildCombinedLocked(long nowTicks)
    {
        ulong seq = ++_sequence;

        if (UseSideways)
        {
            if (_leftConnected && _hasLeftFrame)
            {
                return BuildLeftSideways(_leftFrame, _leftMouseSuppressed, seq);
            }

            if (_rightConnected && _hasRightFrame)
            {
                return BuildRightSideways(_rightFrame, _rightMouseSuppressed, seq);
            }
        }

        ControllerButtons buttons = ControllerButtons.None;
        ushort lx = ControllerState.AxisCenter;
        ushort ly = ControllerState.AxisCenter;
        ushort rx = ControllerState.AxisCenter;
        ushort ry = ControllerState.AxisCenter;
        ushort rawLx = ControllerState.AxisCenter;
        ushort rawLy = ControllerState.AxisCenter;
        ushort rawRx = ControllerState.AxisCenter;
        ushort rawRy = ControllerState.AxisCenter;

        if (_leftConnected && _hasLeftFrame)
        {
            ControllerButtons leftButtons = _leftMouseSuppressed
                ? _leftFrame.Buttons & ~LeftMouseActionButtons
                : _leftFrame.Buttons;
            buttons |= leftButtons;
            if (!_leftMouseSuppressed)
            {
                lx = _leftFrame.StickX;
                ly = _leftFrame.StickY;
            }
            rawLx = _leftFrame.RawStickX;
            rawLy = _leftFrame.RawStickY;
        }

        if (_rightConnected && _hasRightFrame)
        {
            ControllerButtons rightButtons = _rightMouseSuppressed
                ? _rightFrame.Buttons & ~RightMouseActionButtons
                : _rightFrame.Buttons;
            buttons |= rightButtons;
            if (!_rightMouseSuppressed)
            {
                rx = _rightFrame.StickX;
                ry = _rightFrame.StickY;
            }
            rawRx = _rightFrame.RawStickX;
            rawRy = _rightFrame.RawStickY;
        }

        // Prefer Right Joy-Con 2 IMU when paired (matches Nintendo Switch console convention),
        // seamlessly falling back to Left Joy-Con 2 if Right is unavailable or invalid.
        bool imuValid = false;
        ImuSample imu = default;
        uint motionTsUs = 0;
        if (_rightConnected && _hasRightFrame && _rightFrame.ImuValid)
        {
            imuValid = true;
            imu = _rightFrame.Imu;
            motionTsUs = _rightFrame.MotionTimestampUs;
        }
        else if (_leftConnected && _hasLeftFrame && _leftFrame.ImuValid)
        {
            imuValid = true;
            imu = _leftFrame.Imu;
            motionTsUs = _leftFrame.MotionTimestampUs;
        }

        BatteryInfo combinedBattery = CombineBattery(
            _leftConnected && _hasLeftFrame ? _leftFrame.Battery : null,
            _rightConnected && _hasRightFrame ? _rightFrame.Battery : null);

        return new ControllerState
        {
            Buttons = buttons,
            LeftX = lx,
            LeftY = ly,
            RightX = rx,
            RightY = ry,
            RawSticks = new RawStickAxes(rawLx, rawLy, rawRx, rawRy),
            ImuValid = imuValid,
            Imu = imu,
            MotionTimestampUs = motionTsUs,
            Battery = combinedBattery,
            ReceivedTicks = nowTicks,
            Sequence = seq
        };
    }

    private static ControllerState BuildLeftSideways(JoyCon2SideFrame f, bool mouseSuppressed, ulong seq)
    {
        // Holding Left Joy-Con 2 horizontally (magnetic rail on top, 90 deg CCW):
        // Physical +X (toward rail) -> sideways +Y (Up)
        // Physical +Y (toward L/ZL) -> sideways -X (Left)
        ushort sideX = mouseSuppressed ? ControllerState.AxisCenter : InvertAxis(f.StickY);
        ushort sideY = mouseSuppressed ? ControllerState.AxisCenter : f.StickX;

        ControllerButtons src = mouseSuppressed ? f.Buttons & ~LeftMouseActionButtons : f.Buttons;
        ControllerButtons mapped = ControllerButtons.None;

        if ((src & ControllerButtons.DPadRight) != 0) mapped |= ControllerButtons.X; // North
        if ((src & ControllerButtons.DPadDown) != 0) mapped |= ControllerButtons.A;  // East
        if ((src & ControllerButtons.DPadLeft) != 0) mapped |= ControllerButtons.B;  // South
        if ((src & ControllerButtons.DPadUp) != 0) mapped |= ControllerButtons.Y;    // West

        if ((src & ControllerButtons.LeftSL) != 0) mapped |= ControllerButtons.L;
        if ((src & ControllerButtons.LeftSR) != 0) mapped |= ControllerButtons.R;
        if ((src & ControllerButtons.L) != 0) mapped |= ControllerButtons.ZL;
        if ((src & ControllerButtons.ZL) != 0) mapped |= ControllerButtons.ZR;

        if ((src & ControllerButtons.Minus) != 0) mapped |= ControllerButtons.Plus;
        if ((src & ControllerButtons.Capture) != 0) mapped |= ControllerButtons.Minus;
        if ((src & ControllerButtons.LeftStick) != 0) mapped |= ControllerButtons.LeftStick;

        return new ControllerState
        {
            Buttons = mapped,
            LeftX = sideX,
            LeftY = sideY,
            RightX = ControllerState.AxisCenter,
            RightY = ControllerState.AxisCenter,
            RawSticks = new RawStickAxes(f.RawStickX, f.RawStickY, ControllerState.AxisCenter, ControllerState.AxisCenter),
            ImuValid = f.ImuValid,
            Imu = f.ImuValid ? RotateSidewaysImu(JoyCon2Side.Left, f.Imu) : f.Imu,
            MotionTimestampUs = f.MotionTimestampUs,
            Battery = f.Battery,
            ReceivedTicks = f.ReceivedTicks,
            Sequence = seq
        };
    }

    private ControllerState BuildRightSideways(JoyCon2SideFrame f, bool mouseSuppressed, ulong seq)
    {
        // Holding Right Joy-Con 2 horizontally (magnetic rail on top, 90 deg CW):
        // Physical +Y (toward R/ZR) -> sideways +X (Right)
        // Physical -X (toward rail) -> sideways +Y (Up)
        ushort sideX = mouseSuppressed ? ControllerState.AxisCenter : f.StickY;
        ushort sideY = mouseSuppressed ? ControllerState.AxisCenter : InvertAxis(f.StickX);

        ControllerButtons src = mouseSuppressed ? f.Buttons & ~RightMouseActionButtons : f.Buttons;
        ControllerButtons mapped = ControllerButtons.None;

        if ((src & ControllerButtons.Y) != 0) mapped |= ControllerButtons.X; // North
        if ((src & ControllerButtons.X) != 0) mapped |= ControllerButtons.A; // East
        if ((src & ControllerButtons.A) != 0) mapped |= ControllerButtons.B; // South
        if ((src & ControllerButtons.B) != 0) mapped |= ControllerButtons.Y; // West

        if ((src & ControllerButtons.RightSL) != 0) mapped |= ControllerButtons.L;
        if ((src & ControllerButtons.RightSR) != 0) mapped |= ControllerButtons.R;
        if ((src & ControllerButtons.R) != 0) mapped |= ControllerButtons.ZL;
        if ((src & ControllerButtons.ZR) != 0) mapped |= ControllerButtons.ZR;

        if ((src & ControllerButtons.Plus) != 0) mapped |= ControllerButtons.Plus;
        if ((src & ControllerButtons.Home) != 0) mapped |= ControllerButtons.Home;
        if ((src & ControllerButtons.C) != 0)
            mapped |= _outputProfile == VirtualOutputProfile.Switch2Pro ? ControllerButtons.C : ControllerButtons.Minus;
        if ((src & ControllerButtons.RightStick) != 0) mapped |= ControllerButtons.LeftStick;

        return new ControllerState
        {
            Buttons = mapped,
            LeftX = sideX,
            LeftY = sideY,
            RightX = ControllerState.AxisCenter,
            RightY = ControllerState.AxisCenter,
            RawSticks = new RawStickAxes(ControllerState.AxisCenter, ControllerState.AxisCenter, f.RawStickX, f.RawStickY),
            ImuValid = f.ImuValid,
            Imu = f.ImuValid ? RotateSidewaysImu(JoyCon2Side.Right, f.Imu) : f.Imu,
            MotionTimestampUs = f.MotionTimestampUs,
            Battery = f.Battery,
            ReceivedTicks = f.ReceivedTicks,
            Sequence = seq
        };
    }

    /// <summary>
    /// Rotates a single-side Joy-Con 2 body-frame 6-axis IMU sample (+X right, +Y top, +Z out of face)
    /// into the horizontal (sideways) gamepad frame with the magnetic rail on top (+Y forward):
    /// - Left (90 deg CCW around +Z):  X_side = -Y_phys, Y_side = +X_phys, Z_side = +Z_phys
    /// - Right (90 deg CW around +Z):  X_side = +Y_phys, Y_side = -X_phys, Z_side = +Z_phys
    /// Both transforms are proper right-handed rotations (det = +1) so Accel and Gyro share the same mapping.
    /// </summary>
    public static ImuSample RotateSidewaysImu(JoyCon2Side side, ImuSample imu) =>
        side == JoyCon2Side.Left
            ? new ImuSample(
                AccelX: SafeNegate(imu.AccelY),
                AccelY: imu.AccelX,
                AccelZ: imu.AccelZ,
                GyroX: SafeNegate(imu.GyroY),
                GyroY: imu.GyroX,
                GyroZ: imu.GyroZ)
            : new ImuSample(
                AccelX: imu.AccelY,
                AccelY: SafeNegate(imu.AccelX),
                AccelZ: imu.AccelZ,
                GyroX: imu.GyroY,
                GyroY: SafeNegate(imu.GyroX),
                GyroZ: imu.GyroZ);

    private static short SafeNegate(short value) =>
        value == short.MinValue ? short.MaxValue : (short)(-value);

    private static ushort InvertAxis(ushort value)
    {
        if (value == ControllerState.AxisCenter)
        {
            return ControllerState.AxisCenter;
        }
        if (value > ControllerState.AxisCenter)
        {
            int scaled = (int)Math.Round((value - ControllerState.AxisCenter) * (2048.0 / 2047.0));
            return (ushort)Math.Clamp(ControllerState.AxisCenter - scaled, 0, ControllerState.AxisMax);
        }
        int posScaled = (int)Math.Round((ControllerState.AxisCenter - value) * (2047.0 / 2048.0));
        return (ushort)Math.Clamp(ControllerState.AxisCenter + posScaled, 0, ControllerState.AxisMax);
    }

    private static BatteryInfo CombineBattery(BatteryInfo? left, BatteryInfo? right)
    {
        if (left is null && right is null) return BatteryInfo.Empty;
        if (left is null) return right!.Value;
        if (right is null) return left.Value;

        BatteryInfo l = left.Value;
        BatteryInfo r = right.Value;

        // Report the lower battery of the two sides so low-battery warnings stay conservative.
        if (l.HasLevel && r.HasLevel)
        {
            return l.ApproximatePercent <= r.ApproximatePercent ? l : r;
        }
        if (l.HasLevel) return l;
        if (r.HasLevel) return r;
        return l.VoltageMillivolts > 0 && (r.VoltageMillivolts == 0 || l.VoltageMillivolts <= r.VoltageMillivolts) ? l : r;
    }
}
