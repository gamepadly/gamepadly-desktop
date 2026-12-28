using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Gamepadly.Desktop.Windows.Driver;

public sealed record UsbipCommandResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Success => ExitCode == 0;
}

internal interface IBridgeUsbipDriver
{
    Task<IReadOnlyList<int>> FindAttachedPortsForLocalServerAsync(int tcpPort, CancellationToken ct);
    Task<(bool Success, int? VhciPort, string Output)> AttachLocalAsync(int tcpPort, string busId, CancellationToken ct);
    Task<UsbipCommandResult> DetachPortAsync(int vhciPort, CancellationToken ct);
}

/// <summary>
/// Wraps the separately installed BSD-2-Clause usbip-win2 CLI (usbip.exe) to attach and detach
/// our local loopback virtual USB device.
/// </summary>
public sealed class UsbipWin2Client : IBridgeUsbipDriver
{
    public string ExePath { get; }

    private UsbipWin2Client(string exePath)
    {
        ExePath = exePath;
    }

    public static UsbipWin2Client? TryLocate()
    {
        string[] candidates =
        [
            @"C:\Program Files\USBip\usbip.exe",
            @"C:\Program Files (x86)\USBip\usbip.exe"
        ];

        foreach (string path in candidates)
        {
            if (File.Exists(path))
            {
                return new UsbipWin2Client(path);
            }
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "usbip.exe");
                    if (File.Exists(candidate))
                    {
                        return new UsbipWin2Client(candidate);
                    }
                }
                catch { /* ignore malformed PATH entries */ }
            }
        }

        return null;
    }

    public Task<UsbipCommandResult> GetVersionAsync(CancellationToken ct = default) =>
        RunAsync(["--version"], TimeSpan.FromSeconds(5), ct);

    public Task<UsbipCommandResult> ListPortsAsync(CancellationToken ct = default) =>
        RunAsync(["port"], TimeSpan.FromSeconds(5), ct);

    public Task<UsbipCommandResult> ListRemoteAsync(int tcpPort, CancellationToken ct = default) =>
        RunAsync(["--tcp-port", tcpPort.ToString(), "list", "-r", "127.0.0.1"], TimeSpan.FromSeconds(8), ct);

    public async Task<(bool Success, int? VhciPort, string Output)> AttachLocalAsync(
        int tcpPort,
        string busId,
        CancellationToken ct = default)
    {
        UsbipCommandResult res = await RunAsync(
            ["--tcp-port", tcpPort.ToString(), "attach", "-r", "127.0.0.1", "-b", busId, "--once", "--terse"],
            TimeSpan.FromSeconds(12),
            ct).ConfigureAwait(false);

        string combined = CombineOutput(res);
        if (!res.Success)
        {
            return (false, null, combined);
        }

        int? port = ParseAttachedVhciPort(res.StdOut, combined);
        return (true, port, combined);
    }

    public static int? ParseAttachedVhciPort(string? stdOut, string? combinedOutput)
    {
        if (!string.IsNullOrWhiteSpace(stdOut) &&
            int.TryParse(stdOut.Trim(), out int parsedPort) &&
            parsedPort >= 0)
        {
            return parsedPort;
        }

        if (!string.IsNullOrWhiteSpace(combinedOutput))
        {
            Match m = Regex.Match(combinedOutput, @"\bport\s+(\d+)\b", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int p) && p >= 0)
            {
                return p;
            }
        }

        return null;
    }

    public Task<UsbipCommandResult> DetachPortAsync(int vhciPort, CancellationToken ct = default) =>
        RunAsync(["detach", "-p", vhciPort.ToString()], TimeSpan.FromSeconds(8), ct);

    public async Task<IReadOnlyList<int>> FindAttachedPortsForLocalServerAsync(int tcpPort, CancellationToken ct = default)
    {
        UsbipCommandResult res = await ListPortsAsync(ct).ConfigureAwait(false);
        if (!res.Success || string.IsNullOrWhiteSpace(res.StdOut))
        {
            return [];
        }

        var ports = new List<int>();
        string[] lines = res.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        int? currentPort = null;
        string targetMarker = $"127.0.0.1:{tcpPort}/";

        foreach (string line in lines)
        {
            Match portMatch = Regex.Match(line, @"^Port\s+(\d+):", RegexOptions.IgnoreCase);
            if (portMatch.Success && int.TryParse(portMatch.Groups[1].Value, out int p))
            {
                currentPort = p;
                continue;
            }

            if (currentPort.HasValue && line.Contains(targetMarker, StringComparison.OrdinalIgnoreCase))
            {
                ports.Add(currentPort.Value);
                currentPort = null;
            }
        }

        return ports;
    }

    private async Task<UsbipCommandResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ExePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {ExePath}");
        Task<string> outTask = proc.StandardOutput.ReadToEndAsync(ct);
        Task<string> errTask = proc.StandardError.ReadToEndAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignored */ }
            throw;
        }

        string stdout = await outTask.ConfigureAwait(false);
        string stderr = await errTask.ConfigureAwait(false);
        return new UsbipCommandResult(proc.ExitCode, stdout, stderr);
    }

    private static string CombineOutput(UsbipCommandResult r)
    {
        string o = r.StdOut.Trim();
        string e = r.StdErr.Trim();
        if (o.Length == 0) return e;
        if (e.Length == 0) return o;
        return $"{o} | {e}";
    }
}
