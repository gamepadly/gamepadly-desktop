using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Rumble;

namespace Gamepadly.Desktop.Core.Transport;

/// <summary>
/// Unified physical controller transport contract implemented by Switch 2 Pro (BLE/USB),
/// Switch 1 Pro (USB/Bluetooth HID), and future physical controller transports.
/// </summary>
public interface IControllerTransport : IAsyncDisposable
{
    ControllerKind ControllerKind { get; }
    ControllerCapabilities Capabilities { get; }
    string TransportName { get; }
    string DeviceDescription { get; }
    bool IsConnected { get; }
    double InputRateHz { get; }
    long RumblePacketsSent { get; }
    double RumbleGain { get; set; }

    event Action<ControllerState>? StateReceived;
    event Action<string>? Disconnected;

    ValueTask SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken);
    ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken);
    ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken);
    void ResetRumbleState() { }
}
