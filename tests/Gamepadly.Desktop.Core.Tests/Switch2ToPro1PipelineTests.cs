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
