using Gamepadly.Desktop.Platform.Transport;
using Windows.Devices.Enumeration;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class ClassicPairingTests
{
    private const string Target = "11:22:33:44:55:66";
    private const string Other = "AA:BB:CC:DD:EE:FF";

    private static PhysicalPro1Device Device(string? address) =>
        new("test-path", "test-instance", "test-parent", Pro1ConnectionBus.Bluetooth, 49, 49, "Pro Controller",
            BluetoothAddress: address);

    [Fact]
    public async Task NormalReconnectDuringNegativeInquiryWaitsForHidInsteadOfRequestingSync()
    {
        var result = await Pro1BluetoothDiscovery.ExecuteRePairPreflightAndUnpairAsync(
            Target, (_, _) => Task.FromResult(false), () => null,
            _ => Task.FromResult((IsPaired: true, IsConnected: true)),
            _ => throw new InvalidOperationException("Connected device must keep its pairing."),
            _ => { }, CancellationToken.None);

        Assert.Equal(RePairPreflightStatus.AlreadyConnectedOverAep, result.Status);
    }

    [Fact]
    public void ExplicitHidAddressOverridesIncidentalPathMatch()
    {
        var other = Device(Other) with { HidPath = @"HID\DEV_112233445566" };
        Assert.False(Pro1BluetoothDiscovery.MatchesHidDeviceMac(other, Target));
        Assert.True(Pro1BluetoothDiscovery.MatchesHidDeviceMac(other, Other));
        Assert.False(Pro1BluetoothDiscovery.MatchesHidDeviceMac(
            other with { BluetoothAddress = null, PhysicalParentId = @"BTHENUM\DEV_AABBCCDDEEFF" }, Target));
        Assert.False(Pro1BluetoothDiscovery.MatchesHidDeviceMac(
            Device(null) with { InstanceId = @"HID\F112233445566F" }, Target));
    }

    [Fact]
    public async Task WaitForMatchingHidIgnoresEarlierAndUnidentifiedDevices()
    {
        var target = Device(Target);
        var other = Device(Other);
        var unknown = Device(null);
        var wired = target with { Bus = Pro1ConnectionBus.Usb };
        int polls = 0;
        var match = await Pro1BluetoothDiscovery.WaitForMatchingHidAsync(
            Target, () => ++polls == 1 ? [other, unknown, wired] : [other, target],
            TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Same(target, match);
        Assert.Equal(2, polls);
        Assert.Null(await Pro1BluetoothDiscovery.WaitForMatchingHidAsync(
            Target, () => [other, unknown, wired], TimeSpan.Zero, CancellationToken.None));
    }

    [Fact]
    public async Task CancellationWhileEnumeratingDoesNotReturnHid()
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Pro1BluetoothDiscovery.WaitForMatchingHidAsync(Target, () =>
            {
                cts.Cancel();
                return [Device(Target)];
            }, TimeSpan.Zero, cts.Token));
    }

    [Fact]
    public void PairingUsesTheSameVerifiedEndpointAcrossRefreshes()
    {
        var target = new ClassicBluetoothPro1Candidate(
            "A", "Pro Controller", Target, IsPaired: true, CanPair: true, NeedsRePair: true);
        Assert.Equal(Target, Pro1BluetoothDiscovery.ConfirmPairingAddress(target, "112233445566"));
        Assert.Throws<IOException>(() => Pro1BluetoothDiscovery.ConfirmPairingAddress(target, Other));
        Assert.Throws<IOException>(() => Pro1BluetoothDiscovery.ConfirmPairingAddress(target, ""));
        var missing = target with { Address = "" };
        Assert.Throws<IOException>(() => Pro1BluetoothDiscovery.ConfirmPairingAddress(missing, Target));
        Assert.Equal(Target, Pro1BluetoothDiscovery.ConfirmPairingAddress(
            missing with { IsPaired = false, NeedsRePair = false }, Target));
    }

    [Fact]
    public async Task UnknownAddressCannotEnterUnpair()
    {
        await Assert.ThrowsAsync<IOException>(() =>
            Pro1BluetoothDiscovery.ExecuteRePairPreflightAndUnpairAsync(
                "00:00:00:00:00:00", (_, _) => Task.FromResult(true), () => null,
                _ => Task.FromResult((true, false)),
                _ => throw new InvalidOperationException("Missing target identity."),
                _ => { }, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HidThatAppearsDuringAepRefreshWinsEvenAfterNegativeInquiry(bool sync)
    {
        var target = Device(Target);
        int polls = 0;
        var result = await Pro1BluetoothDiscovery.ExecuteRePairPreflightAndUnpairAsync(
            Target, (_, _) => Task.FromResult(sync), () => ++polls == 1 ? null : target,
            _ => Task.FromResult((true, false)),
            _ => throw new InvalidOperationException("HID appeared during the refresh."),
            _ => { }, CancellationToken.None);
        Assert.Equal(RePairPreflightStatus.AlreadyConnectedOverHid, result.Status);
        Assert.Same(target, result.LiveHidDevice);
    }

    [Fact]
    public async Task LateCancellationStopsUnpairAfterAllPreflightChecks()
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Pro1BluetoothDiscovery.ExecuteRePairPreflightAndUnpairAsync(
                Target, (_, _) => Task.FromResult(true), () => null,
                _ => Task.FromResult((true, false)),
                _ => throw new InvalidOperationException("Cancelled request."),
                _ => cts.Cancel(), cts.Token));
    }

    [Fact]
    public void EnumerationCompletionDoesNotPromoteStaleUnpairedEndpoint()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch.AddDays(100);
        Assert.False(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            true, true, 0, start.AddDays(-2), start, start.AddSeconds(6), 6000));
        Assert.True(Pro1BluetoothDiscovery.IsFreshClassicInquiry(
            true, true, null, null, start, start.AddSeconds(6), 6000));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CachedUnpairedUpdatesNeedNewEvidenceBeforeAndAfterEnumeration(bool completed)
    {
        DateTimeOffset start = new(2026, 5, 10, 15, 0, 0, TimeSpan.Zero);
        DateTimeOffset stale = start.AddDays(-2);
        bool Accept(bool added, int? rssi, DateTimeOffset? seen) =>
            Pro1BluetoothDiscovery.HasUnpairedInquiryEvidence(
                added, completed, rssi, seen, stale, start, start.AddSeconds(5), 5000);

        Assert.False(Accept(false, null, null)); // Display-name or IsPresent-only change
        Assert.False(Accept(false, 0, stale));
        Assert.False(Accept(false, null, stale.AddSeconds(1)));
        Assert.True(Accept(false, -45, null));
        Assert.True(Accept(false, null, start.AddSeconds(3)));
        Assert.True(Accept(true, null, null)); // Newly discovered after cache burst
    }
}
