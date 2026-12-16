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

    [Fact]
    public void ClampAndScalePro1HdRumble_PreservesHoldWordsWithoutMuting()
    {
        // Left: active Format-1 absolute frame; Right: packetKind == 0 hold word [0x00, 0x00, 0x00, 0x00]
        byte[] leftActiveRightHold = [0x00, 0xC8, 0x40, 0x72, 0x00, 0x00, 0x00, 0x00];
        byte[] clamped = XboxRumbleToHdRumbleSynthesizer.ClampAndScalePro1HdRumble(leftActiveRightHold, gain: 1.0);

        var (lHi, lLo) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(clamped.AsSpan(0, 4));
        Assert.InRange(lHi, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.InRange(lLo, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.True(clamped.AsSpan(4, 4).SequenceEqual(new byte[] { 0x00, 0x00, 0x00, 0x00 }));

        // Zero gain must still force neutral stop on both sides
        byte[] zeroGain = XboxRumbleToHdRumbleSynthesizer.ClampAndScalePro1HdRumble(leftActiveRightHold, gain: 0.0);
        Assert.True(zeroGain.AsSpan().SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));
    }

    [Fact]
    public void Pro1HdRumblePassThroughScaler_DecodesCompressedFramesSafelyWithin085AndPreservesHoldWords()
    {
        var scaler = new Pro1HdRumblePassThroughScaler();

        // 1. Both sides hold words when gain > 0 -> pure no-op (returns false)
        byte[] allHold = new byte[8];
        Assert.False(scaler.TryScale(allHold, gain: 1.0, out _, out _));

        // 2. Seed both motors via Format-1 absolute frame (amp code 80)
        uint absWord = (1u << 30) | (80u << 23) | (64u << 16) | (80u << 9) | (64u << 2);
        byte[] seedPacket = new byte[8];
        BitConverter.GetBytes(absWord).CopyTo(seedPacket, 0);
        BitConverter.GetBytes(absWord).CopyTo(seedPacket, 4);
        Assert.True(scaler.TryScale(seedPacket, gain: 1.0, out byte[] scaledSeed, out bool seedActive));
        Assert.True(seedActive);

        // 3. Send Format-3 (3 relative delta subframes) with op=1 (max fixed preset) on Left,
        //    and hold word [0x00, 0x00, 0x00, 0x00] on Right.
        //    Left must decode to active rumble strictly <= 0.85; Right must stay hold [0x00, 0x00, 0x00, 0x00].
        uint fmt3MaxWord = (3u << 30) | (1u << 25) | (1u << 20) | (1u << 15) | (1u << 10) | (1u << 5) | 1u;
        byte[] fmt3AndHold = new byte[8];
        BitConverter.GetBytes(fmt3MaxWord).CopyTo(fmt3AndHold, 0);
        Assert.True(scaler.TryScale(fmt3AndHold, gain: 1.5, out byte[] scaledFmt3, out bool fmt3Active));
        Assert.True(fmt3Active);
        var (f3Hi, f3Lo) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(scaledFmt3.AsSpan(0, 4));
        Assert.InRange(f3Hi, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.InRange(f3Lo, 0.70, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.True(scaledFmt3.AsSpan(4, 4).SequenceEqual(new byte[] { 0x00, 0x00, 0x00, 0x00 }));

        // 4. Send Format-2 (high absolute + low relative) on Left and Format-3 stop (op=0) on Right
        uint fmt2Word = (2u << 30) | (90u << 23) | (4u << 18) | (64u << 1) | 1u | (4u << 13) | (4u << 8);
        uint fmt3StopWord = 3u << 30; // all opcodes = 0 (silence)
        byte[] fmt2AndStop = new byte[8];
        BitConverter.GetBytes(fmt2Word).CopyTo(fmt2AndStop, 0);
        BitConverter.GetBytes(fmt3StopWord).CopyTo(fmt2AndStop, 4);
        Assert.True(scaler.TryScale(fmt2AndStop, gain: 1.0, out byte[] scaledFmt2, out bool fmt2Active));
        Assert.True(fmt2Active);
        var (f2Hi, f2Lo) = XboxRumbleToHdRumbleSynthesizer.DecodePro1SideAmplitudes(scaledFmt2.AsSpan(0, 4));
        Assert.InRange(f2Hi, 0.40, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.InRange(f2Lo, 0.40, XboxRumbleToHdRumbleSynthesizer.Pro1MaxSafeAmplitude);
        Assert.True(scaledFmt2.AsSpan(4, 4).SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralSide));

        // 5. Both sides stop via Format-3 op=0 -> returns Pro1NeutralPair with isActive == false
        byte[] bothStop = new byte[8];
        BitConverter.GetBytes(fmt3StopWord).CopyTo(bothStop, 0);
        BitConverter.GetBytes(fmt3StopWord).CopyTo(bothStop, 4);
        Assert.True(scaler.TryScale(bothStop, gain: 1.0, out byte[] scaledStop, out bool stopActive));
        Assert.False(stopActive);
        Assert.True(scaledStop.AsSpan().SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));
    }
}
