using Gamepadly.Desktop.Core.Model;

namespace Gamepadly.Desktop.Core.JoyCon2;

public enum JoyCon2Side
{
    Left = 0,
    Right = 1
}

/// <summary>
/// Parsed single-side Joy-Con 2 input frame from a 63-byte BLE FD2 notification.
/// </summary>
public readonly record struct JoyCon2SideFrame(
    JoyCon2Side Side,
    ControllerButtons Buttons,
    ushort StickX,
    ushort StickY,
    ushort RawStickX,
    ushort RawStickY,
    bool ImuValid,
    ImuSample Imu,
    uint MotionTimestampUs,
    BatteryInfo Battery,
    OpticalMouseSample Optical,
    long ReceivedTicks);

[Flags]
public enum OpticalMouseButtons : byte
{
    None = 0,
    Left = 1 << 0,
    Right = 1 << 1,
    Middle = 1 << 2
}

/// <summary>
/// Incremental user-mode mouse output produced by <see cref="JoyCon2OpticalMouseEngine"/>.
/// </summary>
public readonly record struct OpticalMouseOutput(
    int DeltaX,
    int DeltaY,
    int WheelDelta,
    OpticalMouseButtons PressedButtons,
    OpticalMouseButtons ReleasedButtons,
    bool IsSideActiveOnSurface,
    bool HasRawMotion = false)
{
    public bool HasAnyAction =>
        DeltaX != 0 ||
        DeltaY != 0 ||
        WheelDelta != 0 ||
        PressedButtons != OpticalMouseButtons.None ||
        ReleasedButtons != OpticalMouseButtons.None;

    public static OpticalMouseOutput Inactive => new(0, 0, 0, OpticalMouseButtons.None, OpticalMouseButtons.None, false, false);
}
