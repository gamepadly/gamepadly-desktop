using System.Security.Cryptography;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Platform.Driver;
using Gamepadly.Desktop.Platform.Runtime;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Platform.Transport;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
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

    [Theory]
    [InlineData(0, true, true, DriverInstallOutcome.InstalledReady)]
    [InlineData(3010, true, true, DriverInstallOutcome.RebootRequired)]
    [InlineData(0, true, false, DriverInstallOutcome.Failed)]
    [InlineData(0, false, true, DriverInstallOutcome.Failed)]
    [InlineData(3010, true, false, DriverInstallOutcome.Failed)]
    [InlineData(3010, false, false, DriverInstallOutcome.Failed)]
    [InlineData(1603, true, true, DriverInstallOutcome.Failed)]
    [InlineData(2, false, false, DriverInstallOutcome.Failed)]
    public void DriverInstaller_RequiresCliAndControllerEvenOnSuccess(
        int code, bool cli, bool controller, DriverInstallOutcome expected)
    {
        DriverInstallResult result = UsbipDriverInstaller.VerifyInstallation(code, cli, controller);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(code, result.ExitCode);
        if (expected == DriverInstallOutcome.Failed)
        {
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        }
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
                CButtonTarget = BackButtonTarget.R3,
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
            Assert.Equal(BackButtonTarget.R3, loaded.CButtonTarget);
            Assert.Equal(new BackButtonMapping(BackButtonTarget.L3, BackButtonTarget.B, BackButtonTarget.R3), loaded.GetBackButtonMapping());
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
            Assert.Equal(BackButtonTarget.None, legacy.CButtonTarget);
            Assert.False(legacy.CheckUpdatesOnLaunch);
            Assert.Equal("0.1.5", legacy.LastNotifiedUpdateVersion);

            File.WriteAllText(portablePath, """{"GripLeftTarget":"A","GripRightTarget":"B","CButtonTarget":"invalid"}""");
            Assert.Equal(new BackButtonMapping(BackButtonTarget.A, BackButtonTarget.B),
                BridgeSettingsStore.Load(portablePath).GetBackButtonMapping());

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
    public void BridgeControllerService_ResolveEffectiveOutputProfile_HonorsSwitchProByDefaultAndBlocksDevVirtualLoop()
    {
        Assert.Equal(
            VirtualOutputProfile.SwitchPro1,
            BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.Switch1Pro, VirtualOutputProfile.SwitchPro1));
        Assert.Equal(
            VirtualOutputProfile.Xbox360,
            BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.Switch1Pro, VirtualOutputProfile.Xbox360));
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
    public void Switch2ProOutput_DefaultsToNativeAndRemembersAllThreeChoicesSeparately()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"OutputProfile":"SwitchPro1","CButtonTarget":"R3"}""");
            var settings = BridgeSettingsStore.Load(path);
            Assert.Equal(VirtualOutputProfile.Switch2Pro, settings.GetOutputProfile(ControllerKind.Switch2Pro));
            foreach (var profile in new[] { VirtualOutputProfile.Switch2Pro, VirtualOutputProfile.SwitchPro1, VirtualOutputProfile.Xbox360 })
            {
                settings = settings.WithOutputProfile(ControllerKind.Switch2Pro, profile);
                BridgeSettingsStore.Save(settings, path);
                var restored = BridgeSettingsStore.Load(path);
                Assert.Equal(profile, restored.GetOutputProfile(ControllerKind.Switch2Pro));
                Assert.Equal(profile, BridgeControllerService.ResolveEffectiveOutputProfile(ControllerKind.Switch2Pro, profile));
                Assert.Equal(BackButtonTarget.R3, restored.CButtonTarget);
                Assert.Equal(VirtualOutputProfile.SwitchPro1, restored.GetOutputProfile(ControllerKind.Switch1Pro));
                Assert.Equal(VirtualOutputProfile.JoyCon2, restored.GetOutputProfile(ControllerKind.JoyCon2Pair));
            }
            File.WriteAllText(path, """{"OutputProfile":"Xbox360"}""");
            var xbox = BridgeSettingsStore.Load(path);
            Assert.Equal(VirtualOutputProfile.Xbox360, xbox.GetOutputProfile(ControllerKind.Switch2Pro));
            BridgeSettingsStore.Save(xbox.WithOutputProfile(ControllerKind.Switch2Pro, VirtualOutputProfile.Switch2Pro), path);
            var native = BridgeSettingsStore.Load(path);
            Assert.Equal(VirtualOutputProfile.Switch2Pro, native.GetOutputProfile(ControllerKind.Switch2Pro));
            Assert.Equal(VirtualOutputProfile.Xbox360, native.GetOutputProfile(ControllerKind.Switch1Pro));
            Assert.Equal(VirtualOutputProfile.SwitchPro1, BridgeControllerService.ResolveEffectiveOutputProfile(
                ControllerKind.Switch1Pro, VirtualOutputProfile.Switch2Pro));
            Assert.Equal(VirtualOutputProfile.Xbox360, BridgeControllerService.ResolveEffectiveOutputProfile(
                ControllerKind.Switch1Pro, VirtualOutputProfile.Switch2Pro, allowPro1ToPro1: false));
        }
        finally { File.Delete(path); }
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
        Assert.Contains("/RESTARTEXITCODE=3010", UsbipDriverInstaller.SilentInstallArguments);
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
    public void Pro1BluetoothDiscovery_IsPairedPro1LiveInquiryCandidate_MatchesActiveSyncAndRejectsStalePairedGhosts()
    {
        DateTimeOffset scanStartUtc = new(2026, 12, 28, 14, 15, 00, TimeSpan.Zero);
        DateTimeOffset nowUtc = new(2026, 12, 28, 14, 15, 04, TimeSpan.Zero);
        TimeSpan utcPlus8 = TimeSpan.FromHours(8);

        // 1. Live UTC stLastSeen advancing strictly past pre-scan baseline -> accept
        Assert.True(Pro1BluetoothDiscovery.IsPairedPro1LiveInquiryCandidate(
            name: "Pro Controller",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: new DateTime(2026, 12, 28, 14, 15, 03),
            baselineLastSeenRaw: new DateTime(2026, 12, 28, 14, 14, 58),
            scanStartUtc,
            nowUtc,
            utcPlus8));

        // 2. Live local wall-clock stLastSeen (Windows bthprops UTC+8 quirk) advancing past baseline -> accept
        Assert.True(Pro1BluetoothDiscovery.IsPairedPro1LiveInquiryCandidate(
            name: "Pro Controller",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: new DateTime(2026, 12, 28, 22, 15, 03),
            baselineLastSeenRaw: new DateTime(2026, 12, 28, 22, 14, 58),
            scanStartUtc,
            nowUtc,
            utcPlus8));

        // 3. Recent disconnect 2s before scan (baseline == lastSeen) -> MUST reject (prevents false-positive unpair!)
        Assert.False(Pro1BluetoothDiscovery.IsPairedPro1LiveInquiryCandidate(
            name: "Pro Controller",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: new DateTime(2026, 12, 28, 22, 14, 58),
            baselineLastSeenRaw: new DateTime(2026, 12, 28, 22, 14, 58),
            scanStartUtc,
            nowUtc,
            utcPlus8));

        // 4. Timezone aliasing: local stLastSeen from exactly 8 hours ago matches scanStartUtc numerically,
        //    but did NOT advance past pre-scan baseline -> MUST reject!
        Assert.False(Pro1BluetoothDiscovery.IsPairedPro1LiveInquiryCandidate(
            name: "Pro Controller",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: new DateTime(2026, 12, 28, 14, 15, 00),
            baselineLastSeenRaw: new DateTime(2026, 12, 28, 14, 15, 00),
            scanStartUtc,
            nowUtc,
            utcPlus8));

        // 5. Sleeping paired Pro Controller with stale LastSeen -> MUST reject even without baseline
        Assert.False(Pro1BluetoothDiscovery.IsPairedPro1LiveInquiryCandidate(
            name: "Pro Controller",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: new DateTime(2026, 12, 28, 22, 13, 00),
            baselineLastSeenRaw: null,
            scanStartUtc,
            nowUtc,
            utcPlus8));
        Assert.False(Pro1BluetoothDiscovery.IsPairedPro1LiveInquiryCandidate(
            name: "Pro Controller",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: new DateTime(2026, 12, 15, 22, 48, 39),
            baselineLastSeenRaw: null,
            scanStartUtc,
            nowUtc,
            utcPlus8));

        // 6. Already connected or non-Switch-Pro device -> MUST reject
        Assert.False(Pro1BluetoothDiscovery.IsPairedPro1LiveInquiryCandidate(
            name: "Pro Controller",
            isAuthenticated: true,
            isConnected: true,
            lastSeenRaw: new DateTime(2026, 12, 28, 22, 15, 03),
            baselineLastSeenRaw: new DateTime(2026, 12, 28, 22, 14, 00),
            scanStartUtc,
            nowUtc,
            utcPlus8));
        Assert.False(Pro1BluetoothDiscovery.IsPairedPro1LiveInquiryCandidate(
            name: "iPhone 17",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: new DateTime(2026, 12, 28, 22, 15, 03),
            baselineLastSeenRaw: new DateTime(2026, 12, 28, 22, 14, 00),
            scanStartUtc,
            nowUtc,
            utcPlus8));

        // 7. WinRT AEP paired LastSeen advancement guard
        DateTimeOffset aepBase = new(2026, 12, 28, 14, 14, 59, TimeSpan.Zero);
        Assert.False(Pro1BluetoothDiscovery.IsLivePairedAepLastSeen(aepBase, aepBase, scanStartUtc, nowUtc, utcPlus8));
        Assert.True(Pro1BluetoothDiscovery.IsLivePairedAepLastSeen(
            new DateTimeOffset(2026, 12, 28, 14, 15, 02, TimeSpan.Zero), aepBase, scanStartUtc, nowUtc, utcPlus8));

        // 8. Verify Win32 BLUETOOTH_DEVICE_SEARCH_PARAMS / BLUETOOTH_DEVICE_INFO marshaled sizes on x64
        Assert.Equal(IntPtr.Size == 8 ? 40 : 32, System.Runtime.InteropServices.Marshal.SizeOf<Pro1BluetoothDiscovery.Win32BtNative.BluetoothDeviceSearchParams>());
        Assert.Equal(560, System.Runtime.InteropServices.Marshal.SizeOf<Pro1BluetoothDiscovery.Win32BtNative.BluetoothDeviceInfo>());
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

        var serialMatchedBtDevice = btDevice with
        {
            PhysicalParentId = @"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\8&1234",
            BluetoothAddress = "98:B6:E9:11:22:33"
        };
        Assert.True(Pro1BluetoothDiscovery.MatchesHidDeviceMac(serialMatchedBtDevice, "98:B6:E9:11:22:33"));
    }

    [Fact]
    public void Pro1HidTransport_TryExtractBluetoothAddress_ParsesClassicBleAndSerialWhileIgnoringGuidsAndSentinels()
    {
        // Classic Bluetooth DEV_<MAC> ancestor
        Assert.True(Pro1HidTransport.TryExtractBluetoothAddress([
            @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\8&1234",
            @"BTHENUM\DEV_98B6E9123456\7&5678"
        ], serialNumber: null, out ulong devMac));
        Assert.Equal(0x000098B6E9123456UL, devMac);
        Assert.Equal("98:B6:E9:12:34:56", Pro1HidTransport.FormatBluetoothAddress(devMac));

        // Verify Windows BTH_ADDR little-endian memory layout for IOCTL_BTH_DISCONNECT_DEVICE (0x0041000C)
        Assert.Equal(0x0041000Cu, Pro1HidTransport.IoctlBthDisconnectDevice);
        byte[] bthAddrBytes = BitConverter.GetBytes(devMac);
        Assert.Equal([0x56, 0x34, 0x12, 0xE9, 0xB6, 0x98, 0x00, 0x00], bthAddrBytes);

        // Classic Bluetooth service channel instance (&<MAC>_C00000000) containing Bluetooth Base UUID in GUID
        Assert.True(Pro1HidTransport.TryExtractBluetoothAddress([
            @"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\7&1A2B3C4D&0&98B6E9AABBCC_C00000000"
        ], serialNumber: null, out ulong serviceMac));
        Assert.Equal(0x000098B6E9AABBCCUL, serviceMac);

        // Classic Bluetooth BLUETOOTHDEVICE_<MAC>
        Assert.True(Pro1HidTransport.TryExtractBluetoothAddress([
            @"BTHENUM\DEV_OTHER\7&1A2B3C4D&0&BLUETOOTHDEVICE_AABBCCDDEEFF"
        ], serialNumber: null, out ulong bthDevMac));
        Assert.Equal(0x0000AABBCCDDEEFFUL, bthDevMac);

        // BLE HOGP BTHLEDEVICE node with trailing _<MAC> before instance slash
        Assert.True(Pro1HidTransport.TryExtractBluetoothAddress([
            @"BTHLEDEVICE\{00001812-0000-1000-8000-00805F9B34FB}_DEV_VID&02057E_PID&2009_REV&0001_112233445566\8&1234567&0&0012"
        ], serialNumber: null, out ulong bleNodeMac));
        Assert.Equal(0x0000112233445566UL, bleNodeMac);

        // Fallback to HidD_GetSerialNumberString when PnP IDs omit the MAC
        Assert.True(Pro1HidTransport.TryExtractBluetoothAddress([
            @"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\8&1234"
        ], serialNumber: "98:b6:e9:de:ad:be\0\0", out ulong serialMac));
        Assert.Equal(0x000098B6E9DEADBEUL, serialMac);

        // Must NEVER mistake Bluetooth Base UUID node (00805F9B34FB) or USB/sentinel serials for a MAC
        Assert.False(Pro1HidTransport.TryExtractBluetoothAddress([
            @"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\8&1234"
        ], serialNumber: null, out _));
        Assert.False(Pro1HidTransport.TryExtractBluetoothAddress([
            @"USB\VID_057E&PID_2009\000000000001"
        ], serialNumber: "000000000001", out _));
        Assert.False(Pro1HidTransport.TryExtractBluetoothAddress([], serialNumber: "00:00:00:00:00:00", out _));
        Assert.False(Pro1HidTransport.TryExtractBluetoothAddress([], serialNumber: "FF:FF:FF:FF:FF:FF", out _));
        Assert.False(Pro1HidTransport.TryExtractBluetoothAddress([], serialNumber: "00:80:5F:9B:34:FB", out _));
    }

    [Fact]
    public async Task Pro1HidTransport_ExecuteDisconnectSequence_DisconnectsBluetoothInStrictOrderAndSkipsUsbOrAlreadyDropped()
    {
        // 1. Active Bluetooth disconnect: stop-rumble (0x10) -> HCI sleep (0x01/0x06/0x00) -> close handles -> radio IOCTL
        var btEvents = new List<string>();
        var btReports = new List<byte[]>();
        ulong? disconnectedAddr = null;
        byte pkt = 0;

        await Pro1HidTransport.ExecuteDisconnectSequenceAsync(
            bus: Pro1ConnectionBus.Bluetooth,
            wasConnected: true,
            disconnectBluetoothOnDispose: true,
            outputReportLen: 49,
            nextPacketNum: () => (byte)(++pkt & 0x0F),
            writeReportAsync: (report, _) =>
            {
                btReports.Add(report);
                btEvents.Add($"write:0x{report[0]:X2}");
                return Task.CompletedTask;
            },
            closeWriterAndReaderAsync: () =>
            {
                btEvents.Add("close-handles");
                return Task.CompletedTask;
            },
            readLoopTask: Task.CompletedTask,
            bluetoothAddress: 0x000098B6E9123456UL,
            disconnectRadioLink: (addr, _) =>
            {
                disconnectedAddr = addr;
                btEvents.Add($"ioctl:0x{addr:X12}");
                return true;
            },
            log: _ => { },
            hciSettleDelayMs: 0);

        Assert.Equal(["write:0x10", "write:0x01", "close-handles", "ioctl:0x98B6E9123456"], btEvents);
        Assert.Equal(2, btReports.Count);
        Assert.Equal(0x06, btReports[1][10]);
        Assert.Equal(0x00, btReports[1][11]);
        Assert.Equal(0x000098B6E9123456UL, disconnectedAddr);

        // 2. USB-C disconnect: stop-rumble (0x10) -> USB enable timeout (0x80 0x05), NEVER 0x06 or BT IOCTL
        var usbReports = new List<byte[]>();
        bool usbIoctlCalled = false;
        await Pro1HidTransport.ExecuteDisconnectSequenceAsync(
            bus: Pro1ConnectionBus.Usb,
            wasConnected: true,
            disconnectBluetoothOnDispose: true,
            outputReportLen: 64,
            nextPacketNum: () => 1,
            writeReportAsync: (report, _) => { usbReports.Add(report); return Task.CompletedTask; },
            closeWriterAndReaderAsync: () => Task.CompletedTask,
            readLoopTask: Task.CompletedTask,
            bluetoothAddress: 0x000098B6E9123456UL,
            disconnectRadioLink: (_, _) => { usbIoctlCalled = true; return true; },
            log: _ => { },
            hciSettleDelayMs: 0);

        Assert.Equal(2, usbReports.Count);
        Assert.Equal(0x10, usbReports[0][0]);
        Assert.Equal(0x80, usbReports[1][0]);
        Assert.Equal(0x05, usbReports[1][1]);
        Assert.False(usbIoctlCalled);

        // 3. Bluetooth link already physically dropped (wasConnected=false) -> skip 0x06 and IOCTL
        var droppedReports = new List<byte[]>();
        bool droppedIoctlCalled = false;
        await Pro1HidTransport.ExecuteDisconnectSequenceAsync(
            bus: Pro1ConnectionBus.Bluetooth,
            wasConnected: false,
            disconnectBluetoothOnDispose: true,
            outputReportLen: 49,
            nextPacketNum: () => 1,
            writeReportAsync: (report, _) => { droppedReports.Add(report); return Task.CompletedTask; },
            closeWriterAndReaderAsync: () => Task.CompletedTask,
            readLoopTask: Task.CompletedTask,
            bluetoothAddress: 0x000098B6E9123456UL,
            disconnectRadioLink: (_, _) => { droppedIoctlCalled = true; return true; },
            log: _ => { },
            hciSettleDelayMs: 0);

        Assert.Single(droppedReports);
        Assert.Equal(0x10, droppedReports[0][0]);
        Assert.False(droppedIoctlCalled);

        // 4. Aborted/failed connect teardown (disconnectBluetoothOnDispose=false) -> skip 0x06 and IOCTL
        var abortedReports = new List<byte[]>();
        bool abortedIoctlCalled = false;
        await Pro1HidTransport.ExecuteDisconnectSequenceAsync(
            bus: Pro1ConnectionBus.Bluetooth,
            wasConnected: true,
            disconnectBluetoothOnDispose: false,
            outputReportLen: 49,
            nextPacketNum: () => 1,
            writeReportAsync: (report, _) => { abortedReports.Add(report); return Task.CompletedTask; },
            closeWriterAndReaderAsync: () => Task.CompletedTask,
            readLoopTask: Task.CompletedTask,
            bluetoothAddress: 0x000098B6E9123456UL,
            disconnectRadioLink: (_, _) => { abortedIoctlCalled = true; return true; },
            log: _ => { },
            hciSettleDelayMs: 0);

        Assert.Single(abortedReports);
        Assert.Equal(0x10, abortedReports[0][0]);
        Assert.False(abortedIoctlCalled);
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

    [Fact]
    public void Pro1BluetoothDiscovery_HasLivePairedSyncUpdateEvidence_RejectsIsPresentChurnAndStaleCache()
    {
        DateTimeOffset scanStart = new(2026, 12, 28, 15, 0, 0, TimeSpan.Zero);
        DateTimeOffset now = scanStart.AddSeconds(3);
        DateTimeOffset oneDayAgo = scanStart.AddDays(-1);

        // IsPresent-only update with no delta RSSI and no delta LastSeenTime must NEVER trigger NeedsRePair
        // (even if the merged AEP still held a stale cached RSSI of -55 from earlier).
        Assert.False(Pro1BluetoothDiscovery.HasLivePairedSyncUpdateEvidence(
            updateRssiDelta: null,
            updateLastSeenDelta: null,
            baselineLastSeen: oneDayAgo,
            scanStartUtc: scanStart,
            nowUtc: now,
            localUtcOffset: TimeSpan.Zero));

        // Ghost RSSI = 0 and stale 1-day-old LastSeenTime must be rejected
        Assert.False(Pro1BluetoothDiscovery.HasLivePairedSyncUpdateEvidence(
            updateRssiDelta: 0,
            updateLastSeenDelta: oneDayAgo,
            baselineLastSeen: oneDayAgo,
            scanStartUtc: scanStart,
            nowUtc: now,
            localUtcOffset: TimeSpan.Zero));

        // Unchanged LastSeenTime matching pre-scan baseline must be rejected
        DateTimeOffset justBeforeScan = scanStart.AddMilliseconds(-500);
        Assert.False(Pro1BluetoothDiscovery.HasLivePairedSyncUpdateEvidence(
            updateRssiDelta: null,
            updateLastSeenDelta: justBeforeScan,
            baselineLastSeen: justBeforeScan,
            scanStartUtc: scanStart,
            nowUtc: now,
            localUtcOffset: TimeSpan.Zero));

        // Live negative RSSI carried in the current update delta itself IS valid proof
        Assert.True(Pro1BluetoothDiscovery.HasLivePairedSyncUpdateEvidence(
            updateRssiDelta: -58,
            updateLastSeenDelta: null,
            baselineLastSeen: oneDayAgo,
            scanStartUtc: scanStart,
            nowUtc: now,
            localUtcOffset: TimeSpan.Zero));

        // Fresh LastSeenTime strictly advancing past baseline during the scan IS valid proof
        Assert.True(Pro1BluetoothDiscovery.HasLivePairedSyncUpdateEvidence(
            updateRssiDelta: null,
            updateLastSeenDelta: scanStart.AddSeconds(2),
            baselineLastSeen: oneDayAgo,
            scanStartUtc: scanStart,
            nowUtc: now,
            localUtcOffset: TimeSpan.Zero));
    }

    [Fact]
    public async Task Pro1BluetoothDiscovery_ExecuteRePairPreflightAndUnpair_GuardsCancelHidAndAepReconnect()
    {
        var liveHid = new PhysicalPro1Device(
            HidPath: @"\\?\hid#vid_057e&pid_2009#bt",
            InstanceId: @"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\8&1&0&AABBCCDDEEFF",
            PhysicalParentId: @"BTHENUM\DEV_AABBCCDDEEFF",
            ProductName: "Pro Controller",
            Bus: Pro1ConnectionBus.Bluetooth,
            InputReportLength: 49,
            OutputReportLength: 49,
            BluetoothAddress: "AA:BB:CC:DD:EE:FF");

        // 1. Offline controller (verification returns false) -> 0 unpairs
        int unpairCalls = 0;
        var offline = await Pro1BluetoothDiscovery.ExecuteRePairPreflightAndUnpairAsync(
            "AA:BB:CC:DD:EE:FF",
            verifyStillInSyncAsync: (_, _) => Task.FromResult(false),
            findLiveBluetoothHid: () => null,
            refreshAepStatusAsync: _ => Task.FromResult((true, false)),
            unpairAsync: _ => { unpairCalls++; return Task.FromResult(DeviceUnpairingResultStatus.Unpaired); },
            log: _ => { },
            CancellationToken.None);
        Assert.Equal(RePairPreflightStatus.NotInSyncMode, offline.Status);
        Assert.Equal(0, unpairCalls);

        // 2. User cancels while sync Win32 inquiry is running and returns true -> throws OCE, 0 unpairs
        using (var cts = new CancellationTokenSource())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await Pro1BluetoothDiscovery.ExecuteRePairPreflightAndUnpairAsync(
                    "AA:BB:CC:DD:EE:FF",
                    verifyStillInSyncAsync: (_, _) =>
                    {
                        cts.Cancel();
                        return Task.FromResult(true);
                    },
                    findLiveBluetoothHid: () => null,
                    refreshAepStatusAsync: _ => Task.FromResult((true, false)),
                    unpairAsync: _ => { unpairCalls++; return Task.FromResult(DeviceUnpairingResultStatus.Unpaired); },
                    log: _ => { },
                    cts.Token));
        }
        Assert.Equal(0, unpairCalls);

        // 3. Controller reconnects over Bluetooth HID while verification is running -> 0 unpairs, returns HID device
        var hidReconnected = await Pro1BluetoothDiscovery.ExecuteRePairPreflightAndUnpairAsync(
            "AA:BB:CC:DD:EE:FF",
            verifyStillInSyncAsync: (_, _) => Task.FromResult(true),
            findLiveBluetoothHid: () => liveHid,
            refreshAepStatusAsync: _ => Task.FromResult((true, false)),
            unpairAsync: _ => { unpairCalls++; return Task.FromResult(DeviceUnpairingResultStatus.Unpaired); },
            log: _ => { },
            CancellationToken.None);
        Assert.Equal(RePairPreflightStatus.AlreadyConnectedOverHid, hidReconnected.Status);
        Assert.Same(liveHid, hidReconnected.LiveHidDevice);
        Assert.Equal(0, unpairCalls);

        // 4. Controller reconnects in Windows Bluetooth AEP (IsConnected=true) before UnpairAsync -> 0 unpairs
        var aepReconnected = await Pro1BluetoothDiscovery.ExecuteRePairPreflightAndUnpairAsync(
            "AA:BB:CC:DD:EE:FF",
            verifyStillInSyncAsync: (_, _) => Task.FromResult(true),
            findLiveBluetoothHid: () => null,
            refreshAepStatusAsync: _ => Task.FromResult((IsPaired: true, IsConnected: true)),
            unpairAsync: _ => { unpairCalls++; return Task.FromResult(DeviceUnpairingResultStatus.Unpaired); },
            log: _ => { },
            CancellationToken.None);
        Assert.Equal(RePairPreflightStatus.AlreadyConnectedOverAep, aepReconnected.Status);
        Assert.Equal(0, unpairCalls);

        // 5. Confirmed live SYNC, still paired, disconnected, no HID, not cancelled -> exactly 1 unpair
        var confirmed = await Pro1BluetoothDiscovery.ExecuteRePairPreflightAndUnpairAsync(
            "AA:BB:CC:DD:EE:FF",
            verifyStillInSyncAsync: (_, _) => Task.FromResult(true),
            findLiveBluetoothHid: () => null,
            refreshAepStatusAsync: _ => Task.FromResult((IsPaired: true, IsConnected: false)),
            unpairAsync: _ => { unpairCalls++; return Task.FromResult(DeviceUnpairingResultStatus.Unpaired); },
            log: _ => { },
            CancellationToken.None);
        Assert.Equal(RePairPreflightStatus.Unpaired, confirmed.Status);
        Assert.Equal(1, unpairCalls);
    }

    [Fact]
    public void Pro1BluetoothDiscovery_IsStrictPreUnpairLiveInquiryConfirmed_RejectsPreProbeCacheAndMissingBaseline()
    {
        DateTimeOffset probeStartUtc = new(2026, 12, 28, 15, 0, 10, TimeSpan.Zero);
        DateTimeOffset nowUtc = probeStartUtc.AddSeconds(3);
        DateTime baseline = new(2026, 12, 28, 15, 0, 0, DateTimeKind.Unspecified);

        // Missing baseline -> never allow unpair
        Assert.False(Pro1BluetoothDiscovery.IsStrictPreUnpairLiveInquiryConfirmed(
            "Pro Controller",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: probeStartUtc.AddSeconds(1).UtcDateTime,
            baselineLastSeenRaw: null,
            probeStartUtc: probeStartUtc,
            nowUtc: nowUtc,
            localUtcOffset: TimeSpan.Zero));

        // Cache update newer than baseline but 500ms BEFORE probeStartUtc -> MUST be rejected (zero backward grace)
        Assert.False(Pro1BluetoothDiscovery.IsStrictPreUnpairLiveInquiryConfirmed(
            "Pro Controller",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: probeStartUtc.AddMilliseconds(-500).UtcDateTime,
            baselineLastSeenRaw: baseline,
            probeStartUtc: probeStartUtc,
            nowUtc: nowUtc,
            localUtcOffset: TimeSpan.Zero));

        // Connected controller -> rejected even with fresh timestamp
        Assert.False(Pro1BluetoothDiscovery.IsStrictPreUnpairLiveInquiryConfirmed(
            "Pro Controller",
            isAuthenticated: true,
            isConnected: true,
            lastSeenRaw: probeStartUtc.AddSeconds(1).UtcDateTime,
            baselineLastSeenRaw: baseline,
            probeStartUtc: probeStartUtc,
            nowUtc: nowUtc,
            localUtcOffset: TimeSpan.Zero));

        // Fresh timestamp strictly after baseline AND >= probeStartUtc -> confirmed
        Assert.True(Pro1BluetoothDiscovery.IsStrictPreUnpairLiveInquiryConfirmed(
            "Pro Controller",
            isAuthenticated: true,
            isConnected: false,
            lastSeenRaw: probeStartUtc.AddSeconds(1).UtcDateTime,
            baselineLastSeenRaw: baseline,
            probeStartUtc: probeStartUtc,
            nowUtc: nowUtc,
            localUtcOffset: TimeSpan.Zero));
    }

    [Fact]
    public async Task BridgeControllerService_AntiCheatAutoPause_DoesNotSleepPhysicalBluetoothPro1()
    {
        Assert.False(BridgeControllerService.ShouldDisconnectBluetoothOnTeardown(pausedForProcess: "VALORANT"));
        Assert.True(BridgeControllerService.ShouldDisconnectBluetoothOnTeardown(pausedForProcess: null));

        var sentReports = new List<byte[]>();
        bool ioctlCalled = false;
        await Pro1HidTransport.ExecuteDisconnectSequenceAsync(
            bus: Pro1ConnectionBus.Bluetooth,
            wasConnected: true,
            disconnectBluetoothOnDispose: BridgeControllerService.ShouldDisconnectBluetoothOnTeardown("VALORANT"),
            outputReportLen: 49,
            nextPacketNum: () => 1,
            writeReportAsync: (report, _) => { sentReports.Add(report); return Task.CompletedTask; },
            closeWriterAndReaderAsync: () => Task.CompletedTask,
            readLoopTask: Task.CompletedTask,
            bluetoothAddress: 0x000098B6E9123456UL,
            disconnectRadioLink: (_, _) => { ioctlCalled = true; return true; },
            log: _ => { },
            hciSettleDelayMs: 0);

        Assert.Single(sentReports);
        Assert.Equal(0x10, sentReports[0][0]); // stop-rumble only; never 0x01/0x06 HCI sleep
        Assert.False(ioctlCalled);
    }

    [Fact]
    public async Task BridgeControllerService_WirelessScanRace_PrioritizesSwitch1ProWhenTargeted_AndDiscardsDroppedTransport()
    {
        var bleCand = new BleScanCandidate(
            Address: 0x112233445566UL,
            FormattedAddress: "11:22:33:44:55:66",
            Name: "Switch 2 Pro",
            Rssi: -45,
            HasNintendoCompanyId: true,
            Score: 120);
        var btCand = new ClassicBluetoothPro1Candidate(
            DeviceId: "Bluetooth#Pro1",
            Name: "Pro Controller",
            Address: "AA:BB:CC:DD:EE:FF",
            IsPaired: false,
            CanPair: true);

        // 1. Switch1Pro targeted: BLE finishes at 40ms, Pro1 HID wakes at 100ms -> Pro1 HID must win, not BLE.
        using (var pro1Cts = new CancellationTokenSource())
        using (var bleSoftCts = new CancellationTokenSource())
        using (var btCts = new CancellationTokenSource())
        {
            var livePro1 = new FakeControllerTransport(ControllerKind.Switch1Pro) { IsConnected = true };
            Task<Gamepadly.Desktop.Core.Transport.IControllerTransport?> pro1Task = Task.Run(async () =>
            {
                await Task.Delay(100, pro1Cts.Token);
                return (Gamepadly.Desktop.Core.Transport.IControllerTransport?)livePro1;
            });
            Task<IReadOnlyList<BleScanCandidate>> bleTask = Task.Run(async () =>
            {
                await Task.Delay(40);
                return (IReadOnlyList<BleScanCandidate>)[bleCand];
            });
            Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> btTask = Task.Run(async () =>
            {
                await Task.Delay(250, btCts.Token);
                return (IReadOnlyList<ClassicBluetoothPro1Candidate>)[btCand];
            });

            var result = await BridgeControllerService.AwaitWirelessScanRaceAsync(
                pro1Task,
                bleTask,
                btTask,
                pro1Cts,
                bleSoftCts,
                btCts,
                preferredControllerKind: ControllerKind.Switch1Pro,
                log: _ => { },
                ct: CancellationToken.None);

            Assert.Same(livePro1, result.WakingPro1Transport);
            Assert.False(livePro1.Disposed);
        }

        // 2. Switch1Pro targeted: BLE finishes at 40ms, Classic BT matches at 100ms -> Classic BT must win over BLE.
        using (var pro1Cts = new CancellationTokenSource())
        using (var bleSoftCts = new CancellationTokenSource())
        using (var btCts = new CancellationTokenSource())
        {
            Task<Gamepadly.Desktop.Core.Transport.IControllerTransport?> pro1Task = Task.Run(async () =>
            {
                await Task.Delay(500, pro1Cts.Token);
                return (Gamepadly.Desktop.Core.Transport.IControllerTransport?)null;
            });
            Task<IReadOnlyList<BleScanCandidate>> bleTask = Task.Run(async () =>
            {
                await Task.Delay(40);
                return (IReadOnlyList<BleScanCandidate>)[bleCand];
            });
            Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> btTask = Task.Run(async () =>
            {
                await Task.Delay(100, btCts.Token);
                return (IReadOnlyList<ClassicBluetoothPro1Candidate>)[btCand];
            });

            var result = await BridgeControllerService.AwaitWirelessScanRaceAsync(
                pro1Task,
                bleTask,
                btTask,
                pro1Cts,
                bleSoftCts,
                btCts,
                preferredControllerKind: ControllerKind.Switch1Pro,
                log: _ => { },
                ct: CancellationToken.None);

            Assert.Null(result.WakingPro1Transport);
            Assert.Single(result.ClassicBtCandidates);
            Assert.Equal(btCand.Address, result.ClassicBtCandidates[0].Address);
        }

        // 3. Waking Pro 1 connects at 30ms then drops before BLE/BT wind-down finishes -> discarded & disposed cleanly.
        using (var pro1Cts = new CancellationTokenSource())
        using (var bleSoftCts = new CancellationTokenSource())
        using (var btCts = new CancellationTokenSource())
        {
            var droppingPro1 = new FakeControllerTransport(ControllerKind.Switch1Pro) { IsConnected = true };
            Task<Gamepadly.Desktop.Core.Transport.IControllerTransport?> pro1Task = Task.Run(async () =>
            {
                await Task.Delay(30, pro1Cts.Token);
                return (Gamepadly.Desktop.Core.Transport.IControllerTransport?)droppingPro1;
            });
            Task<IReadOnlyList<BleScanCandidate>> bleTask = Task.Run(async () =>
            {
                try { await Task.Delay(500, bleSoftCts.Token); } catch (OperationCanceledException) { }
                // Simulate controller dropping during scan wind-down before return
                droppingPro1.IsConnected = false;
                return (IReadOnlyList<BleScanCandidate>)[];
            });
            Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> btTask = Task.Run(async () =>
            {
                await Task.Delay(500, btCts.Token);
                return (IReadOnlyList<ClassicBluetoothPro1Candidate>)[];
            });

            var result = await BridgeControllerService.AwaitWirelessScanRaceAsync(
                pro1Task,
                bleTask,
                btTask,
                pro1Cts,
                bleSoftCts,
                btCts,
                preferredControllerKind: ControllerKind.Switch1Pro,
                log: _ => { },
                ct: CancellationToken.None);

            Assert.Null(result.WakingPro1Transport);
            Assert.True(droppingPro1.Disposed);
        }

        // 4. Manual Scan (no pro1HidTask): Switch1Pro targeted, BLE returns at 40ms, Classic BT returns at 120ms
        //    -> Classic BT must NOT be cancelled at 40ms and ResolveWirelessScanWinner must pick ClassicPro1 over Ble.
        using (var pro1Cts = new CancellationTokenSource())
        using (var bleSoftCts = new CancellationTokenSource())
        using (var btCts = new CancellationTokenSource())
        {
            Task<IReadOnlyList<BleScanCandidate>> bleTask = Task.Run(async () =>
            {
                await Task.Delay(40);
                return (IReadOnlyList<BleScanCandidate>)[bleCand];
            });
            Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> btTask = Task.Run(async () =>
            {
                await Task.Delay(120, btCts.Token);
                return (IReadOnlyList<ClassicBluetoothPro1Candidate>)[btCand];
            });

            var result = await BridgeControllerService.AwaitWirelessScanRaceAsync(
                pro1HidTask: Task.FromResult<Gamepadly.Desktop.Core.Transport.IControllerTransport?>(null),
                bleScanTask: bleTask,
                classicBtTask: btTask,
                pro1HidCts: pro1Cts,
                bleSoftStopCts: bleSoftCts,
                btScanCts: btCts,
                preferredControllerKind: ControllerKind.Switch1Pro,
                log: _ => { },
                ct: CancellationToken.None);

            Assert.Single(result.ClassicBtCandidates);
            Assert.Equal(btCand.Address, result.ClassicBtCandidates[0].Address);
            Assert.Equal(
                BridgeControllerService.WirelessScanWinner.ClassicPro1,
                BridgeControllerService.ResolveWirelessScanWinner(result, ControllerKind.Switch1Pro));
            Assert.Equal(
                BridgeControllerService.WirelessScanWinner.Ble,
                BridgeControllerService.ResolveWirelessScanWinner(result, preferredControllerKind: null));
        }
    }

    internal sealed class FakeControllerTransport : Gamepadly.Desktop.Core.Transport.IControllerTransport, IBluetoothDisconnectPolicy
    {
        public FakeControllerTransport(ControllerKind kind) => ControllerKind = kind;

        public ControllerKind ControllerKind { get; }
        public ControllerCapabilities Capabilities => ControllerCapabilities.Switch1Pro;
        public string TransportName => "FakeBT";
        public string DeviceDescription => "Fake Switch Pro (Bluetooth)";
        public bool IsConnected { get; set; } = true;
        public double InputRateHz => 67.0;
        public long RumblePacketsSent => 0;
        public double RumbleGain { get; set; } = 1.0;
        public bool Disposed { get; private set; }
        public bool DisconnectBluetoothOnDispose { get; set; } = true;

#pragma warning disable CS0067
        public event Action<ControllerState>? StateReceived;
        public event Action<string>? Disconnected;
#pragma warning restore CS0067

        public ValueTask SendRumbleAsync(Gamepadly.Desktop.Core.Rumble.RumbleCommand command, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            IsConnected = false;
            return ValueTask.CompletedTask;
        }
    }
}
