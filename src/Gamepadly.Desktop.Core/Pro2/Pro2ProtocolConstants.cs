namespace Gamepadly.Desktop.Core.Pro2;

/// <summary>
/// Device family identified from Nintendo BLE Company ID 0x0553 manufacturer payloads or names.
/// </summary>
public enum Switch2BleDeviceKind
{
    Unknown = 0,
    Switch2Pro = 1,
    JoyCon2Left = 2,
    JoyCon2Right = 3
}

/// <summary>
/// Advertising intent encoded in Nintendo Switch 2 BLE ManufacturerData (Company ID 0x0553).
/// </summary>
public enum Switch2BleAdvertisementKind
{
    Unknown = 0,
    Pairing = 1,
    Reconnect = 2,
    Wake = 3
}

/// <summary>
/// Publicly documented Switch 2 Pro Controller (057E:2069) and Joy-Con 2 (Left 057E:2067, Right 057E:2066)
/// BLE GATT UUIDs and read-only session initialization commands.
/// Never sends pairing-commit (0x15/0x03) or Flash/NVRAM write commands.
/// </summary>
public static class Pro2ProtocolConstants
{
    public const ushort VendorId = 0x057E;
    public const ushort ProductId = 0x2069;
    public const ushort JoyCon2LeftProductId = 0x2067;
    public const ushort JoyCon2RightProductId = 0x2066;
    public const ushort NintendoBleCompanyId = 0x0553;
    public const ushort RequestedFd2ReportRateHz = 133;

    // Switch 2 proprietary BLE GATT characteristic UUIDs (shared across Switch 2 Pro & Joy-Con 2)
    public static readonly Guid NotifyFd2Uuid = Guid.Parse("ab7de9be-89fe-49ad-828f-118f09df7fd2");
    public static readonly Guid NotifyPrimaryUuid = Guid.Parse("7492866c-ec3e-4619-8258-32755ffcc0f8");
    public static readonly Guid JoyCon2LeftPrimaryUuid = Guid.Parse("cc1bbbb5-7354-4d32-a716-a81cb241a32a");
    public static readonly Guid JoyCon2RightPrimaryUuid = Guid.Parse("d5a9e01e-2ffc-4cca-b20c-8b67142bf442");
    public static readonly Guid AckUuid = Guid.Parse("c765a961-d9d8-4d36-a20a-5315b111836a");
    public static readonly Guid CommandUuid = Guid.Parse("649d4ac9-8eb7-4e6c-af44-1ea54fe5f005");
    public static readonly Guid RumbleUuid = Guid.Parse("cc483f51-9258-427d-a939-630c31f72b05");
    public static readonly Guid JoyCon2LeftRumbleUuid = Guid.Parse("289326cb-a471-485d-a8f4-240c14f18241");
    public static readonly Guid JoyCon2RightRumbleUuid = Guid.Parse("fa19b0fb-cd1f-46a7-84a1-bbb09e00c149");
    public static readonly Guid CccdUuid = Guid.Parse("00002902-0000-1000-8000-00805f9b34fb");

    // Standard Bluetooth SIG Device Information Service (0x180A) read-only metadata characteristics (non-PII)
    public static readonly Guid DisFirmwareRevisionUuid = Guid.Parse("00002a26-0000-1000-8000-00805f9b34fb");
    public static readonly Guid DisHardwareRevisionUuid = Guid.Parse("00002a27-0000-1000-8000-00805f9b34fb");
    public static readonly Guid DisPnpIdUuid = Guid.Parse("00002a50-0000-1000-8000-00805f9b34fb");

    // Read-only SPI flash calibration addresses (2 MB internal flash, strictly read-only via 0x02/0x04)
    public const uint SpiFactoryPrimaryStickAddress = 0x000130A8;
    public const uint SpiFactorySecondaryStickAddress = 0x000130E8;
    public const uint SpiUserPrimaryStickAddress = 0x001FC040;
    public const uint SpiUserSecondaryStickAddress = 0x001FC060;
    public const uint SpiUserSecondaryStickAltAddress = 0x001FC080;
    public const byte SpiStickCalibrationLength = 9;
    public const byte SpiUserStickCalibrationLength = 11;
    public const byte SpiMaxBleReadLength = 0x4F;

    // Official Switch 2 feature selection masks (Command 0x0C):
    // 0x01=buttons, 0x02=sticks, 0x04=IMU, 0x10=optical mouse, 0x20=rumble/battery current
    public const byte JoyCon2FeatureMask = 0x37;
    public const byte ConnectionConfirmHapticSampleId = 0x03;

    /// <summary>
    /// Universal Switch 2 BLE HD Rumble 2 initialization command (0x0A/0x08 with wildcard 0xFF profile).
    /// Used by Switch 2 Pro and as an automatic fallback if a Joy-Con 2 revision times out on the Joy-Con 2 specific profile.
    /// </summary>
    public static readonly byte[] UniversalBleRumbleInitCommand =
        [0x0A, 0x91, 0x01, 0x08, 0x00, 0x14, 0x00, 0x00, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x35, 0x00, 0x46, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    /// <summary>
    /// Safe BLE session initialization sequence (explicitly omits 0x15/0x03 pairing-commit to avoid touching controller pairing Flash).
    /// </summary>
    public static readonly byte[][] SafeBleInitCommands =
    [
        [0x03, 0x91, 0x01, 0x0D, 0x00, 0x08, 0x00, 0x00, 0x01, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF],
        [0x07, 0x91, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00],
        [0x16, 0x91, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00],
        [0x0C, 0x91, 0x01, 0x02, 0x00, 0x04, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00],
        [0x11, 0x91, 0x01, 0x03, 0x00, 0x00, 0x00, 0x00],
        [0x0A, 0x91, 0x01, 0x08, 0x00, 0x14, 0x00, 0x00, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x35, 0x00, 0x46, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x0C, 0x91, 0x01, 0x04, 0x00, 0x04, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00],
        [0x03, 0x91, 0x01, 0x0A, 0x00, 0x04, 0x00, 0x00, 0x09, 0x00, 0x00, 0x00],
        [0x10, 0x91, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00],
        [0x01, 0x91, 0x01, 0x0C, 0x00, 0x00, 0x00, 0x00],
        [0x01, 0x91, 0x01, 0x01, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x09, 0x91, 0x01, 0x07, 0x00, 0x08, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]
    ];

    /// <summary>
    /// Safe USB-C vendor-interface (MI_01) bulk initialization sequence (session-only, zero Flash writes).
    /// Enables unified 0x05 HID reports, 6-axis IMU (0x0C/0x04 mask 0x27), and HD Rumble 2 (0x0A/0x08 + 0x01/0x0C + 0x01/0x01),
    /// and re-asserts feature enable after starting USB streaming so BLE-to-USB transitions always keep IMU &amp; rumble active.
    /// </summary>
    public static readonly (byte Command, byte Subcommand, byte[] Payload)[] SafeUsbInitCommands =
    [
        (0x07, 0x01, []),
        (0x0C, 0x02, [0x27, 0x00, 0x00, 0x00]),
        (0x11, 0x01, []),
        (0x0A, 0x08, Convert.FromHexString("01FFFFFFFFFFFFFFFF3500460000000000000000")),
        (0x0C, 0x04, [0x27, 0x00, 0x00, 0x00]),
        (0x01, 0x0C, []),
        (0x01, 0x01, []),
        (0x03, 0x0A, [0x05, 0x00, 0x00, 0x00]),
        (0x03, 0x0D, Convert.FromHexString("0100FFFFFFFFFFFF")),
        (0x0C, 0x04, [0x27, 0x00, 0x00, 0x00])
    ];

    /// <summary>
    /// Builds a read-only BLE session initialization sequence tailored for Joy-Con 2 Left (report 0x07)
    /// or Joy-Con 2 Right (report 0x08). Uses the official Joy-Con 2 feature mask (0x37: buttons, sticks,
    /// IMU, optical mouse, rumble/battery telemetry) and Joy-Con 2 HD Rumble 2 calibration profile,
    /// strictly omitting any pairing-commit (0x15/0x03) or Flash/NVRAM write commands.
    /// </summary>
    public static byte[][] GetSafeJoyCon2BleInitCommands(bool isRightSide)
    {
        byte reportId = isRightSide ? (byte)0x08 : (byte)0x07;
        return
        [
            [0x03, 0x91, 0x01, 0x0D, 0x00, 0x08, 0x00, 0x00, 0x01, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF],
            [0x07, 0x91, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00],
            [0x16, 0x91, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00],
            [0x0C, 0x91, 0x01, 0x02, 0x00, 0x04, 0x00, 0x00, JoyCon2FeatureMask, 0x00, 0x00, 0x00],
            [0x11, 0x91, 0x01, 0x03, 0x00, 0x00, 0x00, 0x00],
            [0x0A, 0x91, 0x01, 0x08, 0x00, 0x14, 0x00, 0x00, 0x01, 0x59, 0x09, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x35, 0x00, 0x46, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00],
            [0x0C, 0x91, 0x01, 0x04, 0x00, 0x04, 0x00, 0x00, JoyCon2FeatureMask, 0x00, 0x00, 0x00],
            [0x03, 0x91, 0x01, 0x0A, 0x00, 0x04, 0x00, 0x00, reportId, 0x00, 0x00, 0x00],
            [0x10, 0x91, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00],
            [0x09, 0x91, 0x01, 0x07, 0x00, 0x08, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]
        ];
    }

    /// <summary>
    /// Builds a read-only BLE SPI flash memory read request (Command 0x02 / Subcommand 0x04).
    /// Never writes or erases controller flash memory.
    /// </summary>
    public static byte[] BuildBleFlashReadCommand(uint address, byte length)
    {
        byte clampedLen = Math.Clamp(length, (byte)1, SpiMaxBleReadLength);
        return
        [
            0x02, 0x91, 0x01, 0x04, 0x00, 0x08, 0x00, 0x00,
            clampedLen, 0x7E, 0x00, 0x00,
            (byte)(address & 0xFF),
            (byte)((address >> 8) & 0xFF),
            (byte)((address >> 16) & 0xFF),
            (byte)((address >> 24) & 0xFF)
        ];
    }

    /// <summary>
    /// Parses a BLE SPI flash read response (Command 0x02 / Subcommand 0x04) received on the ACK characteristic.
    /// Response format: [8B header] [1B readLen] [3B pad] [4B address LE] [readLen bytes of flash data].
    /// </summary>
    public static bool TryParseBleFlashReadResponse(
        ReadOnlySpan<byte> ackPayload,
        uint expectedAddress,
        int minLength,
        out ReadOnlySpan<byte> flashData)
    {
        flashData = default;
        if (ackPayload.Length < 16 ||
            ackPayload[0] != 0x02 ||
            ackPayload[1] != 0x01 ||
            ackPayload[3] != 0x04)
        {
            return false;
        }

        byte returnedLen = ackPayload[8];
        uint returnedAddr = (uint)(ackPayload[12] |
                                   (ackPayload[13] << 8) |
                                   (ackPayload[14] << 16) |
                                   (ackPayload[15] << 24));
        if (returnedAddr != expectedAddress || returnedLen < minLength || ackPayload.Length < 16 + returnedLen)
        {
            return false;
        }

        flashData = ackPayload.Slice(16, returnedLen);
        return true;
    }

    /// <summary>
    /// Builds a BLE preset vibration sample command (Command 0x0A / Subcommand 0x02).
    /// Sample 0x03 plays Nintendo's official soft click-click connection confirmation pulse.
    /// </summary>
    public static byte[] BuildBleVibrationSampleCommand(byte sampleId = ConnectionConfirmHapticSampleId) =>
    [
        0x0A, 0x91, 0x01, 0x02, 0x00, 0x04, 0x00, 0x00,
        sampleId, 0x00, 0x00, 0x00
    ];

    /// <summary>
    /// Builds a BLE player-LED command packet (0x09/0x07) using the low 4-bit LED mask.
    /// </summary>
    public static byte[] BuildBlePlayerLedCommand(byte ledMask) =>
    [
        0x09, 0x91, 0x01, 0x07, 0x00, 0x08, 0x00, 0x00,
        (byte)(ledMask & 0x0F), 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ];

    /// <summary>
    /// Builds a USB vendor bulk player-LED payload for command 0x09 / subcommand 0x07.
    /// </summary>
    public static byte[] BuildUsbPlayerLedPayload(byte ledMask) =>
    [
        (byte)(ledMask & 0x0F), 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ];

    /// <summary>
    /// Identifies the Switch 2 BLE controller model carried in a Nintendo ManufacturerData payload (Company ID 0x0553)
    /// using the little-endian USB VID/PID signature: 057E:2069 (Switch 2 Pro), 057E:2067 (Joy-Con 2 L), 057E:2066 (Joy-Con 2 R).
    /// </summary>
    public static Switch2BleDeviceKind IdentifyManufacturerSignature(ReadOnlySpan<byte> payload)
    {
        if (payload.Length >= 7 && payload[3] == 0x7E && payload[4] == 0x05 && payload[6] == 0x20)
        {
            Switch2BleDeviceKind direct = MatchProductIdLowByte(payload[5]);
            if (direct != Switch2BleDeviceKind.Unknown)
            {
                return direct;
            }
        }

        for (int i = 0; i <= payload.Length - 4; i++)
        {
            if (payload[i] == 0x7E && payload[i + 1] == 0x05 && payload[i + 3] == 0x20)
            {
                Switch2BleDeviceKind matched = MatchProductIdLowByte(payload[i + 2]);
                if (matched != Switch2BleDeviceKind.Unknown)
                {
                    return matched;
                }
            }
        }

        return Switch2BleDeviceKind.Unknown;
    }

    private static Switch2BleDeviceKind MatchProductIdLowByte(byte pidLo) => pidLo switch
    {
        0x69 => Switch2BleDeviceKind.Switch2Pro,
        0x67 => Switch2BleDeviceKind.JoyCon2Left,
        0x66 => Switch2BleDeviceKind.JoyCon2Right,
        _ => Switch2BleDeviceKind.Unknown
    };

    /// <summary>
    /// Checks whether a Nintendo BLE ManufacturerData payload (Company ID 0x0553) carries
    /// the Switch 2 Pro Controller USB VID/PID signature (057E:2069 little-endian).
    /// </summary>
    public static bool HasSwitch2ProManufacturerSignature(ReadOnlySpan<byte> payload) =>
        IdentifyManufacturerSignature(payload) == Switch2BleDeviceKind.Switch2Pro;

    /// <summary>
    /// Classifies the advertising intent carried in a Nintendo Switch 2 ManufacturerData payload (Company ID 0x0553):
    /// Pairing (SYNC button held, target host MAC all 0x00), Reconnect (short button press, target host MAC present),
    /// or Wake (Home button wake-console advertisement, byte 11 = 0x81).
    /// </summary>
    public static Switch2BleAdvertisementKind IdentifyAdvertisementKind(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 18 || IdentifyManufacturerSignature(payload) == Switch2BleDeviceKind.Unknown)
        {
            return Switch2BleAdvertisementKind.Unknown;
        }

        byte flag = payload[11];
        if (flag == 0x81)
        {
            return Switch2BleAdvertisementKind.Wake;
        }

        if (flag == 0x00)
        {
            bool anyHostByte = false;
            for (int i = 12; i < 18; i++)
            {
                if (payload[i] != 0x00)
                {
                    anyHostByte = true;
                    break;
                }
            }
            return anyHostByte ? Switch2BleAdvertisementKind.Reconnect : Switch2BleAdvertisementKind.Pairing;
        }

        return Switch2BleAdvertisementKind.Unknown;
    }

    public static bool IsJoyCon2(Switch2BleDeviceKind kind) =>
        kind is Switch2BleDeviceKind.JoyCon2Left or Switch2BleDeviceKind.JoyCon2Right;

    public static string GetDefaultDisplayName(Switch2BleDeviceKind kind) => kind switch
    {
        Switch2BleDeviceKind.Switch2Pro => "Switch 2 Pro",
        Switch2BleDeviceKind.JoyCon2Left => "Joy-Con 2 (L)",
        Switch2BleDeviceKind.JoyCon2Right => "Joy-Con 2 (R)",
        _ => "Nintendo BLE Controller"
    };

    public static bool NameLooksLikeSwitch2Pro(string? localName)
    {
        if (string.IsNullOrWhiteSpace(localName)) return false;
        string trimmed = localName.Trim();
        // Exclude common IoT / smart-home wall switches (e.g. lumi.switch.acn016)
        if (trimmed.StartsWith("lumi.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("aqara", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string normalized = trimmed.Replace('_', ' ').Replace('-', ' ');
        if (normalized.Contains("joy con", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("joycon", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return normalized.Contains("pro controller", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("switch 2", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("switch2", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("switch pro", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("nintendo", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("pro2", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("pro 2", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("ns2pro", StringComparison.OrdinalIgnoreCase);
    }

    public static Switch2BleDeviceKind GuessKindFromName(string? localName)
    {
        if (string.IsNullOrWhiteSpace(localName)) return Switch2BleDeviceKind.Unknown;
        string normalized = localName.Trim().Replace('_', ' ').Replace('-', ' ');
        if (normalized.Contains("joy con", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("joycon", StringComparison.OrdinalIgnoreCase))
        {
            if (normalized.Contains("(l)", StringComparison.OrdinalIgnoreCase) ||
                normalized.EndsWith(" l", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("left", StringComparison.OrdinalIgnoreCase))
            {
                return Switch2BleDeviceKind.JoyCon2Left;
            }
            if (normalized.Contains("(r)", StringComparison.OrdinalIgnoreCase) ||
                normalized.EndsWith(" r", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("right", StringComparison.OrdinalIgnoreCase))
            {
                return Switch2BleDeviceKind.JoyCon2Right;
            }
        }
        return NameLooksLikeSwitch2Pro(localName) ? Switch2BleDeviceKind.Switch2Pro : Switch2BleDeviceKind.Unknown;
    }

    public static int ScoreSwitch2Advertisement(
        string? localName,
        bool hasNintendoCompanyId,
        IEnumerable<Guid> serviceUuids,
        Switch2BleDeviceKind manufacturerKind,
        out Switch2BleDeviceKind resolvedKind)
    {
        bool hasFd2 = serviceUuids.Contains(NotifyFd2Uuid);
        Switch2BleDeviceKind nameKind = GuessKindFromName(localName);
        resolvedKind = manufacturerKind != Switch2BleDeviceKind.Unknown
            ? manufacturerKind
            : nameKind != Switch2BleDeviceKind.Unknown
                ? nameKind
                : (hasNintendoCompanyId || hasFd2)
                    ? Switch2BleDeviceKind.Switch2Pro
                    : Switch2BleDeviceKind.Unknown;

        if (manufacturerKind == Switch2BleDeviceKind.Unknown &&
            !hasNintendoCompanyId &&
            nameKind == Switch2BleDeviceKind.Unknown &&
            !hasFd2)
        {
            return 0;
        }

        int score = 0;
        if (manufacturerKind != Switch2BleDeviceKind.Unknown) score += 100;
        if (hasFd2) score += 80;
        if (hasNintendoCompanyId) score += 40;
        if (nameKind != Switch2BleDeviceKind.Unknown) score += 25;
        if (resolvedKind == Switch2BleDeviceKind.Switch2Pro &&
            !string.IsNullOrEmpty(localName))
        {
            if (localName.Contains("Pro", StringComparison.OrdinalIgnoreCase)) score += 10;
            if (localName.Contains("Controller", StringComparison.OrdinalIgnoreCase)) score += 10;
        }
        return score;
    }

    public static int ScoreAdvertisement(
        string? localName,
        bool hasNintendoCompanyId,
        IEnumerable<Guid> serviceUuids,
        bool hasSwitch2ProSignature = false)
    {
        return ScoreSwitch2Advertisement(
            localName,
            hasNintendoCompanyId,
            serviceUuids,
            hasSwitch2ProSignature ? Switch2BleDeviceKind.Switch2Pro : Switch2BleDeviceKind.Unknown,
            out _);
    }

    /// <summary>
    /// Formats a standard 7-byte Bluetooth SIG PnP ID characteristic payload (UUID 0x2A50)
    /// into a compact non-PII diagnostic string (e.g. "057E:2067 v0001 src=2").
    /// </summary>
    public static bool TryFormatBlePnpId(ReadOnlySpan<byte> payload, out string formatted)
    {
        formatted = string.Empty;
        if (payload.Length < 7)
        {
            return false;
        }

        byte vidSource = payload[0];
        ushort vid = (ushort)(payload[1] | (payload[2] << 8));
        ushort pid = (ushort)(payload[3] | (payload[4] << 8));
        ushort version = (ushort)(payload[5] | (payload[6] << 8));
        if (vid == 0 && pid == 0)
        {
            return false;
        }

        formatted = $"{vid:X4}:{pid:X4} v{version:X4} src={vidSource}";
        return true;
    }

    /// <summary>
    /// Extracts a bounded printable ASCII string from a read-only GATT metadata characteristic
    /// (such as Firmware Revision 0x2A26 or Hardware Revision 0x2A27) for diagnostic logging.
    /// </summary>
    public static string? SanitizeDiagnosticAscii(ReadOnlySpan<byte> payload, int maxLength = 32)
    {
        if (payload.Length == 0 || maxLength <= 0)
        {
            return null;
        }

        int limit = Math.Min(payload.Length, maxLength);
        Span<char> chars = stackalloc char[limit];
        int written = 0;
        for (int i = 0; i < limit; i++)
        {
            byte b = payload[i];
            if (b == 0) break;
            if (b is >= 0x20 and <= 0x7E)
            {
                chars[written++] = (char)b;
            }
        }

        string trimmed = new string(chars[..written]).Trim();
        return trimmed.Length > 0 ? trimmed : null;
    }
}
