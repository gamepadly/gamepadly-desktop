using System.Runtime.InteropServices;

namespace Gamepadly.Desktop.Platform.Transport;

/// <summary>
/// When the Desktop window is covered, Windows 11 can ignore the virtual controller's
/// existing timeBeginPeriod request and turn its 4 ms timer into a ~15.6 ms timer.
/// Honor that request while bridging Switch 2 Pro or Joy-Con 2 BLE. This does not raise the timer
/// resolution on its own or change the power plan.
/// </summary>
internal sealed class Pro2BleTimerPolicy : IDisposable
{
    private const int ProcessPowerThrottling = 4;
    private const uint IgnoreTimerResolution = 0x4;
    private const nint CurrentProcess = -1; // GetCurrentProcess pseudo-handle
    private static readonly object Gate = new();
    private static int _users;
    private static Policy _previous;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Policy
    {
        internal uint Version, ControlMask, StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessInformation(nint process, int kind, ref Policy data, int size);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessInformation(nint process, int kind, ref Policy data, int size);

    private Pro2BleTimerPolicy() { }

    internal static bool TryRead(out Policy policy)
    {
        policy = new Policy { Version = 1 };
        return OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
            GetProcessInformation(CurrentProcess, ProcessPowerThrottling, ref policy, Marshal.SizeOf<Policy>());
    }

    private static bool Apply(Policy policy) =>
        SetProcessInformation(CurrentProcess, ProcessPowerThrottling, ref policy, Marshal.SizeOf<Policy>());

    internal static Pro2BleTimerPolicy? Acquire()
    {
        lock (Gate)
        {
            if (_users == 0)
            {
                if (!TryRead(out _previous)) return null;
                var policy = _previous;
                policy.ControlMask |= IgnoreTimerResolution;
                policy.StateMask &= ~IgnoreTimerResolution;
                if (!Apply(policy)) return null;
            }
            _users++;
            return new Pro2BleTimerPolicy();
        }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (--_users == 0) Apply(_previous);
        }
    }
}
