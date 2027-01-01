using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Gamepadly.Desktop.Platform.Driver;

public sealed record UsbipCommandResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Success => ExitCode == 0;
}

public interface IBridgeUsbipDriver
{
    Task<IReadOnlyList<int>> FindAttachedPortsForLocalServerAsync(int tcpPort, CancellationToken ct);
    Task<(bool Success, int? VhciPort, string Output)> AttachLocalAsync(int tcpPort, string busId, CancellationToken ct);
    Task<UsbipCommandResult> DetachPortAsync(int vhciPort, CancellationToken ct);
}

// Keep installation checks separate from the public attach/detach contract.
internal interface IBridgeUsbipClient : IBridgeUsbipDriver
{
    bool ControllerRegistered { get; }
    Task<UsbipCommandResult> GetVersionAsync(CancellationToken ct);
    Task<UsbipCommandResult> ListPortsAsync(CancellationToken ct);
}

internal sealed record UsbipDriverCheck(string? Version = null, string? Ports = null, string? Error = null)
{
    internal bool Ready => Error is null;
}

/// <summary>
/// Wraps the separately installed BSD-2-Clause usbip-win2 CLI (usbip.exe) to attach and detach
/// our local loopback virtual USB device.
/// </summary>
public sealed class UsbipWin2Client : IBridgeUsbipClient
{
    public string ExePath { get; }
    bool IBridgeUsbipClient.ControllerRegistered => UsbipDriverInstaller.IsControllerRegistered();

    private UsbipWin2Client(string exePath)
    {
        ExePath = exePath;
    }

    internal static UsbipWin2Client? TryLocateInstalled()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length == 0) continue;
            string path = Path.Combine(root, "USBip", "usbip.exe");
            if (File.Exists(path)) return new UsbipWin2Client(path);
        }

        // A user may have chosen another local directory in the official installer.
        const string uninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{199505b0-b93d-4521-a8c7-897818e0205a}_is1";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(uninstallKey);
            string? directory = (key?.GetValue("InstallLocation") as string)?.Trim().Trim('"');
            if (directory is { Length: >= 3 } && Path.IsPathFullyQualified(directory) && directory[1] == ':')
            {
                string path = Path.Combine(directory, "usbip.exe");
                if (File.Exists(path)) return new UsbipWin2Client(path);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Registry metadata is optional for portable CLI discovery.
        }
        return null;
    }

    public static UsbipWin2Client? TryLocate()
    {
        var installed = TryLocateInstalled();
        if (installed is not null) return installed;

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

    internal static async Task<UsbipDriverCheck> CheckDriverAsync(
        IBridgeUsbipClient? client, CancellationToken ct, bool listPorts = false)
    {
        ct.ThrowIfCancellationRequested();
        if (client is null) return new(Error: "usbip.exe was not found.");
        try
        {
            if (!client.ControllerRegistered) return new(Error: "The usbip2_ude controller is not registered.");
            var version = await client.GetVersionAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!version.Success) return new(Error: $"usbip --version failed (exit {version.ExitCode}).");
            if (!listPorts) return new(Version: version.StdOut.Trim());

            var ports = await client.ListPortsAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return ports.Success
                ? new(Version: version.StdOut.Trim(), Ports: ports.StdOut.TrimEnd())
                : new(Error: $"usbip port failed (exit {ports.ExitCode}).");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(Error: "USB/IP driver check timed out.");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return new(Error: ex.Message);
        }
    }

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
