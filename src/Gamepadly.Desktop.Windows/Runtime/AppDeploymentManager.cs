using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Gamepadly.Desktop.Windows.Settings;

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
    public const string SingleInstanceMutexName = @"Local\Gamepadly.Desktop.SingleInstance";
    public const string ActivateEventName = @"Local\Gamepadly.Desktop.ActivateWindow";
    public const string ShutdownEventName = @"Local\Gamepadly.Desktop.Shutdown";

    public static string CanonicalAppDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Gamepadly",
        "Desktop");

    public static string CanonicalExePath => Path.Combine(CanonicalAppDir, "GamepadlyDesktop.exe");

    public static string StartMenuShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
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
            foreach (string? candidate in new[] { info.ProductVersion, info.FileVersion })
            {
                if (TryParseSemVer(candidate, out int maj, out int min, out int pat) &&
                    (maj > 0 || min > 0 || pat > 0))
                {
                    return $"{maj}.{min}.{pat}";
                }
            }
        }
        catch { /* ignored */ }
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

    public static bool IsPortableMode(string? exePath, string[] args)
    {
        if (args.Any(a => a.Equals("--portable", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        string? dir = string.IsNullOrWhiteSpace(exePath) ? null : Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(dir)) return false;

        return File.Exists(Path.Combine(dir, "portable")) ||
               File.Exists(Path.Combine(dir, "settings.json"));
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

        if (PathsEqual(currentExe, canonicalExe))
        {
            EnsureDesktopIntegrations(canonicalExe);
            return RelocationOutcome.ContinueHere;
        }

        bool minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        string forwardedFlags = minimized ? " --minimized" : string.Empty;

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

    public static void EnsureStartMenuShortcut(string targetExe)
    {
        try
        {
            string shortcutPath = StartMenuShortcutPath;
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
                link.SetDescription("Gamepadly Desktop — Open-source PC controller companion");
                link.SetIconLocation(targetExe, 0);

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

    private static void SafeDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignored */ }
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
