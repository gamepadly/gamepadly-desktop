using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Rumble;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class Switch1ToPro2RumbleTests
{
    [Fact]
    public void NeutralPro1Rumble_TranslatesToInactivePro2Packet()
    {
        var translator = new Switch1ToPro2RumbleTranslator();
        // Standard Switch Pro 1 neutral rumble: [0x00, 0x01, 0x40, 0x40] x 2
        byte[] neutralPro1 = [0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40];

        Assert.True(translator.TryTranslate(neutralPro1, out byte[] raw02, out bool isActive));
        Assert.Equal(64, raw02.Length);
        Assert.Equal(0x02, raw02[0]);
        Assert.True(Pro2RumbleEncoder.HasKnownBlocks(raw02));
        Assert.False(isActive);
    }

    [Fact]
    public void ActiveDualBandPro1Rumble_TranslatesAndScalesToBleAndUsb()
    {
        var translator = new Switch1ToPro2RumbleTranslator();
        // Format-1 absolute packet for both motors with strong low & high band amplitude
        // Left:  HF=320Hz (pitch 0 -> code 0x40 << 2 = 0x100 -> byte0=0x00, byte1 bit0=1), HFA=0x30 (<<1=0x60 -> byte1=0x61)
        //        LF=160Hz (pitch 0 -> code 0x40), LFA=0x28 (-> byte3 = 0x40 + 0x14 = 0x54)
        // Let's craft a clean Format-1 word directly: format=1 (bits 30..31 = 01 -> byte3 bit6=1)
        // bits 0..1=00, bits 2..8=highPitch(64), bits 9..15=highAmp(80), bits 16..22=lowPitch(64), bits 23..29=lowAmp(80)
        uint word = (1u << 30) | (80u << 23) | (64u << 16) | (80u << 9) | (64u << 2);
        byte[] pro1 = new byte[8];
        BitConverter.GetBytes(word).CopyTo(pro1, 0);
        BitConverter.GetBytes(word).CopyTo(pro1, 4);

        Assert.True(translator.TryTranslate(pro1, out byte[] raw02, out bool isActive));
        Assert.True(isActive);

        byte[] ble33 = new byte[Pro2RumbleEncoder.BlePacketSize];
        Assert.True(Pro2RumbleEncoder.TryEncodeBlePacket(raw02, sequence: 7, gain: 1.0, ble33, out bool bleActive));
        Assert.True(bleActive);
        Assert.Equal(0x00, ble33[0]);
        Assert.Equal(0x57, ble33[1]);
        Assert.Equal(0x57, ble33[17]);

        // Zero gain forces neutral silent packet
        byte[] muted = new byte[Pro2RumbleEncoder.BlePacketSize];
        Assert.True(Pro2RumbleEncoder.TryEncodeBlePacket(raw02, sequence: 8, gain: 0.0, muted, out bool mutedActive));
        Assert.False(mutedActive);
        Assert.False(Pro2RumbleEncoder.HasActiveEffect(muted));

        // USB 64-byte encoding keeps Report ID 0x02
        byte[] usb64 = new byte[Pro2RumbleEncoder.UsbReportSize];
        Assert.True(Pro2RumbleEncoder.TryEncodeUsbReport(raw02, sequence: 3, gain: 0.5, usb64, out bool usbActive));
        Assert.Equal(0x02, usb64[0]);
        Assert.True(usbActive);
    }

    [Fact]
    public void NeutralStopPackets_HaveZeroAmplitude()
    {
        byte[] bleStop = Pro2RumbleEncoder.BuildNeutralBlePacket(5);
        Assert.Equal(33, bleStop.Length);
        Assert.Equal(0x55, bleStop[1]);
        Assert.False(Pro2RumbleEncoder.HasActiveEffect(bleStop));

        byte[] usbStop = Pro2RumbleEncoder.BuildNeutralUsbReport(2);
        Assert.Equal(64, usbStop.Length);
        Assert.Equal(0x02, usbStop[0]);
        Assert.False(Pro2RumbleEncoder.HasActiveEffect(usbStop));
    }

    [Fact]
    public void FrequencyHzToPro2Pitch_MapsStandardCentersAccurately()
    {
        Assert.Equal(333u, Switch1ToPro2RumbleTranslator.FrequencyHzToPro2Pitch(110.0));
        Assert.Equal(385u, Switch1ToPro2RumbleTranslator.FrequencyHzToPro2Pitch(160.0));
        Assert.Equal(481u, Switch1ToPro2RumbleTranslator.FrequencyHzToPro2Pitch(320.0));
    }
}
