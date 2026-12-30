using System.Buffers.Binary;
using System.Text;

namespace Gamepadly.Desktop.Core.VirtualPro1;

/// <summary>
/// Standard USB 2.0 Full-Speed and USB HID 1.11 descriptors for a virtual Nintendo Switch Pro Controller (057E:2009).
/// Clean-room implementation based on USB HID 1.11 specification and public Switch Pro protocol documentation.
/// </summary>
public static class SwitchPro1Descriptors
{
    public const ushort VendorId = 0x057E;
    public const ushort ProductId = 0x2009;
    public const ushort BcdDevice = 0x0200;

    public const byte EndpointInAddress = 0x81;
    public const byte EndpointOutAddress = 0x01;
    public const byte EndpointInNumber = 0x01;
    public const byte EndpointOutNumber = 0x01;
    public const ushort EndpointMaxPacketSize = 64;
    public const byte EndpointPollingIntervalMs = 4; // 250Hz Full-Speed interrupt polling for low-latency BLE/USB forwarding

    public const string ManufacturerString = "Nintendo Co., Ltd.";
    public const string ProductString = "Pro Controller";
    public const string SerialNumberString = "000000000001";

    /// <summary>
    /// Standard Switch Pro Controller HID Report Descriptor.
    /// - Input Report 0x30 (63 bytes): Full 60-250Hz standard mode (buttons + 12-bit sticks + 3x IMU)
    /// - Input Report 0x21 (63 bytes): Subcommand reply
    /// - Input Report 0x81 (63 bytes): USB command reply
    /// - Input Report 0x3F (11 bytes): Simple HID compatibility mode (16 buttons + Hat + 4x 16-bit axes)
    /// - Output Reports 0x01 / 0x10 / 0x80 (63 bytes each): Subcommands, HD Rumble, and USB handshake
    /// </summary>
    public static readonly byte[] HidReportDescriptor =
    [
        0x05, 0x01,       // Usage Page (Generic Desktop Controls)
        0x09, 0x05,       // Usage (Game Pad)
        0xA1, 0x01,       // Collection (Application)

        // Input Report 0x30: Standard Full Input Report (63 bytes after Report ID)
        0x85, 0x30,       //   Report ID (0x30)
        0x06, 0x00, 0xFF, //   Usage Page (Vendor Defined 0xFF00)
        0x09, 0x01,       //   Usage (0x01)
        0x15, 0x00,       //   Logical Minimum (0)
        0x26, 0xFF, 0x00, //   Logical Maximum (255)
        0x75, 0x08,       //   Report Size (8)
        0x95, 0x3F,       //   Report Count (63)
        0x81, 0x02,       //   Input (Data, Var, Abs)

        // Input Report 0x21: Subcommand Reply (63 bytes after Report ID)
        0x85, 0x21,       //   Report ID (0x21)
        0x09, 0x01,       //   Usage (0x01)
        0x75, 0x08,       //   Report Size (8)
        0x95, 0x3F,       //   Report Count (63)
        0x81, 0x02,       //   Input (Data, Var, Abs)

        // Input Report 0x81: USB Command Reply (63 bytes after Report ID)
        0x85, 0x81,       //   Report ID (0x81)
        0x09, 0x01,       //   Usage (0x01)
        0x75, 0x08,       //   Report Size (8)
        0x95, 0x3F,       //   Report Count (63)
        0x81, 0x02,       //   Input (Data, Var, Abs)

        // Input Report 0x3F: Simple HID Compatibility Mode (11 bytes after Report ID)
        0x85, 0x3F,       //   Report ID (0x3F)
        0x05, 0x09,       //   Usage Page (Button)
        0x19, 0x01,       //   Usage Minimum (Button 1)
        0x29, 0x10,       //   Usage Maximum (Button 16)
        0x15, 0x00,       //   Logical Minimum (0)
        0x25, 0x01,       //   Logical Maximum (1)
        0x75, 0x01,       //   Report Size (1)
        0x95, 0x10,       //   Report Count (16) -> 2 bytes
        0x81, 0x02,       //   Input (Data, Var, Abs)
        0x05, 0x01,       //   Usage Page (Generic Desktop)
        0x09, 0x39,       //   Usage (Hat switch)
        0x15, 0x00,       //   Logical Minimum (0)
        0x25, 0x07,       //   Logical Maximum (7)
        0x35, 0x00,       //   Physical Minimum (0)
        0x46, 0x3B, 0x01, //   Physical Maximum (315)
        0x65, 0x14,       //   Unit (Degrees)
        0x75, 0x04,       //   Report Size (4)
        0x95, 0x01,       //   Report Count (1)
        0x81, 0x42,       //   Input (Data, Var, Abs, Null)
        0x75, 0x04,       //   Report Size (4)
        0x95, 0x01,       //   Report Count (1) -> padding nibble (total 1 byte for hat)
        0x81, 0x01,       //   Input (Const)
        // Reset global Physical Min/Max and Unit so hat-switch degrees (0..315 deg) do not bleed into stick axes.
        0x35, 0x00,       //   Physical Minimum (0)
        0x45, 0x00,       //   Physical Maximum (0 -> revert to logical bounds per HID 1.11)
        0x65, 0x00,       //   Unit (None)
        0x05, 0x01,       //   Usage Page (Generic Desktop)
        0x09, 0x30,       //   Usage (X)
        0x09, 0x31,       //   Usage (Y)
        0x09, 0x32,       //   Usage (Z)
        0x09, 0x35,       //   Usage (Rz)
        0x15, 0x00,       //   Logical Minimum (0)
        0x27, 0xFF, 0xFF, 0x00, 0x00, // Logical Maximum (65535)
        0x75, 0x10,       //   Report Size (16)
        0x95, 0x04,       //   Report Count (4) -> 8 bytes (total 2+1+8 = 11 bytes)
        0x81, 0x02,       //   Input (Data, Var, Abs)

        // Output Report 0x01: Rumble + Subcommand (63 bytes after Report ID)
        0x85, 0x01,       //   Report ID (0x01)
        0x06, 0x00, 0xFF, //   Usage Page (Vendor Defined 0xFF00)
        0x09, 0x01,       //   Usage (0x01)
        0x15, 0x00,       //   Logical Minimum (0)
        0x26, 0xFF, 0x00, //   Logical Maximum (255)
        0x75, 0x08,       //   Report Size (8)
        0x95, 0x3F,       //   Report Count (63)
        0x91, 0x02,       //   Output (Data, Var, Abs)

        // Output Report 0x10: Rumble Only (63 bytes after Report ID)
        0x85, 0x10,       //   Report ID (0x10)
        0x09, 0x01,       //   Usage (0x01)
        0x75, 0x08,       //   Report Size (8)
        0x95, 0x3F,       //   Report Count (63)
        0x91, 0x02,       //   Output (Data, Var, Abs)

        // Output Report 0x80: USB Proprietary Handshake (63 bytes after Report ID)
        0x85, 0x80,       //   Report ID (0x80)
        0x09, 0x01,       //   Usage (0x01)
        0x75, 0x08,       //   Report Size (8)
        0x95, 0x3F,       //   Report Count (63)
        0x91, 0x02,       //   Output (Data, Var, Abs)

        0xC0              // End Collection
    ];

    public static readonly byte[] DeviceDescriptor =
    [
        18,                         // bLength
        0x01,                       // bDescriptorType = DEVICE
        0x00, 0x02,                 // bcdUSB = 2.00
        0x00,                       // bDeviceClass (defined at interface level)
        0x00,                       // bDeviceSubClass
        0x00,                       // bDeviceProtocol
        64,                         // bMaxPacketSize0
        (byte)(VendorId & 0xFF),
        (byte)(VendorId >> 8),
        (byte)(ProductId & 0xFF),
        (byte)(ProductId >> 8),
        (byte)(BcdDevice & 0xFF),
        (byte)(BcdDevice >> 8),
        1,                          // iManufacturer
        2,                          // iProduct
        3,                          // iSerialNumber
        1                           // bNumConfigurations
    ];

    public static byte[] BuildConfigurationDescriptor()
    {
        ushort reportDescLen = (ushort)HidReportDescriptor.Length;
        const ushort totalLength = 9 + 9 + 9 + 7 + 7; // 41 bytes
        byte[] desc = new byte[totalLength];

        // Configuration Descriptor (9 bytes)
        desc[0] = 9;
        desc[1] = 0x02; // CONFIGURATION
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(2, 2), totalLength);
        desc[4] = 1;    // bNumInterfaces
        desc[5] = 1;    // bConfigurationValue
        desc[6] = 0;    // iConfiguration
        desc[7] = 0xA0; // bmAttributes: Bus Powered + Remote Wakeup
        desc[8] = 250;  // bMaxPower: 500 mA

        // Interface 0 Descriptor (9 bytes)
        desc[9] = 9;
        desc[10] = 0x04; // INTERFACE
        desc[11] = 0;    // bInterfaceNumber
        desc[12] = 0;    // bAlternateSetting
        desc[13] = 2;    // bNumEndpoints
        desc[14] = 0x03; // bInterfaceClass = HID
        desc[15] = 0x00; // bInterfaceSubClass = None
        desc[16] = 0x00; // bInterfaceProtocol = None
        desc[17] = 0;    // iInterface

        // HID Descriptor (9 bytes)
        desc[18] = 9;
        desc[19] = 0x21; // HID
        desc[20] = 0x11; // bcdHID 1.11
        desc[21] = 0x01;
        desc[22] = 0x00; // bCountryCode
        desc[23] = 0x01; // bNumDescriptors
        desc[24] = 0x22; // bDescriptorType = REPORT
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(25, 2), reportDescLen);

        // Endpoint IN 0x81 Descriptor (7 bytes)
        desc[27] = 7;
        desc[28] = 0x05; // ENDPOINT
        desc[29] = EndpointInAddress;
        desc[30] = 0x03; // bmAttributes = Interrupt
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(31, 2), EndpointMaxPacketSize);
        desc[33] = EndpointPollingIntervalMs;

        // Endpoint OUT 0x01 Descriptor (7 bytes)
        desc[34] = 7;
        desc[35] = 0x05; // ENDPOINT
        desc[36] = EndpointOutAddress;
        desc[37] = 0x03; // bmAttributes = Interrupt
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(38, 2), EndpointMaxPacketSize);
        desc[40] = EndpointPollingIntervalMs;

        return desc;
    }

    public static byte[] BuildHidDescriptor()
    {
        ushort reportDescLen = (ushort)HidReportDescriptor.Length;
        byte[] desc = new byte[9];
        desc[0] = 9;
        desc[1] = 0x21;
        desc[2] = 0x11;
        desc[3] = 0x01;
        desc[4] = 0x00;
        desc[5] = 0x01;
        desc[6] = 0x22;
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(7, 2), reportDescLen);
        return desc;
    }

    public static byte[]? BuildStringDescriptor(byte index, string product = ProductString, string serial = SerialNumberString) => index switch
    {
        0 => [4, 0x03, 0x09, 0x04], // en-US (0x0409)
        1 => EncodeUsbString(ManufacturerString),
        2 => EncodeUsbString(product),
        3 => EncodeUsbString(serial),
        _ => null
    };

    private static byte[] EncodeUsbString(string text)
    {
        int byteCount = Encoding.Unicode.GetByteCount(text);
        byte[] desc = new byte[2 + byteCount];
        desc[0] = checked((byte)desc.Length);
        desc[1] = 0x03; // STRING
        Encoding.Unicode.GetBytes(text, 0, text.Length, desc, 2);
        return desc;
    }
}
