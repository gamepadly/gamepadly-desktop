using System.Runtime.Versioning;
using Windows.Devices.Bluetooth;

namespace Gamepadly.Desktop.Windows.Transport;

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
    public static Pro2BleLink Open(BluetoothLEDevice device, Action<string> log, string tag = "BLE")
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
        link.Start();
        return link;
    }

    internal static ushort? ReadInterval(BluetoothLEDevice? device)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        try { return device?.GetConnectionParameters()?.ConnectionInterval; }
        catch { return null; } // Some drivers accept a preference but expose no link telemetry.
    }

    // Request once during the handshake. Switching preferences after input starts can
    // briefly return the connection to the driver's slow default interval.
    internal void Start()
    {
        if (!Apply(fast: true)) FallBack("request unavailable");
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
