using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Platform.Runtime;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Platform.Transport;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public class JoyCon2WindowsTests
{
    [Fact]
    public void Win32MouseInjector_InputStructMatchesPlatformAbiSize()
    {
        int expected = IntPtr.Size == 8 ? 40 : 28;
        Assert.Equal(expected, Win32MouseInjector.InputStructSize);
    }

    [Fact]
    public void BridgeSettings_LoadsLegacyJsonWithoutJoyCon2FieldsAndSanitizes()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"gamepadly-jc2-settings-{Guid.NewGuid():N}.json");
        try
        {
            // Simulate a v0.4.0 settings.json lacking Joy-Con 2 properties
            File.WriteAllText(tempPath, """
                {
                  "ConnectionMode": "Auto",
                  "OutputProfile": "SwitchPro1",
                  "FaceButtonLayout": "PositionalXbox",
                  "StickDeadzonePercent": 4.0,
                  "RumbleGain": 1.0
                }
                """);

            BridgeSettings loaded = BridgeSettingsStore.Load(tempPath);
            Assert.Null(loaded.LastJoyCon2LeftAddress);
            Assert.Null(loaded.LastJoyCon2RightAddress);
            Assert.True(loaded.JoyCon2OpticalMouseEnabled);
            Assert.Equal(JoyCon2OpticalMouseEngine.DefaultSensitivity, loaded.JoyCon2MouseSensitivity);
            Assert.True(loaded.JoyCon2SingleSideHorizontal);

            BridgeSettings updated = loaded with
            {
                LastJoyCon2LeftAddress = "  aa:bb:cc:dd:ee:01 ",
                LastJoyCon2RightAddress = "  aa:bb:cc:dd:ee:02 ",
                JoyCon2OpticalMouseEnabled = false,
                JoyCon2MouseSensitivity = 99.0,
                JoyCon2SingleSideHorizontal = false
            };

            BridgeSettingsStore.Save(updated, tempPath);
            BridgeSettings roundTripped = BridgeSettingsStore.Load(tempPath);
            Assert.Equal("AA:BB:CC:DD:EE:01", roundTripped.LastJoyCon2LeftAddress);
            Assert.Equal("AA:BB:CC:DD:EE:02", roundTripped.LastJoyCon2RightAddress);
            Assert.False(roundTripped.JoyCon2OpticalMouseEnabled);
            Assert.Equal(JoyCon2OpticalMouseEngine.MaxSensitivity, roundTripped.JoyCon2MouseSensitivity);
            Assert.False(roundTripped.JoyCon2SingleSideHorizontal);
        }
        finally
        {
            try { File.Delete(tempPath); } catch { /* ignored */ }
        }
    }

    [Theory]
    [InlineData("jc2", VirtualOutputProfile.JoyCon2)]
    [InlineData("joy-con", VirtualOutputProfile.JoyCon1)]
    [InlineData("pro2", VirtualOutputProfile.Switch2Pro)]
    [InlineData("pro1", VirtualOutputProfile.SwitchPro1)]
    [InlineData("xbox360", VirtualOutputProfile.Xbox360)]
    public void JoyConProfileDefaultsToNativeAndIsRememberedIndependently(string name, VirtualOutputProfile profile)
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """{"OutputProfile":"Xbox360","Switch2ProOutputProfile":"SwitchPro1"}""");
            var settings = BridgeSettingsStore.Load(file);
            Assert.Equal(VirtualOutputProfile.JoyCon2, settings.GetOutputProfile(ControllerKind.JoyCon2Pair));
            Assert.True(ControllerProfileParser.TryParseOutputProfile(name, out var parsed));
            Assert.Equal(profile, parsed);
            BridgeSettingsStore.Save(settings.WithOutputProfile(ControllerKind.JoyCon2Pair, profile), file);
            var result = BridgeSettingsStore.Load(file);
            Assert.Equal(profile, result.GetOutputProfile(ControllerKind.JoyCon2Pair));
            Assert.Equal(VirtualOutputProfile.Xbox360, result.GetOutputProfile(ControllerKind.Switch1Pro));
            Assert.Equal(VirtualOutputProfile.SwitchPro1, result.GetOutputProfile(ControllerKind.Switch2Pro));
            Assert.Equal(profile, BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.JoyCon2Pair, profile));
            if (profile.IsSplit())
            {
                Assert.False(BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.Switch2Pro, profile).IsSplit());
                Assert.False(BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.Switch1Pro, profile).IsSplit());
            }
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Pro1BluetoothDiscovery_FiltersStaleCachedAepsAndAcceptsLiveInquiries()
    {
        DateTimeOffset scanStart = new(2026, 12, 15, 6, 0, 0, TimeSpan.Zero);
        DateTimeOffset now = scanStart.AddSeconds(1);

        // Exact reproduction of Windows Classic BT cache ghost: pre-enumeration, RSSI=0, stale LastSeenTime.
        Assert.False(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            fromLiveEventAfterEnumeration: false,
            isPresent: true,
            signalStrength: 0,
            lastSeenUtc: scanStart.AddHours(-8),
            scanStartUtc: scanStart,
            nowUtc: now,
            elapsedSinceWatcherStartMs: 120));

        // Explicitly absent (IsPresent=false) is always rejected even after enumeration.
        Assert.False(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            fromLiveEventAfterEnumeration: true,
            isPresent: false,
            signalStrength: -50,
            lastSeenUtc: scanStart,
            scanStartUtc: scanStart,
            nowUtc: now,
            elapsedSinceWatcherStartMs: 1500));

        // Pre-enumeration initial cache burst (< 600ms) with missing RSSI and missing LastSeenTime is stale.
        Assert.False(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            fromLiveEventAfterEnumeration: false,
            isPresent: true,
            signalStrength: null,
            lastSeenUtc: null,
            scanStartUtc: scanStart,
            nowUtc: now,
            elapsedSinceWatcherStartMs: 150));

        // Brand-new live inquiry arriving after initial cache burst (>= 600ms) without RSSI/LastSeenTime is accepted.
        Assert.True(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            fromLiveEventAfterEnumeration: false,
            isPresent: true,
            signalStrength: null,
            lastSeenUtc: null,
            scanStartUtc: scanStart,
            nowUtc: now,
            elapsedSinceWatcherStartMs: 1200));

        // Live event arriving after EnumerationCompleted is accepted even if adapter omits RSSI.
        Assert.True(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            fromLiveEventAfterEnumeration: true,
            isPresent: true,
            signalStrength: 0,
            lastSeenUtc: null,
            scanStartUtc: scanStart,
            nowUtc: now,
            elapsedSinceWatcherStartMs: 5000));

        // Active negative dBm RSSI proves live Bluetooth inquiry response.
        Assert.True(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            fromLiveEventAfterEnumeration: false,
            isPresent: true,
            signalStrength: -62,
            lastSeenUtc: null,
            scanStartUtc: scanStart,
            nowUtc: now,
            elapsedSinceWatcherStartMs: 120));

        // Fresh LastSeenTime within recent window proves active pairing-mode controller.
        Assert.True(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            fromLiveEventAfterEnumeration: false,
            isPresent: true,
            signalStrength: 0,
            lastSeenUtc: scanStart.AddSeconds(-5),
            scanStartUtc: scanStart,
            nowUtc: now,
            elapsedSinceWatcherStartMs: 120,
            localUtcOffset: TimeSpan.FromHours(8)));

        // Windows local-time-in-UTC-FILETIME quirk (+08:00): 5s ago is fresh, 25min ago is still stale even after 1s.
        Assert.True(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            fromLiveEventAfterEnumeration: false,
            isPresent: true,
            signalStrength: 0,
            lastSeenUtc: scanStart.AddHours(8).AddSeconds(-5),
            scanStartUtc: scanStart,
            nowUtc: now,
            elapsedSinceWatcherStartMs: 120,
            localUtcOffset: TimeSpan.FromHours(8)));
        Assert.False(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            fromLiveEventAfterEnumeration: false,
            isPresent: true,
            signalStrength: 0,
            lastSeenUtc: scanStart.AddHours(8).AddMinutes(-25),
            scanStartUtc: scanStart,
            nowUtc: now,
            elapsedSinceWatcherStartMs: 1500,
            localUtcOffset: TimeSpan.FromHours(8)));
    }

    [Fact]
    public void RollingFileLogger_WritesAndRotatesWithoutExceedingBound()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gamepadly-log-test-{Guid.NewGuid():N}");
        string logPath = Path.Combine(tempDir, "desktop.log");
        try
        {
            using (var logger = new RollingFileLogger(logPath, maxBytesPerFile: 4096))
            {
                string payload = new string('A', 200);
                for (int i = 0; i < 40; i++)
                {
                    logger.WriteLine($"Line {i:D2}: {payload}");
                }
            }

            Assert.True(File.Exists(logPath));
            Assert.True(File.Exists(logPath + ".1"));
            string current = File.ReadAllText(logPath);
            Assert.Contains("Line 39:", current);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignored */ }
        }
    }

    [Fact]
    public void BridgeControllerService_JoyCon2RememberedFallbackPolicyMatchesIntent()
    {
        var settings = new BridgeSettings
        {
            LastJoyCon2LeftAddress = "AA:BB:CC:DD:EE:01",
            LastJoyCon2RightAddress = "AA:BB:CC:DD:EE:02"
        };

        // Remembered pair (flagged or address-matched) without fresh scan -> fallback allowed
        Assert.True(BridgeControllerService.ShouldFallbackToWirelessScanOnJoyCon2Failure(
            settings,
            new JoyCon2ConnectTarget("AA:BB:CC:DD:EE:01", "AA:BB:CC:DD:EE:02", IsRememberedFallback: true),
            addressesFromFreshScan: false));
        Assert.True(BridgeControllerService.ShouldFallbackToWirelessScanOnJoyCon2Failure(
            settings,
            new JoyCon2ConnectTarget("aa:bb:cc:dd:ee:01", null, IsRememberedFallback: false),
            addressesFromFreshScan: false));

        // Fresh scan selection -> never silently hide real GATT error behind fallback scan
        Assert.False(BridgeControllerService.ShouldFallbackToWirelessScanOnJoyCon2Failure(
            settings,
            new JoyCon2ConnectTarget("AA:BB:CC:DD:EE:01", "AA:BB:CC:DD:EE:02", IsRememberedFallback: true),
            addressesFromFreshScan: true));

        // Explicit non-remembered MAC -> do not silently hijack to a different device
        Assert.False(BridgeControllerService.ShouldFallbackToWirelessScanOnJoyCon2Failure(
            settings,
            new JoyCon2ConnectTarget("11:22:33:44:55:66", null, IsRememberedFallback: false),
            addressesFromFreshScan: false));

        // Empty target with IsRememberedFallback=false -> false
        Assert.False(BridgeControllerService.ShouldFallbackToWirelessScanOnJoyCon2Failure(
            settings,
            new JoyCon2ConnectTarget(null, null, IsRememberedFallback: false),
            addressesFromFreshScan: false));
    }

    [Fact]
    public void Pro2BleTransport_FormatGattFailureHintPrioritizesWindowsPairingConflict()
    {
        string pairedHint = Pro2BleTransport.FormatGattFailureHint(
            GattCommunicationStatus.Unreachable,
            isWindowsPaired: true,
            isJoyCon2: true);
        Assert.Contains("Windows Bluetooth Settings", pairedHint, StringComparison.OrdinalIgnoreCase);

        string jc2Unreachable = Pro2BleTransport.FormatGattFailureHint(
            GattCommunicationStatus.Unreachable,
            isWindowsPaired: false,
            isJoyCon2: true);
        Assert.Contains("magnetic-rail sync button", jc2Unreachable, StringComparison.OrdinalIgnoreCase);

        string accessDenied = Pro2BleTransport.FormatGattFailureHint(
            GattCommunicationStatus.AccessDenied,
            isWindowsPaired: false,
            isJoyCon2: false);
        Assert.Contains("privacy", accessDenied, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(string.Empty, Pro2BleTransport.FormatGattFailureHint(
            GattCommunicationStatus.Success,
            isWindowsPaired: false,
            isJoyCon2: true));
    }

    [Fact]
    public void BridgeSettings_ResolvesRememberedJoyCon2OnLaunch_PreservesPairOnPowerOff_AndClearsOnReset()
    {
        // 1. Saved Joy-Con 2 pair with no LastBleAddress resolves to jc2:pair on launch
        var jc2Only = new BridgeSettings
        {
            LastJoyCon2LeftAddress = "AA:BB:CC:DD:EE:01",
            LastJoyCon2RightAddress = "AA:BB:CC:DD:EE:02"
        }.Sanitize();
        var (ble1, jc2Key1) = jc2Only.ResolveInitialWirelessSelection();
        Assert.Null(ble1);
        Assert.Equal(BridgeSettings.PreferredTargetJoyCon2Pair, jc2Key1);

        // 2. When both Pro 2 and Joy-Con 2 MACs are saved, LastPreferredWirelessDevice controls launch selection
        var bothPreferJc2 = jc2Only with
        {
            LastBleAddress = "11:22:33:44:55:66",
            LastPreferredWirelessDevice = BridgeSettings.PreferredTargetJoyCon2Pair
        };
        var (ble2, jc2Key2) = bothPreferJc2.ResolveInitialWirelessSelection();
        Assert.Null(ble2);
        Assert.Equal(BridgeSettings.PreferredTargetJoyCon2Pair, jc2Key2);

        var bothPreferPro2 = bothPreferJc2 with { LastPreferredWirelessDevice = BridgeSettings.PreferredTargetPro2 };
        var (ble3, jc2Key3) = bothPreferPro2.ResolveInitialWirelessSelection();
        Assert.Equal("11:22:33:44:55:66", ble3);
        Assert.Null(jc2Key3);

        // 3. During dual Joy-Con 2 power-off (Left disconnects first while Right is briefly still alive),
        //    jc2:pair must NOT be demoted to jc2:right.
        string? afterLeftDrop = BridgeSettings.ResolveJoyCon2SelectionAfterMembershipUpdate(
            currentSelectedKey: BridgeSettings.PreferredTargetJoyCon2Pair,
            connectedLeftAddress: null,
            connectedRightAddress: "AA:BB:CC:DD:EE:02",
            savedLeftAddress: "AA:BB:CC:DD:EE:01",
            savedRightAddress: "AA:BB:CC:DD:EE:02");
        Assert.Equal(BridgeSettings.PreferredTargetJoyCon2Pair, afterLeftDrop);

        // Explicit single-side intent stays single-side until companion hot-joins
        string? singleSideStay = BridgeSettings.ResolveJoyCon2SelectionAfterMembershipUpdate(
            currentSelectedKey: BridgeSettings.PreferredTargetJoyCon2Right,
            connectedLeftAddress: null,
            connectedRightAddress: "AA:BB:CC:DD:EE:02",
            savedLeftAddress: "AA:BB:CC:DD:EE:01",
            savedRightAddress: "AA:BB:CC:DD:EE:02");
        Assert.Equal(BridgeSettings.PreferredTargetJoyCon2Right, singleSideStay);

        string? upgradedOnHotJoin = BridgeSettings.ResolveJoyCon2SelectionAfterMembershipUpdate(
            currentSelectedKey: BridgeSettings.PreferredTargetJoyCon2Right,
            connectedLeftAddress: "AA:BB:CC:DD:EE:01",
            connectedRightAddress: "AA:BB:CC:DD:EE:02",
            savedLeftAddress: "AA:BB:CC:DD:EE:01",
            savedRightAddress: "AA:BB:CC:DD:EE:02");
        Assert.Equal(BridgeSettings.PreferredTargetJoyCon2Pair, upgradedOnHotJoin);

        // 4. Clearing remembered devices forgets both Switch 2 Pro and Joy-Con 2 addresses and persists across save/load
        BridgeSettings cleared = bothPreferJc2.ClearRememberedWirelessDevices();
        Assert.Null(cleared.LastBleAddress);
        Assert.Null(cleared.LastBleName);
        Assert.Null(cleared.LastJoyCon2LeftAddress);
        Assert.Null(cleared.LastJoyCon2RightAddress);
        Assert.Null(cleared.LastPreferredWirelessDevice);
        Assert.Equal((null, null), cleared.ResolveInitialWirelessSelection());

        string tempPath = Path.Combine(Path.GetTempPath(), $"gamepadly-jc2-pref-{Guid.NewGuid():N}.json");
        try
        {
            BridgeSettingsStore.Save(bothPreferJc2, tempPath);
            BridgeSettings reloaded = BridgeSettingsStore.Load(tempPath);
            Assert.Equal(BridgeSettings.PreferredTargetJoyCon2Pair, reloaded.LastPreferredWirelessDevice);
            Assert.Equal((null, BridgeSettings.PreferredTargetJoyCon2Pair), reloaded.ResolveInitialWirelessSelection());

            BridgeSettingsStore.Save(cleared, tempPath);
            BridgeSettings reloadedCleared = BridgeSettingsStore.Load(tempPath);
            Assert.Null(reloadedCleared.LastJoyCon2LeftAddress);
            Assert.Null(reloadedCleared.LastJoyCon2RightAddress);
            Assert.Null(reloadedCleared.LastPreferredWirelessDevice);
        }
        finally
        {
            try { File.Delete(tempPath); } catch { /* ignored */ }
        }
    }

    [Fact]
    public void JoyCon2PairBleTransport_HotJoinFilter_PrefersSavedCompanionAndRejectsUnrelatedWakeAds()
    {
        const ulong savedCompanion = 0xAABBCCDDEE02UL;
        const ulong strangerDevice = 0x112233445566UL;

        // Saved companion MAC is always accepted regardless of ad kind (including Wake/Reconnect/Pairing)
        Assert.True(JoyCon2PairBleTransport.ShouldAcceptHotJoinAdvertisement(
            savedCompanion, Gamepadly.Desktop.Core.Pro2.Switch2BleAdvertisementKind.Wake, savedCompanion));
        Assert.True(JoyCon2PairBleTransport.ShouldAcceptHotJoinAdvertisement(
            savedCompanion, Gamepadly.Desktop.Core.Pro2.Switch2BleAdvertisementKind.Reconnect, savedCompanion));
        Assert.True(JoyCon2PairBleTransport.ShouldAcceptHotJoinAdvertisement(
            savedCompanion, Gamepadly.Desktop.Core.Pro2.Switch2BleAdvertisementKind.Pairing, savedCompanion));

        // Unrelated nearby 0x81 Wake advertisement is ALWAYS rejected (never hijack another console's Joy-Con 2)
        Assert.False(JoyCon2PairBleTransport.ShouldAcceptHotJoinAdvertisement(
            strangerDevice, Gamepadly.Desktop.Core.Pro2.Switch2BleAdvertisementKind.Wake, savedCompanion));
        Assert.False(JoyCon2PairBleTransport.ShouldAcceptHotJoinAdvertisement(
            strangerDevice, Gamepadly.Desktop.Core.Pro2.Switch2BleAdvertisementKind.Wake, expectedCompanionAddress: null));

        // When a saved companion MAC is already known, reject non-saved Reconnect ads, but allow explicit Pairing ads
        Assert.False(JoyCon2PairBleTransport.ShouldAcceptHotJoinAdvertisement(
            strangerDevice, Gamepadly.Desktop.Core.Pro2.Switch2BleAdvertisementKind.Reconnect, savedCompanion));
        Assert.True(JoyCon2PairBleTransport.ShouldAcceptHotJoinAdvertisement(
            strangerDevice, Gamepadly.Desktop.Core.Pro2.Switch2BleAdvertisementKind.Pairing, savedCompanion));

        // When no saved companion MAC exists yet, allow Reconnect and Pairing ads from a new companion
        Assert.True(JoyCon2PairBleTransport.ShouldAcceptHotJoinAdvertisement(
            strangerDevice, Gamepadly.Desktop.Core.Pro2.Switch2BleAdvertisementKind.Reconnect, expectedCompanionAddress: null));
        Assert.True(JoyCon2PairBleTransport.ShouldAcceptHotJoinAdvertisement(
            strangerDevice, Gamepadly.Desktop.Core.Pro2.Switch2BleAdvertisementKind.Pairing, expectedCompanionAddress: null));
    }
}
