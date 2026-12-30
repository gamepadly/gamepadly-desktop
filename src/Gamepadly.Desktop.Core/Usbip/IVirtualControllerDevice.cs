using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.VirtualPro1;
using Gamepadly.Desktop.Core.VirtualPro2;
using Gamepadly.Desktop.Core.VirtualXbox360;

namespace Gamepadly.Desktop.Core.Usbip;

/// <summary>
/// Virtual controller on top of the loopback USB/IP server.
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

public static class VirtualControllerFactory
{
    public static IVirtualControllerDevice CreateJoyCon(
        VirtualOutputProfile profile, JoyCon2Side side, Action<string>? log = null)
    {
        // Keep side identities stable regardless of connection order or companion hot-plug.
        var (bus, number) = side == JoyCon2Side.Left ? ("1-1", 1u) : ("1-2", 2u);
        return profile switch
        {
            VirtualOutputProfile.JoyCon2 => new VirtualSwitch2ProDevice(bus, number, side),
            VirtualOutputProfile.JoyCon1 => new VirtualSwitchPro1Device(bus, number, log, side),
            _ => throw new ArgumentOutOfRangeException(nameof(profile))
        };
    }

    public static IVirtualControllerDevice Create(
        VirtualOutputProfile profile, string busId, FaceButtonLayout layout, Action<string>? log = null) =>
        profile switch
        {
            VirtualOutputProfile.Switch2Pro => new VirtualSwitch2ProDevice(busId),
            VirtualOutputProfile.SwitchPro1 => new VirtualSwitchPro1Device(busId, log: log),
            VirtualOutputProfile.Xbox360 => new VirtualXbox360Device(busId, faceButtonLayout: layout, log: log),
            _ => throw new ArgumentOutOfRangeException(nameof(profile))
        };
}
