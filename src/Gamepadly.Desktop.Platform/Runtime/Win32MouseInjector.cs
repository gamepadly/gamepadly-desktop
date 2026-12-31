using System.Runtime.InteropServices;
using Gamepadly.Desktop.Core.JoyCon2;

namespace Gamepadly.Desktop.Platform.Runtime;

/// <summary>
/// Abstraction over OS mouse injection so optical mouse logic can be tested without touching the host cursor.
/// </summary>
public interface IMouseInjector
{
    void Apply(OpticalMouseOutput output);
    void ReleaseAllButtons();
}

/// <summary>
/// Pure user-mode Windows mouse injector backed by user32.dll SendInput (zero kernel drivers).
/// Tracks pressed mouse buttons locally so ReleaseAllButtons() guarantees no stuck clicks on disconnect or exit.
/// </summary>
public sealed class Win32MouseInjector : IMouseInjector
{
    private const uint InputMouse = 0;

    private const uint MouseEventFMove = 0x0001;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint MouseEventFRightDown = 0x0008;
    private const uint MouseEventFRightUp = 0x0010;
    private const uint MouseEventFMiddleDown = 0x0020;
    private const uint MouseEventFMiddleUp = 0x0040;
    private const uint MouseEventFWheel = 0x0800;

    private readonly object _gate = new();
    private OpticalMouseButtons _heldButtons;

    public static int InputStructSize => Marshal.SizeOf<Input>();

    public void Apply(OpticalMouseOutput output)
    {
        if (!output.HasAnyAction)
        {
            return;
        }

        lock (_gate)
        {
            Span<Input> batch = stackalloc Input[8];
            int count = 0;

            if (output.DeltaX != 0 || output.DeltaY != 0)
            {
                batch[count++] = CreateMouseInput(output.DeltaX, output.DeltaY, 0, MouseEventFMove);
            }

            if ((output.PressedButtons & OpticalMouseButtons.Left) != 0 &&
                (_heldButtons & OpticalMouseButtons.Left) == 0)
            {
                batch[count++] = CreateMouseInput(0, 0, 0, MouseEventFLeftDown);
                _heldButtons |= OpticalMouseButtons.Left;
            }
            if ((output.PressedButtons & OpticalMouseButtons.Right) != 0 &&
                (_heldButtons & OpticalMouseButtons.Right) == 0)
            {
                batch[count++] = CreateMouseInput(0, 0, 0, MouseEventFRightDown);
                _heldButtons |= OpticalMouseButtons.Right;
            }
            if ((output.PressedButtons & OpticalMouseButtons.Middle) != 0 &&
                (_heldButtons & OpticalMouseButtons.Middle) == 0)
            {
                batch[count++] = CreateMouseInput(0, 0, 0, MouseEventFMiddleDown);
                _heldButtons |= OpticalMouseButtons.Middle;
            }

            if ((output.ReleasedButtons & OpticalMouseButtons.Left) != 0 &&
                (_heldButtons & OpticalMouseButtons.Left) != 0)
            {
                batch[count++] = CreateMouseInput(0, 0, 0, MouseEventFLeftUp);
                _heldButtons &= ~OpticalMouseButtons.Left;
            }
            if ((output.ReleasedButtons & OpticalMouseButtons.Right) != 0 &&
                (_heldButtons & OpticalMouseButtons.Right) != 0)
            {
                batch[count++] = CreateMouseInput(0, 0, 0, MouseEventFRightUp);
                _heldButtons &= ~OpticalMouseButtons.Right;
            }
            if ((output.ReleasedButtons & OpticalMouseButtons.Middle) != 0 &&
                (_heldButtons & OpticalMouseButtons.Middle) != 0)
            {
                batch[count++] = CreateMouseInput(0, 0, 0, MouseEventFMiddleUp);
                _heldButtons &= ~OpticalMouseButtons.Middle;
            }

            if (output.WheelDelta != 0)
            {
                batch[count++] = CreateMouseInput(0, 0, unchecked((uint)output.WheelDelta), MouseEventFWheel);
            }

            if (count > 0)
            {
                SendBatch(batch[..count]);
            }
        }
    }

    public void ReleaseAllButtons()
    {
        lock (_gate)
        {
            if (_heldButtons == OpticalMouseButtons.None)
            {
                return;
            }

            Span<Input> batch = stackalloc Input[3];
            int count = 0;

            if ((_heldButtons & OpticalMouseButtons.Left) != 0)
            {
                batch[count++] = CreateMouseInput(0, 0, 0, MouseEventFLeftUp);
            }
            if ((_heldButtons & OpticalMouseButtons.Right) != 0)
            {
                batch[count++] = CreateMouseInput(0, 0, 0, MouseEventFRightUp);
            }
            if ((_heldButtons & OpticalMouseButtons.Middle) != 0)
            {
                batch[count++] = CreateMouseInput(0, 0, 0, MouseEventFMiddleUp);
            }

            _heldButtons = OpticalMouseButtons.None;
            if (count > 0)
            {
                SendBatch(batch[..count]);
            }
        }
    }

    private static Input CreateMouseInput(int dx, int dy, uint mouseData, uint flags) => new()
    {
        Type = InputMouse,
        Union = new InputUnion
        {
            Mouse = new MouseInput
            {
                Dx = dx,
                Dy = dy,
                MouseData = mouseData,
                Flags = flags,
                Time = 0,
                ExtraInfo = nuint.Zero
            }
        }
    };

    private static void SendBatch(ReadOnlySpan<Input> inputs)
    {
        if (inputs.IsEmpty) return;
        try
        {
            _ = SendInput((uint)inputs.Length, ref MemoryMarshal.GetReference(inputs), Marshal.SizeOf<Input>());
        }
        catch
        {
            // Non-fatal if desktop session is locked / UAC secure desktop is active.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeybdInput Keyboard;
        [FieldOffset(0)] public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Message;
        public ushort ParamL;
        public ushort ParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, ref Input pInputs, int cbSize);
}
