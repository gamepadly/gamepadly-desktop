using System.Security.Cryptography;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Windows.Driver;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Windows.Transport;
using Windows.Devices.Bluetooth;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class WindowsRuntimeTests
{
    [Theory]
    [InlineData("https://github.com/vadimgrn/usbip-win2/releases/download/v.0.9.8.1/USBip-0.9.8.1-x64.exe", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/foo", true)]
    [InlineData("https://release-assets.githubusercontent.com/bar", true)]
    [InlineData("http://github.com/vadimgrn/usbip-win2/file.exe", false)]
    [InlineData("https://evilgithub.com/file.exe", false)]
    [InlineData("https://example.com/github.com/file.exe", false)]
    public void DriverInstaller_HostAllowlist_EnforcesHttpsGitHubDomainsOnly(string url, bool expected)
    {
        Assert.Equal(expected, UsbipDriverInstaller.IsAllowedDownloadUri(new Uri(url)));
    }

    [Fact]
    public void DriverInstaller_ClassifyExitCode_MapsReadyRebootAndFailure()
    {
        Assert.Equal(DriverInstallOutcome.InstalledReady, UsbipDriverInstaller.ClassifyExitCode(0).Outcome);
        Assert.Equal(DriverInstallOutcome.RebootRequired, UsbipDriverInstaller.ClassifyExitCode(3010).Outcome);
        Assert.Equal(DriverInstallOutcome.Failed, UsbipDriverInstaller.ClassifyExitCode(1603).Outcome);
    }

    [Fact]
    public async Task DriverInstaller_VerifyFileSha256_ValidatesExactMatchAndRejectsMismatch()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"gpd-hash-test-{Guid.NewGuid():N}.bin");
        try
        {
            byte[] payload = "gamepadly-desktop-sha256-test"u8.ToArray();
            await File.WriteAllBytesAsync(tmp, payload);
            string expectedHex = Convert.ToHexString(SHA256.HashData(payload));

            Assert.True(await UsbipDriverInstaller.VerifyFileSha256Async(tmp, expectedHex));
            Assert.True(await UsbipDriverInstaller.VerifyFileSha256Async(tmp, expectedHex.ToLowerInvariant()));
            Assert.False(await UsbipDriverInstaller.VerifyFileSha256Async(tmp, new string('0', 64)));
            Assert.False(await UsbipDriverInstaller.VerifyFileSha256Async(tmp + ".missing", expectedHex));
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void SettingsStore_SanitizesRoundTripAndSupportsPortableMarker()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"gpd-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // Without portable marker -> falls back to LocalAppData
            string normalPath = BridgeSettingsStore.ResolveDefaultFilePath(dir);
            Assert.DoesNotContain(dir, normalPath, StringComparison.OrdinalIgnoreCase);

            // With portable marker -> resolves side-by-side settings.json
            File.WriteAllText(Path.Combine(dir, "portable"), "");
            string portablePath = BridgeSettingsStore.ResolveDefaultFilePath(dir);
            Assert.Equal(Path.Combine(dir, "settings.json"), portablePath);

            var dirty = new BridgeSettings
            {
                ConnectionMode = ConnectionModePreference.Ble,
                Language = "zh_Hant_TW",
                LastBleAddress = " aa:bb:cc:dd:ee:ff ",
                StickDeadzonePercent = 99.0,
                RumbleGain = 9.5,
                GripLeftTarget = BackButtonTarget.L3,
                GripRightTarget = BackButtonTarget.B,
                UsbipTcpPort = 80,
                LastNotifiedUpdateVersion = " v0.2.0 "
            };

            BridgeSettingsStore.Save(dirty, portablePath);
            BridgeSettings loaded = BridgeSettingsStore.Load(portablePath);

            Assert.Equal(ConnectionModePreference.Ble, loaded.ConnectionMode);
            Assert.Equal("zh-TW", loaded.Language);
            Assert.Equal("AA:BB:CC:DD:EE:FF", loaded.LastBleAddress);
            Assert.Equal(20.0, loaded.StickDeadzonePercent);
            Assert.Equal(2.0, loaded.RumbleGain);
            Assert.Equal(BackButtonTarget.L3, loaded.GripLeftTarget);
            Assert.Equal(BackButtonTarget.B, loaded.GripRightTarget);
            Assert.Equal(new BackButtonMapping(BackButtonTarget.L3, BackButtonTarget.B), loaded.GetBackButtonMapping());
            Assert.Equal(3240, loaded.UsbipTcpPort);
            Assert.True(loaded.CheckUpdatesOnLaunch);
            Assert.Equal("0.2.0", loaded.LastNotifiedUpdateVersion);

            Assert.Null(BridgeSettings.NormalizeNotifiedVersion(null));
            Assert.Null(BridgeSettings.NormalizeNotifiedVersion("not-a-version"));
            Assert.Null(BridgeSettings.NormalizeNotifiedVersion("0.2.0-beta.1"));
            Assert.Equal("1.4.2", BridgeSettings.NormalizeNotifiedVersion("v1.4.2"));

            // Backward compatibility: legacy settings.json with removed AutoConnectOnLaunch field
            // and missing or invalid back-button targets loads cleanly without resetting other fields.
            File.WriteAllText(portablePath, """
                {
                  "ConnectionMode": "Usb",
                  "AutoConnectOnLaunch": true,
                  "GripLeftTarget": "InvalidButtonName",
                  "GripRightTarget": "right_stick",
                  "CheckUpdatesOnLaunch": false,
                  "LastNotifiedUpdateVersion": "v0.1.5"
                }
                """);
            BridgeSettings legacy = BridgeSettingsStore.Load(portablePath);
            Assert.Equal(ConnectionModePreference.Usb, legacy.ConnectionMode);
            Assert.Equal(0.0, legacy.StickDeadzonePercent);
            Assert.Equal(BackButtonTarget.None, legacy.GripLeftTarget);
            Assert.Equal(BackButtonTarget.R3, legacy.GripRightTarget);
            Assert.False(legacy.CheckUpdatesOnLaunch);
            Assert.Equal("0.1.5", legacy.LastNotifiedUpdateVersion);

            Assert.Equal("auto", BridgeSettings.NormalizeLanguageCode(null));
            Assert.Equal("auto", BridgeSettings.NormalizeLanguageCode("sv-SE"));
            Assert.Equal("es", BridgeSettings.NormalizeLanguageCode("es-MX"));
            Assert.Equal("pt", BridgeSettings.NormalizeLanguageCode("pt_BR"));
            Assert.Equal("de", BridgeSettings.NormalizeLanguageCode("de-AT"));
            Assert.Equal("fr", BridgeSettings.NormalizeLanguageCode("fr-CA"));
            Assert.Equal("ru", BridgeSettings.NormalizeLanguageCode("ru-RU"));
            Assert.Equal("zh-CN", BridgeSettings.NormalizeLanguageCode("zh"));
            Assert.Equal("ja", BridgeSettings.NormalizeLanguageCode("ja-JP"));
            Assert.Equal("ko", BridgeSettings.NormalizeLanguageCode("ko-KR"));
            Assert.Equal("en", BridgeSettings.NormalizeLanguageCode("en-US"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void UsbPhysicalChainFilter_AcceptsRealUsbAndRejectsUsbipOrBluetooth()
    {
        Assert.True(Pro2UsbTransport.IsPhysicalUsbChain([
            @"HID\VID_057E&PID_2069&MI_00\7&1234",
            @"USB\VID_057E&PID_2069\00",
            @"USB\ROOT_HUB30\4&1234"
        ]));

        Assert.False(Pro2UsbTransport.IsPhysicalUsbChain([
            @"HID\VID_057E&PID_2009\3&1234",
            @"USB\VID_057E&PID_2009\000000000001",
            @"ROOT\USB\0000"
        ]));

        Assert.False(Pro2UsbTransport.IsPhysicalUsbChain([
            @"HID\VID_057E&PID_2069\7&1234",
            @"USBIP_WIN2\UDE\1",
            @"USB\ROOT_HUB30\4&1234"
        ]));

        Assert.False(Pro2UsbTransport.IsPhysicalUsbChain([
            @"BTHENUM\DEV_AABBCCDDEEFF\8&1234"
        ]));
    }

    [Theory]
    [InlineData("v0.2.0", "0.1.0", 1)]
    [InlineData("0.1.0", "v0.1.0", 0)]
    [InlineData("0.1.0", "0.1.1", -1)]
    [InlineData("1.0.0+abc123", "0.9.9", 1)]
    public void DeploymentManager_CompareVersions_OrdersSemVerAccurately(string left, string right, int expectedSign)
    {
        int cmp = AppDeploymentManager.CompareVersions(left, right);
        Assert.Equal(expectedSign, Math.Sign(cmp));
    }

    [Theory]
    [InlineData("v0.2.0-beta.1", false)]
    [InlineData("0.1.0", true)]
    [InlineData("v1.2.3", true)]
    [InlineData("not-a-version", false)]
    public void DeploymentManager_TryParseSemVer_RejectsPrereleaseAndInvalidTags(string raw, bool expected)
    {
        Assert.Equal(expected, AppDeploymentManager.TryParseSemVer(raw, out _, out _, out _));
    }

    [Fact]
    public void DeploymentManager_AtomicSwapBinary_ReplacesTargetAndPreservesOldCopy()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"gpd-swap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string target = Path.Combine(dir, "GamepadlyDesktop.exe");
            string staged = Path.Combine(dir, "GamepadlyDesktop.exe.new");
            File.WriteAllText(target, "old-version");
            File.WriteAllText(staged, "new-version");

            AppDeploymentManager.AtomicSwapBinary(target, staged);

            Assert.Equal("new-version", File.ReadAllText(target));
            Assert.False(File.Exists(staged));
            Assert.Equal("old-version", File.ReadAllText(target + ".old"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DeploymentManager_DetectsUnpackedDevBuildVsSingleFileAndPortable()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"gpd-mode-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string fakeExe = Path.Combine(dir, "GamepadlyDesktop.exe");
            File.WriteAllText(fakeExe, "MZ");

            Assert.True(AppDeploymentManager.IsSingleFilePublishedBinary(fakeExe));
            Assert.False(AppDeploymentManager.IsPortableMode(fakeExe, []));
            Assert.True(AppDeploymentManager.IsPortableMode(fakeExe, ["--portable"]));

            File.WriteAllText(Path.Combine(dir, "GamepadlyDesktop.deps.json"), "{}");
            Assert.False(AppDeploymentManager.IsSingleFilePublishedBinary(fakeExe));

            File.WriteAllText(Path.Combine(dir, "unins000.exe"), "MZ");
            Assert.True(AppDeploymentManager.IsInstallerManaged(fakeExe));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("https://api.github.com/repos/gamepadly/gamepadly-desktop/releases/latest", true)]
    [InlineData("http://api.github.com/repos/gamepadly/gamepadly-desktop/releases/latest", false)]
    [InlineData("https://evilapi.github.com/repos/x", false)]
    public void UpdateManager_ApiAllowlist_EnforcesHttpsApiGitHubOnly(string url, bool expected)
    {
        Assert.Equal(expected, AppUpdateManager.IsAllowedApiUri(new Uri(url)));
    }

    [Theory]
    [InlineData("https://github.com/gamepadly/gamepadly-desktop/releases/download/v0.2.1/GamepadlyDesktop.exe", true)]
    [InlineData("https://github.com/gamepadly/gamepadly-desktop/releases/latest/download/GamepadlyDesktop.exe", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/123", true)]
    [InlineData("http://github.com/gamepadly/gamepadly-desktop/file.exe", false)]
    [InlineData("https://evilgithub.com/file.exe", false)]
    public void UpdateManager_DownloadAllowlist_EnforcesHttpsGitHubDomainsOnly(string url, bool expected)
    {
        Assert.Equal(expected, AppUpdateManager.IsAllowedDownloadUri(new Uri(url)));
    }

    [Fact]
    public void UpdateManager_AssetNames_UseUnversionedStandardNames()
    {
        Assert.Equal("GamepadlyDesktop.exe", AppUpdateManager.BuildPortableAssetName());
        Assert.Equal("GamepadlyDesktop-Setup.exe", AppUpdateManager.BuildSetupAssetName());
    }

    [Fact]
    public void UpdateManager_ParseSha256ForAsset_HandlesBomPrefixAndExactAssetMatch()
    {
        string hashPortable = new('a', 64);
        string hashSetup = new('B', 64);
        string hashLegacyPortable = new('c', 64);
        string hashLegacySetup = new('d', 64);
        string sums =
            $"\uFEFF# release checksums\n" +
            $"{hashPortable}  *./GamepadlyDesktop.exe\n" +
            $"{hashSetup}  GamepadlyDesktop-Setup.exe\n" +
            $"{hashLegacyPortable}  GamepadlyDesktop-v0.2.1-win-x64.exe\n" +
            $"{hashLegacySetup}  GamepadlyDesktop-Setup-v0.2.1-x64.exe\n" +
            $"short  bad.exe\n";

        Assert.Equal(hashPortable, AppUpdateManager.ParseSha256ForAsset(sums, AppUpdateManager.BuildPortableAssetName()));
        Assert.Equal(hashSetup.ToLowerInvariant(), AppUpdateManager.ParseSha256ForAsset(sums, AppUpdateManager.BuildSetupAssetName()));
        Assert.Equal(hashLegacyPortable, AppUpdateManager.ParseSha256ForAsset(sums, "GamepadlyDesktop-v0.2.1-win-x64.exe"));
        Assert.Equal(string.Empty, AppUpdateManager.ParseSha256ForAsset(sums, "missing.exe"));
    }

    [Fact]
    public async Task UpdateManager_VerifyPeAndSha256_ValidatesMzHeaderAndDigest()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"gpd-pe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string validPe = Path.Combine(dir, "valid.exe");
            byte[] pePayload = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00];
            await File.WriteAllBytesAsync(validPe, pePayload);
            string peHash = Convert.ToHexString(SHA256.HashData(pePayload)).ToLowerInvariant();

            Assert.True(await AppUpdateManager.VerifyPeAndSha256Async(validPe, peHash));
            Assert.False(await AppUpdateManager.VerifyPeAndSha256Async(validPe, new string('0', 64)));

            string nonPe = Path.Combine(dir, "notpe.exe");
            byte[] htmlPayload = "<html>not an exe</html>"u8.ToArray();
            await File.WriteAllBytesAsync(nonPe, htmlPayload);
            string htmlHash = Convert.ToHexString(SHA256.HashData(htmlPayload)).ToLowerInvariant();

            Assert.False(await AppUpdateManager.VerifyPeAndSha256Async(nonPe, htmlHash));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("0.2.0", null, true)]
    [InlineData("0.2.0", "", true)]
    [InlineData("0.2.0", "0.1.0", true)]
    [InlineData("0.3.0", "0.2.0", true)]
    [InlineData("0.2.0", "0.2.0", false)]
    [InlineData("0.2.0", "v0.2.0", false)]
    [InlineData("0.2.0", "0.3.0", false)]
    [InlineData("invalid", null, false)]
    [InlineData("0.2.0-beta.1", null, false)]
    [InlineData("0.2.0", "corrupt", true)]
    public void UpdateManager_ShouldNotifyUpdate_DeduplicatesPerVersionAndNotifiesNewerReleases(
        string? availableVersion,
        string? lastNotifiedVersion,
        bool expected)
    {
        Assert.Equal(expected, AppUpdateManager.ShouldNotifyUpdate(availableVersion, lastNotifiedVersion));
    }

    [Fact]
    public void BleTransport_EnsureAdapterReadyForScan_ValidatesAdapterAndAllowsLegacyBle4Adapters()
    {
        var missing = new BleAdapterStatus(false, false, false, false, null, "none");
        var missingEx = Assert.Throws<BleScanException>(() => Pro2BleTransport.EnsureAdapterReadyForScan(missing));
        Assert.Equal(BleScanFailureReason.NoBluetoothAdapter, missingEx.Reason);

        var noBle = new BleAdapterStatus(true, false, true, false, true, "no-ble");
        var noBleEx = Assert.Throws<BleScanException>(() => Pro2BleTransport.EnsureAdapterReadyForScan(noBle));
        Assert.Equal(BleScanFailureReason.BluetoothLowEnergyUnsupported, noBleEx.Reason);

        var noCentral = new BleAdapterStatus(true, true, false, false, true, "no-central");
        var noCentralEx = Assert.Throws<BleScanException>(() => Pro2BleTransport.EnsureAdapterReadyForScan(noCentral));
        Assert.Equal(BleScanFailureReason.BluetoothLowEnergyUnsupported, noCentralEx.Reason);

        var radioOff = new BleAdapterStatus(true, true, true, false, false, "off");
        var radioOffEx = Assert.Throws<BleScanException>(() => Pro2BleTransport.EnsureAdapterReadyForScan(radioOff));
        Assert.Equal(BleScanFailureReason.BluetoothRadioOff, radioOffEx.Reason);

        // Some drivers report capability flags as false while Bluetooth radio is turned off;
        // RadioOn == false must take precedence over BluetoothLowEnergyUnsupported.
        var radioOffCapsFalse = new BleAdapterStatus(true, false, false, false, false, "off-caps-false");
        var radioOffCapsEx = Assert.Throws<BleScanException>(() => Pro2BleTransport.EnsureAdapterReadyForScan(radioOffCapsFalse));
        Assert.Equal(BleScanFailureReason.BluetoothRadioOff, radioOffCapsEx.Reason);

        var accessDenied = new BleAdapterStatus(false, false, false, false, null, "denied", ProbeFailed: true, AccessDenied: true);
        var accessDeniedEx = Assert.Throws<BleScanException>(() => Pro2BleTransport.EnsureAdapterReadyForScan(accessDenied));
        Assert.Equal(BleScanFailureReason.BluetoothDisabledByPolicy, accessDeniedEx.Reason);

        // Transient adapter probe errors should not hard-block a legacy BLE scan attempt.
        Pro2BleTransport.EnsureAdapterReadyForScan(new BleAdapterStatus(false, false, false, false, null, "transient", ProbeFailed: true));

        // Bluetooth 4.x adapter (no Extended Advertising) with RadioOn=true or unknown must pass.
        Pro2BleTransport.EnsureAdapterReadyForScan(new BleAdapterStatus(true, true, true, false, true, "bt4-on"));
        Pro2BleTransport.EnsureAdapterReadyForScan(new BleAdapterStatus(true, true, true, false, null, "bt4-unknown"));
        Pro2BleTransport.EnsureAdapterReadyForScan(new BleAdapterStatus(true, true, true, true, true, "bt5-on"));
    }

    [Theory]
    [InlineData(BluetoothError.NotSupported, true)]
    [InlineData(BluetoothError.TransportNotSupported, true)]
    [InlineData(BluetoothError.OtherError, true)]
    [InlineData(BluetoothError.RadioNotAvailable, false)]
    [InlineData(BluetoothError.DisabledByUser, false)]
    [InlineData(BluetoothError.DisabledByPolicy, false)]
    [InlineData(BluetoothError.Success, false)]
    public void BleTransport_ShouldFallbackFromExtendedAdvertising_MatchesTransientAndUnsupportedErrors(
        BluetoothError error,
        bool expected)
    {
        Assert.Equal(expected, Pro2BleTransport.ShouldFallbackFromExtendedAdvertising(error));
    }

    [Theory]
    [InlineData(BluetoothError.RadioNotAvailable, BleScanFailureReason.BluetoothRadioOff)]
    [InlineData(BluetoothError.DisabledByUser, BleScanFailureReason.BluetoothRadioOff)]
    [InlineData(BluetoothError.DisabledByPolicy, BleScanFailureReason.BluetoothDisabledByPolicy)]
    [InlineData(BluetoothError.ConsentRequired, BleScanFailureReason.BluetoothDisabledByPolicy)]
    [InlineData(BluetoothError.NotSupported, BleScanFailureReason.BluetoothLowEnergyUnsupported)]
    [InlineData(BluetoothError.TransportNotSupported, BleScanFailureReason.BluetoothLowEnergyUnsupported)]
    [InlineData(BluetoothError.ResourceInUse, BleScanFailureReason.BluetoothWatcherError)]
    public void BleTransport_ClassifyWatcherStoppedError_MapsNativeErrorsToDiagnosticReasons(
        BluetoothError nativeError,
        BleScanFailureReason expectedReason)
    {
        Assert.Equal(expectedReason, Pro2BleTransport.ClassifyWatcherStoppedError(nativeError));
        BleScanException ex = Pro2BleTransport.CreateWatcherStoppedException(nativeError);
        Assert.Equal(expectedReason, ex.Reason);
        Assert.Equal(nativeError, ex.NativeError);
    }

    [Fact]
    public void Pro1PhysicalChainFilter_AcceptsUsbAndBluetooth_AndRejectsVirtualSelfLoopNodes()
    {
        Assert.True(Pro1HidTransport.IsPhysicalPro1Chain([
            @"HID\VID_057E&PID_2009\7&1234",
            @"USB\VID_057E&PID_2009\000000000001",
            @"USB\ROOT_HUB30\4&1234"
        ], out Pro1ConnectionBus usbBus));
        Assert.Equal(Pro1ConnectionBus.Usb, usbBus);

        Assert.True(Pro1HidTransport.IsPhysicalPro1Chain([
            @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\8&1234",
            @"BTHENUM\DEV_98B6E9112233\7&5678"
        ], out Pro1ConnectionBus btBus));
        Assert.Equal(Pro1ConnectionBus.Bluetooth, btBus);

        // Bluetooth controller paired through a USB Bluetooth dongle must still classify as Bluetooth (not USB)
        Assert.True(Pro1HidTransport.IsPhysicalPro1Chain([
            @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\8&1234",
            @"BTHENUM\DEV_98B6E9112233\7&5678",
            @"USB\VID_8087&PID_0029\5&1234",
            @"USB\ROOT_HUB30\4&1234"
        ], out Pro1ConnectionBus btViaUsbDongleBus));
        Assert.Equal(Pro1ConnectionBus.Bluetooth, btViaUsbDongleBus);

        // Must strictly reject our own virtual usbip-win2 Switch Pro 1 node & third-party virtual bus drivers
        Assert.False(Pro1HidTransport.IsPhysicalPro1Chain([
            @"HID\VID_057E&PID_2009\3&1234",
            @"USB\VID_057E&PID_2009\000000000001",
            @"ROOT\USB\0000"
        ], out _));

        Assert.False(Pro1HidTransport.IsPhysicalPro1Chain([
            @"HID\VID_057E&PID_2009\7&1234",
            @"USBIP_WIN2\UDE\1",
            @"USB\ROOT_HUB30\4&1234"
        ], out _));

        Assert.False(Pro1HidTransport.IsPhysicalPro1Chain([
            @"HID\VID_057E&PID_2009\7&1234",
            @"ROOT\SYSTEM\0001"
        ], out _));

        Assert.False(Pro1HidTransport.IsPhysicalPro1Chain([
            @"HID\VID_057E&PID_2009\7&1234",
            @"VIGEM\XUSB\0001"
        ], out _));

        Assert.False(Pro1HidTransport.IsPhysicalPro1Chain([
            @"HID\VID_057E&PID_2009\7&1234",
            @"NEFARIUS\VIRTUALBUS\0001"
        ], out _));

        Assert.False(Pro1HidTransport.IsPhysicalPro1Chain([
            @"HID\VID_057E&PID_2009\7&1234",
            @"SWD\VIRTUAL\0001"
        ], out _));
    }

    [Fact]
    public void BridgeControllerService_ResolveEffectiveOutputProfile_ProtectsPro1FromAccidentalSelfLoop()
    {
        Assert.Equal(
            VirtualOutputProfile.Xbox360,
            BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.Switch1Pro, VirtualOutputProfile.SwitchPro1, allowPro1ToPro1: false));
        Assert.Equal(
            VirtualOutputProfile.SwitchPro1,
            BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.Switch1Pro, VirtualOutputProfile.SwitchPro1, allowPro1ToPro1: true));
        Assert.Equal(
            VirtualOutputProfile.SwitchPro1,
            BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.Switch2Pro, VirtualOutputProfile.SwitchPro1));
        Assert.Equal(
            VirtualOutputProfile.Xbox360,
            BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.Switch2Pro, VirtualOutputProfile.Xbox360));
    }

    [Fact]
    public void SettingsStore_PreservesV04Fields_AndFallsBackSafelyOnLegacyOrCorruptEnums()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"gpd-v04-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "settings.json");

            // 1. Round-trip v0.4 fields
            var v04 = new BridgeSettings
            {
                OutputProfile = VirtualOutputProfile.Xbox360,
                FaceButtonLayout = FaceButtonLayout.LiteralNintendo,
                AntiCheatAutoPause = false
            };
            BridgeSettingsStore.Save(v04, file);
            BridgeSettings loaded = BridgeSettingsStore.Load(file);
            Assert.Equal(VirtualOutputProfile.Xbox360, loaded.OutputProfile);
            Assert.Equal(FaceButtonLayout.LiteralNintendo, loaded.FaceButtonLayout);
            Assert.False(loaded.AntiCheatAutoPause);

            // 2. Pure v0.3.2 legacy JSON with all v0.4.0 fields completely omitted
            File.WriteAllText(file, """
                {
                  "ConnectionMode": "Ble",
                  "StickDeadzonePercent": 5.0,
                  "RumbleGain": 1.2
                }
                """);
            BridgeSettings omitted = BridgeSettingsStore.Load(file);
            Assert.Equal(ConnectionModePreference.Ble, omitted.ConnectionMode);
            Assert.Equal(VirtualOutputProfile.SwitchPro1, omitted.OutputProfile);
            Assert.Equal(FaceButtonLayout.PositionalXbox, omitted.FaceButtonLayout);
            Assert.True(omitted.AntiCheatAutoPause);
            Assert.Equal(5.0, omitted.StickDeadzonePercent);
            Assert.Equal(1.2, omitted.RumbleGain);

            // 3. Corrupt enum values fallback cleanly without resetting other fields
            File.WriteAllText(file, """
                {
                  "ConnectionMode": "Auto",
                  "OutputProfile": "UnknownDevice",
                  "FaceButtonLayout": "InvalidLayout",
                  "StickDeadzonePercent": 6.0
                }
                """);
            BridgeSettings legacy = BridgeSettingsStore.Load(file);
            Assert.Equal(VirtualOutputProfile.SwitchPro1, legacy.OutputProfile);
            Assert.Equal(FaceButtonLayout.PositionalXbox, legacy.FaceButtonLayout);
            Assert.True(legacy.AntiCheatAutoPause);
            Assert.Equal(6.0, legacy.StickDeadzonePercent);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EnvironmentGuard_DetectsConflictingAppsAndStrictAntiCheatGames()
    {
        IReadOnlyList<string> conflicts = EnvironmentGuard.FindConflictingInputApps(["explorer", "steam.exe", "Ryujinx", "notepad"]);
        Assert.Equal(["Steam", "Ryujinx"], conflicts);

        Assert.Empty(EnvironmentGuard.FindConflictingInputApps(["explorer", "chrome", "GamepadlyDesktop"]));

        Assert.Equal("VALORANT", EnvironmentGuard.FindStrictAntiCheatGame(["vgc", "VALORANT-Win64-Shipping.exe"]));
        Assert.Null(EnvironmentGuard.FindStrictAntiCheatGame(["vgc", "explorer", "steam"]));
    }

    [Fact]
    public void DriverInstaller_SilentArgs_SuppressUnwantedDesktopShortcut()
    {
        Assert.Contains("/VERYSILENT", UsbipDriverInstaller.SilentInstallArguments);
        Assert.Contains("/NORESTART", UsbipDriverInstaller.SilentInstallArguments);
        Assert.Contains("!desktopicon", UsbipDriverInstaller.SilentInstallArguments);
    }

    [Fact]
    public void DeploymentManager_SharedDropFolders_IgnoreGenericPortableMarkersUnlessExplicit()
    {
        string tempRoot = Path.GetTempPath();
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        Assert.True(AppDeploymentManager.IsSharedDropDirectory(tempRoot));
        if (!string.IsNullOrEmpty(desktop))
        {
            Assert.True(AppDeploymentManager.IsSharedDropDirectory(desktop));
        }
        Assert.True(AppDeploymentManager.IsSharedDropDirectory(downloads));
        Assert.False(AppDeploymentManager.IsSharedDropDirectory(Path.Combine(downloads, "GamepadlyPortable")));

        string tempFakeExe = Path.Combine(tempRoot, "GamepadlyDesktop.exe");
        Assert.True(AppDeploymentManager.IsPortableMode(tempFakeExe, ["--portable"]));

        string dedicatedDir = Path.Combine(tempRoot, $"gpd-portable-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dedicatedDir);
        try
        {
            Assert.False(AppDeploymentManager.IsSharedDropDirectory(dedicatedDir));
            Assert.False(AppDeploymentManager.HasPortableMarkerInDirectory(dedicatedDir));

            // Generic portable/settings.json are honored in dedicated directories,
            // but ignored in shared drop directories unless app-specific marker is present.
            File.WriteAllText(Path.Combine(dedicatedDir, AppDeploymentManager.LegacyPortableMarkerFileName), string.Empty);
            File.WriteAllText(Path.Combine(dedicatedDir, "settings.json"), "{}");
            Assert.True(AppDeploymentManager.HasPortableMarkerInDirectory(dedicatedDir, isSharedDropDirectory: false));
            Assert.False(AppDeploymentManager.HasPortableMarkerInDirectory(dedicatedDir, isSharedDropDirectory: true));

            string appMarker = Path.Combine(dedicatedDir, AppDeploymentManager.PortableMarkerFileName);
            File.WriteAllText(appMarker, string.Empty);
            Assert.True(AppDeploymentManager.HasPortableMarkerInDirectory(dedicatedDir, isSharedDropDirectory: true));
            Assert.Equal(Path.Combine(dedicatedDir, "settings.json"), BridgeSettingsStore.ResolveDefaultFilePath(dedicatedDir));
        }
        finally
        {
            Directory.Delete(dedicatedDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("0.3.2", "0.4.0", true)]
    [InlineData("0.4.0", "0.4.0", true)]
    [InlineData("0.4.0", "0.3.2", false)]
    [InlineData("0.4.0", "", false)]
    [InlineData("0.4.0", "0.4.0-dev", false)]
    public void DeploymentManager_ShouldPreferInstalledCopy_ReusesSameOrNewerInstalledVersionOnly(
        string currentVersion,
        string installedVersion,
        bool expected)
    {
        Assert.Equal(expected, AppDeploymentManager.ShouldPreferInstalledCopy(currentVersion, installedVersion));
    }

    [Theory]
    [InlineData("0.4.0-dev", "0.4.0.0", "")]
    [InlineData("0.4.0-beta.1+abc123", "0.4.0.0", "")]
    [InlineData("0.4.0+abc123", "0.4.0.0", "0.4.0")]
    [InlineData("", "0.3.2.0", "0.3.2")]
    public void DeploymentManager_SelectStableFileVersion_RejectsPrereleaseProductVersion(
        string productVersion,
        string fileVersion,
        string expected)
    {
        Assert.Equal(expected, AppDeploymentManager.SelectStableFileVersion(productVersion, fileVersion));
    }

    [Fact]
    public void DeploymentManager_EnsureStartMenuShortcut_WritesAppUserModelId()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"gpd-lnk-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string fakeExe = Path.Combine(dir, "GamepadlyDesktop.exe");
            File.WriteAllText(fakeExe, "MZ");
            string lnkPath = Path.Combine(dir, "Gamepadly Desktop.lnk");

            AppDeploymentManager.EnsureStartMenuShortcut(fakeExe, lnkPath, AppDeploymentManager.AppUserModelId);

            Assert.True(File.Exists(lnkPath));
            Assert.Equal(AppDeploymentManager.AppUserModelId, AppDeploymentManager.TryReadShortcutAppUserModelId(lnkPath));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DeploymentManager_TryMigrateMisfiledSharedFolderSettings_MigratesGamepadlyOnlyAndNeverOverwrites()
    {
        string root = Path.Combine(Path.GetTempPath(), $"gpd-migrate-{Guid.NewGuid():N}");
        string fakeDownloads = Path.Combine(root, "fake-downloads");
        string targetSettings = Path.Combine(root, "canonical", "settings.json");
        Directory.CreateDirectory(fakeDownloads);
        try
        {
            string sourceFile = Path.Combine(fakeDownloads, "settings.json");

            // 1. Unrelated app settings.json (e.g., VS Code) must never be migrated.
            File.WriteAllText(sourceFile, """{"editor.fontSize": 14, "language": "zh-CN"}""");
            Assert.False(AppDeploymentManager.LooksLikeGamepadlySettingsJson(File.ReadAllText(sourceFile)));
            Assert.False(AppDeploymentManager.TryMigrateMisfiledSharedFolderSettings(
                fakeDownloads, targetSettings, assumeSharedDropDirectory: true));
            Assert.False(File.Exists(targetSettings));

            // 2. BOM-prefixed Gamepadly JSON is recognized cleanly.
            Assert.True(AppDeploymentManager.LooksLikeGamepadlySettingsJson("\uFEFF{\"UsbipTcpPort\":3240}"));

            // 3. Non-shared directory does not migrate unless explicitly assumed shared.
            File.WriteAllText(sourceFile, """{"Language":"ja","StickDeadzonePercent":7,"UsbipTcpPort":3240}""");
            Assert.True(AppDeploymentManager.LooksLikeGamepadlySettingsJson(File.ReadAllText(sourceFile)));
            Assert.False(AppDeploymentManager.TryMigrateMisfiledSharedFolderSettings(
                fakeDownloads, targetSettings, assumeSharedDropDirectory: false));
            Assert.False(File.Exists(targetSettings));

            // 4. Genuine Gamepadly settings.json in a shared drop folder migrates cleanly without deleting original.
            Assert.True(AppDeploymentManager.TryMigrateMisfiledSharedFolderSettings(
                fakeDownloads, targetSettings, assumeSharedDropDirectory: true));
            Assert.True(File.Exists(targetSettings));
            Assert.True(File.Exists(sourceFile));
            BridgeSettings migrated = BridgeSettingsStore.Load(targetSettings);
            Assert.Equal("ja", migrated.Language);
            Assert.Equal(7.0, migrated.StickDeadzonePercent);

            // 5. Existing canonical settings.json must never be overwritten.
            File.WriteAllText(sourceFile, """{"Language":"de","StickDeadzonePercent":12,"UsbipTcpPort":3240}""");
            Assert.False(AppDeploymentManager.TryMigrateMisfiledSharedFolderSettings(
                fakeDownloads, targetSettings, assumeSharedDropDirectory: true));
            Assert.Equal("ja", BridgeSettingsStore.Load(targetSettings).Language);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Pro1HidTransport_DevExternalUsbipOptIn_AllowsExternalSimButAlwaysBlocksSelfAndVigem()
    {
        string[] externalSimChain =
        [
            @"HID\VID_057E&PID_2009\4&1234",
            @"USB\VID_057E&PID_2009\GSIM-SWPRO-0001",
            @"ROOT\USB\0000"
        ];
        string[] selfVirtualChain =
        [
            @"HID\VID_057E&PID_2009\4&5678",
            @"USB\VID_057E&PID_2009\000000000001",
            @"ROOT\USB\0000"
        ];
        string[] vigemChain =
        [
            @"HID\VID_057E&PID_2009\4&9999",
            @"USB\VID_057E&PID_2009\GSIM-SWPRO-0001",
            @"ROOT\NEFARIUS\VIGEMBUS\0000"
        ];
        string[] physicalUsbChain =
        [
            @"HID\VID_057E&PID_2009\7&1234",
            @"USB\VID_057E&PID_2009\000000000002",
            @"USB\ROOT_HUB30\4&1234"
        ];

        // Default strict production check rejects external USB/IP simulator.
        Assert.False(Pro1HidTransport.IsPhysicalPro1Chain(externalSimChain, out _));

        // Dev opt-in accepts external USB/IP simulator and flags IsDevVirtualUsbip = true.
        Assert.True(Pro1HidTransport.IsPhysicalPro1Chain(externalSimChain, out Pro1ConnectionBus bus, allowExternalUsbip: true, out bool isDevVirtual));
        Assert.Equal(Pro1ConnectionBus.Usb, bus);
        Assert.True(isDevVirtual);

        // Even with Dev opt-in enabled, Desktop's own virtual Switch Pro (000000000001) and ViGEm remain hard-blocked.
        Assert.False(Pro1HidTransport.IsPhysicalPro1Chain(selfVirtualChain, out _, allowExternalUsbip: true, out _));
        Assert.False(Pro1HidTransport.IsPhysicalPro1Chain(vigemChain, out _, allowExternalUsbip: true, out _));

        // Real physical USB remains IsDevVirtualUsbip = false.
        Assert.True(Pro1HidTransport.IsPhysicalPro1Chain(physicalUsbChain, out Pro1ConnectionBus physBus, allowExternalUsbip: true, out bool physDevVirtual));
        Assert.Equal(Pro1ConnectionBus.Usb, physBus);
        Assert.False(physDevVirtual);
    }

    [Fact]
    public async Task BridgeControllerService_SwitchOutputProfileAsync_ReturnsFalseSafelyWhenDisconnected()
    {
        await using var service = new BridgeControllerService();
        bool switched = await service.SwitchOutputProfileAsync(
            VirtualOutputProfile.SwitchPro1,
            allowPro1ToPro1: true,
            checkAntiCheat: false);

        Assert.False(switched);
        BridgeStatusSnapshot snap = service.GetSnapshot();
        Assert.Equal(BridgeLifecycleState.Disconnected, snap.Lifecycle);
        Assert.False(snap.IsDevVirtualUsbip);
    }

    [Theory]
    [InlineData(null, "Switch Pro")]
    [InlineData("", "Switch Pro")]
    [InlineData("   ", "Switch Pro")]
    [InlineData("DeviceName", "Switch Pro")]
    [InlineData("Wireless Gamepad", "Switch Pro")]
    [InlineData("  wireless gamepad  ", "Switch Pro")]
    [InlineData("HID-compliant game controller", "Switch Pro")]
    [InlineData("USB Input Device", "Switch Pro")]
    [InlineData("Pro Controller", "Pro Controller")]
    [InlineData("  Pro Controller\0\0", "Pro Controller")]
    [InlineData("8BitDo Ultimate", "8BitDo Ultimate")]
    public void Pro1HidTransport_NormalizeProductName_ReplacesGenericHidNamesAndPreservesRealNames(
        string? rawName,
        string expected)
    {
        Assert.Equal(expected, Pro1HidTransport.NormalizeProductName(rawName));
    }

    [Theory]
    [InlineData("Pro Controller", "Bluetooth#Bluetooth00:11:22:33:44:55-98:b6:e9:11:22:33", false, true, true)]
    [InlineData("pro controller", "Bluetooth#Bluetooth00:11:22:33:44:55-98:b6:e9:11:22:33", false, true, true)]
    [InlineData("Nintendo Switch Pro", "Bluetooth#Bluetooth00:11:22:33:44:55-aa:bb:cc:dd:ee:ff", false, true, true)]
    [InlineData("", "BTHENUM\\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\\8&1234", false, true, true)]
    [InlineData(null, "HID\\VID_057E&PID_2009\\7&1234", false, true, true)]
    [InlineData("Pro Controller", "Bluetooth#Bluetooth00:11:22:33:44:55-98:b6:e9:11:22:33", true, true, false)]
    [InlineData("Pro Controller", "Bluetooth#Bluetooth00:11:22:33:44:55-98:b6:e9:11:22:33", false, false, false)]
    [InlineData("Switch 2 Pro", "Bluetooth#Bluetooth00:11:22:33:44:55-98:b6:e9:11:22:33", false, true, false)]
    [InlineData("Xbox Wireless Controller", "Bluetooth#Bluetooth00:11:22:33:44:55-98:b6:e9:11:22:33", false, true, false)]
    public void Pro1BluetoothDiscovery_IsSwitchPro1ClassicCandidate_MatchesUnpairedPro1Only(
        string? name,
        string? deviceId,
        bool isPaired,
        bool canPair,
        bool expected)
    {
        Assert.Equal(expected, Pro1BluetoothDiscovery.IsSwitchPro1ClassicCandidate(name, deviceId, isPaired, canPair));
    }

    [Fact]
    public void Pro1BluetoothDiscovery_MacNormalizationAndHidMatching_HandlesColonHyphenAndCompactFormats()
    {
        Assert.Equal("98:B6:E9:11:22:33", Pro1BluetoothDiscovery.NormalizeMacAddress("98b6e9112233"));
        Assert.Equal("98:B6:E9:11:22:33", Pro1BluetoothDiscovery.NormalizeMacAddress("98-b6-e9-11-22-33"));
        Assert.Equal("98:B6:E9:11:22:33", Pro1BluetoothDiscovery.NormalizeMacAddress(" 98:B6:E9:11:22:33 "));

        var btDevice = new PhysicalPro1Device(
            HidPath: @"\\?\hid#{00001124-0000-1000-8000-00805f9b34fb}_vid&0002057e_pid&2009#8&1234",
            InstanceId: @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\8&1234",
            PhysicalParentId: @"BTHENUM\DEV_98B6E9112233\7&5678",
            Bus: Pro1ConnectionBus.Bluetooth,
            InputReportLength: 49,
            OutputReportLength: 49,
            ProductName: "Switch Pro");

        Assert.True(Pro1BluetoothDiscovery.MatchesHidDeviceMac(btDevice, "98:B6:E9:11:22:33"));
        Assert.True(Pro1BluetoothDiscovery.MatchesHidDeviceMac(btDevice, "98-b6-e9-11-22-33"));
        Assert.False(Pro1BluetoothDiscovery.MatchesHidDeviceMac(btDevice, "AA:BB:CC:DD:EE:FF"));
        Assert.False(Pro1BluetoothDiscovery.MatchesHidDeviceMac(btDevice, ""));
    }

    [Theory]
    [InlineData("0", "0", 0)]
    [InlineData("1", "1", 1)]
    [InlineData("  0  ", "  0  ", 0)]
    [InlineData("", "succesfully attached to port 0", 0)]
    [InlineData("", "attached to port 3", 3)]
    [InlineData("-1", "-1", null)]
    [InlineData("", "", null)]
    public void UsbipWin2Client_ParseAttachedVhciPort_AcceptsPortZeroAndPositivePorts(
        string stdOut,
        string combined,
        int? expected)
    {
        Assert.Equal(expected, UsbipWin2Client.ParseAttachedVhciPort(stdOut, combined));
    }

    [Fact]
    public async Task BridgeControllerService_StartLocalServerWithFallbackAsync_UsesEphemeralPortWhenPreferredIsOccupied()
    {
        using var blocker = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        blocker.Start();
        int occupiedPort = ((System.Net.IPEndPoint)blocker.LocalEndpoint).Port;

        using var virtualDev = new Gamepadly.Desktop.Core.VirtualPro1.VirtualSwitchPro1Device(busId: "1-1");
        var logs = new List<string>();
        var (server, boundPort) = await BridgeControllerService.StartLocalServerWithFallbackAsync(
            virtualDev,
            occupiedPort,
            logs.Add);
        try
        {
            Assert.True(boundPort > 0);
            Assert.NotEqual(occupiedPort, boundPort);
            Assert.Equal(boundPort, server.Port);
            Assert.Contains(logs, l => l.Contains("already in use", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await server.DisposeAsync();
        }
    }
}
