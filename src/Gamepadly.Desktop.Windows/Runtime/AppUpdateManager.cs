using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Gamepadly.Desktop.Windows.Runtime;

public sealed record AppReleaseInfo(
    string Version,
    string TagName,
    string HtmlUrl,
    string PortableAssetName,
    string PortableDownloadUrl,
    string SetupAssetName,
    string SetupDownloadUrl,
    string ChecksumsDownloadUrl);

public sealed record AppUpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    AppReleaseInfo? Release = null,
    string? ErrorMessage = null);

public sealed record AppUpdateDownloadResult(
    bool Success,
    string? DownloadedPath = null,
    string? ErrorMessage = null);

/// <summary>
/// Checks GitHub Releases for newer stable versions of Gamepadly Desktop and downloads update artifacts
/// with strict HTTPS host-allowlist redirect validation, size caps, PE header verification, and SHA-256 verification.
/// </summary>
public static class AppUpdateManager
{
    public const string ReleasesPageUrl = "https://github.com/gamepadly/gamepadly-desktop/releases/latest";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/gamepadly/gamepadly-desktop/releases/latest";
    private const string ExpectedRepoPrefix = "https://github.com/gamepadly/gamepadly-desktop/";
    private const string ExpectedTagPrefix = "https://github.com/gamepadly/gamepadly-desktop/releases/tag/";
    private const string ChecksumsAssetName = "SHA256SUMS.txt";

    private const int MaxRedirects = 5;
    private const int MaxNetworkAttempts = 2;
    private const long MaxApiBytes = 512L * 1024;
    private const long MaxChecksumsBytes = 64L * 1024;
    private const long MaxBinaryBytes = 250L * 1024 * 1024; // Self-contained .NET 10 EXE + future headroom
    private const long MinBinaryBytes = 64L * 1024;

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None
        })
        {
            Timeout = TimeSpan.FromMinutes(3)
        };

        string version = GetCurrentAppVersion();
        if (!client.DefaultRequestHeaders.UserAgent.TryParseAdd($"GamepadlyDesktop/{version}"))
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GamepadlyDesktop/0.1.0");
        }
        return client;
    }

    public static string GetCurrentAppVersion()
    {
        Assembly? entry = Assembly.GetEntryAssembly();
        if (entry?.GetName().Name?.StartsWith("Gamepadly", StringComparison.OrdinalIgnoreCase) == true)
        {
            string? infoVer = entry.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVer))
            {
                string clean = infoVer.Split('+')[0].Trim().TrimStart('v', 'V');
                if (clean.Length > 0) return clean;
            }
            if (entry.GetName().Version is Version v)
            {
                return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
            }
        }
        return "0.1.0";
    }

    public static string BuildPortableAssetName(string normalizedVersion) =>
        $"GamepadlyDesktop-v{normalizedVersion}-win-x64.exe";

    public static string BuildSetupAssetName(string normalizedVersion) =>
        $"GamepadlyDesktop-Setup-v{normalizedVersion}-x64.exe";

    public static bool IsAllowedApiUri(Uri? uri) =>
        uri is not null &&
        uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
        uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase);

    public static bool IsAllowedDownloadUri(Uri? uri)
    {
        if (uri is null || !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string host = uri.Host.ToLowerInvariant();
        return host == "github.com" || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
    }

    public static bool ShouldNotifyUpdate(string? availableVersion, string? lastNotifiedVersion)
    {
        if (!AppDeploymentManager.TryParseSemVer(availableVersion, out _, out _, out _))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(lastNotifiedVersion) ||
            !AppDeploymentManager.TryParseSemVer(lastNotifiedVersion, out _, out _, out _))
        {
            return true;
        }

        return AppDeploymentManager.CompareVersions(availableVersion, lastNotifiedVersion) > 0;
    }

    public static async Task<AppUpdateCheckResult> CheckForUpdateAsync(
        string? currentVersion = null,
        CancellationToken ct = default)
    {
        string localVersion = string.IsNullOrWhiteSpace(currentVersion) ? GetCurrentAppVersion() : currentVersion;

        // Primary: lightweight 302 redirect on /releases/latest (immune to api.github.com 60 req/hr IP limits).
        AppUpdateCheckResult redirectRes = await CheckViaReleasesRedirectAsync(localVersion, ct).ConfigureAwait(false);
        if (redirectRes.Success)
        {
            return redirectRes;
        }

        // Fallback: GitHub REST API /releases/latest.
        AppUpdateCheckResult apiRes = await CheckViaGitHubApiAsync(localVersion, ct).ConfigureAwait(false);
        if (apiRes.Success)
        {
            return apiRes;
        }

        return new AppUpdateCheckResult(
            Success: false,
            UpdateAvailable: false,
            ErrorMessage: string.IsNullOrWhiteSpace(apiRes.ErrorMessage) ? redirectRes.ErrorMessage : apiRes.ErrorMessage);
    }

    private static async Task<AppUpdateCheckResult> CheckViaReleasesRedirectAsync(string localVersion, CancellationToken ct)
    {
        Exception? lastEx = null;
        for (int attempt = 1; attempt <= MaxNetworkAttempts; attempt++)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

                var startUri = new Uri(ReleasesPageUrl);
                using var req = new HttpRequestMessage(HttpMethod.Get, startUri);
                using HttpResponseMessage resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                int code = (int)resp.StatusCode;
                if (code is not (301 or 302 or 303 or 307 or 308))
                {
                    return new AppUpdateCheckResult(false, false, ErrorMessage: $"Unexpected status from releases/latest: HTTP {code}");
                }

                Uri? location = resp.Headers.Location;
                if (location is null)
                {
                    return new AppUpdateCheckResult(false, false, ErrorMessage: "Release redirect missing Location header.");
                }

                Uri targetUri = location.IsAbsoluteUri ? location : new Uri(startUri, location);
                if (!IsAllowedDownloadUri(targetUri))
                {
                    return new AppUpdateCheckResult(false, false, ErrorMessage: "Blocked disallowed release redirect target.");
                }

                string fullUrl = targetUri.AbsoluteUri;
                if (!fullUrl.StartsWith(ExpectedTagPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return new AppUpdateCheckResult(false, false, ErrorMessage: "No published release tag found yet.");
                }

                string tagSegment = fullUrl[ExpectedTagPrefix.Length..];
                int cut = tagSegment.IndexOfAny(['/', '?', '#']);
                if (cut >= 0) tagSegment = tagSegment[..cut];
                string tagName = Uri.UnescapeDataString(tagSegment).Trim();

                if (!AppDeploymentManager.TryParseSemVer(tagName, out int maj, out int min, out int pat))
                {
                    return new AppUpdateCheckResult(false, false, ErrorMessage: $"Unexpected release tag: {tagName}");
                }

                string normalized = $"{maj}.{min}.{pat}";
                string escapedTag = Uri.EscapeDataString(tagName);
                string downloadBase = $"{ExpectedRepoPrefix}releases/download/{escapedTag}/";
                string portableName = BuildPortableAssetName(normalized);
                string setupName = BuildSetupAssetName(normalized);

                var release = new AppReleaseInfo(
                    Version: normalized,
                    TagName: tagName,
                    HtmlUrl: ExpectedTagPrefix + escapedTag,
                    PortableAssetName: portableName,
                    PortableDownloadUrl: downloadBase + portableName,
                    SetupAssetName: setupName,
                    SetupDownloadUrl: downloadBase + setupName,
                    ChecksumsDownloadUrl: downloadBase + ChecksumsAssetName);

                bool available = AppDeploymentManager.CompareVersions(normalized, localVersion) > 0;
                return new AppUpdateCheckResult(true, available, release);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastEx = ex;
                if (attempt < MaxNetworkAttempts)
                {
                    await Task.Delay(500 * attempt, ct).ConfigureAwait(false);
                }
            }
        }

        return new AppUpdateCheckResult(false, false, ErrorMessage: lastEx?.Message ?? "Release check failed.");
    }

    private static async Task<AppUpdateCheckResult> CheckViaGitHubApiAsync(string localVersion, CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            byte[] payload = await DownloadBytesStrictAsync(LatestReleaseApiUrl, isApi: true, MaxApiBytes, timeoutCts.Token)
                .ConfigureAwait(false);

            using JsonDocument doc = JsonDocument.Parse(payload);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new AppUpdateCheckResult(false, false, ErrorMessage: "Invalid GitHub release payload.");
            }

            if ((root.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True) ||
                (root.TryGetProperty("prerelease", out JsonElement preEl) && preEl.ValueKind == JsonValueKind.True))
            {
                return new AppUpdateCheckResult(true, false);
            }

            string tagName = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
            if (!AppDeploymentManager.TryParseSemVer(tagName, out int maj, out int min, out int pat))
            {
                return new AppUpdateCheckResult(false, false, ErrorMessage: $"Unexpected release tag: {tagName}");
            }

            string normalized = $"{maj}.{min}.{pat}";
            string htmlUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) ? htmlEl.GetString() ?? string.Empty : string.Empty;
            if (!htmlUrl.StartsWith(ExpectedRepoPrefix, StringComparison.OrdinalIgnoreCase))
            {
                htmlUrl = ReleasesPageUrl;
            }

            string portableName = BuildPortableAssetName(normalized);
            string setupName = BuildSetupAssetName(normalized);
            string portableUrl = string.Empty;
            string setupUrl = string.Empty;
            string sumsUrl = string.Empty;

            if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsEl.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty;
                    string dl = asset.TryGetProperty("browser_download_url", out JsonElement u) ? u.GetString() ?? string.Empty : string.Empty;
                    if (string.Equals(name, portableName, StringComparison.OrdinalIgnoreCase))
                    {
                        portableUrl = dl;
                    }
                    else if (string.Equals(name, setupName, StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl = dl;
                    }
                    else if (string.Equals(name, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        sumsUrl = dl;
                    }
                }
            }

            var release = new AppReleaseInfo(
                Version: normalized,
                TagName: tagName,
                HtmlUrl: htmlUrl,
                PortableAssetName: portableName,
                PortableDownloadUrl: portableUrl,
                SetupAssetName: setupName,
                SetupDownloadUrl: setupUrl,
                ChecksumsDownloadUrl: sumsUrl);

            bool available = AppDeploymentManager.CompareVersions(normalized, localVersion) > 0;
            return new AppUpdateCheckResult(true, available, release);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AppUpdateCheckResult(false, false, ErrorMessage: ex.Message);
        }
    }

    public static async Task<AppUpdateDownloadResult> DownloadAndVerifyAssetAsync(
        AppReleaseInfo release,
        bool useSetupInstaller,
        string destinationPath,
        IProgress<(string Stage, int? Percent)>? progress = null,
        CancellationToken ct = default)
    {
        string assetName = useSetupInstaller ? release.SetupAssetName : release.PortableAssetName;
        string downloadUrl = useSetupInstaller ? release.SetupDownloadUrl : release.PortableDownloadUrl;

        if (string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(release.ChecksumsDownloadUrl))
        {
            return new AppUpdateDownloadResult(false, ErrorMessage: $"Release {release.TagName} is missing {assetName} or {ChecksumsAssetName}.");
        }

        try
        {
            progress?.Report(("verifying-sums", null));
            byte[] sumsBytes = await DownloadBytesStrictAsync(release.ChecksumsDownloadUrl, isApi: false, MaxChecksumsBytes, ct)
                .ConfigureAwait(false);
            string sumsText = Encoding.UTF8.GetString(sumsBytes);
            string expectedHash = ParseSha256ForAsset(sumsText, assetName);
            if (string.IsNullOrEmpty(expectedHash))
            {
                return new AppUpdateDownloadResult(false, ErrorMessage: $"No valid SHA-256 entry for {assetName} found in {ChecksumsAssetName}.");
            }

            string? dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            SafeDelete(destinationPath);

            progress?.Report(("downloading", 0));
            await DownloadToFileStrictAsync(downloadUrl, destinationPath, MaxBinaryBytes, progress, ct).ConfigureAwait(false);

            progress?.Report(("verifying", null));
            var fi = new FileInfo(destinationPath);
            if (!fi.Exists || fi.Length < MinBinaryBytes)
            {
                SafeDelete(destinationPath);
                return new AppUpdateDownloadResult(false, ErrorMessage: "Downloaded update binary is incomplete.");
            }

            bool validPeAndHash = await VerifyPeAndSha256Async(destinationPath, expectedHash, ct).ConfigureAwait(false);
            if (!validPeAndHash)
            {
                SafeDelete(destinationPath);
                return new AppUpdateDownloadResult(false, ErrorMessage: "Update integrity verification failed (PE header or SHA-256 mismatch).");
            }

            return new AppUpdateDownloadResult(true, DownloadedPath: destinationPath);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SafeDelete(destinationPath);
            throw;
        }
        catch (Exception ex)
        {
            SafeDelete(destinationPath);
            return new AppUpdateDownloadResult(false, ErrorMessage: ex.Message);
        }
    }

    public static string ParseSha256ForAsset(string? sumsText, string? assetName)
    {
        if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(assetName)) return string.Empty;
        if (sumsText[0] == '\uFEFF') sumsText = sumsText[1..];

        foreach (string rawLine in sumsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            int sep = -1;
            for (int i = 0; i < line.Length; i++)
            {
                if (char.IsWhiteSpace(line[i]))
                {
                    sep = i;
                    break;
                }
            }
            if (sep != 64) continue;

            string hashCandidate = line[..64];
            if (!IsHex64(hashCandidate)) continue;

            string filePart = line[sep..].Trim();
            if (filePart.StartsWith('*')) filePart = filePart[1..].Trim();
            if (filePart.StartsWith("./", StringComparison.Ordinal) || filePart.StartsWith(".\\", StringComparison.Ordinal))
            {
                filePart = filePart[2..];
            }

            if (string.Equals(Path.GetFileName(filePart), assetName, StringComparison.OrdinalIgnoreCase))
            {
                return hashCandidate.ToLowerInvariant();
            }
        }

        return string.Empty;
    }

    public static async Task<bool> VerifyPeAndSha256Async(string filePath, string expectedSha256Hex, CancellationToken ct = default)
    {
        if (!File.Exists(filePath) || !IsHex64(expectedSha256Hex)) return false;

        byte[] expectedBytes = Convert.FromHexString(expectedSha256Hex);
        await using FileStream fs = File.OpenRead(filePath);
        int b0 = fs.ReadByte();
        int b1 = fs.ReadByte();
        if (b0 != 0x4D || b1 != 0x5A) // "MZ" PE magic
        {
            return false;
        }

        fs.Position = 0;
        byte[] actualBytes = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    private static async Task<byte[]> DownloadBytesStrictAsync(string startUrl, bool isApi, long maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await ExecuteStrictGetAsync(startUrl, isApi, maxBytes, ms, progress: null, ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    private static async Task DownloadToFileStrictAsync(
        string startUrl,
        string destPath,
        long maxBytes,
        IProgress<(string Stage, int? Percent)>? progress,
        CancellationToken ct)
    {
        await using var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await ExecuteStrictGetAsync(startUrl, isApi: false, maxBytes, fs, progress, ct).ConfigureAwait(false);
        await fs.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task ExecuteStrictGetAsync(
        string startUrl,
        bool isApi,
        long maxBytes,
        Stream destination,
        IProgress<(string Stage, int? Percent)>? progress,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(startUrl, UriKind.Absolute, out Uri? currentUri))
        {
            throw new InvalidOperationException("Invalid update URL.");
        }

        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            bool allowed = isApi ? IsAllowedApiUri(currentUri) : IsAllowedDownloadUri(currentUri);
            if (!allowed)
            {
                throw new InvalidOperationException($"Blocked disallowed update host: {currentUri.Host}");
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
            req.Headers.TryAddWithoutValidation("Accept", isApi ? "application/vnd.github+json" : "*/*");

            using HttpResponseMessage resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308)
            {
                Uri? location = resp.Headers.Location;
                if (location is null)
                {
                    throw new InvalidOperationException("Redirect response missing Location header.");
                }
                currentUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Unexpected HTTP status {code} from {currentUri.Host}.");
            }

            long? contentLen = resp.Content.Headers.ContentLength;
            if (contentLen.HasValue && contentLen.Value > maxBytes)
            {
                throw new IOException($"Update payload exceeds {maxBytes / (1024 * 1024)} MB safety limit.");
            }

            await using Stream net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int lastPct = -1;
            int read;

            while ((read = await net.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                totalRead += read;
                if (totalRead > maxBytes)
                {
                    throw new IOException($"Update download exceeded {maxBytes / (1024 * 1024)} MB safety limit.");
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                if (progress is not null && contentLen is > 0)
                {
                    int pct = (int)Math.Clamp(totalRead * 100L / contentLen.Value, 0, 100);
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        progress.Report(("downloading", pct));
                    }
                }
            }
            return;
        }

        throw new IOException("Too many HTTP redirects while downloading update.");
    }

    private static bool IsHex64(string? s)
    {
        if (s is null || s.Length != 64) return false;
        foreach (char c in s)
        {
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    private static void SafeDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignored */ }
    }
}
