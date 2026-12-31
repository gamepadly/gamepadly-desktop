using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Core.Usbip;
using Gamepadly.Desktop.Platform.Driver;
using Gamepadly.Desktop.Platform.Transport;

namespace Gamepadly.Desktop.Windows.Service;

/// <summary>
/// One merged output or one independently attachable USB/IP device per connected side.
/// The caller serializes updates. Readers can take a snapshot without holding the operation gate.
/// </summary>
internal sealed class BridgeOutputs(
    VirtualOutputProfile profile, IBridgeUsbipDriver? driver, int preferredPort, Action<string> log,
    bool trace = false) : IAsyncDisposable
{
    internal sealed record Slot(JoyCon2Side? Side, ControllerBridgePipeline Pipeline, UsbipLocalServer Server, int? Port);
    private volatile Slot[] _slots = [];
    public Slot[] Slots => _slots;
    public VirtualOutputProfile Profile => profile;

    public async Task<bool> AttachAsync(IControllerTransport? transport, BackButtonMapping mapping,
        FaceButtonLayout layout, Func<CancellationToken, Task<bool>>? pauseIfBlocked, CancellationToken ct)
    {
        if (transport is JoyCon2PairBleTransport pair) pair.SetOutputProfile(profile);
        if (profile.IsSplit())
        {
            if (transport is not null and not IJoyCon2Pair)
                throw new InvalidOperationException("Split output requires Joy-Con 2 input.");
            return await SyncSidesAsync((IJoyCon2Pair?)transport, pauseIfBlocked, ct).ConfigureAwait(false);
        }
        return await AttachSlotAsync(null, transport, mapping, layout, pauseIfBlocked, ct).ConfigureAwait(false);
    }

    // A link instance identifies one BLE connection. Ignore stale notifications after a rapid rejoin.
    public async Task<bool> SyncSidesAsync(IJoyCon2Pair? pair,
        Func<CancellationToken, Task<bool>>? pauseIfBlocked, CancellationToken ct)
    {
        foreach (var slot in _slots)
        {
            if (slot.Pipeline.Transport == pair?.GetSide(slot.Side!.Value) &&
                slot.Pipeline.Transport?.IsConnected != false) continue;
            _slots = _slots.Where(other => other != slot).ToArray();
            await CloseAsync(slot).ConfigureAwait(false);
        }

        foreach (var side in new[] { JoyCon2Side.Left, JoyCon2Side.Right })
        {
            var link = pair?.GetSide(side);
            if (pair is not null && link?.IsConnected != true) continue;
            if (_slots.Any(slot => slot.Side == side)) continue;
            if (!await AttachSlotAsync(side, link, BackButtonMapping.None, FaceButtonLayout.PositionalXbox,
                    pauseIfBlocked, ct).ConfigureAwait(false)) return false;
        }
        if (_slots.Length == 0) throw new IOException("No Joy-Con 2 side is connected.");
        return true;
    }

    private async Task<bool> AttachSlotAsync(JoyCon2Side? side, IControllerTransport? source,
        BackButtonMapping mapping, FaceButtonLayout layout,
        Func<CancellationToken, Task<bool>>? pauseIfBlocked, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var device = side.HasValue
            ? VirtualControllerFactory.CreateJoyCon(profile, side.Value, log)
            : VirtualControllerFactory.Create(profile, "1-1", layout, log);
        var pipeline = new ControllerBridgePipeline(source, device, log, mapping, layout);
        UsbipLocalServer? server = null;
        int? port = null;
        bool attaching = false;
        bool published = false;
        try
        {
            // Bind before stale-port cleanup so another live Desktop session is never detached.
            (server, int tcp) = await BridgeControllerService.StartLocalServerWithFallbackAsync(
                device, _slots.Length == 0 ? preferredPort : 0, log, trace).ConfigureAwait(false);
            if (driver is not null)
            {
                foreach (int stale in await driver.FindAttachedPortsForLocalServerAsync(tcp, ct).ConfigureAwait(false))
                    await driver.DetachPortAsync(stale, ct).ConfigureAwait(false);
                if (pauseIfBlocked is not null && await pauseIfBlocked(ct).ConfigureAwait(false)) return false;
                ct.ThrowIfCancellationRequested();
                if (source?.IsConnected == false) throw new IOException("Controller disconnected before virtual output could attach.");
                attaching = true;
                var result = await driver.AttachLocalAsync(tcp, device.Info.BusId, ct).ConfigureAwait(false);
                port = result.VhciPort;
                if (!result.Success)
                    throw new IOException($"Failed to attach virtual {device.DeviceDisplayName} via usbip-win2: {result.Output}");
                log($"[USBIP] Attached {device.DeviceDisplayName} on VHCI port {port?.ToString() ?? "?"}.");
            }
            ct.ThrowIfCancellationRequested();
            if (source?.IsConnected == false) throw new IOException("Controller disconnected while attaching virtual output.");
            _slots = [.. _slots, new(side, pipeline, server, port)];
            published = true;
            return true;
        }
        finally
        {
            if (!published)
            {
                if (attaching) await DetachAsync(port, server!.Port).ConfigureAwait(false);
                await pipeline.DisposeAsync().ConfigureAwait(false);
                if (server is not null) await server.DisposeAsync().ConfigureAwait(false);
                device.Dispose();
            }
        }
    }

    private async Task DetachAsync(int? port, int tcp)
    {
        if (driver is null) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (port.HasValue)
                await driver.DetachPortAsync(port.Value, timeout.Token).ConfigureAwait(false);
            else
                foreach (int p in await driver.FindAttachedPortsForLocalServerAsync(tcp, timeout.Token).ConfigureAwait(false))
                    await driver.DetachPortAsync(p, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) { log($"[USBIP] Detach cleanup warning: {ex.Message}"); }
    }

    private async Task CloseAsync(Slot slot)
    {
        await DetachAsync(slot.Port, slot.Server.Port).ConfigureAwait(false);
        await slot.Pipeline.DisposeAsync().ConfigureAwait(false);
        await slot.Server.DisposeAsync().ConfigureAwait(false);
        slot.Pipeline.VirtualDevice.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        var slots = _slots;
        _slots = [];
        foreach (var slot in slots) await CloseAsync(slot).ConfigureAwait(false);
    }
}
