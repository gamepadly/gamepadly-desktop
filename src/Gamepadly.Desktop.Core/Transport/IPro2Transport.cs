using System.Runtime.CompilerServices;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Rumble;

namespace Gamepadly.Desktop.Core.Transport;

public interface IPro2Transport : IControllerTransport
{
    private static readonly ConditionalWeakTable<IPro2Transport, Switch1ToPro2RumbleTranslator> DefaultTranslators = new();

    ControllerKind IControllerTransport.ControllerKind => ControllerKind.Switch2Pro;
    ControllerCapabilities IControllerTransport.Capabilities => ControllerCapabilities.Switch2Pro;

    ValueTask SendRumbleAsync(ReadOnlyMemory<byte> raw02Report, bool isActive, CancellationToken cancellationToken);

    void IControllerTransport.ResetRumbleState()
    {
        if (DefaultTranslators.TryGetValue(this, out Switch1ToPro2RumbleTranslator? translator))
        {
            lock (translator)
            {
                translator.Reset();
            }
        }
    }

    ValueTask IControllerTransport.SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken)
    {
        switch (command.Kind)
        {
            case RumbleCommandKind.Neutral:
                if (DefaultTranslators.TryGetValue(this, out Switch1ToPro2RumbleTranslator? neutralTranslator))
                {
                    lock (neutralTranslator)
                    {
                        neutralTranslator.Reset();
                    }
                }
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
                Switch1ToPro2RumbleTranslator translator = DefaultTranslators.GetOrCreateValue(this);
                byte[] pro1Raw02;
                bool pro1Active;
                lock (translator)
                {
                    if (!translator.TryTranslate(command.Pro1HdRumble8.Span, out pro1Raw02, out pro1Active))
                    {
                        return ValueTask.CompletedTask;
                    }
                }
                return SendRumbleAsync(pro1Raw02, pro1Active, cancellationToken);

            default:
                return ValueTask.CompletedTask;
        }
    }
}
