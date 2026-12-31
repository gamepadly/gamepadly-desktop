using System.Diagnostics;

namespace Gamepadly.Desktop.Platform.Runtime;

/// <summary>
/// Read-only runtime process checks for:
/// 1) Steam / modern SDL emulators that natively support Switch Pro 1 (to warn about potential double input
///    when Switch Pro 1 is bridged to Virtual Xbox 360 without ever installing HidHide).
/// 2) Strict anti-cheat game executables where virtual USB controllers should be automatically released
///    when AntiCheatAutoPause is enabled.
/// </summary>
public static class EnvironmentGuard
{
    private static readonly (string ProcessName, string DisplayName)[] ConflictingInputApps =
    [
        ("steam", "Steam"),
        ("ryujinx", "Ryujinx"),
        ("cemu", "Cemu"),
        ("dolphin", "Dolphin"),
        ("yuzu", "Yuzu"),
        ("suyu", "Suyu"),
        ("eden", "Eden"),
        ("citron", "Citron"),
        ("rpcs3", "RPCS3"),
        ("pcsx2-qt", "PCSX2"),
        ("pcsx2", "PCSX2")
    ];

    private static readonly (string ProcessName, string DisplayName)[] StrictAntiCheatGames =
    [
        ("VALORANT-Win64-Shipping", "VALORANT"),
        ("League of Legends", "League of Legends")
    ];

    public static IReadOnlyList<string> MonitoredAntiCheatGameNames { get; } =
        StrictAntiCheatGames.Select(g => g.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static IReadOnlyList<string> DetectConflictingInputApps() =>
        FindConflictingInputApps(SnapshotRunningProcessNames());

    public static string? DetectStrictAntiCheatGame() =>
        FindStrictAntiCheatGame(SnapshotRunningProcessNames());

    public static IReadOnlyList<string> SnapshotRunningProcessNames() =>
        EnumerateRunningProcessNames();

    public static IReadOnlyList<string> FindConflictingInputApps(IEnumerable<string> processNames)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        foreach (string raw in processNames)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string name = NormalizeProcessName(raw);
            foreach (var (proc, display) in ConflictingInputApps)
            {
                if (name.Equals(proc, StringComparison.OrdinalIgnoreCase) && seen.Add(display))
                {
                    found.Add(display);
                }
            }
        }
        return found;
    }

    public static string? FindStrictAntiCheatGame(IEnumerable<string> processNames)
    {
        foreach (string raw in processNames)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string name = NormalizeProcessName(raw);
            foreach (var (proc, display) in StrictAntiCheatGames)
            {
                if (name.Equals(proc, StringComparison.OrdinalIgnoreCase))
                {
                    return display;
                }
            }
        }
        return null;
    }

    private static string NormalizeProcessName(string raw)
    {
        string trimmed = raw.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }

    private static IReadOnlyList<string> EnumerateRunningProcessNames()
    {
        var names = new List<string>();
        Process[] procs;
        try
        {
            procs = Process.GetProcesses();
        }
        catch
        {
            return names;
        }

        foreach (Process p in procs)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(p.ProcessName))
                {
                    names.Add(p.ProcessName);
                }
            }
            catch { /* ignore protected processes */ }
            finally
            {
                p.Dispose();
            }
        }

        return names;
    }
}
