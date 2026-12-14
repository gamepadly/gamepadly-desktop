using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Rumble;

namespace Gamepadly.Desktop.Core.Usbip;

/// <summary>
/// Unified virtual controller interface shared by VirtualSwitchPro1Device and VirtualXbox360Device
/// on top of the loopback USB/IP server.
/// </summary>
public interface IVirtualControllerDevice : IUsbipVirtualDevice, IDisposable
{
    VirtualOutputProfile OutputProfile { get; }
    string DeviceDisplayName { get; }
    byte StatusCode { get; }
    bool ImuEnabled { get; }
    byte PlayerLedMask { get; }

    event Action<RumbleCommand>? RumbleCommandReceived;
    event Action<byte>? PlayerLedChanged;
    event Action<bool>? HostAttachmentChanged;

    void UpdateInputState(ControllerState state);
}
