using System.Diagnostics;

namespace Gamepadly.Desktop.Core.Model;

/// <summary>
/// Normalized digital buttons using physical Nintendo Switch Pro / Switch 2 Pro naming.
/// </summary>
[Flags]
public enum ControllerButtons : uint
{
    None = 0,
    B = 1u << 0,       // South
    A = 1u << 1,       // East
    Y = 1u << 2,       // West
    X = 1u << 3,       // North
    L = 1u << 4,
    R = 1u << 5,
    ZL = 1u << 6,
    ZR = 1u << 7,
    Minus = 1u << 8,
    Plus = 1u << 9,
    LeftStick = 1u << 10,
    RightStick = 1u << 11,
    DPadDown = 1u << 12,
    DPadRight = 1u << 13,
    DPadLeft = 1u << 14,
    DPadUp = 1u << 15,
    Home = 1u << 16,
    Capture = 1u << 17,
    GripRight = 1u << 18, // Switch 2 Pro GR
    GripLeft = 1u << 19,  // Switch 2 Pro GL
    C = 1u << 20,         // Switch 2 Pro / Joy-Con 2 (R) C button
    LeftSL = 1u << 21,    // Joy-Con 2 (L) SL rail button
    LeftSR = 1u << 22,    // Joy-Con 2 (L) SR rail button
    RightSL = 1u << 23,   // Joy-Con 2 (R) SL rail button
    RightSR = 1u << 24    // Joy-Con 2 (R) SR rail button
}

/// <summary>
/// Raw optical mouse sensor telemetry reported in Joy-Con 2 BLE FD2 frames (bytes 16..23).
/// </summary>
public readonly record struct OpticalMouseSample(
    short RawX,
    short RawY,
    ushort Quality,
    ushort Distance,
    bool Valid)
{
    public static OpticalMouseSample Empty => new(0, 0, 0, ushort.MaxValue, false);
}

/// <summary>
/// 6-axis IMU sample in Switch 2 Pro body frame:
/// +X = right, +Y = forward (toward triggers/USB-C), +Z = up (out of face buttons);
/// Gyro axes follow the right-hand rule around (+X pitch, +Y roll, +Z yaw).
/// </summary>
public readonly record struct ImuSample(
    short AccelX,
    short AccelY,
    short AccelZ,
    short GyroX,
    short GyroY,
    short GyroZ);

public readonly record struct RawStickAxes(
    ushort LeftX,
    ushort LeftY,
    ushort RightX,
    ushort RightY);

public readonly record struct BatteryInfo(
    byte LevelNineScale, // 0..9, or 255 if unknown
    byte ApproximatePercent, // 0..100, or 255 if unknown
    bool PowerKnown,
    bool ExternalPower,
    bool Charging,
    ushort VoltageMillivolts)
{
    public const byte Unknown = 255;

    public static BatteryInfo Empty => new(Unknown, Unknown, false, false, false, 0);

    public bool HasLevel => LevelNineScale <= 9;

    /// <summary>
    /// Converts to Switch Pro 1 upper-nibble battery level (0=empty, 2=critical, 4=low, 6=medium, 8=full)
    /// plus bit 0 for charging flag (total 4-bit value 0..9 in high nibble of report byte 2).
    /// </summary>
    public byte ToPro1BatteryNibble()
    {
        byte level = HasLevel
            ? LevelNineScale switch
            {
                >= 8 => (byte)8, // 8..9 (89%..100%) -> 4 bars (100%)
                >= 6 => (byte)6, // 6..7 (67%..78%)  -> 3 bars (75%)
                >= 4 => (byte)4, // 4..5 (44%..56%)  -> 2 bars (50%)
                >= 1 => (byte)2, // 1..3 (11%..33%)  -> 1 bar  (25%)
                _ => (byte)0     // 0    (0%)        -> 0 bars (0%)
            }
            : (byte)8; // Default to full when level hasn't been read yet so hosts don't show critical alerts.

        if (Charging)
        {
            level |= 1;
        }
        return level;
    }
}

/// <summary>
/// Immutable-friendly snapshot of a controller input frame normalized to Switch 12-bit axes (0..4095, center 2048).
/// </summary>
public sealed class ControllerState
{
    public const ushort AxisCenter = 2048;
    public const ushort AxisMax = 4095;

    public ControllerButtons Buttons { get; set; }
    public ushort LeftX { get; set; } = AxisCenter;
    public ushort LeftY { get; set; } = AxisCenter;
    public ushort RightX { get; set; } = AxisCenter;
    public ushort RightY { get; set; } = AxisCenter;

    public RawStickAxes RawSticks { get; set; } = new(AxisCenter, AxisCenter, AxisCenter, AxisCenter);

    public bool ImuValid { get; set; }
    public ImuSample Imu { get; set; }
    public uint MotionTimestampUs { get; set; }

    public BatteryInfo Battery { get; set; } = BatteryInfo.Empty;
    public OpticalMouseSample Optical { get; set; } = OpticalMouseSample.Empty;
    public bool HeadsetPresent { get; set; }

    public long ReceivedTicks { get; set; } = Stopwatch.GetTimestamp();
    public ulong Sequence { get; set; }

    public bool IsPressed(ControllerButtons button) => (Buttons & button) != 0;

    public ControllerState Clone() => (ControllerState)MemberwiseClone();

    public static ControllerState Neutral() => new();
}
