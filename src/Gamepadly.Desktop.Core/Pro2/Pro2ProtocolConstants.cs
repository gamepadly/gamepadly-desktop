namespace Gamepadly.Desktop.Core.Pro2;

/// <summary>
/// Publicly documented Switch 2 Pro Controller (057E:2069) BLE GATT UUIDs and read-only session initialization commands.
/// Never sends pairing-commit (0x15/0x03) or Flash/NVRAM write commands.
/// </summary>
public static class Pro2ProtocolConstants
{
    public const ushort VendorId = 0x057E;
    public const ushort ProductId = 0x2069;
    public const ushort NintendoBleCompanyId = 0x0553;
    public const ushort RequestedFd2ReportRateHz = 133;

    // Switch 2 Pro proprietary BLE GATT characteristic UUIDs
    public static readonly Guid NotifyFd2Uuid = Guid.Parse("ab7de9be-89fe-49ad-828f-118f09df7fd2");
    public static readonly Guid NotifyPrimaryUuid = Guid.Parse("7492866c-ec3e-4619-8258-32755ffcc0f8");
    public static readonly Guid AckUuid = Guid.Parse("c765a961-d9d8-4d36-a20a-5315b111836a");
    public static readonly Guid CommandUuid = Guid.Parse("649d4ac9-8eb7-4e6c-af44-1ea54fe5f005");
    public static readonly Guid RumbleUuid = Guid.Parse("cc483f51-9258-427d-a939-630c31f72b05");
    public static readonly Guid CccdUuid = Guid.Parse("00002902-0000-1000-8000-00805f9b34fb");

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
    /// </summary>
    public static readonly (byte Command, byte Subcommand, byte[] Payload)[] SafeUsbInitCommands =
    [
        (0x07, 0x01, []),
        (0x0C, 0x02, [0x27, 0x00, 0x00, 0x00]),
        (0x11, 0x01, []),
        (0x0A, 0x08, Convert.FromHexString("01FFFFFFFFFFFFFFFF3500460000000000000000")),
        (0x0C, 0x04, [0x27, 0x00, 0x00, 0x00]),
        (0x03, 0x0A, [0x05, 0x00, 0x00, 0x00]),
        (0x03, 0x0D, Convert.FromHexString("0100FFFFFFFFFFFF"))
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

    public static bool NameLooksLikeSwitch2Pro(string? localName)
    {
        if (string.IsNullOrWhiteSpace(localName)) return false;
        string normalized = localName.Replace('_', ' ').Replace('-', ' ');
        return normalized.Contains("pro controller", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("switch", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("nintendo", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("pro2", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("pro 2", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("ns2pro", StringComparison.OrdinalIgnoreCase);
    }

    public static int ScoreAdvertisement(string? localName, bool hasNintendoCompanyId, IEnumerable<Guid> serviceUuids)
    {
        bool hasFd2 = serviceUuids.Contains(NotifyFd2Uuid);
        bool nameMatch = NameLooksLikeSwitch2Pro(localName);
        if (!hasNintendoCompanyId && !nameMatch && !hasFd2)
        {
            return 0;
        }

        int score = 0;
        if (hasFd2) score += 80;
        if (hasNintendoCompanyId) score += 30;
        if (nameMatch) score += 40;
        if (!string.IsNullOrEmpty(localName) && localName.Contains("Pro", StringComparison.OrdinalIgnoreCase)) score += 10;
        if (!string.IsNullOrEmpty(localName) && localName.Contains("Controller", StringComparison.OrdinalIgnoreCase)) score += 10;
        return score;
    }
}
