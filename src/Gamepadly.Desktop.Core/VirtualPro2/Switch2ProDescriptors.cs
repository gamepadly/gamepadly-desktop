using System.Text;
using Gamepadly.Desktop.Core.Usbip;

namespace Gamepadly.Desktop.Core.VirtualPro2;

// Composite gamepad only. No audio interfaces or physical device identifiers are exposed.
internal static class Switch2ProDescriptors
{
    public const string Serial = "GPDSKPRO200001";
    public const ushort Revision = 0x0210;

    private static readonly byte[] Device =
    [
        18, 1, 0, 2, 0xEF, 2, 1, 64, 0x7E, 0x05, 0x69, 0x20,
        (byte)(Revision & 255), (byte)(Revision >> 8), 1, 2, 3, 1
    ];

    // 0x05 unified input, 0x09 Pro input (21 buttons + four 12-bit axes), 0x02 rumble.
    private static readonly byte[] Report =
    [
        5, 1, 9, 5, 0xA1, 1,
        0x85, 5, 5, 0xFF, 9, 1, 0x15, 0, 0x26, 0xFF, 0, 0x95, 63, 0x75, 8, 0x81, 2,
        0x85, 9, 9, 1, 0x95, 2, 0x81, 2,
        5, 9, 0x19, 1, 0x29, 21, 0x25, 1, 0x95, 21, 0x75, 1, 0x81, 2,
        0x95, 1, 0x75, 3, 0x81, 3,
        5, 1, 9, 1, 0xA1, 0, 9, 0x30, 9, 0x31, 9, 0x33, 9, 0x35,
        0x26, 0xFF, 15, 0x95, 4, 0x75, 12, 0x81, 2, 0xC0,
        5, 0xFF, 9, 2, 0x26, 0xFF, 0, 0x95, 52, 0x75, 8, 0x81, 2,
        0x85, 2, 9, 1, 0x95, 63, 0x91, 2, 0xC0
    ];

    private static readonly byte[] Hid = [9, 0x21, 0x11, 1, 0, 1, 0x22, (byte)Report.Length, 0];
    private static readonly byte[] Configuration =
    [
        9, 2, 80, 0, 2, 1, 4, 0xC0, 250,
        8, 11, 0, 1, 3, 0, 0, 0,
        9, 4, 0, 0, 2, 3, 0, 0, 5, .. Hid,
        7, 5, 0x81, 3, 64, 0, 4, 7, 5, 1, 3, 64, 0, 4,
        8, 11, 1, 1, 0xFF, 0, 0, 0,
        9, 4, 1, 0, 2, 0xFF, 0, 0, 6,
        7, 5, 0x02, 2, 64, 0, 0, 7, 5, 0x82, 2, 64, 0, 0
    ];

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

    public static byte[]? Get(UsbSetupPacket setup) => (setup.Type, setup.Request, setup.ValueHigh) switch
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
            2 => UsbString("Switch 2 Pro Controller"),
            3 => UsbString(Serial),
            4 => UsbString("Gamepad"),
            5 => UsbString("If_Hid"),
            6 => UsbString("WinUSB"),
            0xEE => UsbString("MSFT100\u0001"),
            _ => null
        },
        _ => null
    };

    private static byte[] UsbString(string value) =>
        [(byte)(2 + 2 * value.Length), 3, .. Encoding.Unicode.GetBytes(value)];
}
