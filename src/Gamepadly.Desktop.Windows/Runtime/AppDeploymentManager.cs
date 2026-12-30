using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json;
using Gamepadly.Desktop.Windows.Settings;
using Microsoft.Win32;

namespace Gamepadly.Desktop.Windows.Runtime;

public enum RelocationOutcome
{
    ContinueHere,
    ExitCurrentProcess,
    RunningInstanceNeedsManualQuit,
    AlreadyRunningElevated
}

public enum SingleInstanceStatus
{
    Acquired,
    AlreadyRunning,
    AlreadyRunningElevated
}

/// <summary>
/// Manages single-instance coordination, graceful cross-version handoff, canonical tray path standardization,
/// Start Menu integration, and safe NTFS atomic binary swaps for Gamepadly Desktop.
/// </summary>
public static class AppDeploymentManager
{
    public const string AppUserModelId = "Gamepadly.Desktop";
    public const string DevAppUserModelId = "Gamepadly.Desktop.Dev";
    public const string PortableMarkerFileName = "gamepadly-desktop.portable";
    public const string LegacyPortableMarkerFileName = "portable";
    public const string InnoSetupUninstallSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{8E91C73A-2F5B-4B9E-8C24-9A1D72E4F501}_is1";
    public const string SingleInstanceMutexName = @"Local\Gamepadly.Desktop.SingleInstance";
    public const string ActivateEventName = @"Local\Gamepadly.Desktop.ActivateWindow";
    public const string ShutdownEventName = @"Local\Gamepadly.Desktop.Shutdown";

    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly HashSet<string> GamepadlySettingsFingerprintKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "UsbipTcpPort",
        "StickDeadzonePercent",
        "RumbleGain",
        "GripLeftTarget",
        "GripRightTarget",
        "CButtonTarget",
        "AntiCheatAutoPause",
        "OutputProfile",
        "FaceButtonLayout",
        "LastBleAddress"
    };

    public static void TrySetProcessAppUserModelId(bool isDevBuild)
    {
        try
        {
            _ = SetCurrentProcessExplicitAppUserModelID(isDevBuild ? DevAppUserModelId : AppUserModelId);
        }
        catch { /* non-fatal on unsupported hosts */ }
    }

    public static string CanonicalAppDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Gamepadly",
        "Desktop");

    public static string CanonicalExePath => Path.Combine(CanonicalAppDir, "GamepadlyDesktop.exe");

    public static string StartMenuShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        "Gamepadly Desktop.lnk");

    public static string CommonStartMenuShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        "Gamepadly Desktop.lnk");

    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            return Path.GetFullPath(path).TrimEnd('\\', '/');
        }
        catch
        {
            return path.Trim();
        }
    }

    public static bool PathsEqual(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) &&
        !string.IsNullOrWhiteSpace(b) &&
        string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);

    public static bool TryParseSemVer(string? raw, out int major, out int minor, out int patch)
    {
        major = 0;
        minor = 0;
        patch = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
        {
            s = s[1..];
        }

        // Ignore build metadata; reject prerelease tags as stable version matches.
        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0) s = s[..plusIdx];
        if (s.Contains('-')) return false;

        string[] parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return false;

        if (!int.TryParse(parts[0], out major) || major < 0) return false;
        if (!int.TryParse(parts[1], out minor) || minor < 0) return false;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0)) return false;
        return true;
    }

    public static int CompareVersions(string? left, string? right)
    {
        bool lOk = TryParseSemVer(left, out int lMaj, out int lMin, out int lPat);
        bool rOk = TryParseSemVer(right, out int rMaj, out int rMin, out int rPat);
        if (!lOk && !rOk) return 0;
        if (!lOk) return -1;
        if (!rOk) return 1;

        if (lMaj != rMaj) return lMaj.CompareTo(rMaj);
        if (lMin != rMin) return lMin.CompareTo(rMin);
        return lPat.CompareTo(rPat);
    }

    public static string ReadFileVersion(string exePath)
    {
        try
        {
            if (!File.Exists(exePath)) return string.Empty;
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(exePath);
            return SelectStableFileVersion(info.ProductVersion, info.FileVersion);
        }
        catch { /* ignored */ }
        return string.Empty;
    }

    public static string SelectStableFileVersion(string? productVersion, string? fileVersion)
    {
        if (!string.IsNullOrWhiteSpace(productVersion))
        {
            string trimmedProduct = productVersion.Trim();
            int plusIdx = trimmedProduct.IndexOf('+');
            string coreProduct = plusIdx >= 0 ? trimmedProduct[..plusIdx] : trimmedProduct;
            // Prerelease/dev builds (e.g., 0.4.0-dev, 0.4.0-beta.1) must not fall through to FileVersion.
            if (coreProduct.Contains('-'))
            {
                return string.Empty;
            }
        }

        foreach (string? candidate in new[] { productVersion, fileVersion })
        {
            if (TryParseSemVer(candidate, out int maj, out int min, out int pat) &&
                (maj > 0 || min > 0 || pat > 0))
            {
                return $"{maj}.{min}.{pat}";
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Returns true only for self-contained single-file published executables (never unpacked dev builds or dotnet.exe).
    /// </summary>
    public static bool IsSingleFilePublishedBinary(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;
        string fileName = Path.GetFileName(exePath);
        if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? dir = Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(dir)) return false;

        // Unpacked dev/framework-dependent builds always ship a .deps.json side-by-side.
        if (File.Exists(Path.Combine(dir, "GamepadlyDesktop.deps.json")) ||
            File.Exists(Path.Combine(dir, "GamepadlyDesktop.dll")))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Returns true when the directory is a shared user drop folder (Downloads, Desktop, Documents,
    /// UserProfile, or Temp root) where generic 'portable' or 'settings.json' files often belong to other apps.
    /// Dedicated subdirectories inside those folders return false.
    /// </summary>
    public static bool IsSharedDropDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;

        string normalized = NormalizePath(dir);
        if (string.IsNullOrEmpty(normalized)) return false;

        if (PathsEqual(normalized, GetDownloadsDirectory()) ||
            PathsEqual(normalized, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)) ||
            PathsEqual(normalized, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)) ||
            PathsEqual(normalized, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)) ||
            PathsEqual(normalized, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ||
            PathsEqual(normalized, Path.GetTempPath()))
        {
            return true;
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return !string.IsNullOrEmpty(userProfile) &&
               PathsEqual(normalized, Path.Combine(userProfile, "Downloads"));
    }

    public static bool HasPortableMarkerInDirectory(string? dir) =>
        HasPortableMarkerInDirectory(dir, IsSharedDropDirectory(dir));

    public static bool HasPortableMarkerInDirectory(string? dir, bool isSharedDropDirectory)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;

        if (File.Exists(Path.Combine(dir, PortableMarkerFileName)))
        {
            return true;
        }

        if (isSharedDropDirectory)
        {
            return false;
        }

        return File.Exists(Path.Combine(dir, LegacyPortableMarkerFileName)) ||
               File.Exists(Path.Combine(dir, "settings.json"));
    }

    public static bool IsPortableMode(string? exePath, string[] args)
    {
        if (args.Any(a => a.Equals("--portable", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        string? dir = string.IsNullOrWhiteSpace(exePath) ? null : Path.GetDirectoryName(exePath);
        return HasPortableMarkerInDirectory(dir);
    }

    /// <summary>
    /// Returns true when the app is managed by the Inno Setup installer (unins000.exe present or under Program Files).
    /// </summary>
    public static bool IsInstallerManaged(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        string normalized = NormalizePath(exePath);
        string? dir = Path.GetDirectoryName(normalized);
        if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "unins000.exe")))
        {
            return true;
        }

        string pf64 = NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        string pf86 = NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

        return (!string.IsNullOrEmpty(pf64) && normalized.StartsWith(pf64 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) ||
               (!string.IsNullOrEmpty(pf86) && normalized.StartsWith(pf86 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Acquires the cross-version single-instance mutex safely, distinguishing normal contention from elevated UAC instances.
    /// </summary>
    public static SingleInstanceStatus TryAcquireSingleInstance(out Mutex? mutex)
    {
        mutex = null;
        try
        {
            var candidate = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
            if (createdNew)
            {
                mutex = candidate;
                return SingleInstanceStatus.Acquired;
            }

            bool acquired = false;
            try
            {
                acquired = candidate.WaitOne(0, false);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (acquired)
            {
                mutex = candidate;
                return SingleInstanceStatus.Acquired;
            }

            candidate.Dispose();
            return SingleInstanceStatus.AlreadyRunning;
        }
        catch (UnauthorizedAccessException)
        {
            return SingleInstanceStatus.AlreadyRunningElevated;
        }
    }

    public static SingleInstanceStatus ProbeRunningInstance()
    {
        SingleInstanceStatus status = TryAcquireSingleInstance(out Mutex? probe);
        if (probe is not null)
        {
            try { probe.ReleaseMutex(); } catch { /* ignored */ }
            probe.Dispose();
        }
        return status;
    }

    public static bool TrySignalActivate()
    {
        try
        {
            using EventWaitHandle ev = EventWaitHandle.OpenExisting(ActivateEventName);
            ev.Set();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Requests a running instance to perform a clean hardware disconnect and exit, waiting up to timeoutMs for mutex release.
    /// </summary>
    public static bool TryRequestRunningInstanceShutdown(int timeoutMs, out bool elevatedConflict)
    {
        elevatedConflict = false;
        SingleInstanceStatus initial = ProbeRunningInstance();
        if (initial == SingleInstanceStatus.Acquired) return true;
        if (initial == SingleInstanceStatus.AlreadyRunningElevated)
        {
            elevatedConflict = true;
            return false;
        }

        bool signaled = false;
        try
        {
            using EventWaitHandle ev = EventWaitHandle.OpenExisting(ShutdownEventName);
            ev.Set();
            signaled = true;
        }
        catch
        {
            signaled = false;
        }

        int waitTotal = signaled ? timeoutMs : 500;
        int elapsed = 0;
        while (elapsed < waitTotal)
        {
            Thread.Sleep(100);
            elapsed += 100;
            SingleInstanceStatus current = ProbeRunningInstance();
            if (current == SingleInstanceStatus.Acquired) return true;
            if (current == SingleInstanceStatus.AlreadyRunningElevated)
            {
                elevatedConflict = true;
                return false;
            }
        }

        return ProbeRunningInstance() == SingleInstanceStatus.Acquired;
    }

    /// <summary>
    /// Returns the path of an existing Inno Setup managed installation (if present),
    /// checking 64-bit Uninstall registry metadata first and the default Program Files folder as fallback.
    /// </summary>
    public static string? TryFindInstalledExePath()
    {
        foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using RegistryKey? key = baseKey.OpenSubKey(InnoSetupUninstallSubKey, writable: false);
                string? installDir = (key?.GetValue("InstallLocation") as string)
                    ?? (key?.GetValue("Inno Setup: App Path") as string);
                if (!string.IsNullOrWhiteSpace(installDir))
                {
                    string cleanedDir = installDir.Trim().Trim('"').Trim();
                    if (!string.IsNullOrEmpty(cleanedDir))
                    {
                        string candidate = Path.Combine(cleanedDir, "GamepadlyDesktop.exe");
                        if (File.Exists(candidate) && IsInstallerManaged(candidate))
                        {
                            return NormalizePath(candidate);
                        }
                    }
                }
            }
            catch { /* ignore registry read failures */ }
        }

        string pf64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(pf64))
        {
            string fallback = Path.Combine(pf64, "Gamepadly", "Desktop", "GamepadlyDesktop.exe");
            if (File.Exists(fallback) && IsInstallerManaged(fallback))
            {
                return NormalizePath(fallback);
            }
        }

        return null;
    }

    public static bool ShouldPreferInstalledCopy(string currentVersion, string installedVersion) =>
        !string.IsNullOrWhiteSpace(installedVersion) &&
        TryParseSemVer(installedVersion, out _, out _, out _) &&
        CompareVersions(currentVersion, installedVersion) <= 0;

    /// <summary>
    /// Returns true only when the JSON object contains at least one Gamepadly-Desktop-specific setting key,
    /// avoiding false positives against unrelated settings.json files (e.g., VS Code or Windows Terminal).
    /// </summary>
    public static bool LooksLikeGamepadlySettingsJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            string cleaned = json.TrimStart('\uFEFF');
            using JsonDocument doc = JsonDocument.Parse(cleaned);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (GamepadlySettingsFingerprintKeys.Contains(prop.Name))
                {
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Migrates a Gamepadly settings.json that an older build may have written into a shared drop folder
    /// (such as Downloads) into the standard %LocalAppData%\GamepadlyDesktop\settings.json location
    /// without overwriting existing canonical settings or deleting the original file.
    /// </summary>
    public static bool TryMigrateMisfiledSharedFolderSettings(
        string? sourceDir,
        string targetSettingsPath,
        bool assumeSharedDropDirectory = false)
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || string.IsNullOrWhiteSpace(targetSettingsPath))
        {
            return false;
        }
        if (!assumeSharedDropDirectory && !IsSharedDropDirectory(sourceDir))
        {
            return false;
        }
        if (File.Exists(targetSettingsPath))
        {
            return false;
        }

        string sourceFile = Path.Combine(sourceDir, "settings.json");
        try
        {
            var fi = new FileInfo(sourceFile);
            if (!fi.Exists || fi.Length <= 0 || fi.Length > 64 * 1024)
            {
                return false;
            }

            string json = File.ReadAllText(sourceFile, Encoding.UTF8);
            if (!LooksLikeGamepadlySettingsJson(json))
            {
                return false;
            }

            string? targetDir = Path.GetDirectoryName(targetSettingsPath);
            if (!string.IsNullOrEmpty(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            File.Copy(sourceFile, targetSettingsPath, overwrite: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Standardizes standalone single-file launches into %LocalAppData%\Gamepadly\Desktop\GamepadlyDesktop.exe
    /// BEFORE creating any tray icon so Windows 11 Taskbar never accumulates duplicate versioned tray entries,
    /// and launching a newer downloaded EXE seamlessly upgrades any older tray instance.
    /// Skipped for explicit portable mode, Inno Setup Program Files installs, and dev builds.
    /// </summary>
    public static RelocationOutcome EnsureCanonicalLocationIfNeeded(
        string currentExePath,
        string currentVersion,
        string[] args,
        bool skipRelocation = false)
    {
        if (skipRelocation ||
            args.Any(a => a.Equals("--no-relocate", StringComparison.OrdinalIgnoreCase)) ||
            IsPortableMode(currentExePath, args) ||
            IsInstallerManaged(currentExePath) ||
            !IsSingleFilePublishedBinary(currentExePath))
        {
            return RelocationOutcome.ContinueHere;
        }

        string currentExe = NormalizePath(currentExePath);
        string canonicalExe = NormalizePath(CanonicalExePath);
        if (string.IsNullOrEmpty(currentExe) || string.IsNullOrEmpty(canonicalExe))
        {
            return RelocationOutcome.ContinueHere;
        }

        TryMigrateMisfiledSharedFolderSettings(Path.GetDirectoryName(currentExe), BridgeSettingsStore.StandardFilePath);

        bool minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        string forwardedFlags = minimized ? " --minimized" : string.Empty;

        // Check for an existing Inno Setup installation BEFORE the canonical-path short-circuit so a
        // surviving %LocalAppData% copy (e.g. after Over-the-Shoulder UAC or a locked cleanup) self-heals
        // and hands off cleanly to the installed copy instead of keeping two Start Menu / tray entries alive.
        string? installedExe = TryFindInstalledExePath();
        if (!string.IsNullOrEmpty(installedExe) && !PathsEqual(currentExe, installedExe))
        {
            string installedVersion = ReadFileVersion(installedExe);
            if (ShouldPreferInstalledCopy(currentVersion, installedVersion))
            {
                try
                {
                    if (StartupRegistration.IsEnabled())
                    {
                        StartupRegistration.SetEnabled(true, installedExe);
                    }
                }
                catch { /* best-effort autostart path sync */ }

                if (!PathsEqual(StartMenuShortcutPath, CommonStartMenuShortcutPath) &&
                    File.Exists(CommonStartMenuShortcutPath))
                {
                    SafeDelete(StartMenuShortcutPath);
                }

                SingleInstanceStatus installedRunning = ProbeRunningInstance();
                if (installedRunning == SingleInstanceStatus.AlreadyRunningElevated)
                {
                    return RelocationOutcome.AlreadyRunningElevated;
                }
                if (installedRunning == SingleInstanceStatus.AlreadyRunning)
                {
                    TrySignalActivate();
                    return RelocationOutcome.ExitCurrentProcess;
                }

                try
                {
                    LaunchDetached(installedExe, $"--no-relocate{forwardedFlags}");
                    return RelocationOutcome.ExitCurrentProcess;
                }
                catch { /* fall through to canonical handling if installed binary cannot launch */ }
            }
        }

        if (PathsEqual(currentExe, canonicalExe))
        {
            EnsureDesktopIntegrations(canonicalExe);
            return RelocationOutcome.ContinueHere;
        }

        try
        {
            Directory.CreateDirectory(CanonicalAppDir);

            bool canonicalExists = File.Exists(canonicalExe);
            string canonicalVersion = canonicalExists ? ReadFileVersion(canonicalExe) : string.Empty;
            bool shouldCopy = !canonicalExists ||
                              string.IsNullOrEmpty(canonicalVersion) ||
                              CompareVersions(currentVersion, canonicalVersion) > 0;

            if (shouldCopy)
            {
                if (!TryRequestRunningInstanceShutdown(5000, out bool elevated))
                {
                    return elevated
                        ? RelocationOutcome.AlreadyRunningElevated
                        : RelocationOutcome.RunningInstanceNeedsManualQuit;
                }

                string stagedNew = canonicalExe + ".new";
                try
                {
                    File.Copy(currentExe, stagedNew, overwrite: true);
                    AtomicSwapBinary(canonicalExe, stagedNew);
                }
                catch
                {
                    SafeDelete(stagedNew);
                    return RelocationOutcome.ContinueHere;
                }

                EnsureDesktopIntegrations(canonicalExe);

                string relaunchArgs = $"--no-relocate --wait-pid {Environment.ProcessId}{forwardedFlags}";
                LaunchDetached(canonicalExe, relaunchArgs);
                return RelocationOutcome.ExitCurrentProcess;
            }

            // Canonical EXE already exists and is the same or newer version.
            EnsureDesktopIntegrations(canonicalExe);
            SingleInstanceStatus running = ProbeRunningInstance();
            if (running == SingleInstanceStatus.AlreadyRunningElevated)
            {
                return RelocationOutcome.AlreadyRunningElevated;
            }
            if (running == SingleInstanceStatus.AlreadyRunning)
            {
                TrySignalActivate();
                return RelocationOutcome.ExitCurrentProcess;
            }

            LaunchDetached(canonicalExe, $"--no-relocate{forwardedFlags}");
            return RelocationOutcome.ExitCurrentProcess;
        }
        catch
        {
            return RelocationOutcome.ContinueHere;
        }
    }

    public static void EnsureDesktopIntegrations(string canonicalExe)
    {
        if (string.IsNullOrWhiteSpace(canonicalExe)) return;
        EnsureStartMenuShortcut(canonicalExe);
        try
        {
            if (StartupRegistration.IsEnabled())
            {
                StartupRegistration.SetEnabled(true, canonicalExe);
            }
        }
        catch { /* best-effort autostart path sync */ }
    }

    /// <summary>
    /// Replaces targetExe in-place with stagedNewExe using NTFS rename-while-running semantics.
    /// Rolls back automatically if placing the new binary fails.
    /// </summary>
    public static void AtomicSwapBinary(string targetExe, string stagedNewExe)
    {
        if (string.IsNullOrWhiteSpace(targetExe) || !File.Exists(stagedNewExe))
        {
            throw new FileNotFoundException("Staged update binary not found.", stagedNewExe);
        }

        string oldExe = targetExe + ".old";
        SafeDelete(oldExe);

        bool movedOriginal = false;
        if (File.Exists(targetExe))
        {
            if (File.Exists(oldExe))
            {
                oldExe = $"{targetExe}.old.{DateTime.UtcNow.Ticks}";
            }
            File.Move(targetExe, oldExe);
            movedOriginal = true;
        }

        try
        {
            File.Move(stagedNewExe, targetExe);
        }
        catch
        {
            if (movedOriginal && File.Exists(oldExe) && !File.Exists(targetExe))
            {
                try { File.Move(oldExe, targetExe); } catch { /* ignored */ }
            }
            throw;
        }
    }

    public static void LaunchDetached(string exePath, string arguments, bool useShellExecute = false)
    {
        var psi = new ProcessStartInfo(exePath, arguments)
        {
            UseShellExecute = useShellExecute,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty
        };
        Process.Start(psi);
    }

    public static void CleanupStaleUpdateFilesAsync(string? currentExePath, int waitPid)
    {
        if (string.IsNullOrWhiteSpace(currentExePath)) return;

        _ = Task.Run(() =>
        {
            try
            {
                if (waitPid > 0 && waitPid != Environment.ProcessId)
                {
                    try
                    {
                        using Process oldProc = Process.GetProcessById(waitPid);
                        oldProc.WaitForExit(5000);
                    }
                    catch { /* process already exited */ }
                }

                string? dir = Path.GetDirectoryName(currentExePath);
                string fileName = Path.GetFileName(currentExePath);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName) || !Directory.Exists(dir))
                {
                    return;
                }

                for (int attempt = 0; attempt < 12; attempt++)
                {
                    bool anyRemaining = false;
                    try
                    {
                        foreach (string oldFile in Directory.GetFiles(dir, fileName + ".old*"))
                        {
                            try { File.Delete(oldFile); }
                            catch { anyRemaining = true; }
                        }

                        string newFile = Path.Combine(dir, fileName + ".new");
                        if (File.Exists(newFile))
                        {
                            try { File.Delete(newFile); }
                            catch { anyRemaining = true; }
                        }
                    }
                    catch { /* ignored */ }

                    if (!anyRemaining) break;
                    Thread.Sleep(250);
                }
            }
            catch { /* best-effort cleanup */ }
        });
    }

    public static void EnsureStartMenuShortcut(
        string targetExe,
        string? shortcutPathOverride = null,
        string? appUserModelId = AppUserModelId)
    {
        try
        {
            string shortcutPath = string.IsNullOrWhiteSpace(shortcutPathOverride)
                ? StartMenuShortcutPath
                : shortcutPathOverride;
            string? shortcutDir = Path.GetDirectoryName(shortcutPath);
            if (!string.IsNullOrEmpty(shortcutDir))
            {
                Directory.CreateDirectory(shortcutDir);
            }

            var link = (IShellLinkW)new ShellLinkCoClass();
            try
            {
                link.SetPath(targetExe);
                link.SetWorkingDirectory(Path.GetDirectoryName(targetExe) ?? string.Empty);
                link.SetDescription("Gamepadly Desktop - Open-source PC controller companion");
                link.SetIconLocation(targetExe, 0);

                if (!string.IsNullOrWhiteSpace(appUserModelId) && link is IPropertyStore propStore)
                {
                    var key = new PropertyKey
                    {
                        FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                        PropertyId = 5 // PKEY_AppUserModel_ID
                    };
                    var pv = new PropVariant
                    {
                        VariantType = 31, // VT_LPWSTR
                        PointerValue = Marshal.StringToCoTaskMemUni(appUserModelId)
                    };
                    try
                    {
                        _ = propStore.SetValue(ref key, ref pv);
                        _ = propStore.Commit();
                    }
                    finally
                    {
                        _ = PropVariantClear(ref pv);
                    }
                }

                var file = (IPersistFile)link;
                file.Save(shortcutPath, false);
            }
            finally
            {
                if (Marshal.IsComObject(link))
                {
                    Marshal.ReleaseComObject(link);
                }
            }
        }
        catch { /* best-effort Start Menu shortcut */ }
    }

    public static string? TryReadShortcutAppUserModelId(string shortcutPath)
    {
        if (string.IsNullOrWhiteSpace(shortcutPath) || !File.Exists(shortcutPath)) return null;
        try
        {
            var link = (IShellLinkW)new ShellLinkCoClass();
            try
            {
                ((IPersistFile)link).Load(shortcutPath, 0);
                if (link is IPropertyStore propStore)
                {
                    var key = new PropertyKey
                    {
                        FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                        PropertyId = 5
                    };
                    if (propStore.GetValue(ref key, out PropVariant pv) == 0)
                    {
                        try
                        {
                            return pv.VariantType == 31 && pv.PointerValue != IntPtr.Zero
                                ? Marshal.PtrToStringUni(pv.PointerValue)
                                : null;
                        }
                        finally
                        {
                            _ = PropVariantClear(ref pv);
                        }
                    }
                }
            }
            finally
            {
                if (Marshal.IsComObject(link))
                {
                    Marshal.ReleaseComObject(link);
                }
            }
        }
        catch { /* ignore COM inspection failures */ }
        return null;
    }

    private static string GetDownloadsDirectory()
    {
        IntPtr pPath = IntPtr.Zero;
        try
        {
            int hr = SHGetKnownFolderPath(in FolderIdDownloads, 0, IntPtr.Zero, out pPath);
            if (hr == 0 && pPath != IntPtr.Zero)
            {
                return Marshal.PtrToStringUni(pPath) ?? string.Empty;
            }
        }
        catch { /* fall back to UserProfile\Downloads */ }
        finally
        {
            if (pPath != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pPath);
            }
        }
        return string.Empty;
    }

    private static void SafeDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignored */ }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        in Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort VariantType;
        [FieldOffset(2)] public ushort Reserved1;
        [FieldOffset(4)] public ushort Reserved2;
        [FieldOffset(6)] public ushort Reserved3;
        [FieldOffset(8)] public IntPtr PointerValue;
        [FieldOffset(16)] public IntPtr ExtraPadding;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant pv);
        [PreserveSig] int Commit();
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
