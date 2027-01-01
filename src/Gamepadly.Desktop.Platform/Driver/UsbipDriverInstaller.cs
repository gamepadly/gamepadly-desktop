using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace Gamepadly.Desktop.Platform.Driver;

public enum DriverInstallOutcome
{
    InstalledReady,
    RebootRequired,
    UserCancelled,
    Failed
}

public sealed record DriverInstallResult(
    DriverInstallOutcome Outcome,
    int? ExitCode = null,
    string? ErrorMessage = null);

/// <summary>
/// Downloads the official WHLK-signed BSD-2-Clause usbip-win2 installer over HTTPS with strict host-allowlist
/// redirect validation, verifies its pinned SHA-256 digest, and invokes a silent UAC-elevated install.
/// </summary>
public static class UsbipDriverInstaller
{
    public const string OfficialVersion = "0.9.8.1";
    public const string OfficialReleasePageUrl = "https://github.com/vadimgrn/usbip-win2/releases/latest";
    public const string OfficialDownloadUrl =
        $"https://github.com/vadimgrn/usbip-win2/releases/download/v.{OfficialVersion}/USBip-{OfficialVersion}-x64.exe";
    public const string OfficialSha256Hex =
        "38CAD6D4432B52D5BB9409D9AD03B72FDFFC4ADA4CD3A48FBECA1A2752A8518A";
    public const string SilentInstallArguments =
        "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTEXITCODE=3010 /SP- /MERGETASKS=\"!desktopicon\"";

    private const int ErrorCancelled = 1223;
    private const int ErrorSuccessRebootRequired = 3010;
    private const int MaxRedirects = 5;
    private const long MaxDownloadBytes = 100L * 1024 * 1024; // 100 MB hard safety cap

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None
    })
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    static UsbipDriverInstaller()
    {
        string version = "0.1.0";
        Assembly? entry = Assembly.GetEntryAssembly();
        if (entry?.GetName().Name?.StartsWith("Gamepadly", StringComparison.OrdinalIgnoreCase) == true)
        {
            string? infoVer = entry.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVer))
            {
                string clean = infoVer.Split('+')[0].Trim();
                if (clean.Length > 0) version = clean;
            }
            else if (entry.GetName().Version is Version v)
            {
                version = $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
            }
        }

        if (!Http.DefaultRequestHeaders.UserAgent.TryParseAdd($"GamepadlyDesktop/{version}"))
        {
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("GamepadlyDesktop/0.1.0");
        }
    }

    public static bool IsAllowedDownloadUri(Uri? uri)
    {
        if (uri is null || !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string host = uri.Host.ToLowerInvariant();
        return host == "github.com" || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
    }

    public static async Task<DriverInstallResult> DownloadAndInstallAsync(
        IProgress<(string Stage, int? Percent)>? progress = null,
        CancellationToken ct = default)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GamepadlyDesktop");
        string installerPath = Path.Combine(tempDir, $"USBip-{OfficialVersion}-x64.exe");

        try
        {
            Directory.CreateDirectory(tempDir);

            bool needsDownload = !File.Exists(installerPath) ||
                                 !await VerifyFileSha256Async(installerPath, OfficialSha256Hex, ct).ConfigureAwait(false);

            if (needsDownload)
            {
                progress?.Report(("downloading", 0));
                await DownloadFileWithValidatedRedirectsAsync(new Uri(OfficialDownloadUrl), installerPath, progress, ct)
                    .ConfigureAwait(false);

                progress?.Report(("verifying", null));
                bool hashOk = await VerifyFileSha256Async(installerPath, OfficialSha256Hex, ct).ConfigureAwait(false);
                if (!hashOk)
                {
                    TryDeleteFile(installerPath);
                    return new DriverInstallResult(
                        DriverInstallOutcome.Failed,
                        ErrorMessage: "Downloaded driver SHA-256 verification failed. Aborted for safety.");
                }
            }

            progress?.Report(("installing", null));

            var psi = new ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = SilentInstallArguments,
                UseShellExecute = true,
                Verb = "runas"
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return new DriverInstallResult(
                    DriverInstallOutcome.Failed,
                    ErrorMessage: "Failed to launch usbip-win2 installer.");
            }

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return VerifyInstallation(proc.ExitCode, UsbipWin2Client.TryLocateInstalled() is not null, IsControllerRegistered());
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return new DriverInstallResult(DriverInstallOutcome.UserCancelled);
        }
        catch (OperationCanceledException)
        {
            return new DriverInstallResult(DriverInstallOutcome.UserCancelled);
        }
        catch (Exception ex)
        {
            return new DriverInstallResult(DriverInstallOutcome.Failed, ErrorMessage: ex.Message);
        }
        finally
        {
            TryDeleteFile(installerPath);
        }
    }

    public static DriverInstallResult ClassifyExitCode(int exitCode) => exitCode switch
    {
        0 => new DriverInstallResult(DriverInstallOutcome.InstalledReady, ExitCode: 0),
        ErrorSuccessRebootRequired => new DriverInstallResult(DriverInstallOutcome.RebootRequired, ExitCode: exitCode),
        _ => new DriverInstallResult(
            DriverInstallOutcome.Failed,
            ExitCode: exitCode,
            ErrorMessage: $"Driver installer exited with code {exitCode}.")
    };

    internal static bool IsControllerRegistered()
    {
        // usbip.exe can be present even if the upstream device installation failed.
        // Check registration only. The driver might not be running until after a reboot.
        try
        {
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\usbip2_ude");
            return service?.GetValue("ImagePath") is string path && !string.IsNullOrWhiteSpace(path);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    internal static DriverInstallResult VerifyInstallation(int exitCode, bool cliPresent, bool controllerRegistered)
    {
        DriverInstallResult result = ClassifyExitCode(exitCode);
        if (result.Outcome == DriverInstallOutcome.Failed || (cliPresent && controllerRegistered))
        {
            return result;
        }

        return new DriverInstallResult(DriverInstallOutcome.Failed, exitCode,
            "USBip installation is incomplete. Check usbip.exe and the usbip2_ude driver, then try again.");
    }

    public static async Task<bool> VerifyFileSha256Async(string filePath, string expectedHex, CancellationToken ct = default)
    {
        try
        {
            await using FileStream fs = File.OpenRead(filePath);
            byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
            string actual = Convert.ToHexString(hash);
            return CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(actual.ToUpperInvariant()),
                System.Text.Encoding.ASCII.GetBytes(expectedHex.Trim().ToUpperInvariant()));
        }
        catch
        {
            return false;
        }
    }

    private static async Task DownloadFileWithValidatedRedirectsAsync(
        Uri startUri,
        string destinationPath,
        IProgress<(string Stage, int? Percent)>? progress,
        CancellationToken ct)
    {
        Uri current = startUri;
        HttpResponseMessage? response = null;

        try
        {
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                if (!IsAllowedDownloadUri(current))
                {
                    throw new InvalidOperationException($"Blocked disallowed download host: {current.Host}");
                }

                response = await Http.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                int code = (int)response.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    Uri? location = response.Headers.Location;
                    response.Dispose();
                    response = null;
                    if (location is null)
                    {
                        throw new InvalidOperationException("Redirect response missing Location header.");
                    }
                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                break;
            }

            if (response is null)
            {
                throw new InvalidOperationException("Exceeded maximum allowed HTTPS redirects.");
            }

            long? totalBytes = response.Content.Headers.ContentLength;
            if (totalBytes.HasValue && totalBytes.Value > MaxDownloadBytes)
            {
                throw new InvalidOperationException($"Driver download size ({totalBytes.Value} bytes) exceeds safety limit.");
            }

            string tmpPath = destinationPath + ".part";
            try
            {
                await using (Stream remote = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (FileStream local = File.Create(tmpPath))
                {
                    byte[] buffer = new byte[64 * 1024];
                    long received = 0;
                    int lastReportedPct = -1;

                    while (true)
                    {
                        int read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false);
                        if (read == 0) break;

                        received += read;
                        if (received > MaxDownloadBytes)
                        {
                            throw new InvalidOperationException("Driver download exceeded maximum safety limit.");
                        }

                        await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                        if (totalBytes.HasValue && totalBytes.Value > 0)
                        {
                            int pct = (int)Math.Clamp(received * 100 / totalBytes.Value, 0, 100);
                            if (pct != lastReportedPct)
                            {
                                lastReportedPct = pct;
                                progress?.Report(("downloading", pct));
                            }
                        }
                    }
                }

                File.Move(tmpPath, destinationPath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(tmpPath);
                throw;
            }
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { /* best effort */ }
    }
}
