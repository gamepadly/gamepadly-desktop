using Gamepadly.Desktop.Core.Model;

namespace Gamepadly.Desktop.Core.Transport;

public interface IPro2Transport : IAsyncDisposable
{
    string TransportName { get; }
    string DeviceDescription { get; }
    bool IsConnected { get; }
    double InputRateHz { get; }
    long RumblePacketsSent { get; }
    double RumbleGain { get; set; }

    event Action<ControllerState>? StateReceived;
    event Action<string>? Disconnected;

    ValueTask SendRumbleAsync(ReadOnlyMemory<byte> raw02Report, bool isActive, CancellationToken cancellationToken);
    ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken);
    ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken);
}
