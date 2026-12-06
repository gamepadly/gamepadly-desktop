using System.Security.Cryptography;
using Gamepadly.Desktop.Windows.Driver;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Windows.Transport;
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
                LastBleAddress = " aa:bb:cc:dd:ee:ff ",
                StickDeadzonePercent = 99.0,
                RumbleGain = 9.5,
                UsbipTcpPort = 80
            };

            BridgeSettingsStore.Save(dirty, portablePath);
            BridgeSettings loaded = BridgeSettingsStore.Load(portablePath);

            Assert.Equal(ConnectionModePreference.Ble, loaded.ConnectionMode);
            Assert.Equal("AA:BB:CC:DD:EE:FF", loaded.LastBleAddress);
            Assert.Equal(20.0, loaded.StickDeadzonePercent);
            Assert.Equal(2.0, loaded.RumbleGain);
            Assert.Equal(3240, loaded.UsbipTcpPort);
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
}
