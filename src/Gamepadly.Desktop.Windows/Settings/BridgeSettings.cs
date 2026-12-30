using System.Text.Json;
using System.Text.Json.Serialization;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Windows.Runtime;

namespace Gamepadly.Desktop.Windows.Settings;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConnectionModePreference
{
    Auto,
    Ble,
    Usb
}

public sealed record BridgeSettings
{
    public const string PreferredTargetPro2 = "pro2";
    public const string PreferredTargetJoyCon2Pair = "jc2:pair";
    public const string PreferredTargetJoyCon2Left = "jc2:left";
    public const string PreferredTargetJoyCon2Right = "jc2:right";

    public ConnectionModePreference ConnectionMode { get; init; } = ConnectionModePreference.Auto;
    public VirtualOutputProfile OutputProfile { get; init; } = VirtualOutputProfile.SwitchPro1;
    public VirtualOutputProfile JoyCon2OutputProfile { get; init; } = VirtualOutputProfile.JoyCon2;
    public VirtualOutputProfile Switch2ProOutputProfile { get; init; } = VirtualOutputProfile.Switch2Pro;
    public FaceButtonLayout FaceButtonLayout { get; init; } = FaceButtonLayout.PositionalXbox;
    public bool AntiCheatAutoPause { get; init; } = true;
    public string Language { get; init; } = "auto";
    public string? LastBleAddress { get; init; }
    public string? LastBleName { get; init; }
    public string? LastJoyCon2LeftAddress { get; init; }
    public string? LastJoyCon2RightAddress { get; init; }
    public string? LastPreferredWirelessDevice { get; init; }
    public bool JoyCon2OpticalMouseEnabled { get; init; } = true;
    public double JoyCon2MouseSensitivity { get; init; } = JoyCon2OpticalMouseEngine.DefaultSensitivity;
    public bool JoyCon2SingleSideHorizontal { get; init; } = true;
    public double StickDeadzonePercent { get; init; } = StickDeadzoneConfig.DefaultPercent;
    public double RumbleGain { get; init; } = 1.0;
    public BackButtonTarget GripLeftTarget { get; init; } = BackButtonTarget.None;
    public BackButtonTarget GripRightTarget { get; init; } = BackButtonTarget.None;
    public BackButtonTarget CButtonTarget { get; init; } = BackButtonTarget.None;
    public int UsbipTcpPort { get; init; } = 3240;
    public bool StartWithWindows { get; init; } = false;
    public bool CheckUpdatesOnLaunch { get; init; } = true;
    public string? LastNotifiedUpdateVersion { get; init; }

    public BackButtonMapping GetBackButtonMapping() =>
        new BackButtonMapping(GripLeftTarget, GripRightTarget, CButtonTarget).Sanitize();

    public VirtualOutputProfile GetOutputProfile(ControllerKind kind) =>
        kind switch
        {
            ControllerKind.Switch2Pro => Switch2ProOutputProfile,
            ControllerKind.JoyCon2Pair => JoyCon2OutputProfile,
            _ => OutputProfile
        };

    public BridgeSettings WithOutputProfile(ControllerKind kind, VirtualOutputProfile profile) =>
        kind switch
        {
            ControllerKind.Switch2Pro => this with { Switch2ProOutputProfile = profile },
            ControllerKind.JoyCon2Pair => this with { JoyCon2OutputProfile = profile },
            _ => this with { OutputProfile = profile }
        };

    public BridgeSettings Sanitize() => this with
    {
        OutputProfile = OutputProfile == VirtualOutputProfile.Xbox360
            ? VirtualOutputProfile.Xbox360 : VirtualOutputProfile.SwitchPro1,
        JoyCon2OutputProfile = Enum.IsDefined(JoyCon2OutputProfile)
            ? JoyCon2OutputProfile : VirtualOutputProfile.JoyCon2,
        Switch2ProOutputProfile = Enum.IsDefined(Switch2ProOutputProfile) && !Switch2ProOutputProfile.IsSplit()
            ? Switch2ProOutputProfile : VirtualOutputProfile.Switch2Pro,
        FaceButtonLayout = ControllerProfileParser.SanitizeFaceButtonLayout(FaceButtonLayout),
        Language = NormalizeLanguageCode(Language),
        StickDeadzonePercent = StickDeadzoneConfig.ClampPercent(StickDeadzonePercent),
        RumbleGain = double.IsFinite(RumbleGain) ? Math.Clamp(Math.Round(RumbleGain, 2), 0.0, 2.0) : 1.0,
        GripLeftTarget = BackButtonMapping.SanitizeTarget(GripLeftTarget),
        GripRightTarget = BackButtonMapping.SanitizeTarget(GripRightTarget),
        CButtonTarget = BackButtonMapping.SanitizeTarget(CButtonTarget),
        UsbipTcpPort = UsbipTcpPort is >= 1024 and <= 65535 ? UsbipTcpPort : 3240,
        LastBleAddress = string.IsNullOrWhiteSpace(LastBleAddress) ? null : LastBleAddress.Trim().ToUpperInvariant(),
        LastBleName = string.IsNullOrWhiteSpace(LastBleName) ? null : LastBleName.Trim(),
        LastJoyCon2LeftAddress = string.IsNullOrWhiteSpace(LastJoyCon2LeftAddress) ? null : LastJoyCon2LeftAddress.Trim().ToUpperInvariant(),
        LastJoyCon2RightAddress = string.IsNullOrWhiteSpace(LastJoyCon2RightAddress) ? null : LastJoyCon2RightAddress.Trim().ToUpperInvariant(),
        LastPreferredWirelessDevice = NormalizePreferredWirelessDevice(LastPreferredWirelessDevice),
        JoyCon2MouseSensitivity = JoyCon2OpticalMouseEngine.SanitizeSensitivity(JoyCon2MouseSensitivity),
        LastNotifiedUpdateVersion = NormalizeNotifiedVersion(LastNotifiedUpdateVersion)
    };

    public BridgeSettings ClearRememberedWirelessDevices() => this with
    {
        LastBleAddress = null,
        LastBleName = null,
        LastJoyCon2LeftAddress = null,
        LastJoyCon2RightAddress = null,
        LastPreferredWirelessDevice = null
    };

    /// <summary>
    /// Resolves which remembered wireless controller should be pre-selected on app launch.
    /// Honors <see cref="LastPreferredWirelessDevice"/> first, then falls back cleanly to remembered
    /// Joy-Con 2 or Switch 2 Pro addresses for legacy settings files.
    /// </summary>
    public (string? BleAddress, string? JoyCon2Key) ResolveInitialWirelessSelection()
    {
        bool hasBle = !string.IsNullOrWhiteSpace(LastBleAddress);
        bool hasJc2L = !string.IsNullOrWhiteSpace(LastJoyCon2LeftAddress);
        bool hasJc2R = !string.IsNullOrWhiteSpace(LastJoyCon2RightAddress);

        string? pref = NormalizePreferredWirelessDevice(LastPreferredWirelessDevice);
        if (pref == PreferredTargetJoyCon2Pair)
        {
            if (hasJc2L && hasJc2R) return (null, PreferredTargetJoyCon2Pair);
            if (hasJc2L) return (null, PreferredTargetJoyCon2Left);
            if (hasJc2R) return (null, PreferredTargetJoyCon2Right);
        }
        else if (pref == PreferredTargetJoyCon2Left && hasJc2L)
        {
            return (null, PreferredTargetJoyCon2Left);
        }
        else if (pref == PreferredTargetJoyCon2Right && hasJc2R)
        {
            return (null, PreferredTargetJoyCon2Right);
        }
        else if (pref == PreferredTargetPro2 && hasBle)
        {
            return (LastBleAddress, null);
        }

        if (hasBle)
        {
            return (LastBleAddress, null);
        }
        if (hasJc2L && hasJc2R)
        {
            return (null, PreferredTargetJoyCon2Pair);
        }
        if (hasJc2L)
        {
            return (null, PreferredTargetJoyCon2Left);
        }
        if (hasJc2R)
        {
            return (null, PreferredTargetJoyCon2Right);
        }
        return (null, null);
    }

    /// <summary>
    /// Resolves the intended Joy-Con 2 selection key after a live pair membership update so that
    /// one side disconnecting first during dual power-off never permanently demotes jc2:pair to single-side.
    /// </summary>
    public static string? ResolveJoyCon2SelectionAfterMembershipUpdate(
        string? currentSelectedKey,
        string? connectedLeftAddress,
        string? connectedRightAddress,
        string? savedLeftAddress,
        string? savedRightAddress)
    {
        bool connL = !string.IsNullOrWhiteSpace(connectedLeftAddress);
        bool connR = !string.IsNullOrWhiteSpace(connectedRightAddress);
        bool savedL = !string.IsNullOrWhiteSpace(savedLeftAddress) || connL;
        bool savedR = !string.IsNullOrWhiteSpace(savedRightAddress) || connR;

        if (connL && connR)
        {
            return PreferredTargetJoyCon2Pair;
        }

        if (string.Equals(currentSelectedKey, PreferredTargetJoyCon2Pair, StringComparison.OrdinalIgnoreCase) &&
            savedL && savedR)
        {
            return PreferredTargetJoyCon2Pair;
        }

        if (connL) return PreferredTargetJoyCon2Left;
        if (connR) return PreferredTargetJoyCon2Right;
        return NormalizePreferredWirelessDevice(currentSelectedKey);
    }

    public static string? NormalizePreferredWirelessDevice(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string norm = raw.Trim().ToLowerInvariant();
        return norm switch
        {
            PreferredTargetPro2 => PreferredTargetPro2,
            PreferredTargetJoyCon2Pair => PreferredTargetJoyCon2Pair,
            PreferredTargetJoyCon2Left => PreferredTargetJoyCon2Left,
            PreferredTargetJoyCon2Right => PreferredTargetJoyCon2Right,
            _ => null
        };
    }

    public static string? NormalizeNotifiedVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return AppDeploymentManager.TryParseSemVer(raw, out int maj, out int min, out int pat)
            ? $"{maj}.{min}.{pat}"
            : null;
    }

    public static string NormalizeLanguageCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "auto";
        string norm = raw.Trim().Replace('_', '-').ToLowerInvariant();
        if (norm is "auto" or "system") return "auto";
        if (norm is "zh-tw" or "zh-hk" or "zh-mo" or "zh-hant" || norm.StartsWith("zh-hant-", StringComparison.Ordinal))
        {
            return "zh-TW";
        }
        if (norm == "zh" || norm.StartsWith("zh-", StringComparison.Ordinal))
        {
            return "zh-CN";
        }
        if (norm == "ja" || norm.StartsWith("ja-", StringComparison.Ordinal))
        {
            return "ja";
        }
        if (norm == "ko" || norm.StartsWith("ko-", StringComparison.Ordinal))
        {
            return "ko";
        }
        if (norm == "es" || norm.StartsWith("es-", StringComparison.Ordinal))
        {
            return "es";
        }
        if (norm == "pt" || norm.StartsWith("pt-", StringComparison.Ordinal))
        {
            return "pt";
        }
        if (norm == "de" || norm.StartsWith("de-", StringComparison.Ordinal))
        {
            return "de";
        }
        if (norm == "fr" || norm.StartsWith("fr-", StringComparison.Ordinal))
        {
            return "fr";
        }
        if (norm == "ru" || norm.StartsWith("ru-", StringComparison.Ordinal))
        {
            return "ru";
        }
        if (norm == "en" || norm.StartsWith("en-", StringComparison.Ordinal))
        {
            return "en";
        }
        return "auto";
    }
}

public static class BridgeSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string StandardFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GamepadlyDesktop",
        "settings.json");

    public static string DefaultFilePath => ResolveDefaultFilePath(AppContext.BaseDirectory);

    /// <summary>
    /// Uses a portable side-by-side settings.json when --portable or an explicit portable marker
    /// is present next to the executable (ignoring generic files in shared folders like Downloads);
    /// otherwise stores settings in %LOCALAPPDATA%\GamepadlyDesktop.
    /// </summary>
    public static string ResolveDefaultFilePath(string? appBaseDirectory, bool forcePortable = false)
    {
        if (!string.IsNullOrWhiteSpace(appBaseDirectory) &&
            (forcePortable || AppDeploymentManager.HasPortableMarkerInDirectory(appBaseDirectory)))
        {
            return Path.Combine(appBaseDirectory, "settings.json");
        }

        return StandardFilePath;
    }

    public static BridgeSettings Load(string? path = null)
    {
        string file = path ?? DefaultFilePath;
        try
        {
            if (!File.Exists(file))
            {
                return new BridgeSettings();
            }

            string json = File.ReadAllText(file);
            using JsonDocument document = JsonDocument.Parse(json);
            BridgeSettings settings = document.Deserialize<BridgeSettings>(JsonOptions) ?? new();
            // Xbox was the only non-default choice in legacy settings shared by all models.
            if (settings.OutputProfile == VirtualOutputProfile.Xbox360 &&
                !document.RootElement.EnumerateObject().Any(p =>
                    p.Name.Equals(nameof(BridgeSettings.Switch2ProOutputProfile), StringComparison.OrdinalIgnoreCase)))
            {
                settings = settings with { Switch2ProOutputProfile = VirtualOutputProfile.Xbox360 };
            }
            return settings.Sanitize();
        }
        catch
        {
            return new BridgeSettings();
        }
    }

    public static void Save(BridgeSettings settings, string? path = null)
    {
        string file = path ?? DefaultFilePath;
        string? dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(settings.Sanitize(), JsonOptions);
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, file, overwrite: true);
    }
}
