using System.Buffers.Binary;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class Pro2ReportParserTests
{
    [Fact]
    public void ParseFd2Payload_DecodesButtonsSticksImuVoltageAndCharge()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro2ReportParser(normalizer);

        byte[] fd2 = new byte[64];
        // Buttons: A (0x08) | Plus (0x200) | DPadUp (0x20000) | ZL (0x800000) | GripLeft (0x2000000) | HeadsetPresent (0x10000000)
        uint rawButtons = 0x00000008u | 0x00000200u | 0x00020000u | 0x00800000u | 0x02000000u | 0x10000000u;
        BinaryPrimitives.WriteUInt32LittleEndian(fd2.AsSpan(4, 4), rawButtons);

        // Sticks: LeftX=3648 (+1600 -> max 4095), LeftY=448 (-1600 -> min 0), RightX=2048 (center), RightY=2848 (+800 -> ~3072)
        Pack12(fd2.AsSpan(10, 3), 3648, 448);
        Pack12(fd2.AsSpan(13, 3), 2048, 2848);

        // Battery voltage 4120 mV and charging code 0x35
        BinaryPrimitives.WriteUInt16LittleEndian(fd2.AsSpan(31, 2), 4120);
        fd2[0x21] = 0x35;

        // Motion timestamp & IMU sample
        BinaryPrimitives.WriteUInt32LittleEndian(fd2.AsSpan(42, 4), 123456u);
        BinaryPrimitives.WriteInt16LittleEndian(fd2.AsSpan(48, 2), 100);
        BinaryPrimitives.WriteInt16LittleEndian(fd2.AsSpan(50, 2), -200);
        BinaryPrimitives.WriteInt16LittleEndian(fd2.AsSpan(52, 2), 4096);
        BinaryPrimitives.WriteInt16LittleEndian(fd2.AsSpan(54, 2), 15);
        BinaryPrimitives.WriteInt16LittleEndian(fd2.AsSpan(56, 2), -25);
        BinaryPrimitives.WriteInt16LittleEndian(fd2.AsSpan(58, 2), 35);

        Assert.True(parser.TryParseFd2Payload(fd2, out ControllerState state, timestampTicks: 1000));
        Assert.True(state.IsPressed(ControllerButtons.A));
        Assert.True(state.IsPressed(ControllerButtons.Plus));
        Assert.True(state.IsPressed(ControllerButtons.DPadUp));
        Assert.True(state.IsPressed(ControllerButtons.ZL));
        Assert.True(state.IsPressed(ControllerButtons.GripLeft));
        Assert.True(state.HeadsetPresent);

        Assert.Equal(4095, state.LeftX);
        Assert.Equal(0, state.LeftY);
        Assert.Equal(2048, state.RightX);
        Assert.InRange(state.RightY, 3060, 3085);

        Assert.Equal(4120, state.Battery.VoltageMillivolts);
        Assert.True(state.Battery.Charging);
        Assert.True(state.Battery.ExternalPower);

        Assert.True(state.ImuValid);
        Assert.Equal(4096, state.Imu.AccelZ);
        Assert.Equal(15, state.Imu.GyroX);
        Assert.Equal(-25, state.Imu.GyroY);
        Assert.Equal(35, state.Imu.GyroZ);
        Assert.Equal(123456u, state.MotionTimestampUs);
    }

    [Fact]
    public void ParseUsbReport05_UnwrapsReportIdAndParsesFd2()
    {
        var parser = new Pro2ReportParser(new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero });
        byte[] usb = new byte[64];
        usb[0] = 0x05;
        BinaryPrimitives.WriteUInt32LittleEndian(usb.AsSpan(5, 4), 0x00000004u); // B button
        Pack12(usb.AsSpan(11, 3), 2048, 2048);
        Pack12(usb.AsSpan(14, 3), 2048, 2048);

        Assert.True(parser.TryParseUsbReport(usb, out ControllerState state));
        Assert.True(state.IsPressed(ControllerButtons.B));
        Assert.Equal(2048, state.LeftX);
    }

    [Fact]
    public void CButton_IsIndependentOfHomeAndCaptureOnBleAndUsb()
    {
        var parser = new Pro2ReportParser();
        byte[] usb = new byte[64];
        usb[0] = 0x05;
        usb[6] = 0x40; // C in the second button byte, after the report ID and counter
        Assert.True(parser.TryParseFd2Payload(usb.AsSpan(1), out ControllerState bleState));
        Assert.True(parser.TryParseUsbReport(usb, out ControllerState usbState));
        Assert.Equal(ControllerButtons.C, bleState.Buttons);
        Assert.Equal(ControllerButtons.C, usbState.Buttons);

        usb[6] = 0x30;
        Assert.True(parser.TryParseUsbReport(usb, out ControllerState released));
        Assert.Equal(ControllerButtons.Home | ControllerButtons.Capture, released.Buttons);
    }

    [Fact]
    public void PrimaryBatterySnapshot_DecodesNineScaleLevelAndCharging()
    {
        var parser = new Pro2ReportParser();
        byte[] primary = new byte[12];
        // level 7 (7 << 2 = 28 = 0x1C -> 78%), unplugged (bit0=0, bit1=0) -> nearest Pro 1 bar is 3 bars (75% = 6)
        primary[1] = 0x1C;
        Assert.True(parser.TryUpdatePrimaryBattery(primary, out BatteryInfo bat));
        Assert.Equal(7, bat.LevelNineScale);
        Assert.Equal(78, bat.ApproximatePercent);
        Assert.False(bat.Charging);
        Assert.Equal(6, bat.ToPro1BatteryNibble());

        // level 8 (89%) and 9 (100%) map to 4 bars (100% = 8), plus bit 0 when charging
        primary[1] = (8 << 2) | 0x03; // external + charging
        Assert.True(parser.TryUpdatePrimaryBattery(primary, out BatteryInfo bat8));
        Assert.Equal(8, bat8.LevelNineScale);
        Assert.Equal(89, bat8.ApproximatePercent);
        Assert.True(bat8.Charging);
        Assert.Equal(9, bat8.ToPro1BatteryNibble());

        // level 5 (56%) maps to 2 bars (50% = 4), level 2 (22%) maps to 1 bar (25% = 2), level 0 maps to 0
        primary[1] = 5 << 2;
        Assert.True(parser.TryUpdatePrimaryBattery(primary, out BatteryInfo bat5));
        Assert.Equal(4, bat5.ToPro1BatteryNibble());

        primary[1] = 2 << 2;
        Assert.True(parser.TryUpdatePrimaryBattery(primary, out BatteryInfo bat2));
        Assert.Equal(2, bat2.ToPro1BatteryNibble());

        primary[1] = 0;
        Assert.True(parser.TryUpdatePrimaryBattery(primary, out BatteryInfo bat0));
        Assert.Equal(0, bat0.ToPro1BatteryNibble());
    }

    [Fact]
    public void SafeInitCommands_NeverIncludePairingCommit15_03()
    {
        Assert.DoesNotContain(Pro2ProtocolConstants.SafeBleInitCommands, cmd => cmd.Length >= 4 && cmd[0] == 0x15 && cmd[3] == 0x03);
        Assert.DoesNotContain(Pro2ProtocolConstants.SafeUsbInitCommands, cmd => cmd.Command == 0x15 && cmd.Subcommand == 0x03);
    }

    [Fact]
    public void StickNormalizer_AppliesInnerDeadzoneAndAutoLearnsCenter()
    {
        var normalizer = new StickNormalizer { Deadzones = new StickDeadzoneConfig(5.0, 5.0) };

        // Feed 20 neutral frames with slight physical center offset (2100, 2000)
        for (int i = 0; i < 20; i++)
        {
            normalizer.Process(ControllerButtons.None, 2100, 2000, 2048, 2048);
        }

        Assert.True(normalizer.AutoCenterLearned);
        Assert.Equal(2100, normalizer.Profile.CenterLeftX);
        Assert.Equal(2000, normalizer.Profile.CenterLeftY);

        // Within 5% radial deadzone (r = sqrt(0.025^2 + 0.025^2) ≈ 3.54% <= 5%) -> snapped cleanly to center 2048
        var (lx, ly, _, _) = normalizer.Process(ControllerButtons.None, 2140, 1960, 2048, 2048);
        Assert.Equal(2048, lx);
        Assert.Equal(2048, ly);
    }

    [Fact]
    public void StickNormalizer_DefaultsToZeroDeadzone_AndUsesRadialCircularDeadzoneWhenEnabled()
    {
        // 1. Default deadzone is 0% (zero hidden snapping for raw calibrated passthrough)
        Assert.Equal(0.0, StickDeadzoneConfig.DefaultPercent);
        Assert.Equal(0.0, StickDeadzoneConfig.Default.LeftPercent);
        Assert.Equal(0.0, StickDeadzoneConfig.Default.RightPercent);
        Assert.Equal(0.0, StickDeadzoneConfig.ClampPercent(double.NaN));

        var defaultNorm = new StickNormalizer();
        Assert.Equal(0.0, defaultNorm.Deadzones.LeftPercent);
        Assert.Equal(0.0, defaultNorm.Deadzones.RightPercent);

        // With 0% deadzone, even a small 2% tilt passes through without snapping to center
        var (rawX, rawY) = StickNormalizer.ApplyRadialDeadzoneAndQuantize(0.02, -0.02, 0.0);
        Assert.True(rawX > ControllerState.AxisCenter);
        Assert.True(rawY < ControllerState.AxisCenter);

        // 2. With 10% radial deadzone:
        //    - Point inside circle (0.06, 0.06 -> r ≈ 0.0849 <= 0.10) snaps to exact center
        var (inX, inY) = StickNormalizer.ApplyRadialDeadzoneAndQuantize(0.06, 0.06, 10.0);
        Assert.Equal(ControllerState.AxisCenter, inX);
        Assert.Equal(ControllerState.AxisCenter, inY);

        //    - Diagonal outside circle (0.08, 0.08 -> r ≈ 0.1131 > 0.10) is NOT swallowed (axial 10% would wrongly snap both to 0!)
        var (diagX, diagY) = StickNormalizer.ApplyRadialDeadzoneAndQuantize(0.08, 0.08, 10.0);
        Assert.True(diagX > ControllerState.AxisCenter);
        Assert.True(diagY > ControllerState.AxisCenter);

        //    - Off-axis push near cardinal (0.02, 0.60 -> r ≈ 0.6003 > 0.10) preserves small X component (no cardinal snapping)
        var (cardX, cardY) = StickNormalizer.ApplyRadialDeadzoneAndQuantize(0.02, 0.60, 10.0);
        Assert.True(cardX > ControllerState.AxisCenter, $"Expected non-zero X without axial snapping, got {cardX}");
        Assert.True(cardY > ControllerState.AxisCenter);

        //    - Outer diagonal gate (0.85, 0.85 -> r ≈ 1.202 >= 1.0) is preserved without shrinking or inflating
        var (gateX, gateY) = StickNormalizer.ApplyRadialDeadzoneAndQuantize(0.85, 0.85, 10.0);
        Assert.Equal(StickNormalizer.QuantizeNormalizedAxis(0.85), gateX);
        Assert.Equal(StickNormalizer.QuantizeNormalizedAxis(0.85), gateY);
    }

    [Fact]
    public void BleAdvertisementScoring_PrioritizesRealSwitch2ProAndRejectsSmartHomeSwitches()
    {
        // Real captured Switch 2 Pro BLE advertisement payload (Company ID 0x0553, empty LocalName)
        byte[] realPro2Mfg = Convert.FromHexString("0100037E0569200001000000000000000F00000000000000");
        Assert.True(Pro2ProtocolConstants.HasSwitch2ProManufacturerSignature(realPro2Mfg));

        int pro2Score = Pro2ProtocolConstants.ScoreAdvertisement("", hasNintendoCompanyId: true, [], hasSwitch2ProSignature: true);
        Assert.True(pro2Score >= 100);

        // Smart-home wall switches containing "switch" must never match
        Assert.False(Pro2ProtocolConstants.NameLooksLikeSwitch2Pro("lumi.switch.acn016"));
        Assert.False(Pro2ProtocolConstants.NameLooksLikeSwitch2Pro("lumi.switch.acn018"));
        Assert.Equal(0, Pro2ProtocolConstants.ScoreAdvertisement("lumi.switch.acn016", hasNintendoCompanyId: false, []));

        // Explicit Nintendo / Switch 2 Pro names still match when present
        Assert.True(Pro2ProtocolConstants.NameLooksLikeSwitch2Pro("Switch 2 Pro Controller"));
        Assert.True(Pro2ProtocolConstants.NameLooksLikeSwitch2Pro("Pro Controller"));
    }

    private static void Pack12(Span<byte> dest, ushort x, ushort y)
    {
        dest[0] = (byte)(x & 0xFF);
        dest[1] = (byte)(((x >> 8) & 0x0F) | ((y & 0x0F) << 4));
        dest[2] = (byte)((y >> 4) & 0xFF);
    }
}
