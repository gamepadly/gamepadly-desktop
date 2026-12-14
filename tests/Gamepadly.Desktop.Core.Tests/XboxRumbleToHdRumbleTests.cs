using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Rumble;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class XboxRumbleToHdRumbleTests
{
    [Fact]
    public void ZeroInputAndZeroGain_AlwaysEmitExactPro1NeutralStopPacket()
    {
        byte[] zero = XboxRumbleToHdRumbleSynthesizer.EncodeToPro1HdRumble(0, 0, gain: 1.0);
        Assert.True(zero.AsSpan().SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));

        byte[] muted = XboxRumbleToHdRumbleSynthesizer.EncodeToPro1HdRumble(255, 255, gain: 0.0);
        Assert.True(muted.AsSpan().SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));
    }

    [Fact]
    public void MaxMotorsWithBoostGain_HardClampsPro1LraAmplitudeAtOrBelow085()
    {
        byte[] boosted = XboxRumbleToHdRumbleSynthesizer.EncodeToPro1HdRumble(255, 255, gain: 1.5);
        var (leftHi, leftLo) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(boosted.AsSpan(0, 4));
        var (rightHi, rightLo) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(boosted.AsSpan(4, 4));

        Assert.InRange(leftLo, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.InRange(rightHi, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.True(leftLo <= XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude, $"Left low-band amplitude exceeded safety limit: {leftLo}");
        Assert.True(leftHi <= XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude, $"Left high-band amplitude exceeded safety limit: {leftHi}");
        Assert.True(rightLo <= XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude, $"Right low-band amplitude exceeded safety limit: {rightLo}");
        Assert.True(rightHi <= XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude, $"Right high-band amplitude exceeded safety limit: {rightHi}");
    }

    [Fact]
    public void DualMotorSeparation_MapsLargeMotorToLowBandLeftAndSmallMotorToHighBandRight()
    {
        byte[] largeOnly = XboxRumbleToHdRumbleSynthesizer.EncodeToPro1HdRumble(200, 0, gain: 1.0);
        var (lHi1, lLo1) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(largeOnly.AsSpan(0, 4));
        var (rHi1, rLo1) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(largeOnly.AsSpan(4, 4));
        Assert.Equal(0.0, lHi1);
        Assert.Equal(0.0, rHi1);
        Assert.True(lLo1 > rLo1 && rLo1 > 0.0);

        byte[] smallOnly = XboxRumbleToHdRumbleSynthesizer.EncodeToPro1HdRumble(0, 200, gain: 1.0);
        var (lHi2, lLo2) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(smallOnly.AsSpan(0, 4));
        var (rHi2, rLo2) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(smallOnly.AsSpan(4, 4));
        Assert.Equal(0.0, lLo2);
        Assert.Equal(0.0, rLo2);
        Assert.True(rHi2 > lHi2 && lHi2 > 0.0);
    }

    [Fact]
    public void ClampAndScalePro1HdRumble_ClampsOverdrivenHostPacketsAndStopsAtZeroGain()
    {
        // Construct an overdriven host 8-byte HD Rumble packet (step 100 = amplitude 1.0)
        byte[] overdriven = [0x00, 0xC8, 0x40, 0x72, 0x00, 0xC8, 0x40, 0x72];
        byte[] clamped = XboxRumbleToHdRumbleSynthesizer.ClampAndScalePro1HdRumble(overdriven, gain: 1.5);

        var (leftHi, leftLo) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(clamped.AsSpan(0, 4));
        Assert.True(leftHi <= XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.True(leftLo <= XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);

        byte[] zeroGain = XboxRumbleToHdRumbleSynthesizer.ClampAndScalePro1HdRumble(overdriven, gain: 0.0);
        Assert.True(zeroGain.AsSpan().SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));
    }

    [Fact]
    public void ClampAndScalePro1HdRumble_FallsBackToNeutralForNonFormat1OrCompressedFrames()
    {
        // Left side: packetKind = 2 (byte3 high bits = 0x80 instead of 0x40)
        // Right side: packetKind = 1 but subMode != 0 (byte0 low bits = 0x01)
        byte[] nonFormat1 = [0x00, 0xC8, 0x40, 0xB2, 0x01, 0xC8, 0x40, 0x72];
        byte[] safe = XboxRumbleToHdRumbleSynthesizer.ClampAndScalePro1HdRumble(nonFormat1, gain: 1.0);
        Assert.True(safe.AsSpan().SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));

        // PacketKind = 3 (byte3 high bits = 0xC0) on left, valid format-1 submode-0 on right
        byte[] mixed = [0x00, 0xC8, 0x40, 0xF2, 0x00, 0xC8, 0x40, 0x72];
        byte[] mixedSafe = XboxRumbleToHdRumbleSynthesizer.ClampAndScalePro1HdRumble(mixed, gain: 1.0);
        Assert.True(mixedSafe.AsSpan(0, 4).SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralSide));
        var (rHi, rLo) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(mixedSafe.AsSpan(4, 4));
        Assert.InRange(rHi, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.InRange(rLo, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
    }

    [Fact]
    public void EdgeInputs_HandleNonFiniteGainNegativeGainAndSilentCutoff()
    {
        // Minimal motor value (1/255 = 0.0039 <= MinAudibleAmplitude 0.01) emits exact neutral silence
        byte[] tiny = XboxRumbleToHdRumbleSynthesizer.EncodeToPro1HdRumble(1, 0, gain: 1.0);
        Assert.True(tiny.AsSpan().SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));

        // Negative gain clamps to 0.0 -> neutral silence
        byte[] negGain = XboxRumbleToHdRumbleSynthesizer.EncodeToPro1HdRumble(200, 200, gain: -1.0);
        Assert.True(negGain.AsSpan().SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));

        // NaN / Infinity gain falls back safely to 1.0 and stays <= 0.85
        byte[] nanGain = XboxRumbleToHdRumbleSynthesizer.EncodeToPro1HdRumble(255, 255, gain: double.NaN);
        var (nanHi, nanLo) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(nanGain.AsSpan(0, 4));
        Assert.InRange(nanLo, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.True(nanHi <= XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);

        byte[] infGain = XboxRumbleToHdRumbleSynthesizer.EncodeToPro1HdRumble(255, 255, gain: double.PositiveInfinity);
        var (infHi, infLo) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(infGain.AsSpan(4, 4));
        Assert.InRange(infHi, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.True(infLo <= XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
    }

    [Fact]
    public void EncodeToPro2Raw02_ProducesValidActiveAndNeutralPro2Packets()
    {
        Assert.True(XboxRumbleToHdRumbleSynthesizer.TryEncodeToPro2Raw02(0, 0, out byte[] stopReport, out bool stopActive));
        Assert.False(stopActive);
        Assert.Equal(Pro2RumbleEncoder.UsbReportSize, stopReport.Length);
        Assert.False(Pro2RumbleEncoder.HasActiveEffect(stopReport));

        Assert.True(XboxRumbleToHdRumbleSynthesizer.TryEncodeToPro2Raw02(220, 140, out byte[] activeReport, out bool isActive));
        Assert.True(isActive);
        Assert.True(Pro2RumbleEncoder.HasActiveEffect(activeReport));

        byte[] ble33 = new byte[Pro2RumbleEncoder.BlePacketSize];
        Assert.True(Pro2RumbleEncoder.TryEncodeBlePacket(activeReport, sequence: 5, gain: 1.0, ble33, out bool bleActive));
        Assert.True(bleActive);
        Assert.Equal(0x55, ble33[1]);
        Assert.Equal(0x55, ble33[17]);
    }
}
