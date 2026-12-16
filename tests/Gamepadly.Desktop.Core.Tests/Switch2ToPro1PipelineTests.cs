using System.Diagnostics;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.VirtualPro1;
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
    public async Task Pipeline_MapsBackButtonsToVirtualPro1_PreservesRawState_AndUpdatesLive()
    {
        var fakeTransport = new FakePro2Transport();
        var virtualPro1 = new VirtualSwitchPro1Device();
        virtualPro1.OnHostAttached();

        // Switch virtual device to standard 0x30 full report mode
        Assert.Equal(0, virtualPro1.HandleEndpointOut(1, [0x80, 0x04]));

        var initialMapping = new BackButtonMapping(BackButtonTarget.A, BackButtonTarget.R3);
        await using var pipeline = new Switch2ToPro1Pipeline(fakeTransport, virtualPro1, initialBackButtonMapping: initialMapping);

        // 1. Press physical GL + GR -> raw LatestState retains GL|GR, virtual Pro 1 receives A (byte 3 = 0x08) and R3 (byte 4 = 0x04)
        fakeTransport.EmitState(new ControllerState { Buttons = ControllerButtons.GripLeft | ControllerButtons.GripRight });
        Assert.Equal(ControllerButtons.GripLeft | ControllerButtons.GripRight, pipeline.LatestState.Buttons);

        byte[]? report1 = await virtualPro1.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(report1);
        Assert.Equal(0x30, report1![0]);
        Assert.Equal(0x08, report1[3]); // A
        Assert.Equal(0x04, report1[4]); // RightStick (R3)

        // 2. While GL+GR remain physically held, change mapping live -> virtual device updates immediately
        pipeline.SetBackButtonMapping(new BackButtonMapping(BackButtonTarget.ZR, BackButtonTarget.DPadLeft));

        byte[]? report2 = await virtualPro1.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(report2);
        Assert.Equal(0x30, report2![0]);
        Assert.Equal(0x80, report2[3]); // ZR (A cleared)
        Assert.Equal(0x00, report2[4]); // R3 cleared
        Assert.Equal(0x08, report2[5]); // DPadLeft

        // 3. Clear mapping live while GL+GR are still held -> virtual device immediately releases mapped buttons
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
            initialBackButtonMapping: new BackButtonMapping(BackButtonTarget.B, BackButtonTarget.None));

        fakeTransport.EmitState(new ControllerState { Buttons = ControllerButtons.GripLeft });
        byte[]? simpleReport = await virtualPro1.ReadEndpointInAsync(1, 64, CancellationToken.None);
        Assert.NotNull(simpleReport);
        Assert.Equal(0x3F, simpleReport![0]);
        Assert.Equal(0x01, simpleReport[1] & 0x01); // B button bit 0 in simple report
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
