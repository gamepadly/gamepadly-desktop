using System.Buffers.Binary;
using System.Diagnostics;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Rumble;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public class JoyCon2Tests
{
    [Fact]
    public void ManufacturerSignature_DistinguishesPro2_JoyCon2Left_And_JoyCon2Right()
    {
        byte[] pro2 = Convert.FromHexString("0100037E0569200001000000000000000F00000000000000");
        byte[] jc2Left = Convert.FromHexString("0100037E0567200001000000000000000F00000000000000");
        byte[] jc2Right = Convert.FromHexString("0100037E0566200001000000000000000F00000000000000");

        Assert.Equal(Switch2BleDeviceKind.Switch2Pro, Pro2ProtocolConstants.IdentifyManufacturerSignature(pro2));
        Assert.Equal(Switch2BleDeviceKind.JoyCon2Left, Pro2ProtocolConstants.IdentifyManufacturerSignature(jc2Left));
        Assert.Equal(Switch2BleDeviceKind.JoyCon2Right, Pro2ProtocolConstants.IdentifyManufacturerSignature(jc2Right));

        Assert.True(Pro2ProtocolConstants.HasSwitch2ProManufacturerSignature(pro2));
        Assert.False(Pro2ProtocolConstants.HasSwitch2ProManufacturerSignature(jc2Left));
        Assert.False(Pro2ProtocolConstants.HasSwitch2ProManufacturerSignature(jc2Right));

        int leftScore = Pro2ProtocolConstants.ScoreSwitch2Advertisement(
            "",
            hasNintendoCompanyId: true,
            Array.Empty<Guid>(),
            Switch2BleDeviceKind.JoyCon2Left,
            out Switch2BleDeviceKind leftKind);
        Assert.Equal(140, leftScore);
        Assert.Equal(Switch2BleDeviceKind.JoyCon2Left, leftKind);

        int rightScore = Pro2ProtocolConstants.ScoreSwitch2Advertisement(
            "",
            hasNintendoCompanyId: true,
            Array.Empty<Guid>(),
            Switch2BleDeviceKind.JoyCon2Right,
            out Switch2BleDeviceKind rightKind);
        Assert.Equal(140, rightScore);
        Assert.Equal(Switch2BleDeviceKind.JoyCon2Right, rightKind);
    }

    [Fact]
    public void RumbleEncoder_EncodesIndependentLeft21B_And_Right17B_WithNeutralStop()
    {
        // Left-only Xbox rumble (large=255, small=0) vs neutral
        Assert.True(XboxRumbleToHdRumbleSynthesizer.TryEncodeToPro2Raw02(255, 0, out byte[] raw02, out bool active));
        Assert.True(active);

        byte[] leftPacket = new byte[Pro2RumbleEncoder.JoyCon2LeftBlePacketSize];
        byte[] rightPacket = new byte[Pro2RumbleEncoder.JoyCon2RightBlePacketSize];

        Assert.True(Pro2RumbleEncoder.TryEncodeJoyCon2SideBlePacket(raw02, isRightSide: false, sequence: 3, gain: 1.0, leftPacket, out bool leftActive));
        Assert.True(Pro2RumbleEncoder.TryEncodeJoyCon2SideBlePacket(raw02, isRightSide: true, sequence: 5, gain: 1.0, rightPacket, out bool rightActive));

        Assert.Equal(21, leftPacket.Length);
        Assert.Equal(17, rightPacket.Length);
        Assert.Equal(0x00, leftPacket[0]);
        Assert.Equal(0x00, rightPacket[0]);
        Assert.Equal(0x53, leftPacket[1]);
        Assert.Equal(0x55, rightPacket[1]);
        Assert.True(leftActive);
        Assert.True(rightActive); // Xbox cross-motor bleed keeps light right feedback
        Assert.All(leftPacket[17..21], b => Assert.Equal(0x00, b));

        // Zero gain must force neutral stop packet on both sides
        Assert.True(Pro2RumbleEncoder.TryEncodeJoyCon2SideBlePacket(raw02, isRightSide: false, sequence: 7, gain: 0.0, leftPacket, out bool leftZero));
        Assert.True(Pro2RumbleEncoder.TryEncodeJoyCon2SideBlePacket(raw02, isRightSide: true, sequence: 7, gain: 0.0, rightPacket, out bool rightZero));
        Assert.False(leftZero);
        Assert.False(rightZero);
        Assert.Equal(Pro2RumbleEncoder.BuildNeutralJoyCon2BlePacket(isRightSide: false, sequence: 7), leftPacket);
        Assert.Equal(Pro2RumbleEncoder.BuildNeutralJoyCon2BlePacket(isRightSide: true, sequence: 7), rightPacket);
    }

    [Fact]
    public void RumbleEncoder_PreservesStrictStereoSeparationForPro1HdRumble()
    {
        // Left-only Switch Pro 1 HD rumble (right 4 bytes neutral [0x00, 0x01, 0x40, 0x40])
        byte[] pro1Rumble8 = new byte[8];
        XboxRumbleToHdRumbleSynthesizer.EncodePro1Side(320.0, 0.7, 160.0, 0.7, pro1Rumble8.AsSpan(0, 4));
        XboxRumbleToHdRumbleSynthesizer.Pro1NeutralSide.CopyTo(pro1Rumble8.AsSpan(4, 4));

        var translator = new Switch1ToPro2RumbleTranslator();
        Assert.True(translator.TryTranslate(pro1Rumble8, out byte[] raw02, out _));

        byte[] leftPacket = new byte[Pro2RumbleEncoder.JoyCon2LeftBlePacketSize];
        byte[] rightPacket = new byte[Pro2RumbleEncoder.JoyCon2RightBlePacketSize];

        Assert.True(Pro2RumbleEncoder.TryEncodeJoyCon2SideBlePacket(raw02, isRightSide: false, sequence: 1, gain: 1.0, leftPacket, out bool leftActive));
        Assert.True(Pro2RumbleEncoder.TryEncodeJoyCon2SideBlePacket(raw02, isRightSide: true, sequence: 1, gain: 1.0, rightPacket, out bool rightActive));

        Assert.True(leftActive);
        Assert.False(rightActive);
    }

    [Fact]
    public void ReportParser_ParsesRealHardwareLeftAndRightFd2Payloads()
    {
        // Real captured resting 63-byte FD2 notifications (0xE0000000 upper button status bits set)
        byte[] realLeft = Convert.FromHexString(
            "1B0E0000000000E0FF0F0C187CFFF77F00000000FF11100C0024015D00B0015D0E002508000000000001CA600000CCFDF9FA4FF607F4200077FFFFFF000000");
        byte[] realRight = Convert.FromHexString(
            "580D0000000000E0FF0FFFF77FBFE78005004600241193020010FF7401C6FF740E00830800000000000181BD0400F5FF000000000000000000000000000000");

        var leftParser = new JoyCon2ReportParser(JoyCon2Side.Left);
        var rightParser = new JoyCon2ReportParser(JoyCon2Side.Right);

        Assert.True(leftParser.TryParseFd2Payload(realLeft, out JoyCon2SideFrame lf, timestampTicks: 1000));
        Assert.Equal(JoyCon2Side.Left, lf.Side);
        Assert.Equal(ControllerButtons.None, lf.Buttons);
        Assert.Equal((ushort)2060, lf.RawStickX);
        Assert.Equal((ushort)1985, lf.RawStickY);
        Assert.Equal((ushort)3677, lf.Battery.VoltageMillivolts);
        Assert.InRange(lf.Battery.ApproximatePercent, (byte)38, (byte)45);
        Assert.False(lf.Battery.Charging);
        Assert.True(lf.Optical.Valid);
        Assert.Equal((ushort)4607, lf.Optical.Quality);
        Assert.Equal((ushort)3088, lf.Optical.Distance);
        Assert.True(lf.ImuValid);

        Assert.True(rightParser.TryParseFd2Payload(realRight, out JoyCon2SideFrame rf, timestampTicks: 1000));
        Assert.Equal(JoyCon2Side.Right, rf.Side);
        Assert.Equal(ControllerButtons.None, rf.Buttons);
        Assert.Equal((ushort)1983, rf.RawStickX);
        Assert.Equal((ushort)2062, rf.RawStickY);
        Assert.Equal((ushort)3700, rf.Battery.VoltageMillivolts);
        Assert.Equal((byte)45, rf.Battery.ApproximatePercent);
        Assert.Equal((short)5, rf.Optical.RawX);
        Assert.Equal((short)70, rf.Optical.RawY);
        Assert.Equal((ushort)659, rf.Optical.Distance);
        // First right frame has all-zero IMU bytes -> must be flagged invalid
        Assert.False(rf.ImuValid);
    }

    [Fact]
    public void ReportParser_DecodesAllSideButtonsAndScalesPhysicalStickRange()
    {
        var leftParser = new JoyCon2ReportParser(JoyCon2Side.Left);
        leftParser.StickNormalizer.Deadzones = StickDeadzoneConfig.Zero;
        byte[] leftPayload = BuildFd2Payload(
            rawButtons: 0xE0FF2900u, // Up|Down|Left|Right|LeftSL|LeftSR|L|ZL|Minus|LeftStick|Capture
            lx: 3280, ly: 780,
            rx: 2047, ry: 2047);

        Assert.True(leftParser.TryParseFd2Payload(leftPayload, out JoyCon2SideFrame lf, timestampTicks: 1000));
        Assert.True((lf.Buttons & ControllerButtons.DPadUp) != 0);
        Assert.True((lf.Buttons & ControllerButtons.DPadDown) != 0);
        Assert.True((lf.Buttons & ControllerButtons.DPadLeft) != 0);
        Assert.True((lf.Buttons & ControllerButtons.DPadRight) != 0);
        Assert.True((lf.Buttons & ControllerButtons.LeftSL) != 0);
        Assert.True((lf.Buttons & ControllerButtons.LeftSR) != 0);
        Assert.True((lf.Buttons & ControllerButtons.L) != 0);
        Assert.True((lf.Buttons & ControllerButtons.ZL) != 0);
        Assert.True((lf.Buttons & ControllerButtons.Minus) != 0);
        Assert.True((lf.Buttons & ControllerButtons.LeftStick) != 0);
        Assert.True((lf.Buttons & ControllerButtons.Capture) != 0);
        // Physical Joy-Con 2 travel (~780..3280) reaches full 0..4095 normalized deflection
        Assert.Equal((ushort)4095, lf.StickX);
        Assert.Equal((ushort)0, lf.StickY);

        var rightParser = new JoyCon2ReportParser(JoyCon2Side.Right);
        rightParser.StickNormalizer.Deadzones = StickDeadzoneConfig.Zero;
        byte[] rightPayload = BuildFd2Payload(
            rawButtons: 0xE00056FFu, // A|B|X|Y|RightSR|RightSL|R|ZR|Plus|RightStick|Home|C
            lx: 2047, ly: 2047,
            rx: 800, ry: 3300);

        Assert.True(rightParser.TryParseFd2Payload(rightPayload, out JoyCon2SideFrame rf, timestampTicks: 1000));
        Assert.True((rf.Buttons & ControllerButtons.A) != 0);
        Assert.True((rf.Buttons & ControllerButtons.B) != 0);
        Assert.True((rf.Buttons & ControllerButtons.X) != 0);
        Assert.True((rf.Buttons & ControllerButtons.Y) != 0);
        Assert.True((rf.Buttons & ControllerButtons.RightSL) != 0);
        Assert.True((rf.Buttons & ControllerButtons.RightSR) != 0);
        Assert.True((rf.Buttons & ControllerButtons.R) != 0);
        Assert.True((rf.Buttons & ControllerButtons.ZR) != 0);
        Assert.True((rf.Buttons & ControllerButtons.Plus) != 0);
        Assert.True((rf.Buttons & ControllerButtons.RightStick) != 0);
        Assert.True((rf.Buttons & ControllerButtons.Home) != 0);
        Assert.True((rf.Buttons & ControllerButtons.C) != 0);
        Assert.Equal((ushort)0, rf.StickX);
        Assert.Equal((ushort)4095, rf.StickY);
    }

    [Fact]
    public void PairCombiner_MergesPair_SuppressesMouseButtons_AndHandlesDisconnect()
    {
        var combiner = new JoyCon2PairCombiner { SingleSideHorizontalMode = true };

        var leftBat = new BatteryInfo(4, 42, true, false, false, 3680);
        var rightBat = new BatteryInfo(7, 78, true, false, false, 3940);
        var leftImu = new ImuSample(10, 20, 4050, 1, 2, 3);
        var rightImu = new ImuSample(-15, 25, 4080, 4, 5, 6);

        var leftFrame = new JoyCon2SideFrame(
            JoyCon2Side.Left, ControllerButtons.L | ControllerButtons.DPadUp,
            StickX: 3000, StickY: 1200, RawStickX: 2800, RawStickY: 1500,
            ImuValid: true, Imu: leftImu, MotionTimestampUs: 100,
            Battery: leftBat, Optical: OpticalMouseSample.Empty, ReceivedTicks: 1000);

        var rightFrame = new JoyCon2SideFrame(
            JoyCon2Side.Right, ControllerButtons.A | ControllerButtons.R | ControllerButtons.ZR,
            StickX: 500, StickY: 3600, RawStickX: 1100, RawStickY: 3000,
            ImuValid: true, Imu: rightImu, MotionTimestampUs: 200,
            Battery: rightBat, Optical: OpticalMouseSample.Empty, ReceivedTicks: 2000);

        combiner.UpdateSideFrame(leftFrame);
        ControllerState paired = combiner.UpdateSideFrame(rightFrame);

        Assert.False(combiner.IsSingleSideHorizontalActive);
        Assert.Equal(ControllerButtons.L | ControllerButtons.DPadUp | ControllerButtons.A | ControllerButtons.R | ControllerButtons.ZR, paired.Buttons);
        Assert.Equal((ushort)3000, paired.LeftX);
        Assert.Equal((ushort)1200, paired.LeftY);
        Assert.Equal((ushort)500, paired.RightX);
        Assert.Equal((ushort)3600, paired.RightY);
        Assert.Equal(rightImu, paired.Imu); // Right IMU preferred when paired
        Assert.Equal((byte)42, paired.Battery.ApproximatePercent); // Conservative lower battery

        // Suppressing mouse-action buttons on Right hides R/ZR and recenters Right Stick while preserving A and Left side
        ControllerState suppressed = combiner.UpdateSideFrame(rightFrame, suppressMouseActionButtons: true);
        Assert.True((suppressed.Buttons & ControllerButtons.A) != 0);
        Assert.True((suppressed.Buttons & ControllerButtons.L) != 0);
        Assert.False((suppressed.Buttons & ControllerButtons.R) != 0);
        Assert.False((suppressed.Buttons & ControllerButtons.ZR) != 0);
        Assert.Equal(ControllerState.AxisCenter, suppressed.RightX);
        Assert.Equal(ControllerState.AxisCenter, suppressed.RightY);

        // Dropping Right falls back to Left seamlessly (IMU falls back to Left)
        combiner.SingleSideHorizontalMode = false;
        ControllerState leftOnly = combiner.SetSideConnected(JoyCon2Side.Right, false);
        Assert.Equal(ControllerButtons.L | ControllerButtons.DPadUp, leftOnly.Buttons);
        Assert.Equal(ControllerState.AxisCenter, leftOnly.RightX);
        Assert.Equal(leftImu, leftOnly.Imu);
    }

    [Fact]
    public void PairCombiner_RotatesSingleSideHorizontalSticksAndButtonsAccurately()
    {
        var combiner = new JoyCon2PairCombiner { SingleSideHorizontalMode = true };

        // Left Joy-Con 2 held sideways (90 deg CCW, rail on top):
        // Physical Stick Right (+X = 4095) -> Sideways UP (+Y = 4095)
        // Physical Stick Up (+Y = 4095) -> Sideways LEFT (-X = 0)
        // DPadRight->X, DPadDown->A, DPadLeft->B, DPadUp->Y, LeftSL->L, LeftSR->R, Minus->Plus
        var leftSideways = new JoyCon2SideFrame(
            JoyCon2Side.Left,
            ControllerButtons.DPadRight | ControllerButtons.LeftSL | ControllerButtons.Minus,
            StickX: 4095, StickY: 4095, RawStickX: 3300, RawStickY: 3300,
            ImuValid: true, Imu: new ImuSample(0, 0, 4096, 0, 0, 0), MotionTimestampUs: 10,
            Battery: BatteryInfo.Empty, Optical: OpticalMouseSample.Empty, ReceivedTicks: 100);

        ControllerState ls = combiner.UpdateSideFrame(leftSideways);
        Assert.True(combiner.IsSingleSideHorizontalActive);
        Assert.Equal((ushort)0, ls.LeftX);
        Assert.Equal((ushort)4095, ls.LeftY);
        Assert.Equal(ControllerButtons.X | ControllerButtons.L | ControllerButtons.Plus, ls.Buttons);

        // Switch to Right-only sideways (90 deg CW, rail on top):
        // Physical Stick Up (+Y = 4095) -> Sideways RIGHT (+X = 4095)
        // Physical Stick Left (-X = 0) -> Sideways UP (+Y = 4095)
        // Y->X, X->A, A->B, B->Y, RightSL->L, RightSR->R
        combiner.SetSideConnected(JoyCon2Side.Left, false);
        var rightSideways = new JoyCon2SideFrame(
            JoyCon2Side.Right,
            ControllerButtons.Y | ControllerButtons.RightSR | ControllerButtons.Plus,
            StickX: 0, StickY: 4095, RawStickX: 700, RawStickY: 3300,
            ImuValid: true, Imu: new ImuSample(0, 0, 4096, 0, 0, 0), MotionTimestampUs: 20,
            Battery: BatteryInfo.Empty, Optical: OpticalMouseSample.Empty, ReceivedTicks: 200);

        ControllerState rs = combiner.UpdateSideFrame(rightSideways);
        Assert.True(combiner.IsSingleSideHorizontalActive);
        Assert.Equal((ushort)4095, rs.LeftX);
        Assert.Equal((ushort)4095, rs.LeftY);
        Assert.Equal(ControllerButtons.X | ControllerButtons.R | ControllerButtons.Plus, rs.Buttons);

        combiner.UpdateSideFrame(rightSideways with { Buttons = ControllerButtons.C });
        Assert.Equal(ControllerButtons.C, combiner.SetOutputProfile(VirtualOutputProfile.Switch2Pro).Buttons);
        Assert.True(combiner.IsSingleSideHorizontalActive);
        var split = combiner.SetOutputProfile(VirtualOutputProfile.JoyCon2);
        Assert.False(combiner.IsSingleSideHorizontalActive);
        Assert.Equal(rightSideways.StickX, split.RightX);
        Assert.Equal(ControllerButtons.Minus, combiner.SetOutputProfile(VirtualOutputProfile.SwitchPro1).Buttons);
        Assert.Equal(ControllerButtons.Minus, combiner.SetOutputProfile(VirtualOutputProfile.Xbox360).Buttons);

        // Resting center (2048, 2048) must stay exact 2048 after sideways inversion (zero -16 XInput drift)
        var restingRight = rightSideways with { StickX = ControllerState.AxisCenter, StickY = ControllerState.AxisCenter };
        ControllerState rsRest = combiner.UpdateSideFrame(restingRight);
        Assert.Equal(ControllerState.AxisCenter, rsRest.LeftX);
        Assert.Equal(ControllerState.AxisCenter, rsRest.LeftY);
    }

    [Fact]
    public void OpticalMouseEngine_EnforcesDoubleLock_Wraparound_AndGuaranteedRelease()
    {
        var engine = new JoyCon2OpticalMouseEngine { Enabled = true, Sensitivity = 1.0 };

        // 0. Uninitialized all-zero optical sample (Distance == 0) must NEVER engage mouse mode even if rail-aligned
        OpticalMouseOutput zeroDist = engine.ProcessFrame(MakeOpticalFrame(
            JoyCon2Side.Right, rawX: 0, rawY: 0, dist: 0, accelX: 4100, accelZ: 20, buttons: ControllerButtons.R));
        Assert.False(zeroDist.IsSideActiveOnSurface);
        Assert.False(zeroDist.HasAnyAction);

        // 1. Finger touching sensor while held flat face-up -> MUST reject (gravity not on rail)
        OpticalMouseOutput handTouch = engine.ProcessFrame(MakeOpticalFrame(
            JoyCon2Side.Right, rawX: 100, rawY: 100, dist: 140, accelX: 50, accelZ: 4050));
        Assert.False(handTouch.IsSideActiveOnSurface);
        Assert.False(handTouch.HasAnyAction);

        // 2. Standing on rail in mid-air -> MUST reject (distance too far)
        OpticalMouseOutput inAir = engine.ProcessFrame(MakeOpticalFrame(
            JoyCon2Side.Right, rawX: 200, rawY: 200, dist: 2800, accelX: 4100, accelZ: 20));
        Assert.False(inAir.IsSideActiveOnSurface);

        // 3. Touch down on desk (Right rail: AccelX >= +2600, dist <= 350): first frame seeds origin with zero jump
        OpticalMouseOutput touchDown = engine.ProcessFrame(MakeOpticalFrame(
            JoyCon2Side.Right, rawX: 32750, rawY: -32750, dist: 145, accelX: 4100, accelZ: 20,
            buttons: ControllerButtons.R));
        Assert.True(touchDown.IsSideActiveOnSurface);
        Assert.Equal(0, touchDown.DeltaX);
        Assert.Equal(0, touchDown.DeltaY);
        Assert.Equal(OpticalMouseButtons.Left, touchDown.PressedButtons);

        // 4. Slide across signed int16 wraparound: +32750 -> -32720 (+66 raw counts => +5 px), -32750 -> +32720 (-66 raw counts => -5 px)
        OpticalMouseOutput moved = engine.ProcessFrame(MakeOpticalFrame(
            JoyCon2Side.Right, rawX: -32720, rawY: 32720, dist: 450, accelX: 2100, accelZ: 300, // Hysteresis stays active!
            buttons: ControllerButtons.R));
        Assert.True(moved.IsSideActiveOnSurface);
        Assert.Equal(5, moved.DeltaX);
        Assert.Equal(-5, moved.DeltaY);
        Assert.Equal(OpticalMouseButtons.None, moved.PressedButtons);
        Assert.Equal(OpticalMouseButtons.None, moved.ReleasedButtons);

        // 5. Lift off desk while still holding R -> MUST immediately release Left mouse button!
        OpticalMouseOutput lifted = engine.ProcessFrame(MakeOpticalFrame(
            JoyCon2Side.Right, rawX: -32700, rawY: 32700, dist: 900, accelX: 400, accelZ: 3900,
            buttons: ControllerButtons.R));
        Assert.False(lifted.IsSideActiveOnSurface);
        Assert.Equal(OpticalMouseButtons.Left, lifted.ReleasedButtons);

        // 6. Dual-side button union: both Left (L) and Right (R) press Left click; lifting Left keeps click held until Right releases!
        _ = engine.ProcessFrame(MakeOpticalFrame(JoyCon2Side.Left, 0, 0, dist: 150, accelX: -4100, accelZ: 10, buttons: ControllerButtons.L));
        OpticalMouseOutput rAlsoDown = engine.ProcessFrame(MakeOpticalFrame(JoyCon2Side.Right, 0, 0, dist: 150, accelX: 4100, accelZ: 10, buttons: ControllerButtons.R));
        Assert.Equal(OpticalMouseButtons.None, rAlsoDown.PressedButtons); // Already held by Left

        OpticalMouseOutput lDropped = engine.ReleaseSide(JoyCon2Side.Left);
        Assert.Equal(OpticalMouseButtons.None, lDropped.ReleasedButtons); // Still held by Right!

        OpticalMouseOutput allReleased = engine.ReleaseAll();
        Assert.Equal(OpticalMouseButtons.Left, allReleased.ReleasedButtons);
    }

    [Fact]
    public void AdvertisementKind_ClassifiesPairingReconnectAndWakePayloads()
    {
        byte[] pairing = Convert.FromHexString("0100037E0567200001000000000000000000000000000000");
        byte[] reconnect = Convert.FromHexString("0100037E0566200001000000112233445566000000000000");
        byte[] wake = Convert.FromHexString("0100037E0569200001000081112233445566000000000000");

        Assert.Equal(Switch2BleAdvertisementKind.Pairing, Pro2ProtocolConstants.IdentifyAdvertisementKind(pairing));
        Assert.Equal(Switch2BleAdvertisementKind.Reconnect, Pro2ProtocolConstants.IdentifyAdvertisementKind(reconnect));
        Assert.Equal(Switch2BleAdvertisementKind.Wake, Pro2ProtocolConstants.IdentifyAdvertisementKind(wake));
    }

    [Fact]
    public void SafeJoyCon2BleInitCommands_UseOfficialMaskProfileReportIds_AndNeverWriteFlash()
    {
        byte[][] leftCmds = Pro2ProtocolConstants.GetSafeJoyCon2BleInitCommands(isRightSide: false);
        byte[][] rightCmds = Pro2ProtocolConstants.GetSafeJoyCon2BleInitCommands(isRightSide: true);

        Assert.Equal(leftCmds.Length, rightCmds.Length);

        foreach (byte[][] seq in new[] { leftCmds, rightCmds })
        {
            // Strictly read-only: never emit 0x15 pairing-commit, 0x0D FW update, or 0x02 flash write/erase.
            Assert.DoesNotContain(seq, c => c[0] == 0x15 || c[0] == 0x0D);
            Assert.DoesNotContain(seq, c => c[0] == 0x02 && c[3] is 0x02 or 0x03 or 0x05);

            // Feature select 0x0C/0x02 & 0x0C/0x04 must use official Joy-Con 2 mask 0x37.
            Assert.Contains(seq, c => c[0] == 0x0C && c[3] == 0x02 && c[8] == Pro2ProtocolConstants.JoyCon2FeatureMask);
            Assert.Contains(seq, c => c[0] == 0x0C && c[3] == 0x04 && c[8] == Pro2ProtocolConstants.JoyCon2FeatureMask);

            // Joy-Con 2 rumble init profile 0x0A/0x08 must start with 0x01 0x59 0x09.
            Assert.Contains(seq, c => c[0] == 0x0A && c[3] == 0x08 && c[8] == 0x01 && c[9] == 0x59 && c[10] == 0x09);
        }

        // Per-side input report selection: Left=0x07, Right=0x08.
        Assert.Contains(leftCmds, c => c[0] == 0x03 && c[3] == 0x0A && c[8] == 0x07);
        Assert.Contains(rightCmds, c => c[0] == 0x03 && c[3] == 0x0A && c[8] == 0x08);
    }

    [Fact]
    public void SpiStickCalibration_ParsesFactoryAndUserFlashBlocks_AndPreservesRangeOnCenterReset()
    {
        // Build read-only 0x02/0x04 request & verify header/address encoding
        byte[] req = Pro2ProtocolConstants.BuildBleFlashReadCommand(Pro2ProtocolConstants.SpiFactoryPrimaryStickAddress, 9);
        Assert.Equal((byte)0x02, req[0]);
        Assert.Equal((byte)0x04, req[3]);
        Assert.Equal((byte)9, req[8]);
        Assert.Equal((byte)0x7E, req[9]);
        Assert.Equal(Pro2ProtocolConstants.SpiFactoryPrimaryStickAddress, BinaryPrimitives.ReadUInt32LittleEndian(req.AsSpan(12, 4)));

        // Public documented factory stick calibration bytes (primary: B3 67 83 2E 66 5E 3A 06 5F)
        byte[] factory9 = Convert.FromHexString("B367832E665E3A065F");
        byte[] ack = new byte[16 + 9];
        ack[0] = 0x02; ack[1] = 0x01; ack[2] = 0x01; ack[3] = 0x04;
        ack[8] = 9;
        BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(12, 4), Pro2ProtocolConstants.SpiFactoryPrimaryStickAddress);
        factory9.CopyTo(ack.AsSpan(16, 9));

        Assert.True(Pro2ProtocolConstants.TryParseBleFlashReadResponse(
            ack, Pro2ProtocolConstants.SpiFactoryPrimaryStickAddress, 9, out ReadOnlySpan<byte> flashData));
        Assert.True(StickCalibrationProfile.TryParseSwitch2StickCalibration(flashData, out SingleStickCalibration cal));
        Assert.Equal((ushort)0x7B3, cal.CenterX);
        Assert.Equal((ushort)0x836, cal.CenterY);
        Assert.Equal((ushort)0x62E, cal.RangePlusX);
        Assert.Equal((ushort)0x5E6, cal.RangePlusY);
        Assert.Equal((ushort)0x63A, cal.RangeMinusX);
        Assert.Equal((ushort)0x5F0, cal.RangeMinusY);

        // User block with 0xB2 0xA1 magic succeeds; uninitialized 0xFF block is rejected.
        byte[] user11 = new byte[11];
        user11[0] = 0xB2; user11[1] = 0xA1;
        factory9.CopyTo(user11.AsSpan(2, 9));
        Assert.True(StickCalibrationProfile.TryParseSwitch2UserStickCalibration(user11, out SingleStickCalibration userCal));
        Assert.Equal(cal, userCal);

        byte[] uninit = Enumerable.Repeat((byte)0xFF, 11).ToArray();
        Assert.False(StickCalibrationProfile.TryParseSwitch2UserStickCalibration(uninit, out _));

        // ResetAutoCenter should keep factory directional ranges while re-learning resting center,
        // whereas ResetToDefaults clears both centers and ranges for a fresh physical controller session.
        var normalizer = new StickNormalizer(StickNormalizer.JoyCon2DefaultDirectionalRange) { Deadzones = StickDeadzoneConfig.Zero };
        normalizer.SetProfile(normalizer.Profile.WithLeftStick(cal, isExplicit: true));
        Assert.True(normalizer.Profile.IsExplicit);
        normalizer.ResetAutoCenter();
        Assert.False(normalizer.Profile.IsExplicit);
        Assert.Equal(cal.RangeMinusX, normalizer.Profile.RangeLeftMinusX);
        Assert.Equal(cal.RangePlusY, normalizer.Profile.RangeLeftPlusY);

        normalizer.ResetToDefaults();
        Assert.Equal(StickNormalizer.JoyCon2DefaultDirectionalRange, normalizer.Profile.RangeLeftMinusX);
        Assert.Equal(StickNormalizer.JoyCon2DefaultDirectionalRange, normalizer.Profile.RangeLeftPlusY);
    }

    [Fact]
    public void RumbleEncoder_EnforcesJoyCon2LraSafeAmplitudeCeiling()
    {
        Assert.True(XboxRumbleToHdRumbleSynthesizer.TryEncodeToPro2Raw02(255, 255, out byte[] raw02, out _));
        byte[] leftPacket = new byte[Pro2RumbleEncoder.JoyCon2LeftBlePacketSize];
        Assert.True(Pro2RumbleEncoder.TryEncodeJoyCon2SideBlePacket(raw02, isRightSide: false, sequence: 1, gain: 2.0, leftPacket, out bool active));
        Assert.True(active);

        ulong frame40 = leftPacket[2] | ((ulong)leftPacket[3] << 8) | ((ulong)leftPacket[4] << 16) |
                        ((ulong)leftPacket[5] << 24) | ((ulong)leftPacket[6] << 32);
        ulong lowAmp = (frame40 >> 10) & 0x3FFUL;
        ulong highAmp = (frame40 >> 30) & 0x3FFUL;

        Assert.InRange(lowAmp, 1UL, Pro2RumbleEncoder.JoyCon2MaxSafeAmplitude10);
        Assert.InRange(highAmp, 0UL, Pro2RumbleEncoder.JoyCon2MaxSafeAmplitude10);
    }

    [Fact]
    public void ReportParser_PrimaryBatterySnapshotAndWarmupButtonSuppression()
    {
        var parser = new JoyCon2ReportParser(JoyCon2Side.Left, warmupButtonFrames: 3);

        // Native 0..9 fuel-gauge snapshot on Report 0x07: level 7/9 (~78%), charging=true, ext=true => (7 << 2) | 0x03 = 0x1F
        byte[] primary = new byte[12];
        primary[0] = 0x01;
        primary[1] = (7 << 2) | 0x03;
        Assert.True(parser.TryUpdatePrimaryBattery(primary, out BatteryInfo snap));
        Assert.Equal((byte)7, snap.LevelNineScale);
        Assert.Equal((byte)78, snap.ApproximatePercent);
        Assert.True(snap.Charging);
        Assert.True(snap.ExternalPower);

        // First 3 frames suppress phantom button bits during BLE init warmup, while 4th frame passes buttons cleanly.
        byte[] pressedPayload = BuildFd2Payload(rawButtons: 0xE0400000u, lx: 2048, ly: 2048, rx: 2047, ry: 2047);
        for (int i = 0; i < 3; i++)
        {
            Assert.True(parser.TryParseFd2Payload(pressedPayload, out JoyCon2SideFrame warmup, timestampTicks: 1000 + i));
            Assert.Equal(ControllerButtons.None, warmup.Buttons);
            Assert.Equal((byte)78, warmup.Battery.ApproximatePercent);
        }

        Assert.True(parser.TryParseFd2Payload(pressedPayload, out JoyCon2SideFrame live, timestampTicks: 2000));
        Assert.Equal(ControllerButtons.L, live.Buttons);
        Assert.Equal((byte)78, live.Battery.ApproximatePercent);

        // Critically low live voltage (< 3500 mV) overrides stale high cached snapshot downward.
        BinaryPrimitives.WriteUInt16LittleEndian(pressedPayload.AsSpan(31, 2), 3380);
        for (int i = 0; i < 20; i++)
        {
            Assert.True(parser.TryParseFd2Payload(pressedPayload, out live, timestampTicks: 3000 + i));
        }
        Assert.True(live.Battery.ApproximatePercent < 20);
    }

    [Fact]
    public void OpticalMouseEngine_SuppressesMicroJitterAtRest()
    {
        var engine = new JoyCon2OpticalMouseEngine { Enabled = true, Sensitivity = 2.0 };
        _ = engine.ProcessFrame(MakeOpticalFrame(JoyCon2Side.Right, rawX: 100, rawY: 100, dist: 140, accelX: 4100, accelZ: 10));

        // +/-2 raw sensor counts must be treated as hand rest noise and produce zero cursor movement.
        for (int i = 0; i < 100; i++)
        {
            int noise = i % 2 == 0 ? 2 : -2;
            var jitter = engine.ProcessFrame(MakeOpticalFrame(
                JoyCon2Side.Right, (short)(100 + noise), (short)(100 - noise), 140, 4100, 10));
            Assert.True(jitter.IsSideActiveOnSurface);
            Assert.False(jitter.HasRawMotion);
            Assert.False(jitter.HasAnyAction);
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    [InlineData(400)]
    public void OpticalMouseEngine_PreservesSlowMotionAlongsideFastMotionAcrossCounterWrap(int reports)
    {
        var engine = new JoyCon2OpticalMouseEngine();
        int x = 0, y = 0;
        for (int i = 0; i <= reports; i++)
        {
            var frame = MakeOpticalFrame(JoyCon2Side.Right,
                unchecked((short)(32760 + 400 * i / reports)), (short)(-4000 * i / reports), 140, 4100, 10);
            var output = engine.ProcessFrame(frame with { ReceivedTicks = i * Stopwatch.Frequency * 3 / (2 * reports) });
            x += output.DeltaX;
            y += output.DeltaY;
        }
        Assert.Equal(30, x);
        Assert.Equal(-307, y);
    }

    [Fact]
    public void OpticalMouseEngine_ScrollSpeedIsIndependentOfSideRateAndMidScrollFallback()
    {
        var engine = new JoyCon2OpticalMouseEngine();
        var left = MakeOpticalFrame(JoyCon2Side.Left, 0, 0, 140, -4100, 0, stickY: 0);
        var right = MakeOpticalFrame(JoyCon2Side.Right, 0, 0, 140, 4100, 0, stickY: 0);
        int leftWheel = 0, rightWheel = 0;
        // 1.5s at 15ms on the left, 7.5ms on the right, then both at 15ms.
        for (int i = 0; i <= 400; i++)
        {
            long ticks = i * Stopwatch.Frequency * 3 / 400;
            if (i % 2 == 0)
                leftWheel += engine.ProcessFrame(left with { ReceivedTicks = ticks }).WheelDelta;
            if (i <= 200 || i % 2 == 0)
                rightWheel += engine.ProcessFrame(right with { ReceivedTicks = ticks }).WheelDelta;
            if (i == 200) Assert.Equal((-1400, -1400), (leftWheel, rightWheel));
        }
        Assert.Equal((-2800, -2800), (leftWheel, rightWheel));
    }

    [Fact]
    public void OpticalMouseEngine_ScrollDoesNotCatchUpAfterIdleOrRelease()
    {
        var engine = new JoyCon2OpticalMouseEngine();
        var frame = MakeOpticalFrame(JoyCon2Side.Right, 0, 0, 140, 4100, 0, stickY: 4095);
        int Scroll(int ms) => engine.ProcessFrame(frame with { ReceivedTicks = ms * Stopwatch.Frequency / 1000 }).WheelDelta;
        Assert.Equal(0, Scroll(0));
        Assert.Equal(0, Scroll(15));
        Assert.Equal(0, Scroll(30));
        Assert.Equal(0, Scroll(30));
        Assert.Equal(40, Scroll(45));
        Assert.Equal(0, Scroll(1045));
        engine.ProcessFrame(frame with { StickY = ControllerState.AxisCenter, ReceivedTicks = 2 * Stopwatch.Frequency });
        Assert.Equal(0, Scroll(4000));
        engine.ReleaseSide(JoyCon2Side.Right);
        Assert.Equal(0, Scroll(6000));
        Assert.Equal(0, Scroll(6015));
        Assert.Equal(0, Scroll(6030));
        Assert.Equal(40, Scroll(6045));
    }

    [Fact]
    public void OpticalMouseInterpolator_ConservesExactDeltaAndStopsImmediatelyOnZero()
    {
        var interp = new OpticalMouseInterpolator(tickMs: 5.0);

        // 15ms report with (11, -7) splits across 3 sub-ticks and sums to EXACTLY (11, -7).
        interp.EnqueueReport(11, -7, reportIntervalMs: 15.0);
        int sumX = 0;
        int sumY = 0;
        int ticks = 0;
        while (interp.TryStep(out int dx, out int dy))
        {
            sumX += dx;
            sumY += dy;
            ticks++;
        }

        Assert.Equal(3, ticks);
        Assert.Equal(11, sumX);
        Assert.Equal(-7, sumY);
        Assert.False(interp.HasPendingMotion);

        // Zero-motion report cancels pending ticks immediately (zero stop inertia).
        interp.EnqueueReport(24, -18, reportIntervalMs: 15.0);
        Assert.True(interp.TryStep(out int firstDx, out int firstDy));
        Assert.NotEqual(0, firstDx);
        Assert.NotEqual(0, firstDy);
        Assert.True(interp.HasPendingMotion);

        interp.EnqueueReport(0, 0, reportIntervalMs: 15.0);
        Assert.False(interp.HasPendingMotion);
        Assert.False(interp.TryStep(out _, out _));

        // Overlapping fast-flick reports must conserve 100% of pixels via flushDx/flushDy even if timer only ticked once.
        interp.EnqueueReport(30, -24, reportIntervalMs: 15.0, out int f1x, out int f1y);
        Assert.Equal(0, f1x);
        Assert.Equal(0, f1y);
        Assert.True(interp.TryStep(out int s1x, out int s1y));
        interp.EnqueueReport(18, -12, reportIntervalMs: 15.0, out int f2x, out int f2y);
        int totalFlickX = s1x + f2x;
        int totalFlickY = s1y + f2y;
        while (interp.TryStep(out int dx, out int dy))
        {
            totalFlickX += dx;
            totalFlickY += dy;
        }
        Assert.Equal(48, totalFlickX);
        Assert.Equal(-36, totalFlickY);
    }

    [Fact]
    public void OpticalMouseInterpolator_PreservesPendingPixelsOnSubPixelAndOnePixelFrames_AndStopsOnStationary()
    {
        var engine = new JoyCon2OpticalMouseEngine { Enabled = true, Sensitivity = 1.0 };
        var interp = new OpticalMouseInterpolator(tickMs: 5.0);

        // Touch down on desk at (0, 0)
        OpticalMouseOutput seed = engine.ProcessFrame(MakeOpticalFrame(JoyCon2Side.Right, 0, 0, dist: 140, accelX: 4100, accelZ: 10));
        Assert.True(seed.IsSideActiveOnSurface);
        Assert.False(seed.HasRawMotion);

        // Simulate a 133Hz (7.5ms) burst: +78 raw (+6px), then active sub-pixel +6 raw (0px, HasRawMotion=true),
        // then +10 raw (+1px, absMotion==1), then +6 raw (0px, HasRawMotion=true), then +10 raw (+1px).
        // Expected engine deltas: 6 + 0 + 1 + 0 + 1 = 8px total (110 raw / 13 = 8.46 -> 8px).
        short[] rawXSequence = [78, 84, 94, 100, 110];
        int engineTotalX = 0;
        int injectedTotalX = 0;

        foreach (short rawX in rawXSequence)
        {
            OpticalMouseOutput outFrame = engine.ProcessFrame(MakeOpticalFrame(
                JoyCon2Side.Right, rawX, 0, dist: 140, accelX: 4100, accelZ: 10));
            Assert.True(outFrame.HasRawMotion);
            engineTotalX += outFrame.DeltaX;

            interp.ProcessMouseOutput(outFrame, reportIntervalMs: 7.5, out int immX, out _);
            injectedTotalX += immX;

            // Simulate only 1 sub-tick running before the next 133Hz report arrives
            if (interp.TryStep(out int stepX, out _))
            {
                injectedTotalX += stepX;
            }
        }

        // Drain any remaining pending ticks after motion completes
        while (interp.TryStep(out int drainX, out _))
        {
            injectedTotalX += drainX;
        }

        Assert.Equal(8, engineTotalX);
        Assert.Equal(engineTotalX, injectedTotalX);

        // Fresh 1px nudge from rest emits immediately without waking pump
        var nudgeOut = new OpticalMouseOutput(1, 0, 0, OpticalMouseButtons.None, OpticalMouseButtons.None, true, HasRawMotion: true);
        bool wakePump = interp.ProcessMouseOutput(nudgeOut, reportIntervalMs: 7.5, out int nudgeImmX, out int nudgeImmY);
        Assert.False(wakePump);
        Assert.Equal(1, nudgeImmX);
        Assert.Equal(0, nudgeImmY);
        Assert.False(interp.HasPendingMotion);

        // Genuinely stationary sensor (HasRawMotion == false) still cancels pending ticks immediately (zero inertia)
        var fastOut = new OpticalMouseOutput(12, 0, 0, OpticalMouseButtons.None, OpticalMouseButtons.None, true, HasRawMotion: true);
        Assert.True(interp.ProcessMouseOutput(fastOut, reportIntervalMs: 15.0, out _, out _));
        Assert.True(interp.TryStep(out int firstStepX, out _));
        Assert.True(firstStepX > 0);
        Assert.True(interp.HasPendingMotion);

        OpticalMouseOutput stationary = engine.ProcessFrame(MakeOpticalFrame(
            JoyCon2Side.Right, 110, 0, dist: 140, accelX: 4100, accelZ: 10));
        Assert.Equal(0, stationary.DeltaX);
        Assert.False(stationary.HasRawMotion);
        Assert.False(interp.ProcessMouseOutput(stationary, reportIntervalMs: 7.5, out _, out _));
        Assert.False(interp.HasPendingMotion);
    }

    [Fact]
    public void PairCombiner_RotatesSingleSideHorizontalImuAndClampsInt16Min()
    {
        var combiner = new JoyCon2PairCombiner { SingleSideHorizontalMode = true };

        // Left Joy-Con 2 held sideways (rail on top, 90 deg CCW around +Z):
        // Standing on rail produces AccelX = -4100 -> nose straight down in sideways frame (AccelY = -4100).
        var leftImu = new ImuSample(AccelX: -4100, AccelY: 300, AccelZ: 100, GyroX: 500, GyroY: -700, GyroZ: 900);
        var leftFrame = new JoyCon2SideFrame(
            JoyCon2Side.Left, ControllerButtons.None,
            ControllerState.AxisCenter, ControllerState.AxisCenter,
            ControllerState.AxisCenter, ControllerState.AxisCenter,
            ImuValid: true, Imu: leftImu, MotionTimestampUs: 10,
            Battery: BatteryInfo.Empty, Optical: OpticalMouseSample.Empty, ReceivedTicks: 100);

        ControllerState ls = combiner.UpdateSideFrame(leftFrame);
        Assert.Equal(-300, ls.Imu.AccelX);
        Assert.Equal(-4100, ls.Imu.AccelY);
        Assert.Equal(100, ls.Imu.AccelZ);
        Assert.Equal(700, ls.Imu.GyroX);
        Assert.Equal(500, ls.Imu.GyroY);
        Assert.Equal(900, ls.Imu.GyroZ);

        // Right Joy-Con 2 held sideways (rail on top, 90 deg CW around +Z):
        // Standing on rail produces AccelX = +4100 -> nose straight down in sideways frame (AccelY = -4100).
        combiner.SetSideConnected(JoyCon2Side.Left, false);
        var rightImu = new ImuSample(AccelX: 4100, AccelY: 300, AccelZ: 100, GyroX: 500, GyroY: -700, GyroZ: 900);
        var rightFrame = new JoyCon2SideFrame(
            JoyCon2Side.Right, ControllerButtons.None,
            ControllerState.AxisCenter, ControllerState.AxisCenter,
            ControllerState.AxisCenter, ControllerState.AxisCenter,
            ImuValid: true, Imu: rightImu, MotionTimestampUs: 20,
            Battery: BatteryInfo.Empty, Optical: OpticalMouseSample.Empty, ReceivedTicks: 200);

        ControllerState rs = combiner.UpdateSideFrame(rightFrame);
        Assert.Equal(300, rs.Imu.AccelX);
        Assert.Equal(-4100, rs.Imu.AccelY);
        Assert.Equal(100, rs.Imu.AccelZ);
        Assert.Equal(-700, rs.Imu.GyroX);
        Assert.Equal(-500, rs.Imu.GyroY);
        Assert.Equal(900, rs.Imu.GyroZ);

        // short.MinValue (-32768) negation must saturate cleanly to short.MaxValue (32767) without overflow
        ImuSample leftExtreme = JoyCon2PairCombiner.RotateSidewaysImu(
            JoyCon2Side.Left,
            new ImuSample(0, short.MinValue, 0, 0, short.MinValue, 0));
        Assert.Equal(short.MaxValue, leftExtreme.AccelX);
        Assert.Equal(short.MaxValue, leftExtreme.GyroX);

        ImuSample rightExtreme = JoyCon2PairCombiner.RotateSidewaysImu(
            JoyCon2Side.Right,
            new ImuSample(short.MinValue, 0, 0, short.MinValue, 0, 0));
        Assert.Equal(short.MaxValue, rightExtreme.AccelY);
        Assert.Equal(short.MaxValue, rightExtreme.GyroY);
    }

    private static JoyCon2SideFrame MakeOpticalFrame(
        JoyCon2Side side,
        short rawX,
        short rawY,
        ushort dist,
        short accelX,
        short accelZ,
        ControllerButtons buttons = ControllerButtons.None,
        ushort stickY = ControllerState.AxisCenter)
    {
        return new JoyCon2SideFrame(
            Side: side,
            Buttons: buttons,
            StickX: ControllerState.AxisCenter,
            StickY: stickY,
            RawStickX: ControllerState.AxisCenter,
            RawStickY: stickY,
            ImuValid: true,
            Imu: new ImuSample(accelX, 0, accelZ, 0, 0, 0),
            MotionTimestampUs: 100,
            Battery: BatteryInfo.Empty,
            Optical: new OpticalMouseSample(rawX, rawY, 2400, dist, Valid: true),
            ReceivedTicks: 1000);
    }

    private static byte[] BuildFd2Payload(uint rawButtons, ushort lx, ushort ly, ushort rx, ushort ry)
    {
        byte[] p = new byte[63];
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4, 4), rawButtons);
        Pack12(p, 10, lx, ly);
        Pack12(p, 13, rx, ry);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(31, 2), 3800);
        p[33] = 0x00;
        BinaryPrimitives.WriteInt16LittleEndian(p.AsSpan(52, 2), 4096); // AccelZ = 1g
        return p;
    }

    private static void Pack12(byte[] buf, int offset, ushort x, ushort y)
    {
        buf[offset] = (byte)(x & 0xFF);
        buf[offset + 1] = (byte)(((x >> 8) & 0x0F) | ((y & 0x0F) << 4));
        buf[offset + 2] = (byte)((y >> 4) & 0xFF);
    }

    [Fact]
    public void TryFormatBlePnpId_ParsesNintendoJoyCon2AndRejectsInvalid()
    {
        // USB VID Source=2, VID=0x057E (LE: 7E 05), PID=0x2067 (LE: 67 20), Ver=0x0102 (LE: 02 01)
        byte[] jc2Left = [0x02, 0x7E, 0x05, 0x67, 0x20, 0x02, 0x01];
        Assert.True(Pro2ProtocolConstants.TryFormatBlePnpId(jc2Left, out string formatted));
        Assert.Equal("057E:2067 v0102 src=2", formatted);

        Assert.False(Pro2ProtocolConstants.TryFormatBlePnpId([0x02, 0x7E, 0x05], out _));
        Assert.False(Pro2ProtocolConstants.TryFormatBlePnpId([0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], out _));
    }

    [Fact]
    public void SanitizeDiagnosticAscii_StripsControlCharsStopsAtNulAndBoundsLength()
    {
        byte[] fwBytes = [.. System.Text.Encoding.ASCII.GetBytes(" 1.2.3\t"), 0x01, 0x00, (byte)'X', (byte)'Y'];
        Assert.Equal("1.2.3", Pro2ProtocolConstants.SanitizeDiagnosticAscii(fwBytes));

        byte[] longBytes = System.Text.Encoding.ASCII.GetBytes("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ");
        Assert.Equal("0123456789ABCDEF", Pro2ProtocolConstants.SanitizeDiagnosticAscii(longBytes, maxLength: 16));

        Assert.Null(Pro2ProtocolConstants.SanitizeDiagnosticAscii([]));
        Assert.Null(Pro2ProtocolConstants.SanitizeDiagnosticAscii([0x00, 0x01, 0x20, 0x00]));
    }

    [Fact]
    public void UniversalBleRumbleInitCommand_UsesStandardWildcardProfile()
    {
        byte[] cmd = Pro2ProtocolConstants.UniversalBleRumbleInitCommand;
        Assert.Equal(28, cmd.Length);
        Assert.Equal(0x0A, cmd[0]);
        Assert.Equal(0x91, cmd[1]);
        Assert.Equal(0x01, cmd[2]);
        Assert.Equal(0x08, cmd[3]);
        Assert.Equal(0xFF, cmd[9]);
        Assert.Equal(0xFF, cmd[10]);
    }
}
