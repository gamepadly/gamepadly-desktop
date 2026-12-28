using System.Buffers.Binary;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro1;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.VirtualPro1;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class Pro1ReportParserTests
{
    [Theory]
    [InlineData(Pro1ProtocolConstants.UsbReportLength)]
    [InlineData(Pro1ProtocolConstants.BluetoothReportLength)]
    public void ParseStandard0x30_DecodesButtonsSticksBatteryAndImuAcrossUsbAndBluetooth(int reportLength)
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro1ReportParser(normalizer);

        byte[] report = new byte[reportLength];
        report[0] = 0x30;
        report[1] = 0x12; // timer
        report[2] = 0x71; // 3 bars (75%) + charging (0x10) + USB power (0x01)

        // Buttons: A (0x08) | ZR (0x80) on right; Plus (0x02) on shared; DPadLeft (0x08) | ZL (0x80) on left
        report[3] = 0x08 | 0x80;
        report[4] = 0x02;
        report[5] = 0x08 | 0x80;

        // Sticks: Left = (2048, 3648), Right = (448, 2048)
        SwitchPro1HidReport.Pack12BitPair(report.AsSpan(6, 3), 2048, 3648);
        SwitchPro1HidReport.Pack12BitPair(report.AsSpan(9, 3), 448, 2048);

        // 3 IMU frames in Pro 1 hardware frame: (+X forward = 100, +Y left = -200, +Z up = 4096)
        for (int f = 0; f < 3; f++)
        {
            int off = 13 + f * 12;
            BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(off + 0, 2), 100);
            BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(off + 2, 2), -200);
            BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(off + 4, 2), 4096);
            BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(off + 6, 2), 300);
            BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(off + 8, 2), -400);
            BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(off + 10, 2), 500);
        }

        Assert.True(parser.TryParseInputReport(report, out ControllerState state));

        Assert.True(state.IsPressed(ControllerButtons.A));
        Assert.True(state.IsPressed(ControllerButtons.ZR));
        Assert.True(state.IsPressed(ControllerButtons.Plus));
        Assert.True(state.IsPressed(ControllerButtons.DPadLeft));
        Assert.True(state.IsPressed(ControllerButtons.ZL));
        Assert.False(state.IsPressed(ControllerButtons.B));

        Assert.Equal((byte)75, state.Battery.ApproximatePercent);
        Assert.True(state.Battery.Charging);
        Assert.True(state.Battery.ExternalPower);

        Assert.Equal((ushort)2048, state.LeftX);
        Assert.Equal(ControllerState.AxisMax, state.LeftY);
        Assert.Equal((ushort)0, state.RightX);
        Assert.Equal((ushort)2048, state.RightY);

        // Body frame is exact inverse of ToPro1ImuFrame: Body.X = -Pro1.Y, Body.Y = +Pro1.X, Body.Z = +Pro1.Z
        Assert.True(state.ImuValid);
        Assert.Equal(200, state.Imu.AccelX);
        Assert.Equal(100, state.Imu.AccelY);
        Assert.Equal(4096, state.Imu.AccelZ);
        Assert.Equal(400, state.Imu.GyroX);
        Assert.Equal(300, state.Imu.GyroY);
        Assert.Equal(500, state.Imu.GyroZ);

        // Round-trip back to Pro 1 frame must recover original hardware sample
        ImuSample roundTrip = SwitchPro1HidReport.ToPro1ImuFrame(state.Imu);
        Assert.Equal(100, roundTrip.AccelX);
        Assert.Equal(-200, roundTrip.AccelY);
        Assert.Equal(4096, roundTrip.AccelZ);
        Assert.Equal(300, roundTrip.GyroX);
        Assert.Equal(-400, roundTrip.GyroY);
        Assert.Equal(500, roundTrip.GyroZ);
    }

    [Fact]
    public void Spi0x603DStickCalibration_AppliesFactoryBounds_AndThirdPartyMissingSpiFallsBackSafely()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro1ReportParser(normalizer);

        // 1. Third-party Switch-mode controller returns all-0xFF SPI calibration -> must not crash or overwrite defaults
        byte[] missingSpi = new byte[49];
        missingSpi[0] = 0x21;
        missingSpi[13] = 0x90;
        missingSpi[14] = 0x10;
        BinaryPrimitives.WriteUInt32LittleEndian(missingSpi.AsSpan(15, 4), Pro1ProtocolConstants.SpiFactoryStickCalAddress);
        missingSpi[19] = 18;
        missingSpi.AsSpan(20, 18).Fill(0xFF);

        Assert.True(parser.TryParseInputReport(missingSpi, out _));
        Assert.False(parser.HasFactoryStickCalibration);
        Assert.Equal(ControllerState.AxisCenter, normalizer.Profile.CenterLeftX);

        // 2. Genuine factory SPI 0x603D calibration (off-center 1950, asymmetric ranges 1400/1500)
        byte[] validSpi = new byte[49];
        validSpi[0] = 0x21;
        validSpi[13] = 0x90;
        validSpi[14] = 0x10;
        BinaryPrimitives.WriteUInt32LittleEndian(validSpi.AsSpan(15, 4), Pro1ProtocolConstants.SpiFactoryStickCalAddress);
        validSpi[19] = 18;
        // Left: [maxAbove, center, minBelow]
        SwitchPro1HidReport.Pack12BitPair(validSpi.AsSpan(20, 3), 1500, 1500);
        SwitchPro1HidReport.Pack12BitPair(validSpi.AsSpan(23, 3), 1950, 2100);
        SwitchPro1HidReport.Pack12BitPair(validSpi.AsSpan(26, 3), 1400, 1450);
        // Right: [center, minBelow, maxAbove]
        SwitchPro1HidReport.Pack12BitPair(validSpi.AsSpan(29, 3), 2020, 2060);
        SwitchPro1HidReport.Pack12BitPair(validSpi.AsSpan(32, 3), 1500, 1500);
        SwitchPro1HidReport.Pack12BitPair(validSpi.AsSpan(35, 3), 1520, 1480);

        Assert.True(parser.TryParseInputReport(validSpi, out _));
        Assert.True(parser.HasFactoryStickCalibration);
        Assert.Equal((ushort)1950, normalizer.Profile.CenterLeftX);
        Assert.Equal((ushort)2100, normalizer.Profile.CenterLeftY);
        Assert.Equal((ushort)1400, normalizer.Profile.RangeLeftMinusX);
        Assert.Equal((ushort)1500, normalizer.Profile.RangeLeftPlusX);
        Assert.Equal((ushort)2020, normalizer.Profile.CenterRightX);

        // Verify a 0x30 report at raw (1950, 2100) normalizes cleanly to exact center (2048, 2048)
        byte[] report30 = new byte[49];
        report30[0] = 0x30;
        SwitchPro1HidReport.Pack12BitPair(report30.AsSpan(6, 3), 1950, 2100);
        SwitchPro1HidReport.Pack12BitPair(report30.AsSpan(9, 3), 2020, 2060);
        Assert.True(parser.TryParseInputReport(report30, out ControllerState centered));
        Assert.Equal(ControllerState.AxisCenter, centered.LeftX);
        Assert.Equal(ControllerState.AxisCenter, centered.LeftY);
    }

    [Fact]
    public void Simple0x3fFallback_DecodesButtonsHatAndInvertedYAxes()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro1ReportParser(normalizer);

        byte[] simple = new byte[12];
        simple[0] = 0x3F;
        BinaryPrimitives.WriteUInt16LittleEndian(simple.AsSpan(1, 2), (1 << 0) | (1 << 5)); // B | R
        simple[3] = 2; // Hat Right
        BinaryPrimitives.WriteUInt16LittleEndian(simple.AsSpan(4, 2), 65535); // LeftX max right
        BinaryPrimitives.WriteUInt16LittleEndian(simple.AsSpan(6, 2), 0);     // LeftY=0 in 0x3F -> Up (4095)
        BinaryPrimitives.WriteUInt16LittleEndian(simple.AsSpan(8, 2), 32768); // RightX center
        BinaryPrimitives.WriteUInt16LittleEndian(simple.AsSpan(10, 2), 32768);

        Assert.True(parser.TryParseInputReport(simple, out ControllerState s));
        Assert.True(s.IsPressed(ControllerButtons.B));
        Assert.True(s.IsPressed(ControllerButtons.R));
        Assert.True(s.IsPressed(ControllerButtons.DPadRight));
        Assert.Equal(ControllerState.AxisMax, s.LeftX);
        Assert.Equal(ControllerState.AxisMax, s.LeftY);
    }

    [Fact]
    public void ProtocolBuilders_IncludeNeutralRumblePaddingAndReadOnlySpiCommand()
    {
        byte[] spiCmd = Pro1ProtocolConstants.BuildSpiReadSubcommand(3, 0x603D, 18, Pro1ProtocolConstants.BluetoothReportLength);
        Assert.Equal(49, spiCmd.Length);
        Assert.Equal(0x01, spiCmd[0]);
        Assert.Equal(0x03, spiCmd[1]);
        Assert.True(spiCmd.AsSpan(2, 8).SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));
        Assert.Equal(0x10, spiCmd[10]); // Read-only SPI read subcommand
        Assert.Equal(0x603Du, BinaryPrimitives.ReadUInt32LittleEndian(spiCmd.AsSpan(11, 4)));
        Assert.Equal(18, spiCmd[15]);

        byte[] stop = Pro1ProtocolConstants.BuildNeutralRumbleReport(7, Pro1ProtocolConstants.UsbReportLength);
        Assert.Equal(64, stop.Length);
        Assert.Equal(0x10, stop[0]);
        Assert.Equal(0x07, stop[1]);
        Assert.True(stop.AsSpan(2, 8).SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));

        // HIDP_CAPS safety: subcommand builders must never pad past device OutputReportLength
        Assert.False(Pro1ProtocolConstants.TryBuildSubcommandReport(1, 0x03, [0x30], reportLength: 11, out _));
        Assert.True(Pro1ProtocolConstants.TryBuildSubcommandReport(1, 0x03, [0x30], reportLength: 12, out byte[] exact12));
        Assert.Equal(12, exact12.Length);

        Assert.False(Pro1ProtocolConstants.TryBuildSpiReadSubcommand(2, 0x603D, 18, reportLength: 15, out _));
        Assert.True(Pro1ProtocolConstants.TryBuildSpiReadSubcommand(2, 0x603D, 18, reportLength: 16, out byte[] exact16));
        Assert.Equal(16, exact16.Length);

        // Session-only Bluetooth HCI disconnect/sleep subcommand (0x01, subcmd 0x06, arg 0x00)
        byte[] btDisconnect = Pro1ProtocolConstants.BuildDisconnectBluetoothSubcommand(0x15, Pro1ProtocolConstants.BluetoothReportLength);
        Assert.Equal(49, btDisconnect.Length);
        Assert.Equal(0x01, btDisconnect[0]);
        Assert.Equal(0x05, btDisconnect[1]); // low 4-bit counter mask
        Assert.True(btDisconnect.AsSpan(2, 8).SequenceEqual(XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair));
        Assert.Equal(Pro1ProtocolConstants.SubcmdSetHciState, btDisconnect[10]);
        Assert.Equal(Pro1ProtocolConstants.HciStateDisconnect, btDisconnect[11]);

        Assert.False(Pro1ProtocolConstants.TryBuildDisconnectBluetoothSubcommand(1, reportLength: 11, out _));
        Assert.True(Pro1ProtocolConstants.TryBuildDisconnectBluetoothSubcommand(1, reportLength: 12, out byte[] exactDisconnect12));
        Assert.Equal(12, exactDisconnect12.Length);
        Assert.Equal(0x06, exactDisconnect12[10]);
        Assert.Equal(0x00, exactDisconnect12[11]);
    }

    [Fact]
    public void Spi0x6020ImuCalibration_SubtractsGyroOriginOnly_AndPreservesGravityForGyroCalibration()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var gyroCal = new Gamepadly.Desktop.Core.Pro2.Pro2GyroCalibration();
        var parser = new Pro1ReportParser(normalizer, gyroCal);

        // SPI 0x6020 (24B): AccelOrigin=(10, -20, 4096), AccelSens=(4096,4096,4096),
        // GyroOrigin=(25, -15, 10), GyroSens=(13371,13371,13371)
        byte[] spiImu = new byte[49];
        spiImu[0] = 0x21;
        spiImu[13] = 0x90; // ACK bit 7 set
        spiImu[14] = 0x10; // SPI read
        BinaryPrimitives.WriteUInt32LittleEndian(spiImu.AsSpan(15, 4), Pro1ProtocolConstants.SpiFactoryImuCalAddress);
        spiImu[19] = 24;
        BinaryPrimitives.WriteInt16LittleEndian(spiImu.AsSpan(20, 2), 10);   // AccelOriginX
        BinaryPrimitives.WriteInt16LittleEndian(spiImu.AsSpan(22, 2), -20);  // AccelOriginY
        BinaryPrimitives.WriteInt16LittleEndian(spiImu.AsSpan(24, 2), 4096); // AccelOriginZ (must NOT cancel gravity!)
        BinaryPrimitives.WriteInt16LittleEndian(spiImu.AsSpan(32, 2), 25);   // GyroOriginX
        BinaryPrimitives.WriteInt16LittleEndian(spiImu.AsSpan(34, 2), -15);  // GyroOriginY
        BinaryPrimitives.WriteInt16LittleEndian(spiImu.AsSpan(36, 2), 10);   // GyroOriginZ

        Assert.True(parser.TryParseInputReport(spiImu, out _));
        Assert.True(parser.ImuCalibration.IsValid);

        // Stationary 0x30 report with centered sticks, 1g gravity on +Z (4096), and hardware gyro sitting at its factory origin
        byte[] rep30 = new byte[49];
        rep30[0] = 0x30;
        SwitchPro1HidReport.Pack12BitPair(rep30.AsSpan(6, 3), 2048, 2048);
        SwitchPro1HidReport.Pack12BitPair(rep30.AsSpan(9, 3), 2048, 2048);
        for (int f = 0; f < 3; f++)
        {
            int off = 13 + f * 12;
            BinaryPrimitives.WriteInt16LittleEndian(rep30.AsSpan(off + 0, 2), 0);
            BinaryPrimitives.WriteInt16LittleEndian(rep30.AsSpan(off + 2, 2), 0);
            BinaryPrimitives.WriteInt16LittleEndian(rep30.AsSpan(off + 4, 2), 4096);
            BinaryPrimitives.WriteInt16LittleEndian(rep30.AsSpan(off + 6, 2), 25);
            BinaryPrimitives.WriteInt16LittleEndian(rep30.AsSpan(off + 8, 2), -15);
            BinaryPrimitives.WriteInt16LittleEndian(rep30.AsSpan(off + 10, 2), 10);
        }

        long stepTicks = System.Diagnostics.Stopwatch.Frequency / 60;
        long baseTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        Assert.True(parser.TryParseInputReport(rep30, out ControllerState s, timestampTicks: baseTicks));
        Assert.True(s.ImuValid);
        // Gravity preserved intact on Z (~4096), NOT collapsed to 0
        Assert.Equal(4096, s.Imu.AccelZ);
        // Gyro origin cleanly removed
        Assert.Equal(0, s.Imu.GyroX);
        Assert.Equal(0, s.Imu.GyroY);
        Assert.Equal(0, s.Imu.GyroZ);

        // Feed stationary frames spanning >2s to confirm Pro2GyroCalibration still converges with preserved gravity vector
        for (int i = 1; i <= 200; i++)
        {
            parser.TryParseInputReport(rep30, out _, timestampTicks: baseTicks + i * stepTicks);
        }
        Assert.True(gyroCal.IsCalibrated);
    }

    [Fact]
    public void Spi0x21_IgnoresNackReplies_MarksExplicitOnSingleValidStick_AndClearsOnResetSession()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro1ReportParser(normalizer);

        // 1. NACK reply (ack bit 7 = 0) must be ignored even if payload looks valid
        byte[] nack = new byte[49];
        nack[0] = 0x21;
        nack[13] = 0x10; // NACK!
        nack[14] = 0x10;
        BinaryPrimitives.WriteUInt32LittleEndian(nack.AsSpan(15, 4), Pro1ProtocolConstants.SpiFactoryStickCalAddress);
        nack[19] = 18;
        SwitchPro1HidReport.Pack12BitPair(nack.AsSpan(20, 3), 1500, 1500);
        SwitchPro1HidReport.Pack12BitPair(nack.AsSpan(23, 3), 1950, 2100);
        SwitchPro1HidReport.Pack12BitPair(nack.AsSpan(26, 3), 1400, 1450);

        Assert.True(parser.TryParseInputReport(nack, out _));
        Assert.False(parser.HasFactoryStickCalibration);
        Assert.False(normalizer.Profile.IsExplicit);

        // 2. ACK reply with ONLY left stick valid (right stick all 0xFF) -> marks HasFactoryStickCalibration & IsExplicit
        byte[] partialAck = (byte[])nack.Clone();
        partialAck[13] = 0x90; // ACK bit 7 set
        partialAck.AsSpan(29, 9).Fill(0xFF);

        Assert.True(parser.TryParseInputReport(partialAck, out _));
        Assert.True(parser.HasFactoryStickCalibration);
        Assert.True(normalizer.Profile.IsExplicit);
        Assert.Equal((ushort)1950, normalizer.Profile.CenterLeftX);
        Assert.Equal(ControllerState.AxisCenter, normalizer.Profile.CenterRightX);

        // 3. ResetSession clears all cached factory SPI calibration flags
        parser.ResetSession();
        Assert.False(parser.HasFactoryStickCalibration);
        Assert.False(parser.ImuCalibration.IsValid);
    }

    [Fact]
    public void ParseStandard0x30_AveragesThreeDistinctImuFramesAccurately()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro1ReportParser(normalizer);

        byte[] rep = new byte[49];
        rep[0] = 0x30;
        short[] ax = [100, 200, 300];   // avg = 200 (Body.Y)
        short[] ay = [-300, -600, -900]; // avg = -600 -> Body.X = +600
        short[] az = [4000, 4100, 4200]; // avg = 4100 (Body.Z)
        short[] gx = [30, 60, 90];       // avg = 60 (Body.GyroY)
        short[] gy = [-10, -20, -30];    // avg = -20 -> Body.GyroX = +20
        short[] gz = [100, 200, 300];    // avg = 200 (Body.GyroZ)

        for (int f = 0; f < 3; f++)
        {
            int off = 13 + f * 12;
            BinaryPrimitives.WriteInt16LittleEndian(rep.AsSpan(off + 0, 2), ax[f]);
            BinaryPrimitives.WriteInt16LittleEndian(rep.AsSpan(off + 2, 2), ay[f]);
            BinaryPrimitives.WriteInt16LittleEndian(rep.AsSpan(off + 4, 2), az[f]);
            BinaryPrimitives.WriteInt16LittleEndian(rep.AsSpan(off + 6, 2), gx[f]);
            BinaryPrimitives.WriteInt16LittleEndian(rep.AsSpan(off + 8, 2), gy[f]);
            BinaryPrimitives.WriteInt16LittleEndian(rep.AsSpan(off + 10, 2), gz[f]);
        }

        Assert.True(parser.TryParseInputReport(rep, out ControllerState state));
        Assert.Equal(600, state.Imu.AccelX);
        Assert.Equal(200, state.Imu.AccelY);
        Assert.Equal(4100, state.Imu.AccelZ);
        Assert.Equal(20, state.Imu.GyroX);
        Assert.Equal(60, state.Imu.GyroY);
        Assert.Equal(200, state.Imu.GyroZ);
    }

    [Fact]
    public void Spi0x8010UserStickCalibration_RealHardwareLeftOverride_PreservesRightFactoryAndResetsCleanly()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro1ReportParser(normalizer);

        // 1. Apply factory SPI 0x603D calibration for both sticks first
        byte[] factorySpi = new byte[49];
        factorySpi[0] = 0x21;
        factorySpi[13] = 0x90;
        factorySpi[14] = 0x10;
        BinaryPrimitives.WriteUInt32LittleEndian(factorySpi.AsSpan(15, 4), Pro1ProtocolConstants.SpiFactoryStickCalAddress);
        factorySpi[19] = Pro1ProtocolConstants.SpiFactoryStickCalLength;
        SwitchPro1HidReport.Pack12BitPair(factorySpi.AsSpan(20, 3), 1600, 1610); // Left maxAbove
        SwitchPro1HidReport.Pack12BitPair(factorySpi.AsSpan(23, 3), 1980, 2010); // Left center
        SwitchPro1HidReport.Pack12BitPair(factorySpi.AsSpan(26, 3), 1580, 1590); // Left minBelow
        SwitchPro1HidReport.Pack12BitPair(factorySpi.AsSpan(29, 3), 2035, 2055); // Right center
        SwitchPro1HidReport.Pack12BitPair(factorySpi.AsSpan(32, 3), 1510, 1520); // Right minBelow
        SwitchPro1HidReport.Pack12BitPair(factorySpi.AsSpan(35, 3), 1530, 1540); // Right maxAbove

        Assert.True(parser.TryParseInputReport(factorySpi, out _));
        Assert.True(parser.HasFactoryStickCalibration);
        Assert.False(parser.HasUserStickCalibration);

        // 2. Real hardware SPI 0x8010 user calibration bytes from a Nintendo Switch 1 Pro:
        //    Left stick calibrated (magic B2 A1 -> xCenter=2071, yCenter=2063), Right stick uncalibrated (all 0xFF)
        byte[] realHardwareSpi8010 =
        [
            0xB2, 0xA1, 0xD1, 0xD5, 0x61, 0x17, 0xF8, 0x80, 0x1B, 0xA6, 0x63,
            0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF
        ];

        Assert.True(Pro1ReportParser.TryParseUserStickCalibration(
            realHardwareSpi8010,
            out Pro1StickCalibration? parsedLeft,
            out Pro1StickCalibration? parsedRight));
        Assert.NotNull(parsedLeft);
        Assert.Null(parsedRight);
        Assert.Equal((ushort)2071, parsedLeft.Value.CenterX);
        Assert.Equal((ushort)2063, parsedLeft.Value.CenterY);
        Assert.Equal((ushort)1489, parsedLeft.Value.RangePlusX);
        Assert.Equal((ushort)1565, parsedLeft.Value.RangePlusY);
        Assert.Equal((ushort)1563, parsedLeft.Value.RangeMinusX);
        Assert.Equal((ushort)1594, parsedLeft.Value.RangeMinusY);

        // Deliver via Input Report 0x21 subcommand reply
        byte[] userSpiReport = new byte[49];
        userSpiReport[0] = 0x21;
        userSpiReport[13] = 0x90;
        userSpiReport[14] = 0x10;
        BinaryPrimitives.WriteUInt32LittleEndian(userSpiReport.AsSpan(15, 4), Pro1ReportParser.SpiUserStickCalAddress);
        userSpiReport[19] = Pro1ReportParser.SpiUserStickCalLength;
        realHardwareSpi8010.CopyTo(userSpiReport.AsSpan(20, Pro1ReportParser.SpiUserStickCalLength));

        Assert.True(parser.TryParseInputReport(userSpiReport, out _));
        Assert.True(parser.HasUserStickCalibration);
        Assert.True(parser.HasLeftUserStickCalibration);
        Assert.False(parser.HasRightUserStickCalibration);

        // Left stick uses user calibration; Right stick remains strictly on factory calibration
        Assert.Equal((ushort)2071, normalizer.Profile.CenterLeftX);
        Assert.Equal((ushort)2063, normalizer.Profile.CenterLeftY);
        Assert.Equal((ushort)1563, normalizer.Profile.RangeLeftMinusX);
        Assert.Equal((ushort)1489, normalizer.Profile.RangeLeftPlusX);
        Assert.Equal((ushort)1594, normalizer.Profile.RangeLeftMinusY);
        Assert.Equal((ushort)1565, normalizer.Profile.RangeLeftPlusY);

        Assert.Equal((ushort)2035, normalizer.Profile.CenterRightX);
        Assert.Equal((ushort)2055, normalizer.Profile.CenterRightY);
        Assert.Equal((ushort)1510, normalizer.Profile.RangeRightMinusX);
        Assert.Equal((ushort)1530, normalizer.Profile.RangeRightPlusX);
        Assert.Equal((ushort)1520, normalizer.Profile.RangeRightMinusY);
        Assert.Equal((ushort)1540, normalizer.Profile.RangeRightPlusY);

        // Raw sticks at (2071, 2063) left and (2035, 2055) right normalize to exact center (2048, 2048)
        byte[] rep30 = new byte[49];
        rep30[0] = 0x30;
        SwitchPro1HidReport.Pack12BitPair(rep30.AsSpan(6, 3), 2071, 2063);
        SwitchPro1HidReport.Pack12BitPair(rep30.AsSpan(9, 3), 2035, 2055);
        Assert.True(parser.TryParseInputReport(rep30, out ControllerState centered));
        Assert.Equal(ControllerState.AxisCenter, centered.LeftX);
        Assert.Equal(ControllerState.AxisCenter, centered.LeftY);
        Assert.Equal(ControllerState.AxisCenter, centered.RightX);
        Assert.Equal(ControllerState.AxisCenter, centered.RightY);

        // 3. ResetSession clears user calibration flags
        parser.ResetSession();
        Assert.False(parser.HasUserStickCalibration);
        Assert.False(parser.HasLeftUserStickCalibration);
        Assert.False(parser.HasRightUserStickCalibration);
    }

    [Fact]
    public void Spi0x8010UserStickCalibration_RightOnlyAndInvalidBlocksHandledIndependently()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro1ReportParser(normalizer);

        // Set explicit factory baseline first
        normalizer.SetProfile(new StickCalibrationProfile(
            CenterLeftX: 1990,
            CenterLeftY: 2010,
            CenterRightX: 2020,
            CenterRightY: 2030,
            RangeLeftMinusX: 1500,
            RangeLeftPlusX: 1510,
            RangeLeftMinusY: 1520,
            RangeLeftPlusY: 1530,
            RangeRightMinusX: 1540,
            RangeRightPlusX: 1550,
            RangeRightMinusY: 1560,
            RangeRightPlusY: 1570,
            IsExplicit: true));

        // All-0xFF user block must return false and leave factory intact
        byte[] emptyUser = new byte[Pro1ReportParser.SpiUserStickCalLength];
        emptyUser.AsSpan().Fill(0xFF);
        Assert.False(parser.ApplyUserStickCalibration(emptyUser));
        Assert.False(parser.HasUserStickCalibration);
        Assert.Equal((ushort)1990, normalizer.Profile.CenterLeftX);
        Assert.Equal((ushort)2020, normalizer.Profile.CenterRightX);

        // Right-only user calibration (Left invalid magic, Right magic B2 A1 with [center, minBelow, maxAbove])
        byte[] rightOnly = new byte[Pro1ReportParser.SpiUserStickCalLength];
        rightOnly.AsSpan(0, 11).Fill(0xFF);
        rightOnly[11] = 0xB2;
        rightOnly[12] = 0xA1;
        SwitchPro1HidReport.Pack12BitPair(rightOnly.AsSpan(13, 3), 2110, 1985); // Right center
        SwitchPro1HidReport.Pack12BitPair(rightOnly.AsSpan(16, 3), 1460, 1470); // Right minBelow
        SwitchPro1HidReport.Pack12BitPair(rightOnly.AsSpan(19, 3), 1480, 1490); // Right maxAbove

        Assert.True(parser.ApplyUserStickCalibration(rightOnly));
        Assert.False(parser.HasLeftUserStickCalibration);
        Assert.True(parser.HasRightUserStickCalibration);

        // Left stays on factory; Right updated to user calibration
        Assert.Equal((ushort)1990, normalizer.Profile.CenterLeftX);
        Assert.Equal((ushort)2010, normalizer.Profile.CenterLeftY);
        Assert.Equal((ushort)2110, normalizer.Profile.CenterRightX);
        Assert.Equal((ushort)1985, normalizer.Profile.CenterRightY);
        Assert.Equal((ushort)1460, normalizer.Profile.RangeRightMinusX);
        Assert.Equal((ushort)1480, normalizer.Profile.RangeRightPlusX);
        Assert.Equal((ushort)1470, normalizer.Profile.RangeRightMinusY);
        Assert.Equal((ushort)1490, normalizer.Profile.RangeRightPlusY);
    }

    [Fact]
    public void Simple0x3fFallback_NormalizesFull16BitRangeWithoutOuterClipping_AndResetSessionRestoresDefaultRanges()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro1ReportParser(normalizer);

        // 78% right deflection on LeftX (58368) must NOT clip to 4095 (was clipped at 78% by 1600-range raw SPI normalizer)
        // Center 32768 on RightX and RightY must normalize to exact 2048
        byte[] simple = new byte[12];
        simple[0] = 0x3F;
        simple[3] = 8; // Neutral hat
        BinaryPrimitives.WriteUInt16LittleEndian(simple.AsSpan(4, 2), 58368); // +78.1% X
        BinaryPrimitives.WriteUInt16LittleEndian(simple.AsSpan(6, 2), 16384); // +50% Y (inverted: 0=up)
        BinaryPrimitives.WriteUInt16LittleEndian(simple.AsSpan(8, 2), 32768); // exact center
        BinaryPrimitives.WriteUInt16LittleEndian(simple.AsSpan(10, 2), 32768);

        Assert.True(parser.TryParseInputReport(simple, out ControllerState s));
        Assert.InRange(s.LeftX, (ushort)3600, (ushort)3700);
        Assert.InRange(s.LeftY, (ushort)3050, (ushort)3095);
        Assert.Equal(ControllerState.AxisCenter, s.RightX);
        Assert.Equal(ControllerState.AxisCenter, s.RightY);

        // USB 0x80 0x05 enable-timeout command builder check
        byte[] usbTimeout = Pro1ProtocolConstants.BuildUsbCommandReport(Pro1ProtocolConstants.UsbCmdEnableTimeout);
        Assert.Equal(0x80, usbTimeout[0]);
        Assert.Equal(0x05, usbTimeout[1]);

        // ResetSession must restore default directional ranges (not leak previous controller's SPI ranges)
        normalizer.SetProfile(normalizer.Profile.WithLeftStick(
            new SingleStickCalibration(1950, 2050, 1250, 1300, 1280, 1320), isExplicit: true));
        Assert.Equal((ushort)1250, normalizer.Profile.RangeLeftMinusX);
        parser.ResetSession();
        Assert.Equal(StickNormalizer.Pro2DefaultDirectionalRange, normalizer.Profile.RangeLeftMinusX);
        Assert.Equal(StickNormalizer.Pro2DefaultDirectionalRange, normalizer.Profile.RangeLeftPlusX);
        Assert.False(normalizer.Profile.IsExplicit);
    }

    [Fact]
    public void PartialFactorySpiCalibration_AllowsAutoCenterLearningOnUncalibratedRightStick()
    {
        var normalizer = new StickNormalizer { Deadzones = StickDeadzoneConfig.Zero };
        var parser = new Pro1ReportParser(normalizer);

        // SPI 0x603D with ONLY Left stick valid, Right stick all 0xFF
        byte[] partialSpi = new byte[49];
        partialSpi[0] = 0x21;
        partialSpi[13] = 0x90;
        partialSpi[14] = 0x10;
        BinaryPrimitives.WriteUInt32LittleEndian(partialSpi.AsSpan(15, 4), Pro1ProtocolConstants.SpiFactoryStickCalAddress);
        partialSpi[19] = 18;
        SwitchPro1HidReport.Pack12BitPair(partialSpi.AsSpan(20, 3), 1500, 1500);
        SwitchPro1HidReport.Pack12BitPair(partialSpi.AsSpan(23, 3), 1960, 2090);
        SwitchPro1HidReport.Pack12BitPair(partialSpi.AsSpan(26, 3), 1450, 1480);
        partialSpi.AsSpan(29, 9).Fill(0xFF);

        Assert.True(parser.TryParseInputReport(partialSpi, out _));
        Assert.True(normalizer.Profile.IsExplicit);
        Assert.True(normalizer.Profile.IsLeftExplicit);
        Assert.False(normalizer.Profile.IsRightExplicit);

        // Feed 20 neutral frames with Right stick resting off-center at (2130, 1990)
        byte[] rep30 = new byte[49];
        rep30[0] = 0x30;
        SwitchPro1HidReport.Pack12BitPair(rep30.AsSpan(6, 3), 1960, 2090);
        SwitchPro1HidReport.Pack12BitPair(rep30.AsSpan(9, 3), 2130, 1990);

        ControllerState last = ControllerState.Neutral();
        for (int i = 0; i < 20; i++)
        {
            Assert.True(parser.TryParseInputReport(rep30, out last));
        }

        // Left preserves its explicit SPI center; Right auto-learns its resting center
        Assert.Equal((ushort)1960, normalizer.Profile.CenterLeftX);
        Assert.Equal((ushort)2090, normalizer.Profile.CenterLeftY);
        Assert.Equal((ushort)2130, normalizer.Profile.CenterRightX);
        Assert.Equal((ushort)1990, normalizer.Profile.CenterRightY);
        Assert.True(normalizer.AutoCenterLearned);
        Assert.Equal(ControllerState.AxisCenter, last.LeftX);
        Assert.Equal(ControllerState.AxisCenter, last.LeftY);
        Assert.Equal(ControllerState.AxisCenter, last.RightX);
        Assert.Equal(ControllerState.AxisCenter, last.RightY);
    }

    [Theory]
    [InlineData(0, false, (byte)0)]
    [InlineData(1, false, (byte)25)]
    [InlineData(2, false, (byte)50)]
    [InlineData(3, false, (byte)75)]
    [InlineData(4, false, (byte)100)]
    [InlineData(2, true, (byte)50)]
    [InlineData(3, true, (byte)75)]
    [InlineData(4, true, (byte)100)]
    public void BatteryBars_RoundTripLosslesslyThroughVirtualPro1Report(int bars, bool charging, byte expectedPercent)
    {
        byte rawBattByte = (byte)((bars << 5) | (charging ? 0x10 : 0x00));
        BatteryInfo decoded = Pro1ReportParser.DecodeBatteryByte(rawBattByte);
        Assert.Equal(expectedPercent, decoded.ApproximatePercent);
        Assert.Equal(charging, decoded.Charging);

        byte[] virtualReport = new byte[SwitchPro1HidReport.StandardReportLength];
        SwitchPro1HidReport.WriteStandardHeader(
            virtualReport,
            0x30,
            timer: 1,
            new ControllerState { Battery = decoded });

        BatteryInfo redecoded = Pro1ReportParser.DecodeBatteryByte(virtualReport[2]);
        Assert.Equal(expectedPercent, redecoded.ApproximatePercent);
        Assert.Equal(charging, redecoded.Charging);
        Assert.Equal(bars, (virtualReport[2] >> 5) & 0x07);
    }
}
