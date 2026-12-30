using System.Buffers.Binary;
using System.Text;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Core.VirtualPro2;
using Xunit;
using static Gamepadly.Desktop.Core.Model.ControllerButtons;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class VirtualSwitch2ProDeviceTests
{
    [Fact]
    public void NativeProfile_EnumeratesHidAndWinUsbAndHonorsDescriptorLengths()
    {
        Assert.True(ControllerProfileParser.TryParseOutputProfile("pro2", out var profile));
        using var dev = VirtualControllerFactory.Create(profile, "1-1", FaceButtonLayout.PositionalXbox);
        Assert.Equal(VirtualOutputProfile.Switch2Pro, dev.OutputProfile);
        Assert.Equal(0x2069, dev.Info.ProductId);
        Assert.Equal(2, dev.Info.NumInterfaces);
        byte[] Get(byte type, byte request, ushort value, ushort index, ushort len) =>
            dev.HandleControlTransfer(new(type, request, value, index, len), []).Data;

        var cfg = Get(0x80, 6, 0x0200, 0, 255);
        Assert.Equal(cfg.Length, BinaryPrimitives.ReadUInt16LittleEndian(cfg.AsSpan(2)));
        Assert.Equal(2, cfg[4]);
        Assert.Equal(3, cfg[22]);
        var hidName = Get(0x80, 6, (ushort)(0x0300 | cfg[25]), 0x0409, 255);
        Assert.Equal("Switch 2 Pro Controller", Encoding.Unicode.GetString(hidName.AsSpan(2)));
        Assert.Equal(0xFF, cfg[62]);
        Assert.Equal(Get(0x81, 6, 0x2200, 0, 255).Length, cfg[33]);
        Assert.Equal("MSFT100", Encoding.Unicode.GetString(Get(0x80, 6, 0x03EE, 0, 18), 2, 14));
        Assert.Equal(16, Get(0xC0, 1, 0, 4, 16).Length);
        var compat = Get(0xC0, 1, 0, 4, 40);
        Assert.Equal(1, compat[16]);
        Assert.Equal("WINUSB", Encoding.ASCII.GetString(compat, 18, 6));
        Assert.Equal(142, Get(0xC1, 1, 1, 5, 255).Length);
    }

    [Fact]
    public async Task ConfiguredHid_StreamsWithoutWinUsbAndResetsOnReconfiguration()
    {
        using var dev = new VirtualSwitch2ProDevice();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var ct = cts.Token;
        dev.OnHostAttached();
        dev.UpdateInputState(new() { Buttons = GripLeft | GripRight | C, ImuValid = true, Imu = new(0, 0, 4096, 100, 0, 0) });
        Configure(dev, 1);
        var report = (await dev.ReadEndpointInAsync(1, 64, ct))!;
        Assert.Equal(0x09, report[0]);
        Assert.Equal(0x1C, report[5]);
        Assert.Equal(0x38, report[12]); // Rumble available without a vendor command.
        Assert.Equal(30, report[15]);
        Assert.NotEqual(report[1], (await dev.ReadEndpointInAsync(1, 64, ct))![1]);

        Configure(dev, 0);
        var pending = dev.ReadEndpointInAsync(1, 64, ct);
        Assert.False(pending.IsCompleted);
        dev.OnHostDetached();
        Assert.Null(await pending);
        dev.OnHostAttached();
        Configure(dev, 1);
        Assert.Equal(9, (await dev.ReadEndpointInAsync(1, 64, ct))![0]);
        dev.OnHostDetached();
        Assert.False(dev.ImuEnabled);
    }

    [Fact]
    public async Task WinUsb_CanTakeOverRunningHidChangeModesAndExplicitlyStop()
    {
        using var dev = new VirtualSwitch2ProDevice();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var ct = cts.Token;
        dev.OnHostAttached();
        Configure(dev, 1);
        dev.UpdateInputState(new() { Buttons = C, ImuValid = true, Imu = new(0, 0, 4096, 100, 0, 0) });
        Assert.Equal(9, (await dev.ReadEndpointInAsync(1, 64, ct))![0]);
        // HID defaults must not change the initial WinUSB feature response.
        Assert.Equal(new byte[12], (await Send(dev, 12, 1, [], ct))[8..]);
        foreach (var (cmd, sub, payload) in Pro2ProtocolConstants.SafeUsbInitCommands)
            Assert.Equal(new byte[] { cmd, 1, 0, sub, 0, 0xF8, 0, 0 }, (await Send(dev, cmd, sub, payload, ct))[..8]);
        var unified = (await dev.ReadEndpointInAsync(1, 64, ct))!;
        Assert.Equal(5, unified[0]);
        Assert.Equal(0x40, unified[6]);
        Assert.Equal(1, unified[42]);
        await Send(dev, 12, 5, [0x24], ct);
        await Send(dev, 3, 10, [9], ct);
        var pro = (await dev.ReadEndpointInAsync(1, 64, ct))!;
        Assert.Equal(9, pro[0]);
        Assert.Equal(0x30, pro[12]);
        Assert.Equal(0, pro[15]);

        await Send(dev, 3, 3, [0], ct);
        Configure(dev, 1); // Repeating the current configuration must not override a stop.
        var stopped = dev.ReadEndpointInAsync(1, 64, ct).AsTask();
        await Assert.ThrowsAsync<TimeoutException>(() => stopped.WaitAsync(TimeSpan.FromMilliseconds(450)));
        await Send(dev, 3, 3, [1], ct);
        Assert.Equal(9, (await stopped)![0]);
        dev.OnHostDetached();
        dev.OnHostAttached();
        Configure(dev, 1);
        Assert.Equal(30, (await dev.ReadEndpointInAsync(1, 64, ct))![15]);
    }

    [Fact]
    public async Task WinUsb_ChoosingUnifiedDuringStartupNeverQueuesAProReport()
    {
        using var dev = new VirtualSwitch2ProDevice();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var ct = cts.Token;
        dev.OnHostAttached();
        Configure(dev, 1);
        var first = dev.ReadEndpointInAsync(1, 64, ct).AsTask();
        await Send(dev, 12, 2, [0x27], ct);
        // A slow native handshake owns input even beyond the HID-only grace period.
        await Assert.ThrowsAsync<TimeoutException>(() => first.WaitAsync(TimeSpan.FromMilliseconds(450)));
        await Send(dev, 3, 10, [5], ct);
        await Send(dev, 3, 0x0D, [1], ct);
        Assert.Equal(5, (await first)![0]);
    }

    [Fact]
    public async Task UnifiedInput_RoundTripsEveryButtonSticksAndCalibratedMotion()
    {
        using var dev = new VirtualSwitch2ProDevice();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var parser = new Pro2ReportParser();
        dev.OnHostAttached();
        foreach (var (cmd, sub, payload) in Pro2ProtocolConstants.SafeUsbInitCommands)
        {
            byte[] reply = await Send(dev, cmd, sub, payload, cts.Token);
            Assert.Equal(new byte[] { cmd, 1, 0, sub, 0, 0xF8, 0, 0 }, reply[..8]);
        }
        Assert.True(dev.ImuEnabled);
        Assert.Equal(5, dev.StatusCode);
        var state = new ControllerState { LeftX = 789, LeftY = 2345, RightX = 25, RightY = 4095,
            ImuValid = true, Imu = new(7, -8, 4096, -321, 654, 123) };
        foreach (ControllerButtons button in Enum.GetValues<ControllerButtons>().Where(x => x <= C))
        {
            state.Buttons = button;
            dev.UpdateInputState(state);
            byte[]? data = await dev.ReadEndpointInAsync(1, 64, cts.Token);
            Assert.True(parser.TryParseUsbReport(data, out var decoded));
            Assert.Equal(button, decoded.Buttons);
            Assert.Equal(new RawStickAxes(789, 2345, 25, 4095), decoded.RawSticks);
            Assert.Equal(state.Imu, decoded.Imu);
        }
    }

    [Fact]
    public async Task ProInput_WaitsForConfigurationOrExplicitStartAndResetsOnReattach()
    {
        using var dev = new VirtualSwitch2ProDevice();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var ct = cts.Token;
        dev.OnHostAttached();
        var pending = dev.ReadEndpointInAsync(1, 64, ct);
        Assert.False(pending.IsCompleted);
        await Send(dev, 12, 2, [0x27, 0, 0, 0], ct);
        await Send(dev, 12, 4, [0x27, 0, 0, 0], ct);
        dev.UpdateInputState(new() { Buttons = B | X | L | ZL | Plus | LeftStick | DPadLeft | Home | Capture | C | GripLeft,
            ImuValid = true, Imu = new(0, 0, 4096, 1643, 0, 0) });
        await Send(dev, 3, 0x0D, [1], ct);
        byte[] report = (await pending)!;
        Assert.Equal(9, report[0]);
        Assert.Equal(new byte[] { 0x49, 0xB4, 0x1B }, report[3..6]);
        Assert.Equal(30, report[15]);
        Assert.Equal(4096 << 16, BinaryPrimitives.ReadInt32LittleEndian(report.AsSpan(40)));
        // A positive X turn encodes a positive Z rotation in the packed quaternion.
        Assert.Equal(3, report[20] & 3);
        uint z = BinaryPrimitives.ReadUInt32LittleEndian(report.AsSpan(28)) >> 7;
        double ratio = z * 2.0 / 0x1FFFFFF - 1;
        Assert.InRange(2 * Math.Atan(ratio) * 800 / 3, 1.73, 1.76);
        await Send(dev, 12, 5, [4], ct);
        Assert.Equal(0, (await dev.ReadEndpointInAsync(1, 64, ct))![15]);
        await Send(dev, 3, 3, [0], ct);
        var stopped = dev.ReadEndpointInAsync(1, 64, ct);
        Assert.False(stopped.IsCompleted);
        dev.OnHostDetached();
        Assert.Null(await stopped);
        dev.OnHostAttached();
        Assert.False(dev.ImuEnabled);
        Assert.Equal(0, dev.PlayerLedMask);
        Assert.Equal(UsbControlResult.ErrPipe, dev.HandleEndpointOut(2, [3, 0x91, 0, 10, 0, 4, 0, 0]));
        var wait = dev.ReadEndpointInAsync(2, 64, ct);
        Assert.False(wait.IsCompleted);
        dev.Dispose();
        Assert.Null(await wait);
    }

    private static void Configure(VirtualSwitch2ProDevice dev, ushort value) =>
        Assert.Equal(0, dev.HandleControlTransfer(new(0, 9, value, 0, 0), []).Status);

    private static async Task<byte[]> Send(VirtualSwitch2ProDevice dev, byte command, byte sub, byte[] payload, CancellationToken ct)
    {
        Assert.Equal(0, dev.HandleEndpointOut(2, [command, 0x91, 0, sub, 0, (byte)payload.Length, 0, 0, .. payload]));
        return (await dev.ReadEndpointInAsync(2, 64, ct))!;
    }
}
