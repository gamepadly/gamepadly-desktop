namespace Gamepadly.Desktop.Core.Rumble;

public enum RumbleCommandKind
{
    Neutral = 0,
    Pro1RawHdRumble = 1,
    DualMotor = 2
}

/// <summary>
/// Unified host-to-controller rumble command emitted by virtual devices (Switch Pro 1 HD Rumble or Xbox 360 dual-motor)
/// and translated into native hardware packets by each physical controller transport.
/// </summary>
public readonly struct RumbleCommand
{
    public RumbleCommandKind Kind { get; }
    public ReadOnlyMemory<byte> Pro1HdRumble8 { get; }
    public byte LargeMotor { get; }
    public byte SmallMotor { get; }

    public bool IsActive => Kind switch
    {
        RumbleCommandKind.DualMotor => LargeMotor > 0 || SmallMotor > 0,
        RumbleCommandKind.Pro1RawHdRumble => !Pro1HdRumble8.IsEmpty && !IsNeutralPro1Block(Pro1HdRumble8.Span),
        _ => false
    };

    private RumbleCommand(RumbleCommandKind kind, ReadOnlyMemory<byte> pro1HdRumble8, byte largeMotor, byte smallMotor)
    {
        Kind = kind;
        Pro1HdRumble8 = pro1HdRumble8;
        LargeMotor = largeMotor;
        SmallMotor = smallMotor;
    }

    public static RumbleCommand Neutral => new(RumbleCommandKind.Neutral, ReadOnlyMemory<byte>.Empty, 0, 0);

    public static RumbleCommand FromPro1HdRumble(ReadOnlyMemory<byte> raw8)
    {
        if (raw8.Length < 8)
        {
            return Neutral;
        }
        return new RumbleCommand(RumbleCommandKind.Pro1RawHdRumble, raw8.Slice(0, 8), 0, 0);
    }

    public static RumbleCommand FromDualMotor(byte largeMotor, byte smallMotor)
    {
        if (largeMotor == 0 && smallMotor == 0)
        {
            return Neutral;
        }
        return new RumbleCommand(RumbleCommandKind.DualMotor, ReadOnlyMemory<byte>.Empty, largeMotor, smallMotor);
    }

    private static bool IsNeutralPro1Block(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) return true;
        return data[0] == 0x00 && data[1] == 0x01 && data[2] == 0x40 && data[3] == 0x40 &&
               data[4] == 0x00 && data[5] == 0x01 && data[6] == 0x40 && data[7] == 0x40;
    }
}
