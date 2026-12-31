using System.Runtime.Versioning;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace Gamepadly.Desktop.Platform.Transport;

/// <summary>
/// One optional interval trial per physical connection. Driven by the transport watchdog,
/// never by a GATT callback or the virtual controller. Teardown joins the watchdog first.
/// </summary>
internal sealed class Pro2BleLink(Func<bool, IDisposable?> request, Action<string> log) : IDisposable
{
    private IDisposable? _lease;
    private bool _fast, _settling;
    private int _badWindows;
    internal string Preference => _lease is null ? "system" : _fast ? "7.5ms" : "ThroughputOptimized";

    [SupportedOSPlatform("windows10.0.22000.0")]
    public static Pro2BleLink Open(BluetoothLEDevice device, Action<string> log, bool tryFast, string tag = "BLE")
    {
        void Log(string message) => log($"[{tag}] {message}");
        var link = new Pro2BleLink(fast =>
        {
            var parameters = fast
                ? Pro2BleInterval.Create()
                : BluetoothLEPreferredConnectionParameters.ThroughputOptimized;
            var lease = device.RequestPreferredConnectionParameters(parameters);
            bool accepted = false;
            try
            {
                var status = lease.Status;
                Log($"Interval request units={parameters.MinConnectionInterval}..{parameters.MaxConnectionInterval} status={status}");
                accepted = status == BluetoothLEPreferredConnectionParametersRequestStatus.Success;
                return accepted ? lease : null;
            }
            finally
            {
                if (!accepted) lease.Dispose();
            }
        }, Log);
        link.Start(tryFast);
        return link;
    }

    private sealed class LinkLostException(string message) : IOException(message);

    internal static IOException GattFailure(GattCommunicationStatus status, string message) =>
        status == GattCommunicationStatus.Unreachable ? new LinkLostException(message) : new IOException(message);

    // Consulted only if a required characteristic is missing. A restricted service
    // must not mask a link failure seen elsewhere, regardless of enumeration order.
    internal static GattCommunicationStatus MergeDiscoveryStatus(GattCommunicationStatus previous, GattCommunicationStatus next) =>
        previous == GattCommunicationStatus.Success || next == GattCommunicationStatus.Unreachable ? next : previous;

    // Windows may grant 7.5 ms but lose the link before FD2 notifications start. Retry the
    // same address once, with fresh GATT handles and no second fast request. The companion
    // Joy-Con, the scan, and the virtual outputs are outside this per-device operation.
    internal static async Task HandshakeAsync(Func<bool, TimeSpan, Task> connect, Func<Pro2BleLink?> current,
        Action releaseGatt, CancellationToken ct, TimeSpan scanTimeout, int minimumSeconds,
        bool briefProbe = false, TimeProvider? clock = null)
    {
        ct.ThrowIfCancellationRequested();
        // A silent remembered address gets one short probe, including GATT cleanup.
        // An advertised or explicitly selected device gets a full handshake per attempt.
        var budget = TimeSpan.FromSeconds(briefProbe ? Math.Clamp(scanTimeout.TotalSeconds, 5, 8)
            : Math.Max(minimumSeconds, scanTimeout.TotalSeconds));
        clock ??= TimeProvider.System;
        long started = clock.GetTimestamp();
        try
        {
            await connect(true, budget).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or LinkLostException &&
                                   !ct.IsCancellationRequested && current() is { _fast: true })
        {
            releaseGatt();
            ct.ThrowIfCancellationRequested();
            if (briefProbe)
            {
                budget -= clock.GetElapsedTime(started);
                // Don't reopen GATT just to time out during setup. Preserve the original failure.
                if (budget < TimeSpan.FromSeconds(1)) throw;
            }
            await connect(false, budget).ConfigureAwait(false);
        }
    }

    internal static ushort? ReadInterval(BluetoothLEDevice? device)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        try { return device?.GetConnectionParameters()?.ConnectionInterval; }
        catch { return null; } // Some drivers accept a preference but expose no link telemetry.
    }

    // Request once during the handshake. Switching preferences after input starts can
    // briefly return the connection to the driver's slow default interval.
    internal void Start(bool tryFast = true)
    {
        if (!tryFast) FallBack("handshake retry");
        else if (!Apply(fast: true)) FallBack("request unavailable");
        else _settling = true;
    }

    internal void Observe(Pro2BleWindow sample)
    {
        if (!_fast) return;
        if (sample.ParsedHz == 0)
        {
            FallBack("no valid input");
            return;
        }
        // Let Windows negotiate, then tolerate one bad window. A successful request alone
        // is not evidence of 133 Hz. Retain near-target input without rounding it up.
        if (_settling)
        {
            _settling = false;
            return;
        }
        bool healthy = sample.ParsedHz >= 120 && sample.ParsedHz >= sample.RawHz * 0.98 &&
            sample.Max < 100 && sample.Gaps <= 4;
        _badWindows = healthy ? 0 : _badWindows + 1;
        if (_badWindows >= 2) FallBack("slow or unstable input");
    }

    private void FallBack(string reason)
    {
        Apply(fast: false);
        log($"7.5ms fallback={Preference} reason={reason}");
    }

    private bool Apply(bool fast)
    {
        Release();
        try
        {
            _lease = request(fast);
            if (_lease is null) return false;
            _fast = fast;
            return true;
        }
        catch (Exception ex)
        {
            log($"Interval request failed: {ex.GetType().Name} (0x{ex.HResult:X8})");
            return false;
        }
    }

    private void Release()
    {
        _fast = false;
        var lease = _lease;
        _lease = null;
        try { lease?.Dispose(); }
        catch (Exception ex) { log($"Interval release failed: {ex.GetType().Name}"); }
    }

    public void Dispose() => Release();
}
