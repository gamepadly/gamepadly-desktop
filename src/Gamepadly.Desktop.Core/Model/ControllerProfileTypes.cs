using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gamepadly.Desktop.Core.Model;

/// <summary>
/// Supported physical controller families handled by Gamepadly Desktop transports.
/// </summary>
[JsonConverter(typeof(SafeControllerKindJsonConverter))]
public enum ControllerKind
{
    Switch2Pro = 0,
    Switch1Pro = 1,
    JoyCon2Pair = 2,
    DualSense = 3
}

/// <summary>
/// Virtual USB controller profiles exposed over the loopback USB/IP server.
/// </summary>
[JsonConverter(typeof(SafeVirtualOutputProfileJsonConverter))]
public enum VirtualOutputProfile
{
    SwitchPro1 = 0,
    Xbox360 = 1,
    Switch2Pro = 2,
    JoyCon2 = 3,
    JoyCon1 = 4
}

/// <summary>
/// Face button mapping when translating Nintendo physical diamond (B=South, A=East, Y=West, X=North)
/// to Xbox 360 XInput face buttons (A=South, B=East, X=West, Y=North).
/// </summary>
[JsonConverter(typeof(SafeFaceButtonLayoutJsonConverter))]
public enum FaceButtonLayout
{
    /// <summary>
    /// Positional PC/Xbox layout: physical South (B) -> Xbox A, East (A) -> Xbox B, West (Y) -> Xbox X, North (X) -> Xbox Y.
    /// </summary>
    PositionalXbox = 0,

    /// <summary>
    /// Literal printed label layout: Nintendo A -> Xbox A, B -> Xbox B, X -> Xbox X, Y -> Xbox Y.
    /// </summary>
    LiteralNintendo = 1
}

/// <summary>
/// Physical controller feature matrix reported by each transport.
/// </summary>
public readonly record struct ControllerCapabilities(
    bool HasBackButtons,
    bool HasHdRumble,
    bool HasImu,
    bool HasBattery)
{
    public static ControllerCapabilities Switch2Pro => new(
        HasBackButtons: true,
        HasHdRumble: true,
        HasImu: true,
        HasBattery: true);

    public static ControllerCapabilities Switch1Pro => new(
        HasBackButtons: false,
        HasHdRumble: true,
        HasImu: true,
        HasBattery: true);

    public static ControllerCapabilities JoyCon2Pair => new(
        HasBackButtons: false,
        HasHdRumble: true,
        HasImu: true,
        HasBattery: true);

    public static ControllerCapabilities None => new(false, false, false, false);
}

public static class ControllerProfileParser
{
    public static bool IsSplit(this VirtualOutputProfile profile) =>
        profile is VirtualOutputProfile.JoyCon2 or VirtualOutputProfile.JoyCon1;

    public static VirtualOutputProfile SanitizeOutputProfile(VirtualOutputProfile value) =>
        Enum.IsDefined(value) ? value : VirtualOutputProfile.SwitchPro1;

    public static FaceButtonLayout SanitizeFaceButtonLayout(FaceButtonLayout value) =>
        Enum.IsDefined(value) ? value : FaceButtonLayout.PositionalXbox;

    public static ControllerKind SanitizeControllerKind(ControllerKind value) =>
        Enum.IsDefined(value) ? value : ControllerKind.Switch2Pro;

    public static bool TryParseOutputProfile(string? raw, out VirtualOutputProfile profile)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            profile = VirtualOutputProfile.SwitchPro1;
            return false;
        }

        string norm = raw.Trim().Replace("_", "").Replace("-", "").Replace(" ", "").ToLowerInvariant();
        switch (norm)
        {
            case "joycon2":
            case "jc2":
                profile = VirtualOutputProfile.JoyCon2;
                return true;

            case "joycon":
            case "joycon1":
            case "jc1":
                profile = VirtualOutputProfile.JoyCon1;
                return true;

            case "pro2":
            case "switch2pro":
            case "switchpro2":
                profile = VirtualOutputProfile.Switch2Pro;
                return true;

            case "xbox":
            case "xbox360":
            case "x360":
            case "xinput":
                profile = VirtualOutputProfile.Xbox360;
                return true;

            case "pro":
            case "pro1":
            case "switchpro":
            case "switchpro1":
            case "nintendo":
                profile = VirtualOutputProfile.SwitchPro1;
                return true;

            default:
                profile = VirtualOutputProfile.SwitchPro1;
                return false;
        }
    }

    public static bool TryParseFaceButtonLayout(string? raw, out FaceButtonLayout layout)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            layout = FaceButtonLayout.PositionalXbox;
            return false;
        }

        string norm = raw.Trim().Replace("_", "").Replace("-", "").Replace(" ", "").ToLowerInvariant();
        switch (norm)
        {
            case "xbox":
            case "positional":
            case "positionalxbox":
            case "pc":
            case "swap":
                layout = FaceButtonLayout.PositionalXbox;
                return true;

            case "nintendo":
            case "literal":
            case "literalnintendo":
            case "switch":
            case "label":
                layout = FaceButtonLayout.LiteralNintendo;
                return true;

            default:
                layout = FaceButtonLayout.PositionalXbox;
                return false;
        }
    }
}

public sealed class SafeVirtualOutputProfileJsonConverter : JsonConverter<VirtualOutputProfile>
{
    public override VirtualOutputProfile Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return ControllerProfileParser.TryParseOutputProfile(reader.GetString(), out VirtualOutputProfile parsed)
                ? parsed
                : VirtualOutputProfile.SwitchPro1;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            return ControllerProfileParser.SanitizeOutputProfile((VirtualOutputProfile)num);
        }

        reader.Skip();
        return VirtualOutputProfile.SwitchPro1;
    }

    public override void Write(Utf8JsonWriter writer, VirtualOutputProfile value, JsonSerializerOptions options) =>
        writer.WriteStringValue(ControllerProfileParser.SanitizeOutputProfile(value).ToString());
}

public sealed class SafeFaceButtonLayoutJsonConverter : JsonConverter<FaceButtonLayout>
{
    public override FaceButtonLayout Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return ControllerProfileParser.TryParseFaceButtonLayout(reader.GetString(), out FaceButtonLayout parsed)
                ? parsed
                : FaceButtonLayout.PositionalXbox;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            return ControllerProfileParser.SanitizeFaceButtonLayout((FaceButtonLayout)num);
        }

        reader.Skip();
        return FaceButtonLayout.PositionalXbox;
    }

    public override void Write(Utf8JsonWriter writer, FaceButtonLayout value, JsonSerializerOptions options) =>
        writer.WriteStringValue(ControllerProfileParser.SanitizeFaceButtonLayout(value).ToString());
}

public sealed class SafeControllerKindJsonConverter : JsonConverter<ControllerKind>
{
    public override ControllerKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String &&
            Enum.TryParse(reader.GetString(), ignoreCase: true, out ControllerKind parsed))
        {
            return ControllerProfileParser.SanitizeControllerKind(parsed);
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            return ControllerProfileParser.SanitizeControllerKind((ControllerKind)num);
        }

        reader.Skip();
        return ControllerKind.Switch2Pro;
    }

    public override void Write(Utf8JsonWriter writer, ControllerKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(ControllerProfileParser.SanitizeControllerKind(value).ToString());
}
