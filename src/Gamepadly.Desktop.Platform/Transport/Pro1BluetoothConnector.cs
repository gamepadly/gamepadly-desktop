using System.Diagnostics;
using Gamepadly.Desktop.Core.Pro1;
using Gamepadly.Desktop.Core.Transport;

namespace Gamepadly.Desktop.Platform.Transport;

/// <summary>Probe paired Switch Pro devices without treating a sleeping node as a user cancellation.</summary>
public static class Pro1BluetoothConnector
{
    public static Task<IControllerTransport?> TryConnectAsync(
        Pro1ReportParser parser,
        double rumbleGain,
        Action<string> log,
        CancellationToken ct,
        TimeSpan window = default,
        Action<PhysicalPro1Device>? onAttempt = null,
        CancellationToken stopPolling = default) =>
        ProbeAsync(Pro1HidTransport.EnumerateDevices, (device, token) =>
        {
            onAttempt?.Invoke(device);
            return Pro1HidTransport.OpenAsync(device, parser, rumbleGain, log, token);
        }, window, TimeSpan.FromSeconds(2), log, ct, stopPolling);

    // The CLI makes one pass. During discovery retry the same HID path after a cooldown:
    // Windows may retain the node for the entire time a Bluetooth controller sleeps.
    internal static async Task<IControllerTransport?> ProbeAsync(
        Func<IReadOnlyList<PhysicalPro1Device>> enumerate,
        Func<PhysicalPro1Device, CancellationToken, Task<IControllerTransport>> open,
        TimeSpan window,
        TimeSpan retryDelay,
        Action<string> log,
        CancellationToken ct,
        CancellationToken stopPolling = default)
    {
        var retryAfter = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
        var timer = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (window > TimeSpan.Zero) deadline.CancelAfter(window);
        // Another discovery source can stop the next poll. Finish checking the current
        // batch so a sleeping first device cannot hide a live one behind it.
        using var poll = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, stopPolling);
        try
        {
            do
            {
                poll.Token.ThrowIfCancellationRequested();
                foreach (var device in enumerate())
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    if (device.Bus != Pro1ConnectionBus.Bluetooth ||
                        retryAfter.TryGetValue(device.HidPath, out TimeSpan next) && timer.Elapsed < next)
                    {
                        continue;
                    }

                    try
                    {
                        return await open(device, deadline.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!deadline.IsCancellationRequested)
                    {
                        retryAfter[device.HidPath] = timer.Elapsed + retryDelay;
                        log($"[PRO1] Skipping unreachable HID {device.DisplayLabel}: {ex.Message}");
                    }
                }

                if (window <= TimeSpan.Zero) break;
                await Task.Delay(250, poll.Token).ConfigureAwait(false);
            } while (timer.Elapsed < window);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && poll.IsCancellationRequested)
        {
            // This scan window ended without a live HID. Other transports may have found a match.
        }
        ct.ThrowIfCancellationRequested();
        return null;
    }
}
