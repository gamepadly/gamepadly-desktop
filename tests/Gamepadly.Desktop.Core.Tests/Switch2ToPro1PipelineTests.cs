using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.VirtualPro1;
using Gamepadly.Desktop.Core.VirtualPro2;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class Switch2ToPro1PipelineTests
{
    [Fact]
    public async Task Pipeline_ForwardsInputs_TranslatesRumble_SyncsLeds_AndSendsNeutralOnDispose()
    {
        var fakeTransport = new FakePro2Transport();
        var virtualPro1 = new VirtualSwitchPro1Device();
        virtualPro1.OnHostAttached();

        var pipeline = new Switch2ToPro1Pipeline(fakeTransport, virtualPro1);

        // 1. Physical input reaches virtual Pro 1
        fakeTransport.EmitState(new ControllerState { Buttons = ControllerButtons.X, LeftX = 1000, LeftY = 3000 });
        Assert.Equal(1, pipeline.ForwardedFrames);
        Assert.Equal(ControllerButtons.X, pipeline.LatestState.Buttons);

        // 2. Host sends Pro 1 active HD Rumble (0x10) -> translated to Pro 2 raw02
        uint word = (1u << 30) | (72u << 23) | (64u << 16) | (72u << 9) | (64u << 2);
        byte[] rumbleReport = new byte[10];
        rumbleReport[0] = 0x10;
        BitConverter.GetBytes(word).CopyTo(rumbleReport, 2);
        BitConverter.GetBytes(word).CopyTo(rumbleReport, 6);

        virtualPro1.HandleEndpointOut(1, rumbleReport);
        await Task.Delay(30);
        Assert.Equal(1, pipeline.TranslatedRumbles);
        Assert.Equal(1, fakeTransport.RumbleCount);
        Assert.True(fakeTransport.LastRumbleActive);

        // 3. Host sets Player LEDs (0x01 subcmd 0x30) -> synced to physical Pro 2
        byte[] ledReport = new byte[12];
        ledReport[0] = 0x01;
        ledReport[10] = 0x30;
        ledReport[11] = 0x05;
        virtualPro1.HandleEndpointOut(1, ledReport);
        await Task.Delay(30);
        Assert.Equal((byte)0x05, fakeTransport.LastLedMask);

        // 4. Disposing pipeline must emit a neutral stop rumble for hardware safety
        await pipeline.DisposeAsync();
        Assert.True(fakeTransport.NeutralSentCount >= 1);
    }

    [Fact]
    public async Task Pipeline_MapsExtraButtonsToVirtualPro1_PreservesRawState_AndUpdatesLive()
    {
        var fakeTransport = new FakePro2Transport();
        var virtualPro1 = new VirtualSwitchPro1Device();
        virtualPro1.OnHostAttached();

        // Switch virtual device to standard 0x30 full report mode
        Assert.Equal(0, virtualPro1.HandleEndpointOut(1, [0x80, 0x04]));

        var initialMapping = new BackButtonMapping(BackButtonTarget.A, BackButtonTarget.R3, BackButtonTarget.Capture);
        await using var pipeline = new Switch2ToPro1Pipeline(fakeTransport, virtualPro1, initialBackButtonMapping: initialMapping);

        const ControllerButtons held = ControllerButtons.GripLeft | ControllerButtons.GripRight | ControllerButtons.C;
        fakeTransport.EmitState(new ControllerState { Buttons = held });
        Assert.Equal(held, pipeline.LatestState.Buttons);
        Assert.Equal(initialMapping, pipeline.BackButtonMapping);

        byte[]? report1 = await virtualPro1.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(report1);
        Assert.Equal(0x30, report1![0]);
        Assert.Equal(0x08, report1[3]); // A
        Assert.Equal(0x24, report1[4]); // R3 + Capture

        // Re-evaluate all three buttons without another physical report.
        pipeline.SetBackButtonMapping(new BackButtonMapping(BackButtonTarget.ZR, BackButtonTarget.DPadLeft, BackButtonTarget.Plus));

        byte[]? report2 = await virtualPro1.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(report2);
        Assert.Equal(0x30, report2![0]);
        Assert.Equal(0x80, report2[3]); // ZR (A cleared)
        Assert.Equal(0x02, report2[4]); // Plus replaces R3 + Capture
        Assert.Equal(0x08, report2[5]); // DPadLeft

        // Clearing all mappings also releases their targets immediately.
        pipeline.SetBackButtonMapping(BackButtonMapping.None);

        byte[]? report3 = await virtualPro1.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(report3);
        Assert.Equal(0x30, report3![0]);
        Assert.Equal(0x00, report3[3]);
        Assert.Equal(0x00, report3[4]);
        Assert.Equal(0x00, report3[5]);
    }

    [Fact]
    public async Task Pipeline_MapsBackButtonsInSimple0x3fMode()
    {
        var fakeTransport = new FakePro2Transport();
        var virtualPro1 = new VirtualSwitchPro1Device();
        virtualPro1.OnHostAttached(); // stays in default 0x3F simple HID mode

        await using var pipeline = new Switch2ToPro1Pipeline(
            fakeTransport,
            virtualPro1,
            initialBackButtonMapping: new BackButtonMapping(BackButtonTarget.B, CButton: BackButtonTarget.R3));

        fakeTransport.EmitState(new ControllerState { Buttons = ControllerButtons.GripLeft | ControllerButtons.C });
        byte[]? simpleReport = await virtualPro1.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(simpleReport);
        Assert.Equal(0x3F, simpleReport![0]);
        Assert.Equal(0x01, simpleReport[1] & 0x01); // B button bit 0 in simple report
        Assert.Equal(0x08, simpleReport[2]); // R3
    }

    [Fact]
    public async Task NativeOutput_IgnoresSavedMappingsAndForwardsFeedback()
    {
        var transport = new FakePro2Transport();
        using var device = new VirtualSwitch2ProDevice();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var map = new BackButtonMapping(BackButtonTarget.A, BackButtonTarget.B, BackButtonTarget.R3);
        await using var pipeline = new ControllerBridgePipeline(transport, device, initialBackButtonMapping: map);
        device.OnHostAttached();
        device.HandleEndpointOut(2, [3, 0x91, 0, 0x0D, 0, 1, 0, 0, 1]);
        for (int i = 7; i >= 0; i--)
        {
            transport.EmitState(new() { Buttons = (ControllerButtons)(i << 18) });
            pipeline.SetBackButtonMapping(map);
            var input = await device.ReadEndpointInAsync(1, 64, cts.Token);
            Assert.Equal(new byte[] { 0, 0, (byte)(i << 2) }, input![3..6]);
        }
        device.HandleEndpointOut(2, [9, 0x91, 0, 7, 0, 1, 0, 0, 5]);
        byte[] report = Pro2RumbleEncoder.BuildNeutralUsbReport(0);
        report[3] |= 0x10;
        device.HandleEndpointOut(1, report);
        while (transport.RumbleCount == 0 || transport.LastLedMask != 5) await Task.Delay(5, cts.Token);
        Assert.True(transport.LastRumbleActive);
        device.HandleEndpointOut(1, Pro2RumbleEncoder.BuildNeutralUsbReport(1));
        while (transport.RumbleCount < 2) await Task.Delay(5, cts.Token);
        Assert.False(transport.LastRumbleActive);
    }

    [Fact]
    public void GyroCalibration_LearnsStationaryBiasAfterTwoSeconds()
    {
        var cal = new Pro2GyroCalibration();
        var neutral = ControllerState.Neutral();
        long start = Stopwatch.GetTimestamp();
        long stepTicks = Stopwatch.Frequency / 100; // 100Hz

        for (int i = 0; i < 250; i++)
        {
            var sample = new ImuSample(0, 0, 4096, 12, -8, 5);
            cal.Apply(neutral, sample, start + i * stepTicks);
        }

        Assert.True(cal.IsCalibrated);
        ImuSample corrected = cal.Apply(neutral, new ImuSample(0, 0, 4096, 12, -8, 5), start + 300 * stepTicks);
        Assert.Equal(0, corrected.GyroX);
        Assert.Equal(0, corrected.GyroY);
        Assert.Equal(0, corrected.GyroZ);
    }

    [Fact]
    public async Task DefaultIPro2Transport_PreservesStatefulRumbleTranslatorAcrossCompressedFrames()
    {
        IControllerTransport transport = new FakePro2Transport();
        var fake = (FakePro2Transport)transport;

        // 1. Seed oscillator state via Format-1 absolute frame (amp code 80)
        uint absWord = (1u << 30) | (80u << 23) | (64u << 16) | (80u << 9) | (64u << 2);
        byte[] seed8 = new byte[8];
        BitConverter.GetBytes(absWord).CopyTo(seed8, 0);
        BitConverter.GetBytes(absWord).CopyTo(seed8, 4);
        await transport.SendRumbleAsync(Gamepadly.Desktop.Core.Rumble.RumbleCommand.FromPro1HdRumble(seed8), CancellationToken.None);
        Assert.Equal(1, fake.RumbleCount);
        Assert.True(fake.LastRumbleActive);

        // 2. Send Format-3 relative-delta frame using op=23 (ampStep=0, pitchStep=+1 -> holds active amplitude)
        //    A stateless per-call translator would start from -256 (silence) and produce inactive rumble!
        uint deltaHoldWord = (3u << 30) | (23u << 25) | (23u << 20) | (23u << 15) | (23u << 10) | (23u << 5) | 23u;
        byte[] delta8 = new byte[8];
        BitConverter.GetBytes(deltaHoldWord).CopyTo(delta8, 0);
        BitConverter.GetBytes(deltaHoldWord).CopyTo(delta8, 4);
        await transport.SendRumbleAsync(Gamepadly.Desktop.Core.Rumble.RumbleCommand.FromPro1HdRumble(delta8), CancellationToken.None);
        Assert.Equal(2, fake.RumbleCount);
        Assert.True(fake.LastRumbleActive);

        // 3. ResetRumbleState clears translator state so the same delta-hold frame starts from silence
        transport.ResetRumbleState();
        await transport.SendRumbleAsync(Gamepadly.Desktop.Core.Rumble.RumbleCommand.FromPro1HdRumble(delta8), CancellationToken.None);
        Assert.Equal(3, fake.RumbleCount);
        Assert.False(fake.LastRumbleActive);
    }

    private sealed class FakePro2Transport : IPro2Transport
    {
        public string TransportName => "Fake";
        public string DeviceDescription => "Fake Pro2";
        public bool IsConnected => true;
        public double InputRateHz => 133.0;
        public long RumblePacketsSent => RumbleCount;
        public double RumbleGain { get; set; } = 1.0;

        public int RumbleCount { get; private set; }
        public bool LastRumbleActive { get; private set; }
        public int NeutralSentCount { get; private set; }
        public byte? LastLedMask { get; private set; }

        public event Action<ControllerState>? StateReceived;
        public event Action<string>? Disconnected { add { } remove { } }

        public void EmitState(ControllerState state) => StateReceived?.Invoke(state);

        public ValueTask SendRumbleAsync(ReadOnlyMemory<byte> raw02Report, bool isActive, CancellationToken cancellationToken)
        {
            RumbleCount++;
            LastRumbleActive = isActive;
            return ValueTask.CompletedTask;
        }

        public ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken)
        {
            NeutralSentCount++;
            return ValueTask.CompletedTask;
        }

        public ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken)
        {
            LastLedMask = ledMask;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
