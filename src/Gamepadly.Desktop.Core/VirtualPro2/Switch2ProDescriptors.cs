using System.Text;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Usbip;

namespace Gamepadly.Desktop.Core.VirtualPro2;

// Composite gamepad only. No audio interfaces or physical device identifiers are exposed.
internal sealed class Switch2ProDescriptors
{
    public static readonly Switch2ProDescriptors Pro = new(null, Pro2ProtocolConstants.ProductId, "Switch 2 Pro Controller", "GPDSKPRO200001", 9);
    public static readonly Switch2ProDescriptors Left = new(JoyCon2Side.Left, Pro2ProtocolConstants.JoyCon2LeftProductId, "Joy-Con 2 (L)", "GPDSKJ2L000001", 7);
    public static readonly Switch2ProDescriptors Right = new(JoyCon2Side.Right, Pro2ProtocolConstants.JoyCon2RightProductId, "Joy-Con 2 (R)", "GPDSKJ2R000001", 8);

    public JoyCon2Side? Side { get; }
    public string Serial { get; }
    public string Product { get; }
    public ushort ProductId { get; }
    public byte InputId { get; }
    public byte OutputId => Side.HasValue ? (byte)1 : (byte)2;
    public ushort Revision => Side.HasValue ? (ushort)0x0100 : (ushort)0x0210;

    private readonly byte[] Device, Report, Hid, Configuration;

    private Switch2ProDescriptors(JoyCon2Side? side, ushort pid, string name, string serial, byte inputId)
    {
        (Side, ProductId, Product, Serial, InputId) = (side, pid, name, serial, inputId);
        Device =
        [
            18, 1, 0, 2, 0xEF, 2, 1, 64, 0x7E, 0x05, (byte)pid, (byte)(pid >> 8),
            (byte)(Revision & 255), (byte)(Revision >> 8), 1, 2, 3, 1
        ];

        // SDL can select 0x05 for the right Joy-Con. Give that report distinct
        // button and axis usages so Raw Input can release each report's keys
        // independently. The HID report IDs and wire bytes stay unchanged.
        bool right = side == JoyCon2Side.Right;
        ReadOnlySpan<byte> header = right
            ? [0x85, InputId, 5, 0xFF, 9, 1, 0x15, 0, 0x26, 0xFF, 0, 0x95, 2, 0x75, 8, 0x81, 2]
            : [
                0x85, 5, 5, 0xFF, 9, 1, 0x15, 0, 0x26, 0xFF, 0, 0x95, 63, 0x75, 8, 0x81, 2,
                0x85, InputId, 9, 1, 0x95, 2, 0x81, 2
            ];
        ReadOnlySpan<byte> rightUnified = right ? [
            0x85, 5, 9, 1, 0x95, 4, 0x81, 2, // timestamp
            5, 9, 0x19, 17, 0x29, 32, 0x25, 1, 0x95, 16, 0x75, 1, 0x81, 2, // bytes 5-6
            5, 0xFF, 9, 1, 0x26, 0xFF, 0, 0x95, 7, 0x75, 8, 0x81, 2,
            5, 1, 9, 1, 0xA1, 0, 9, 0x32, 9, 0x33, 0x26, 0xFF, 15, 0x95, 2,
            0x75, 12, 0x81, 2, 0xC0, // bytes 14-16, Z/Rx
            5, 0xFF, 9, 2, 0x26, 0xFF, 0, 0x95, 47, 0x75, 8, 0x81, 2
        ] : [];
        // The native report has one stick per Joy-Con or two on Pro.
        ReadOnlySpan<byte> controls = side.HasValue
            ? [
                5, 9, 0x19, 1, 0x29, 16, 0x25, 1, 0x95, 16, 0x75, 1, 0x81, 2,
                5, 0xFF, 9, 1, 0x26, 0xFF, 0, 0x95, 1, 0x75, 8, 0x81, 2,
                5, 1, 9, 1, 0xA1, 0, 9, 0x30, 9, 0x31, 0x26, 0xFF, 15, 0x95, 2
            ]
            : [
                5, 9, 0x19, 1, 0x29, 21, 0x25, 1, 0x95, 21, 0x75, 1, 0x81, 2,
                0x95, 1, 0x75, 3, 0x81, 3,
                5, 1, 9, 1, 0xA1, 0, 9, 0x30, 9, 0x31, 9, 0x33, 9, 0x35, 0x26, 0xFF, 15, 0x95, 4
            ];
        Report =
        [
            5, 1, 9, 5, 0xA1, 1,
            .. header,
            .. controls, 0x75, 12, 0x81, 2, 0xC0,
            5, 0xFF, 9, 2, 0x26, 0xFF, 0, 0x95, (byte)(side.HasValue ? 55 : 52), 0x75, 8, 0x81, 2,
            .. rightUnified,
            0x85, OutputId, 9, 1, 0x95, 63, 0x91, 2, 0xC0
        ];

        Hid = [9, 0x21, 0x11, 1, 0, 1, 0x22, (byte)Report.Length, 0];
        Configuration =
        [
            9, 2, 80, 0, 2, 1, 4, 0xC0, 250,
            8, 11, 0, 1, 3, 0, 0, 0,
            9, 4, 0, 0, 2, 3, 0, 0, 5, .. Hid,
            7, 5, 0x81, 3, 64, 0, 4, 7, 5, 1, 3, 64, 0, 4,
            8, 11, 1, 1, 0xFF, 0, 0, 0,
            9, 4, 1, 0, 2, 0xFF, 0, 0, 6,
            7, 5, 0x02, 2, 64, 0, 0, 7, 5, 0x82, 2, 64, 0, 0
        ];
    }

    // Microsoft OS 1.0 descriptors bind only interface 1 to WinUSB.
    private static readonly byte[] CompatibleId =
    [
        40, 0, 0, 0, 0, 1, 4, 0, 1, 0, 0, 0, 0, 0, 0, 0,
        1, 1, .. "WINUSB"u8, .. new byte[16]
    ];
    private static readonly byte[] Properties =
    [
        142, 0, 0, 0, 0, 1, 5, 0, 1, 0, 132, 0, 0, 0, 1, 0, 0, 0,
        40, 0, .. Encoding.Unicode.GetBytes("DeviceInterfaceGUID\0"),
        78, 0, 0, 0, .. Encoding.Unicode.GetBytes("{6F13725E-EF0E-4FD3-AE5F-B2DE989EC825}\0")
    ];

    public byte[]? Get(UsbSetupPacket setup) => (setup.Type, setup.Request, setup.ValueHigh) switch
    {
        (2, _, _) when setup.Index == 4 => CompatibleId,
        (2, _, _) when setup.Index == 5 => Properties,
        (0, 6, 1) => Device,
        (0, 6, 2) => Configuration,
        (0, 6, 0x21) => Hid,
        (0, 6, 0x22) => Report,
        (0, 6, 3) => setup.ValueLow switch
        {
            0 => [4, 3, 9, 4],
            1 => UsbString("Nintendo"),
            2 or 5 => UsbString(Product),
            3 => UsbString(Serial),
            4 => UsbString("Gamepad"),
            6 => UsbString("WinUSB"),
            0xEE => UsbString("MSFT100\u0001"),
            _ => null
        },
        _ => null
    };

    private static byte[] UsbString(string value) =>
        [(byte)(2 + 2 * value.Length), 3, .. Encoding.Unicode.GetBytes(value)];
}
