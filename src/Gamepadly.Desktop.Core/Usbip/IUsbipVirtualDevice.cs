namespace Gamepadly.Desktop.Core.Usbip;

public readonly record struct UsbSetupPacket(
    byte RequestType,
    byte Request,
    ushort Value,
    ushort Index,
    ushort Length)
{
    public bool IsDeviceToHost => (RequestType & 0x80) != 0;
    public byte Type => (byte)((RequestType >> 5) & 0x03); // 0=Standard, 1=Class, 2=Vendor
    public byte Recipient => (byte)(RequestType & 0x1F);   // 0=Device, 1=Interface, 2=Endpoint
    public byte ValueHigh => (byte)(Value >> 8);
    public byte ValueLow => (byte)(Value & 0xFF);
}

public readonly record struct UsbControlResult(int Status, byte[] Data)
{
    public const int Success = 0;
    public const int ErrPipe = -32; // -EPIPE (USB STALL)

    public static UsbControlResult Ok(byte[]? data = null) => new(Success, data ?? []);
    public static UsbControlResult Stall() => new(ErrPipe, []);
}

public sealed record UsbipDeviceInfo(
    string Path,
    string BusId,
    uint BusNum,
    uint DevNum,
    uint Speed,
    ushort VendorId,
    ushort ProductId,
    ushort BcdDevice,
    byte DeviceClass,
    byte DeviceSubClass,
    byte DeviceProtocol,
    byte ConfigurationValue,
    byte NumConfigurations,
    byte NumInterfaces,
    (byte InterfaceClass, byte InterfaceSubClass, byte InterfaceProtocol)[] Interfaces);

/// <summary>
/// Abstraction of a virtual USB device exposed over the loopback USB/IP server.
/// </summary>
public interface IUsbipVirtualDevice
{
    UsbipDeviceInfo Info { get; }

    /// <summary>
    /// Handles a USB Control Transfer on Endpoint 0.
    /// </summary>
    UsbControlResult HandleControlTransfer(UsbSetupPacket setup, ReadOnlySpan<byte> outData);

    /// <summary>
    /// Handles an Interrupt/Bulk OUT transfer on a non-zero endpoint.
    /// </summary>
    int HandleEndpointOut(uint endpointNumber, ReadOnlySpan<byte> data);

    /// <summary>
    /// Waits for the next Interrupt IN payload to return to the host on the specified endpoint.
    /// Returns the payload bytes (truncated to maxLength by caller if needed), or null if cancelled/closed.
    /// </summary>
    ValueTask<byte[]?> ReadEndpointInAsync(uint endpointNumber, int maxLength, CancellationToken cancellationToken);

    /// <summary>
    /// Called when a USB/IP host attaches or detaches this device.
    /// </summary>
    void OnHostAttached();
    void OnHostDetached();
}
