using Gamepadly.Desktop.Core.Model;

namespace Gamepadly.Desktop.Windows.Transport;

public readonly record struct WirelessScanTarget(ControllerKind? Kind)
{
    public string? ModelName => Kind switch
    {
        ControllerKind.Switch1Pro => "Switch Pro",
        ControllerKind.Switch2Pro => "Switch 2 Pro",
        ControllerKind.JoyCon2Pair => "Joy-Con 2",
        _ => null
    };

    public string Status => $"Scanning for {ModelName ?? "Switch Pro / Joy-Con 2"}...";
}

internal sealed class ControllerNotFoundException(WirelessScanTarget target) : TimeoutException(
    target.Kind == ControllerKind.JoyCon2Pair
        ? "No Joy-Con 2 BLE advertisement detected. Long-press the sync button on the magnetic rail until the LEDs flash and retry."
        : $"No {target.ModelName ?? "Switch Pro or Joy-Con 2"} Bluetooth controller found. Long-press the sync button until the LEDs flash and retry.")
{
    public WirelessScanTarget Target { get; } = target;
}
