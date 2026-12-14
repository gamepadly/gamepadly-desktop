using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Rumble;

namespace Gamepadly.Desktop.Core.Transport;

public interface IPro2Transport : IControllerTransport
{
    ControllerKind IControllerTransport.ControllerKind => ControllerKind.Switch2Pro;
    ControllerCapabilities IControllerTransport.Capabilities => ControllerCapabilities.Switch2Pro;

    ValueTask SendRumbleAsync(ReadOnlyMemory<byte> raw02Report, bool isActive, CancellationToken cancellationToken);

    ValueTask IControllerTransport.SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken)
    {
        switch (command.Kind)
        {
            case RumbleCommandKind.Neutral:
                return SendNeutralRumbleAsync(cancellationToken);

            case RumbleCommandKind.DualMotor:
                if (XboxRumbleToHdRumbleSynthesizer.TryEncodeToPro2Raw02(
                        command.LargeMotor,
                        command.SmallMotor,
                        out byte[] dualRaw02,
                        out bool dualActive))
                {
                    return SendRumbleAsync(dualRaw02, dualActive, cancellationToken);
                }
                return ValueTask.CompletedTask;

            case RumbleCommandKind.Pro1RawHdRumble:
                var translator = new Switch1ToPro2RumbleTranslator();
                if (translator.TryTranslate(command.Pro1HdRumble8.Span, out byte[] pro1Raw02, out bool pro1Active))
                {
                    return SendRumbleAsync(pro1Raw02, pro1Active, cancellationToken);
                }
                return ValueTask.CompletedTask;

            default:
                return ValueTask.CompletedTask;
        }
    }
}
