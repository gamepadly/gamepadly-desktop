using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gamepadly.Desktop.Core.Model;

/// <summary>
/// Standard Switch Pro 1 digital button targets for the Switch 2 Pro GL, GR and C buttons.
/// </summary>
[JsonConverter(typeof(SafeBackButtonTargetJsonConverter))]
public enum BackButtonTarget
{
    None = 0,
    A,
    B,
    X,
    Y,
    L,
    R,
    ZL,
    ZR,
    L3,
    R3,
    DPadUp,
    DPadDown,
    DPadLeft,
    DPadRight,
    Plus,
    Minus,
    Home,
    Capture
}

/// <summary>
/// Fault-tolerant JSON converter for <see cref="BackButtonTarget"/>:
/// writes canonical names and falls back to <see cref="BackButtonTarget.None"/> on unknown values
/// so manual edits in settings.json never wipe other user settings.
/// </summary>
public sealed class SafeBackButtonTargetJsonConverter : JsonConverter<BackButtonTarget>
{
    public override BackButtonTarget Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return BackButtonMapping.TryParseTarget(reader.GetString(), out BackButtonTarget parsed)
                ? parsed
                : BackButtonTarget.None;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            return BackButtonMapping.SanitizeTarget((BackButtonTarget)num);
        }

        if (reader.TokenType == JsonTokenType.Null)
        {
            return BackButtonTarget.None;
        }

        reader.Skip();
        return BackButtonTarget.None;
    }

    public override void Write(Utf8JsonWriter writer, BackButtonTarget value, JsonSerializerOptions options)
    {
        BackButtonTarget clean = BackButtonMapping.SanitizeTarget(value);
        writer.WriteStringValue(clean.ToString());
    }
}

/// <summary>
/// Stateless, pure software mapping from physical Switch 2 Pro buttons (GL / GR / C)
/// to standard Switch Pro 1 virtual buttons using OR-merge semantics.
/// </summary>
public readonly record struct BackButtonMapping(
    BackButtonTarget GripLeft = BackButtonTarget.None,
    BackButtonTarget GripRight = BackButtonTarget.None,
    BackButtonTarget CButton = BackButtonTarget.None)
{
    public static BackButtonMapping None => default;

    /// <summary>
    /// Ordered list of selectable targets (None first, followed by all 18 standard Pro 1 buttons).
    /// </summary>
    public static IReadOnlyList<BackButtonTarget> AllTargets { get; } =
    [
        BackButtonTarget.None,
        BackButtonTarget.A,
        BackButtonTarget.B,
        BackButtonTarget.X,
        BackButtonTarget.Y,
        BackButtonTarget.L,
        BackButtonTarget.R,
        BackButtonTarget.ZL,
        BackButtonTarget.ZR,
        BackButtonTarget.L3,
        BackButtonTarget.R3,
        BackButtonTarget.DPadUp,
        BackButtonTarget.DPadDown,
        BackButtonTarget.DPadLeft,
        BackButtonTarget.DPadRight,
        BackButtonTarget.Plus,
        BackButtonTarget.Minus,
        BackButtonTarget.Home,
        BackButtonTarget.Capture
    ];

    public bool IsActive => GripLeft != BackButtonTarget.None || GripRight != BackButtonTarget.None || CButton != BackButtonTarget.None;

    public BackButtonMapping Sanitize() => new(SanitizeTarget(GripLeft), SanitizeTarget(GripRight), SanitizeTarget(CButton));

    /// <summary>
    /// Packs GL, GR and C into successive bytes for atomic updates in the input hot path.
    /// </summary>
    internal int Pack()
    {
        BackButtonMapping clean = Sanitize();
        return (byte)clean.GripLeft | ((byte)clean.GripRight << 8) | ((byte)clean.CButton << 16);
    }

    internal static BackButtonMapping Unpack(int packed) => new(
        SanitizeTarget((BackButtonTarget)(packed & 0xFF)),
        SanitizeTarget((BackButtonTarget)((packed >> 8) & 0xFF)),
        SanitizeTarget((BackButtonTarget)((packed >> 16) & 0xFF)));

    /// <summary>
    /// Merges GL, GR and C with the physical buttons held in this frame.
    /// A shared target stays pressed until all its sources are released.
    /// </summary>
    public ControllerButtons Apply(ControllerButtons physicalButtons)
    {
        ControllerButtons result = physicalButtons;
        if (GripLeft != BackButtonTarget.None && (physicalButtons & ControllerButtons.GripLeft) != 0)
        {
            result |= ToControllerButton(GripLeft);
        }

        if (GripRight != BackButtonTarget.None && (physicalButtons & ControllerButtons.GripRight) != 0)
        {
            result |= ToControllerButton(GripRight);
        }

        if (CButton != BackButtonTarget.None && (physicalButtons & ControllerButtons.C) != 0)
        {
            result |= ToControllerButton(CButton);
        }

        return result;
    }

    public static BackButtonTarget SanitizeTarget(BackButtonTarget target) =>
        Enum.IsDefined(target) ? target : BackButtonTarget.None;

    public static ControllerButtons ToControllerButton(BackButtonTarget target) => target switch
    {
        BackButtonTarget.A => ControllerButtons.A,
        BackButtonTarget.B => ControllerButtons.B,
        BackButtonTarget.X => ControllerButtons.X,
        BackButtonTarget.Y => ControllerButtons.Y,
        BackButtonTarget.L => ControllerButtons.L,
        BackButtonTarget.R => ControllerButtons.R,
        BackButtonTarget.ZL => ControllerButtons.ZL,
        BackButtonTarget.ZR => ControllerButtons.ZR,
        BackButtonTarget.L3 => ControllerButtons.LeftStick,
        BackButtonTarget.R3 => ControllerButtons.RightStick,
        BackButtonTarget.DPadUp => ControllerButtons.DPadUp,
        BackButtonTarget.DPadDown => ControllerButtons.DPadDown,
        BackButtonTarget.DPadLeft => ControllerButtons.DPadLeft,
        BackButtonTarget.DPadRight => ControllerButtons.DPadRight,
        BackButtonTarget.Plus => ControllerButtons.Plus,
        BackButtonTarget.Minus => ControllerButtons.Minus,
        BackButtonTarget.Home => ControllerButtons.Home,
        BackButtonTarget.Capture => ControllerButtons.Capture,
        _ => ControllerButtons.None
    };

    /// <summary>
    /// Short language-neutral symbol for compact status summaries (e.g. "L3", "↑", "+").
    /// </summary>
    public static string ToShortSymbol(BackButtonTarget target) => target switch
    {
        BackButtonTarget.A => "A",
        BackButtonTarget.B => "B",
        BackButtonTarget.X => "X",
        BackButtonTarget.Y => "Y",
        BackButtonTarget.L => "L",
        BackButtonTarget.R => "R",
        BackButtonTarget.ZL => "ZL",
        BackButtonTarget.ZR => "ZR",
        BackButtonTarget.L3 => "L3",
        BackButtonTarget.R3 => "R3",
        BackButtonTarget.DPadUp => "↑",
        BackButtonTarget.DPadDown => "↓",
        BackButtonTarget.DPadLeft => "←",
        BackButtonTarget.DPadRight => "→",
        BackButtonTarget.Plus => "+",
        BackButtonTarget.Minus => "-",
        BackButtonTarget.Home => "Home",
        BackButtonTarget.Capture => "Capture",
        _ => ""
    };

    public static bool TryParseTarget(string? raw, out BackButtonTarget target)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            target = BackButtonTarget.None;
            return true;
        }

        string trimmed = raw.Trim();
        if (trimmed == "+")
        {
            target = BackButtonTarget.Plus;
            return true;
        }
        if (trimmed == "-")
        {
            target = BackButtonTarget.Minus;
            return true;
        }

        string norm = trimmed.Replace("_", "").Replace("-", "").Replace(" ", "").ToLowerInvariant();
        switch (norm)
        {
            case "none":
            case "off":
            case "disabled":
            case "unmapped":
                target = BackButtonTarget.None;
                return true;
            case "a":
                target = BackButtonTarget.A;
                return true;
            case "b":
                target = BackButtonTarget.B;
                return true;
            case "x":
                target = BackButtonTarget.X;
                return true;
            case "y":
                target = BackButtonTarget.Y;
                return true;
            case "l":
                target = BackButtonTarget.L;
                return true;
            case "r":
                target = BackButtonTarget.R;
                return true;
            case "zl":
                target = BackButtonTarget.ZL;
                return true;
            case "zr":
                target = BackButtonTarget.ZR;
                return true;
            case "l3":
            case "ls":
            case "leftstick":
            case "lstick":
                target = BackButtonTarget.L3;
                return true;
            case "r3":
            case "rs":
            case "rightstick":
            case "rstick":
                target = BackButtonTarget.R3;
                return true;
            case "dpadup":
            case "up":
                target = BackButtonTarget.DPadUp;
                return true;
            case "dpaddown":
            case "down":
                target = BackButtonTarget.DPadDown;
                return true;
            case "dpadleft":
            case "left":
                target = BackButtonTarget.DPadLeft;
                return true;
            case "dpadright":
            case "right":
                target = BackButtonTarget.DPadRight;
                return true;
            case "plus":
            case "start":
                target = BackButtonTarget.Plus;
                return true;
            case "minus":
            case "select":
            case "back":
                target = BackButtonTarget.Minus;
                return true;
            case "home":
                target = BackButtonTarget.Home;
                return true;
            case "capture":
            case "screenshot":
                target = BackButtonTarget.Capture;
                return true;
            default:
                target = BackButtonTarget.None;
                return false;
        }
    }
}
