using System.Buffers.Binary;
using System.Text;
using Gamepadly.Desktop.Core.Pro2;

namespace Gamepadly.Desktop.Core.VirtualPro2;

/// <summary>Session commands on interface 1. No vendor command is forwarded to hardware.</summary>
internal sealed class Switch2ProCommands(Switch2ProDescriptors model)
{
    private const uint FactoryBase = 0x13000;
    private readonly byte[] _factory = BuildFactoryData(model);
    private byte _mask;
    private byte _features;
    private bool _hidDefaults;
    private bool _sdlRightGripSetup;
    // HID-only clients can use motion and rumble without changing the WinUSB feature handshake.
    public byte Features => _hidDefaults ? (byte)0x24 : _features;
    public byte ReportId { get; private set; } = model.InputId;
    public byte PlayerLeds { get; private set; }
    // Null until WinUSB configures input or the HID-only fallback starts.
    public bool? Streaming { get; private set; }

    public void StartHidInput()
    {
        _hidDefaults = true;
        Streaming = true;
    }

    public byte[] Respond(ReadOnlySpan<byte> request)
    {
        byte cmd = request[0], sub = request[3];
        byte value = request[5] > 0 ? request[8] : (byte)0;
        // SDL enables charging-grip buttons immediately before selecting the report format.
        bool afterSdlGrip = _sdlRightGripSetup;
        _sdlRightGripSetup = model.InputId == 0x08 && _mask == 0x27 &&
            (cmd, sub, request[5], value) == (0x08, 0x02, 4, 1);
        byte[] payload = [];
        switch (cmd, sub)
        {
            case (0x02, 0x01 or 0x04) when request[5] >= 8:
                uint address = BinaryPrimitives.ReadUInt32LittleEndian(request[12..]);
                int count = sub == 1 ? 64 : Math.Min((int)value, 80);
                payload = ReadCalibration(address, count);
                break;
            case (0x03, 0x03 or 0x0D):
                Streaming = sub == 0x0D || value != 0;
                payload = [1, 0, 0, 0];
                break;
            case (0x03, 0x0A) when value == 0x05 || value == model.InputId:
                Streaming ??= false;
                // SDL 3.5 in Steam inverts both axes for sideways Joy-Con (R) on 0x08.
                // Its unified decoder handles both sideways and paired play with native axes.
                ReportId = afterSdlGrip && request[5] == 4 && value == 0x08 ? (byte)0x05 : value;
                break;
            case (0x07, 0x01):
                payload = [0];
                break;
            case (0x09, 0x07):
                PlayerLeds = (byte)(value & 15);
                break;
            case (0x0C, 0x01):
                payload = [0, 0, 0, 0, _mask, 0, 0, 0, _features, 0, 0, 0];
                break;
            case (0x0C, 0x02 or 0x03 or 0x04 or 0x05):
                Streaming ??= false;
                _hidDefaults = false;
                switch (sub)
                {
                    case 2: _mask = (byte)(value & (model.Side.HasValue ? Pro2ProtocolConstants.JoyCon2FeatureMask : 0x27)); break;
                    case 3: _features = _mask = 0; break;
                    case 4: _features |= (byte)(value & _mask); break;
                    case 5: _features &= (byte)~(value & _mask); break;
                }
                payload = new byte[4];
                break;
            case (0x10, 0x01):
                payload = [1, 1, 5, 2, 12, 0, 0, 0, 255, 255, 255, 255];
                break;
            case (0x11, 0x01):
                payload = [1, 0, 0, 0];
                break;
            case (0x11, 0x03):
                payload = Convert.FromHexString("01200300000AE81C3B797D8B3A0AE89C4258A00B420AE89C4158A00B41");
                break;
            case (0x01, 0x0C):
                payload = [0x61, 0x12, 0x50, 0x10];
                break;
        }
        return [cmd, 1, 0, sub, 0, 0xF8, 0, 0, .. payload];
    }

    private byte[] ReadCalibration(uint address, int count)
    {
        byte[] data = new byte[count + 8];
        data[0] = (byte)count;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), address);
        // Unprogrammed user calibration tells the host to use the normalized factory range.
        for (int i = 0; i < count; i++)
        {
            long offset = (long)address + i - FactoryBase;
            data[i + 8] = offset >= 0 && offset < _factory.Length ? _factory[offset] : (byte)0xFF;
        }
        return data;
    }

    private static byte[] BuildFactoryData(Switch2ProDescriptors model)
    {
        byte[] data = new byte[0x140];
        Array.Fill(data, (byte)0xFF);
        data.AsSpan(0, 18).Clear();
        data[0] = 1;
        Encoding.ASCII.GetBytes(model.Serial, data.AsSpan(2));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x12), Pro2ProtocolConstants.VendorId);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x14), model.ProductId);
        data.AsSpan(0x40, 16).Clear();
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(0x40), 25f);
        data.AsSpan(0x100, 24).Clear();
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(0x114), 9.80665f);
        // StickNormalizer already applied physical calibration. Center 2048, +2047, -2048.
        ReadOnlySpan<byte> stick = [0, 8, 0x80, 0xFF, 0xF7, 0x7F, 0, 8, 0x80];
        stick.CopyTo(data.AsSpan((int)(Pro2ProtocolConstants.SpiFactoryPrimaryStickAddress - FactoryBase)));
        stick.CopyTo(data.AsSpan((int)(Pro2ProtocolConstants.SpiFactorySecondaryStickAddress - FactoryBase)));
        return data;
    }
}
