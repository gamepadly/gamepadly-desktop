using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Platform.Transport;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class DeviceSelectionTests
{
    private static readonly ClassicBluetoothPro1Candidate Sync = new(
        "paired-a", "Pro Controller", "11:22:33:44:55:66", IsPaired: true, CanPair: true, NeedsRePair: true);
    private static readonly PhysicalPro1Device Live = new(
        "path-b", "id-b", "parent-b", Pro1ConnectionBus.Bluetooth, 49, 49,
        "Switch Pro", BluetoothAddress: "11:22:33:44:55:77");
    private static readonly BleScanCandidate Pro2 = new(
        0x112233445588UL, "11:22:33:44:55:88", "Switch 2 Pro", -45, true, 120);
    private static readonly BleScanCandidate Left = Pro2 with
    {
        DeviceKind = Switch2BleDeviceKind.JoyCon2Left,
        Address = 0x112233445599UL,
        FormattedAddress = "11:22:33:44:55:99"
    };
    private static readonly BleScanCandidate Right = Pro2 with
    {
        DeviceKind = Switch2BleDeviceKind.JoyCon2Right,
        Address = 0x1122334455AAUL,
        FormattedAddress = "11:22:33:44:55:AA"
    };

    [Fact]
    public void Only_The_Manually_Selected_Sync_Identity_Has_RePair_Consent()
    {
        var selection = new DeviceSelectionPolicy();
        selection.SelectModel(ControllerKind.Switch1Pro);
        var scan = selection.ResolveScan(ControllerKind.Switch1Pro, new(null, [], [Sync], null), [],
            ConnectionModePreference.Ble);
        Assert.True(scan!.Value.RequiresSyncSelection);
        Assert.False(selection.IsUserSelected(classic: Sync));

        selection.SelectDevice(classic: Sync);
        Assert.True(selection.IsUserSelected(classic: Sync with { Name = "Updated name" }));
        Assert.False(selection.IsUserSelected(classic: Sync with { DeviceId = "other" }));
        Assert.False(selection.IsUserSelected(classic: Sync with { Address = Live.BluetoothAddress! }));
        Assert.False(selection.IsUserSelected(classic: Sync with { NeedsRePair = false }));
        selection.Pro1Connected("paired-a-hid");
        Assert.False(selection.IsUserSelected(classic: Sync));
        Assert.Null(selection.ExplicitHidPath);
    }

    [Fact]
    public void Switching_Back_To_Pro1_Drops_Old_Choices_And_Keeps_The_New_Hid_Eligible()
    {
        var selection = new DeviceSelectionPolicy();
        var offline = Sync with { IsPaired = false, NeedsRePair = false };
        selection.SelectDevice(classic: offline);
        selection.SelectModel(ControllerKind.Switch2Pro);
        selection.SelectModel(ControllerKind.Switch1Pro);
        var scan = selection.ResolveScan(ControllerKind.Switch1Pro, new(null, [Pro2], [offline], null), [Live],
            ConnectionModePreference.Ble);
        Assert.True(scan!.Value.Found);
        Assert.Null(scan.Value.BleAddress);
        Assert.False(selection.IsUserSelected(classic: offline));
        Assert.Null(selection.ExplicitHidPath);
    }

    [Fact]
    public void Auto_And_Explicit_Hids_Are_Distinct_After_Disconnect()
    {
        var selection = new DeviceSelectionPolicy();
        selection.SelectModel(ControllerKind.Switch1Pro);
        selection.Pro1Connected("ble-c");
        Assert.False(selection.IsUserSelected(hidPath: "ble-c"));
        selection.SelectDevice(hidPath: "ble-c");
        selection.Pro1Connected("BLE-C");
        Assert.True(selection.IsUserSelected(hidPath: "ble-c"));
        Assert.False(selection.IsUserSelected(hidPath: Live.HidPath));
        selection.Pro1Connected(Live.HidPath);
        Assert.Null(selection.ExplicitHidPath);
    }

    [Fact]
    public void Changing_Model_Discards_The_Old_Scan_Even_If_The_User_Switches_Back()
    {
        var selection = new DeviceSelectionPolicy();
        selection.SelectModel(ControllerKind.Switch1Pro);
        using var source = new CancellationTokenSource();
        var target = selection.PreferredKind;
        var result = new BridgeControllerService.WirelessScanRaceResult(null, [Pro2], [Sync], null);
        selection.SelectModel(ControllerKind.Switch2Pro);
        Assert.Null(selection.ResolveScan(target, result, [], ConnectionModePreference.Ble));
        source.Cancel();
        selection.SelectModel(ControllerKind.Switch1Pro);
        Assert.Null(selection.ResolveScan(target, result, [], ConnectionModePreference.Ble, source.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pro1_Reconnect_During_Scan_Is_Not_Overridden_By_Pro2(bool hasHid)
    {
        var selection = new DeviceSelectionPolicy();
        selection.SelectModel(ControllerKind.Switch1Pro);
        var result = selection.ResolveScan(ControllerKind.Switch1Pro, new(null, [Pro2], [], null),
            hasHid ? [Live] : [], ConnectionModePreference.Ble)!.Value;
        Assert.Equal(hasHid, result.Found);
        Assert.Null(result.BleAddress);
        Assert.Null(selection.ExplicitHidPath);
        Assert.Equal(ControllerKind.Switch1Pro, selection.PreferredKind);
    }

    [Fact]
    public void Manual_Scan_Respects_Target_Over_Signal_Order_And_Companion_Order()
    {
        var selection = new DeviceSelectionPolicy();
        selection.SelectModel(ControllerKind.JoyCon2Pair);
        Assert.False(selection.ResolveScan(ControllerKind.JoyCon2Pair,
            new(null, [Pro2], [Sync], null), [Live], ConnectionModePreference.Ble)!.Value.Found);
        foreach (var found in new[] { new[] { Pro2, Left, Right }, new[] { Right, Pro2, Left } })
        {
            var scan = selection.ResolveScan(ControllerKind.JoyCon2Pair,
                new(null, found, [], null), [Live], ConnectionModePreference.Ble)!.Value;
            Assert.Equal(BridgeSettings.PreferredTargetJoyCon2Pair, scan.JoyCon2Key);
            Assert.Null(scan.BleAddress);
        }

        selection.SelectModel(ControllerKind.Switch2Pro);
        var pro2Scan = selection.ResolveScan(ControllerKind.Switch2Pro,
            new(null, [Left, Pro2], [Sync], null), [Live], ConnectionModePreference.Ble)!.Value;
        Assert.Equal(Pro2.FormattedAddress, pro2Scan.BleAddress);
        Assert.False(selection.IsUserSelected(bleAddress: pro2Scan.BleAddress));
        Assert.False(selection.ResolveScan(ControllerKind.Switch2Pro,
            new(null, [Left, Right], [], null), [], ConnectionModePreference.Ble)!.Value.Found);
    }

    [Fact]
    public void Explicit_Ble_Selection_Follows_Addresses_Not_A_List_Position_Or_Side_Key()
    {
        var selection = new DeviceSelectionPolicy();
        selection.SelectDevice(bleAddress: Pro2.FormattedAddress);
        Assert.Equal(ControllerKind.Switch2Pro, selection.PreferredKind);
        Assert.True(selection.IsUserSelected(bleAddress: Pro2.FormattedAddress));
        Assert.False(selection.IsUserSelected(bleAddress: Left.FormattedAddress));
        var pair = new JoyCon2ConnectTarget(Left.FormattedAddress, Right.FormattedAddress);
        selection.SelectDevice(joyCon2: pair);
        Assert.Equal(ControllerKind.JoyCon2Pair, selection.PreferredKind);
        Assert.True(selection.IsUserSelected(joyCon2: pair with { IsRememberedFallback = true }));
        Assert.False(selection.IsUserSelected(joyCon2: pair with { RightAddress = null }));
        Assert.False(selection.IsUserSelected(bleAddress: Pro2.FormattedAddress));
    }

    [Fact]
    public void Duplicate_Pro1_Labels_Distinguish_Live_And_Sync_Devices_Without_Hid_Paths()
    {
        const string ready = "Switch Pro (Bluetooth)";
        const string sync = "Switch Pro (Bluetooth · SYNC)";
        const string wired = "Switch Pro (USB-C)";
        var labels = DeviceSelectionPolicy.Pro1Labels([
            (ready, Live.BluetoothAddress, false), (ready, null, false), (sync, Sync.Address, true),
            (sync, Right.FormattedAddress, true), (wired, null, false)]);
        Assert.Equal([ready + " · 55:77", ready + " · #2", sync + " · 55:66", sync + " · 55:AA", wired], labels);
        Assert.Equal(sync + " · 55:66", Assert.Single(DeviceSelectionPolicy.Pro1Labels([(sync, Sync.Address, true)])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Manual_Pair_Remains_Available_After_Scan_Finds_Another_Left(bool seesRight)
    {
        var selection = new DeviceSelectionPolicy();
        var original = new JoyCon2ConnectTarget(Left.FormattedAddress, Right.FormattedAddress);
        selection.SelectDevice(joyCon2: original);
        var settings = new BridgeSettings
        {
            LastJoyCon2LeftAddress = original.LeftAddress, LastJoyCon2RightAddress = original.RightAddress
        };
        var pairs = DeviceSelectionPolicy.JoyCon2Pairs("11:22:33:44:55:BB",
            seesRight ? Right.FormattedAddress : null, settings, selection.ExplicitJoyCon2);
        Assert.Equal(2, pairs.Count);
        Assert.Equal(original, Assert.Single(pairs, p => selection.IsUserSelected(joyCon2: p)));
        Assert.Single(DeviceSelectionPolicy.JoyCon2Pairs(Left.FormattedAddress, Right.FormattedAddress,
            settings, selection.ExplicitJoyCon2));
    }

    [Fact]
    public void Active_JoyCon2_Matches_The_Actual_Left_Or_Pair_Even_When_Scan_Order_Changes()
    {
        var actual = new JoyCon2ConnectTarget(Left.FormattedAddress, null);
        var first = new JoyCon2ConnectTarget("11:22:33:44:55:BB", null);
        Assert.False(DeviceSelectionPolicy.MatchesJoyCon2(first, actual));
        Assert.True(DeviceSelectionPolicy.MatchesJoyCon2(actual with { IsRememberedFallback = true }, actual));

        var pair = actual with { RightAddress = Right.FormattedAddress };
        var items = DeviceSelectionPolicy.JoyCon2Pairs(first.LeftAddress, Right.FormattedAddress, new(), pair);
        Assert.Equal(pair, Assert.Single(items, p => DeviceSelectionPolicy.MatchesJoyCon2(p, pair)));
        Assert.False(DeviceSelectionPolicy.MatchesJoyCon2(pair, actual));
    }

    [Fact]
    public void Powering_Off_One_Side_First_Preserves_The_Pair_Unless_The_User_Chose_A_Single_Side()
    {
        var selection = new DeviceSelectionPolicy();
        var saved = new BridgeSettings
        {
            LastPreferredWirelessDevice = BridgeSettings.PreferredTargetJoyCon2Pair,
            LastJoyCon2LeftAddress = Left.FormattedAddress, LastJoyCon2RightAddress = Right.FormattedAddress
        };
        var lastSide = new JoyCon2ConnectTarget(null, Right.FormattedAddress);
        var restored = selection.JoyCon2AfterDisconnect(lastSide, saved);
        Assert.Equal(new JoyCon2ConnectTarget(Left.FormattedAddress, Right.FormattedAddress,
            IsRememberedFallback: true), restored);
        var selectedLeft = new JoyCon2ConnectTarget(Left.FormattedAddress, null);
        selection.SelectDevice(joyCon2: selectedLeft);
        Assert.Equal(selectedLeft, selection.JoyCon2AfterDisconnect(lastSide, saved));
    }

    [Fact]
    public void Wired_Preview_Uses_The_Same_Target_And_Auto_Order_As_Connection()
    {
        var selection = new DeviceSelectionPolicy();
        var usb = Live with { Bus = Pro1ConnectionBus.Usb };
        var pro2 = new PhysicalPro2UsbDevice("usb2", "id2", "parent2", 64, 64, "Switch 2 Pro");
        Assert.Equal("Switch 2 Pro (USB-C)", selection.WiredPreview([pro2], [usb]));
        Assert.Equal(usb.DisplayLabel, selection.WiredPreview([], [Live, usb]));
        selection.SelectModel(ControllerKind.Switch1Pro);
        Assert.Equal(usb.DisplayLabel, selection.WiredPreview([pro2], [Live, usb]));
        Assert.Null(selection.WiredPreview([pro2], [Live]));
        selection.SelectModel(ControllerKind.Switch2Pro);
        Assert.Equal("Switch 2 Pro (USB-C)", selection.WiredPreview([pro2], [usb]));
        Assert.Null(selection.WiredPreview([], [usb]));
    }
}
