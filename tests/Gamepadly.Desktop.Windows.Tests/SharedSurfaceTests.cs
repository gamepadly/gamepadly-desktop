using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Platform.Transport;
using Gamepadly.Desktop.Ui.Branding;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class SharedSurfaceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OriginalTraySignatureStillWorks(bool connected)
    {
        Func<bool, System.Drawing.Icon> original = AppIconFactory.CreateTrayIcon;
        using var icon = original(connected);
        using var light = AppIconFactory.CreateTrayIcon(connected, true, 24);
        using var dark = AppIconFactory.CreateTrayIcon(connected, false, 24);
        Assert.NotEqual(IntPtr.Zero, icon.Handle);
        Assert.Equal(24, light.Width);
        Assert.Equal(24, dark.Height);
    }

    [Fact]
    public async Task KnownCompanionsAndIndependentDeadzonesAreOptIn()
    {
        await using var pair = new JoyCon2PairBleTransport();
        Assert.True(pair.CanJoin(2, Switch2BleAdvertisementKind.Pairing, 1));
        pair.KnownCompanionsOnly = true;
        Assert.False(pair.CanJoin(2, Switch2BleAdvertisementKind.Pairing, 1));
        Assert.False(pair.CanJoin(2, Switch2BleAdvertisementKind.Pairing, null));
        Assert.True(pair.CanJoin(1, Switch2BleAdvertisementKind.Wake, 1));
        pair.ApplyDeadzone(4);
        var original = pair.GetDeadzone(JoyCon2Side.Left);
        pair.ApplyDeadzone(JoyCon2Side.Right, 12);
        Assert.Equal(original, pair.GetDeadzone(JoyCon2Side.Left));
        Assert.NotEqual(original, pair.GetDeadzone(JoyCon2Side.Right));
    }

    [Fact]
    public async Task PairAcceptsOutputChangesBeforeConnecting()
    {
        await using var pair = new JoyCon2PairBleTransport(opticalMouseEnabled: false);
        Assert.NotNull(typeof(JoyCon2PairBleTransport).GetMethod(nameof(pair.SetOutputProfile)));
        pair.SetOutputProfile(VirtualOutputProfile.Switch2Pro);
        pair.SetOutputProfile(VirtualOutputProfile.SwitchPro1);
        Assert.False(pair.IsConnected);
    }
}
