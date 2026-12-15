using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Windows.Transport;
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

    [Fact]
    public void BridgeControllerService_AllowsBothOutputProfilesForJoyCon2Pair()
    {
        Assert.Equal(
            VirtualOutputProfile.SwitchPro1,
            BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.JoyCon2Pair, VirtualOutputProfile.SwitchPro1));
        Assert.Equal(
            VirtualOutputProfile.Xbox360,
            BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.JoyCon2Pair, VirtualOutputProfile.Xbox360));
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
}
