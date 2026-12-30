using Gamepadly.Desktop.Core.Pro2;

namespace Gamepadly.Desktop.Core.Rumble;

public enum RumbleCommandKind
{
    Neutral = 0,
    Pro1RawHdRumble = 1,
    DualMotor = 2,
    Pro2RawHdRumble = 3
}

/// <summary>
/// Unified host-to-controller rumble command emitted by virtual devices
/// and translated into native hardware packets by each physical controller transport.
/// </summary>
public readonly struct RumbleCommand
{
    public RumbleCommandKind Kind { get; }
    private readonly ReadOnlyMemory<byte> _hdRumble;
    public ReadOnlyMemory<byte> Pro1HdRumble8 => Kind == RumbleCommandKind.Pro1RawHdRumble ? _hdRumble : default;
    public ReadOnlyMemory<byte> Pro2HdRumble => Kind == RumbleCommandKind.Pro2RawHdRumble ? _hdRumble : default;
    public byte LargeMotor { get; }
    public byte SmallMotor { get; }

    public bool IsActive => Kind switch
    {
        RumbleCommandKind.DualMotor => LargeMotor > 0 || SmallMotor > 0,
        RumbleCommandKind.Pro1RawHdRumble => !Pro1HdRumble8.IsEmpty && !IsNeutralPro1Block(Pro1HdRumble8.Span),
        RumbleCommandKind.Pro2RawHdRumble => Pro2RumbleEncoder.HasActiveEffect(_hdRumble.Span),
        _ => false
    };

    private RumbleCommand(RumbleCommandKind kind, ReadOnlyMemory<byte> hdRumble, byte largeMotor, byte smallMotor)
    {
        Kind = kind;
        _hdRumble = hdRumble;
        LargeMotor = largeMotor;
        SmallMotor = smallMotor;
    }

    public static RumbleCommand Neutral => new(RumbleCommandKind.Neutral, ReadOnlyMemory<byte>.Empty, 0, 0);

    public static RumbleCommand FromPro2HdRumble(ReadOnlySpan<byte> report) =>
        Pro2RumbleEncoder.HasKnownBlocks(report) && report[0] == 0x02
            ? new(RumbleCommandKind.Pro2RawHdRumble, report[..Pro2RumbleEncoder.BlePacketSize].ToArray(), 0, 0)
            : Neutral;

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
