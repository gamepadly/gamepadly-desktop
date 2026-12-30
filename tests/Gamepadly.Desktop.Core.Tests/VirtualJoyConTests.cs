using System.Buffers.Binary;
using System.Text;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Usbip;
using Xunit;
using static Gamepadly.Desktop.Core.Model.ControllerButtons;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class VirtualJoyConTests
{
    private static ControllerState State(JoyCon2Side side, bool mouse = false)
    {
        var frame = new JoyCon2SideFrame(side,
            side == JoyCon2Side.Right ? A | ZR | RightSR | C | Plus : DPadLeft | LeftSL | Minus | L,
            0x123, 0x456, 1300, 1500, true, new(12, 23, 4096, 30, 40, 50), 123,
            new(7, 77, true, false, false, 3840), new(32, -2, 13, 42, true), 220);
        return JoyCon2PairCombiner.BuildSideState(frame, mouse);
    }

    [Theory]
    [InlineData(VirtualOutputProfile.JoyCon2, 0x2067, 0x2066)]
    [InlineData(VirtualOutputProfile.JoyCon1, 0x2006, 0x2007)]
    public void SplitDevicesHaveDistinctStableUsbIdentities(VirtualOutputProfile profile, int leftPid, int rightPid)
    {
        using var right = VirtualControllerFactory.CreateJoyCon(profile, JoyCon2Side.Right);
        using var left = VirtualControllerFactory.CreateJoyCon(profile, JoyCon2Side.Left);
        static string Read(IVirtualControllerDevice d, int index) =>
            Encoding.Unicode.GetString(d.HandleControlTransfer(new(0x80, 6, (ushort)(0x300 + index), 0, 255), []).Data.AsSpan(2));
        Assert.NotEqual(left.Info.BusId, right.Info.BusId);
        Assert.NotEqual(Read(left, 3), Read(right, 3));
        foreach (var (device, pid, suffix) in new[] { (left, leftPid, "(L)"), (right, rightPid, "(R)") })
        {
            Assert.Equal(pid, device.Info.ProductId);
            Assert.Equal(profile, device.OutputProfile);
            var descriptor = device.HandleControlTransfer(new(0x80, 6, 0x100, 0, 18), []).Data;
            Assert.Equal(pid, BinaryPrimitives.ReadUInt16LittleEndian(descriptor.AsSpan(10)));
            Assert.Equal((profile == VirtualOutputProfile.JoyCon2 ? "Joy-Con 2 " : "Joy-Con ") + suffix, Read(device, 2));
        }
    }

    [Theory]
    [InlineData(JoyCon2Side.Left, 7, 0x54, 0x80, 15)]
    [InlineData(JoyCon2Side.Right, 8, 0x62, 0x50, 16)]
    public async Task NativeHidAndWinUsbUseSideSpecificButtonsStickMotionAndFeedback(
        JoyCon2Side side, byte id, byte first, byte second, int motion)
    {
        using var dev = VirtualControllerFactory.CreateJoyCon(VirtualOutputProfile.JoyCon2, side);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        bool right = side == JoyCon2Side.Right;
        dev.OnHostAttached();
        dev.UpdateInputState(State(side));
        Assert.Equal(0, dev.HandleControlTransfer(new(0, 9, 1, 0, 0), []).Status);
        var descriptor = dev.HandleControlTransfer(new(0x81, 6, 0x2200, 0, 255), []).Data;
        Assert.True(descriptor.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x85, id]) >= 0);
        Assert.True(descriptor.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x85, 1]) >= 0);
        var report = (await dev.ReadEndpointInAsync(1, 64, timeout.Token))!;
        Assert.Equal(id, report[0]);
        Assert.Equal(new byte[] { 28, first, second, 7, 0x23, 0x61, 0x45 }, report[2..9]);
        Assert.Equal(30, report[motion]);
        Assert.Equal(12 << 16, BinaryPrimitives.ReadInt32LittleEndian(report.AsSpan(motion + 17)));
        Assert.Equal(UsbControlResult.ErrPipe, dev.HandleControlTransfer(new(0xA1, 1, 0x109, 0, 64), []).Status);

        async Task<byte[]> Send(byte cmd, byte sub, params byte[] args)
        {
            Assert.Equal(0, dev.HandleEndpointOut(2, [cmd, 0x91, 0, sub, 0, (byte)args.Length, 0, 0, .. args]));
            return (await dev.ReadEndpointInAsync(2, 128, timeout.Token))!;
        }
        byte[] spi = await Send(2, 4, 2, 0, 0, 0, 0x14, 0x30, 1, 0);
        Assert.Equal(dev.Info.ProductId, BinaryPrimitives.ReadUInt16LittleEndian(spi.AsSpan(16)));
        await Send(12, 2, 0x37);
        await Send(12, 4, 0x37);
        await Send(3, 10, 5);
        var raw = (await dev.ReadEndpointInAsync(1, 64, timeout.Token))!;
        Assert.Equal(5, raw[0]);
        Assert.Equal(State(side).Buttons, JoyCon2ReportParser.DecodeSideButtons(side,
            BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(5))));
        Assert.Equal(new byte[] { 0x23, 0x61, 0x45 }, raw.AsSpan(right ? 14 : 11, 3).ToArray());
        Assert.Equal(32, raw[17]);
        Assert.Equal(42, raw[23]);
        Assert.Equal(12, raw[49]);
        await Send(3, 10, id);
        Assert.Equal(id, (await dev.ReadEndpointInAsync(1, 64, timeout.Token))![0]);
        var moved = State(side);
        moved.Optical = moved.Optical with { RawX = 29 };
        dev.UpdateInputState(moved);
        Assert.Equal(-3, BinaryPrimitives.ReadInt16LittleEndian((await dev.ReadEndpointInAsync(1, 64, timeout.Token))!.AsSpan(10)));
        Assert.Equal(0, (await dev.ReadEndpointInAsync(1, 64, timeout.Token))![10]);

        RumbleCommand rumble = default;
        dev.RumbleCommandReceived += command => rumble = command;
        byte[] packet = Pro2RumbleEncoder.BuildNeutralJoyCon2BlePacket(right, 0);
        packet[0] = 1;
        packet[3] = 0xF0;
        dev.HandleEndpointOut(1, packet);
        Assert.True(rumble.IsActive);
        Assert.True(Pro2RumbleEncoder.HasActiveEffectInBlock(rumble.Pro2HdRumble.Span.Slice(right ? 17 : 1, 16)));
        Assert.False(Pro2RumbleEncoder.HasActiveEffectInBlock(rumble.Pro2HdRumble.Span.Slice(right ? 1 : 17, 16)));
        await Send(12, 5, 0x20);
        Assert.False(rumble.IsActive);
    }

    [Fact]
    public void RightHidExposesControlsAtBothNativeAndSdlOffsets()
    {
        using var dev = VirtualControllerFactory.CreateJoyCon(VirtualOutputProfile.JoyCon2, JoyCon2Side.Right);
        var desc = dev.HandleControlTransfer(new(0x81, 6, 0x2200, 0, 255), []).Data;
        var hid = dev.HandleControlTransfer(new(0x81, 6, 0x2100, 0, 9), []).Data;
        Assert.Equal(desc.Length, BinaryPrimitives.ReadUInt16LittleEndian(hid.AsSpan(7)));

        // Walk the short items, counting the report ID in the byte offsets.
        int id = 0, bits = 0, count = 0, size = 0, page = 0, min = 0, max = 0;
        var fields = new List<(int id, int offset, int page, int first, int last, int count, int size)>();
        for (int i = 0; i < desc.Length;)
        {
            byte item = desc[i++];
            int length = item & 3;
            int value = length == 0 ? 0 : desc[i];
            i += length;
            switch (item)
            {
                case 0x85:
                    if (id != 0) Assert.Equal(64 * 8, bits);
                    id = value;
                    bits = 8;
                    break;
                case 0x05: page = value; break;
                case 0x19: min = value; break;
                case 0x29: max = value; break;
                case 0x09: min = max; max = value; break;
                case 0x75: size = value; break;
                case 0x95: count = value; break;
                case 0x81:
                    if (page is 1 or 9) fields.Add((id, bits / 8, page, min, max, count, size));
                    bits += count * size;
                    break;
                case 0x91: bits += count * size; break;
            }
        }
        Assert.Equal(64 * 8, bits);
        Assert.Equal([(8, 3, 9, 1, 16, 16, 1), (8, 6, 1, 0x30, 0x31, 2, 12),
                      (5, 5, 9, 17, 32, 16, 1), (5, 14, 1, 0x32, 0x33, 2, 12)], fields);
    }

    [Theory]
    [InlineData(JoyCon2Side.Left, 7, 0x27, 7)]
    [InlineData(JoyCon2Side.Right, 8, 0x27, 5)]
    [InlineData(JoyCon2Side.Right, 8, 0x37, 8)]
    public async Task SdlGripSetupUsesUnifiedInputOnlyForTheRightJoyCon2(
        JoyCon2Side side, byte nativeId, byte mask, byte expectedId)
    {
        using var dev = VirtualControllerFactory.CreateJoyCon(VirtualOutputProfile.JoyCon2, side);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        dev.OnHostAttached();
        void Send(byte cmd, byte sub, byte value) =>
            Assert.Equal(0, dev.HandleEndpointOut(2, [cmd, 0x91, 0, sub, 0, 4, 0, 0, value, 0, 0, 0]));

        Send(12, 2, mask);
        Send(12, 4, mask);
        Send(8, 2, 1);
        Send(3, 10, nativeId);
        Assert.Equal(0, dev.HandleEndpointOut(2, [3, 0x91, 0, 13, 0, 8, 0, 0, 1, 0, 255, 255, 255, 255, 255, 255]));
        var state = State(side);
        dev.UpdateInputState(state);
        var report = (await dev.ReadEndpointInAsync(1, 64, timeout.Token))!;
        Assert.Equal(expectedId, report[0]);
        if (expectedId == 5)
        {
            Assert.Equal(state.Buttons, JoyCon2ReportParser.DecodeSideButtons(side,
                BinaryPrimitives.ReadUInt32LittleEndian(report.AsSpan(5))));
            Assert.Equal(12, report[49]); // IMU
            // Rail up: physical -X is up, +Y is right. SDL's unified path swaps the axes.
            const ushort center = ControllerState.AxisCenter, max = ControllerState.AxisMax;
            foreach (var (x, y) in new (ushort, ushort)[] { (0, center), (max, center), (center, max), (center, 0), (center, center) })
            {
                state.RightX = x;
                state.RightY = y;
                dev.UpdateInputState(state);
                var raw = (await dev.ReadEndpointInAsync(1, 64, timeout.Token))!;
                Assert.Equal(x, raw[14] | ((raw[15] & 15) << 8));
                Assert.Equal(y, (raw[15] >> 4) | (raw[16] << 4));
            }
        }
        // A later explicit request outside that startup sequence must be honored.
        Send(3, 10, nativeId);
        Assert.Equal(nativeId, (await dev.ReadEndpointInAsync(1, 64, timeout.Token))![0]);
    }

    [Theory]
    [InlineData(JoyCon2Side.Left, 1)]
    [InlineData(JoyCon2Side.Right, 2)]
    public async Task OriginalJoyCon_AnswersHostAsCorrectSideAndReportsSeparateImu(JoyCon2Side side, byte expectedType)
    {
        using var dev = VirtualControllerFactory.CreateJoyCon(VirtualOutputProfile.JoyCon1, side);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        async Task<byte[]> Send(params byte[] packet)
        {
            dev.HandleEndpointOut(1, packet);
            return (await dev.ReadEndpointInAsync(1, 64, timeout.Token))!;
        }
        dev.OnHostAttached();
        var mac = await Send(0x80, 1);
        Assert.Equal(expectedType, mac[3]);
        var info = await Send(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2);
        Assert.Equal(0x82, info[13]);
        Assert.Equal(expectedType, info[17]);
        Assert.Equal(mac[4..10].Reverse(), info[19..25]);
        await Send(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x40, 1);
        await Send(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0x30);
        dev.UpdateInputState(State(side));
        var report = dev.HandleControlTransfer(new(0xA1, 1, 0x130, 0, 64), []).Data;
        bool right = side == JoyCon2Side.Right;
        Assert.Equal(0x30, report[0]);
        Assert.Equal(right ? new byte[] { 0x98, 2, 0 } : new byte[] { 0, 1, 0x68 }, report[3..6]);
        Assert.Equal(new byte[] { 0x23, 0x61, 0x45 }, report.AsSpan(right ? 9 : 6, 3).ToArray());
        Assert.Equal(23, BinaryPrimitives.ReadInt16LittleEndian(report.AsSpan(13)));
        Assert.Equal(right ? 12 : -12, BinaryPrimitives.ReadInt16LittleEndian(report.AsSpan(15)));
        Assert.Equal(right ? -4096 : 4096, BinaryPrimitives.ReadInt16LittleEndian(report.AsSpan(17)));
        Assert.Equal(right ? -50 : 50, BinaryPrimitives.ReadInt16LittleEndian(report.AsSpan(23)));
    }

    [Fact]
    public void MouseCaptureSuppressesOnlyTheActiveSidesSharedControls()
    {
        var left = State(JoyCon2Side.Left, true);
        var right = State(JoyCon2Side.Right);
        Assert.Equal(DPadLeft | LeftSL | Minus, left.Buttons);
        Assert.Equal(ControllerState.AxisCenter, left.LeftX);
        Assert.Equal(0x123, right.RightX);
        Assert.True(right.IsPressed(ZR));
        Assert.True(left.ImuValid);
    }
}
