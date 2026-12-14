using System.Buffers.Binary;
using System.Text;

namespace Gamepadly.Desktop.Core.VirtualXbox360;

/// <summary>
/// Clean-room USB 2.0 Full-Speed descriptors and Microsoft OS/XUSB capability responses
/// for a retail wired Xbox 360 Controller (045E:028E) bound natively by Windows xusb22.sys.
/// </summary>
public static class Xbox360Descriptors
{
    public const ushort VendorId = 0x045E;
    public const ushort ProductId = 0x028E;
    public const ushort BcdDevice = 0x0114;

    public const byte DeviceClass = 0xFF;
    public const byte DeviceSubClass = 0xFF;
    public const byte DeviceProtocol = 0xFF;

    public const byte InterfaceClass = 0xFF;
    public const byte InterfaceSubClass = 0x5D;
    public const byte InterfaceProtocol = 0x01;

    public const byte EndpointInAddress = 0x81;
    public const byte EndpointOutAddress = 0x01;
    public const byte EndpointInNumber = 0x01;
    public const byte EndpointOutNumber = 0x01;
    public const ushort EndpointMaxPacketSize = 32;
    public const byte EndpointInPollingIntervalMs = 4;  // 250Hz Full-Speed interrupt polling
    public const byte EndpointOutPollingIntervalMs = 8; // 125Hz rumble/LED output polling

    // Use a dedicated vendor code (0x20) distinct from XUSB GET_CAPABILITIES (0x01)
    // so Windows MS OS Extended Properties probes (wIndex=0x0005) never collide with XUSB.
    public const byte MsOsVendorCode = 0x20;
    public const ushort MsOsExtendedCompatIdIndex = 0x0004;
    public const ushort MsOsExtendedPropertiesIndex = 0x0005;

    public const string ManufacturerString = "Microsoft Corporation";
    public const string ProductString = "Controller";
    public const string SerialNumberString = "0000001";

    /// <summary>
    /// Standard 18-byte USB 2.0 Full-Speed Device Descriptor for wired Xbox 360 Controller (045E:028E).
    /// </summary>
    public static readonly byte[] DeviceDescriptor =
    [
        18,                         // bLength
        0x01,                       // bDescriptorType = DEVICE
        0x00, 0x02,                 // bcdUSB = 2.00
        DeviceClass,                // bDeviceClass = 0xFF (Vendor-specific)
        DeviceSubClass,             // bDeviceSubClass = 0xFF
        DeviceProtocol,             // bDeviceProtocol = 0xFF
        0x08,                       // bMaxPacketSize0 = 8 bytes (retail Xbox 360 wired)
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

    /// <summary>
    /// 17-byte Xbox 360 XUSB class-specific descriptor (type 0x21) placed directly after Interface 0.
    /// Declares EP 0x81 (20-byte IN reports) and EP 0x01 (8-byte OUT rumble/LED reports) for xusb22.sys.
    /// </summary>
    public static readonly byte[] InterfaceClassSpecificDescriptor =
    [
        0x11, // bLength = 17 bytes
        0x21, // bDescriptorType = 0x21 (XUSB class-specific)
        0x00, 0x01, 0x01, 0x25,
        EndpointInAddress,  // 0x81 IN endpoint
        0x14,               // 20-byte IN report length
        0x00, 0x00, 0x00, 0x00, 0x13,
        EndpointOutAddress, // 0x01 OUT endpoint
        0x08,               // 8-byte OUT report length
        0x00, 0x00
    ];

    /// <summary>
    /// Microsoft OS String Descriptor (index 0xEE): "MSFT100" + bMS_VendorCode = 0x01.
    /// </summary>
    public static readonly byte[] MsOsStringDescriptor =
    [
        18, 0x03,
        (byte)'M', 0x00,
        (byte)'S', 0x00,
        (byte)'F', 0x00,
        (byte)'T', 0x00,
        (byte)'1', 0x00,
        (byte)'0', 0x00,
        (byte)'0', 0x00,
        MsOsVendorCode,
        0x00
    ];

    /// <summary>
    /// 40-byte Microsoft Extended Compatible ID OS Feature Descriptor (wIndex = 0x0004)
    /// advertising Compatible ID "XUSB10" for Interface 0.
    /// </summary>
    public static readonly byte[] MsOsExtendedCompatIdDescriptor = BuildMsOsExtendedCompatIdDescriptor();

    /// <summary>
    /// Standard 20-byte XUSB input capability mask returned for Vendor Interface IN (0xC1, bRequest=0x01, wValue=0x0100).
    /// </summary>
    public static readonly byte[] InputCapabilitiesResponse =
    [
        0x00, 0x14,
        0xFF, 0xF7, // All standard buttons & D-Pad supported
        0xFF, 0xFF, // Left & right triggers
        0xC0, 0xFF, // Left stick X
        0xC0, 0xFF, // Left stick Y
        0xC0, 0xFF, // Right stick X
        0xC0, 0xFF, // Right stick Y
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ];

    /// <summary>
    /// Standard 8-byte XUSB output/rumble capability mask returned for Vendor Interface IN (0xC1, bRequest=0x01, wValue=0x0000).
    /// </summary>
    public static readonly byte[] OutputCapabilitiesResponse =
    [
        0x00, 0x08, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0x00
    ];

    /// <summary>
    /// Builds the 49-byte Configuration Descriptor:
    /// Config (9B) + Interface 0 (9B) + XUSB Class-Specific (17B) + EP 0x81 IN (7B) + EP 0x01 OUT (7B).
    /// </summary>
    public static byte[] BuildConfigurationDescriptor()
    {
        const ushort totalLength = 9 + 9 + 17 + 7 + 7; // 49 bytes
        byte[] desc = new byte[totalLength];

        // Configuration Descriptor (9 bytes)
        desc[0] = 9;
        desc[1] = 0x02; // CONFIGURATION
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(2, 2), totalLength);
        desc[4] = 1;    // bNumInterfaces (single primary gamepad control interface)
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
        desc[14] = InterfaceClass;
        desc[15] = InterfaceSubClass;
        desc[16] = InterfaceProtocol;
        desc[17] = 0;    // iInterface

        // Xbox 360 Class-Specific Descriptor (17 bytes, offset 18..34)
        InterfaceClassSpecificDescriptor.CopyTo(desc, 18);

        // Endpoint IN 0x81 Descriptor (7 bytes, offset 35..41)
        desc[35] = 7;
        desc[36] = 0x05; // ENDPOINT
        desc[37] = EndpointInAddress;
        desc[38] = 0x03; // bmAttributes = Interrupt
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(39, 2), EndpointMaxPacketSize);
        desc[41] = EndpointInPollingIntervalMs;

        // Endpoint OUT 0x01 Descriptor (7 bytes, offset 42..48)
        desc[42] = 7;
        desc[43] = 0x05; // ENDPOINT
        desc[44] = EndpointOutAddress;
        desc[45] = 0x03; // bmAttributes = Interrupt
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(46, 2), EndpointMaxPacketSize);
        desc[48] = EndpointOutPollingIntervalMs;

        return desc;
    }

    public static byte[]? BuildStringDescriptor(byte index) => index switch
    {
        0 => [4, 0x03, 0x09, 0x04], // en-US (0x0409)
        1 => EncodeUsbString(ManufacturerString),
        2 => EncodeUsbString(ProductString),
        3 => EncodeUsbString(SerialNumberString),
        0xEE => MsOsStringDescriptor,
        _ => null
    };

    private static byte[] BuildMsOsExtendedCompatIdDescriptor()
    {
        byte[] desc = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(desc.AsSpan(0, 4), 40u); // dwLength
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(4, 2), 0x0100); // bcdVersion 1.00
        BinaryPrimitives.WriteUInt16LittleEndian(desc.AsSpan(6, 2), MsOsExtendedCompatIdIndex); // wIndex = 0x0004
        desc[8] = 1; // bCount = 1 function section

        // Function Section (offset 16..39)
        desc[16] = 0; // bFirstInterfaceNumber = 0
        desc[17] = 1; // bReserved1 = 1
        "XUSB10"u8.CopyTo(desc.AsSpan(18, 8)); // compatibleID (null-padded to 8 bytes)
        return desc;
    }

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
