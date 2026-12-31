using System.IO;
using System.Text;

namespace Gamepadly.Desktop.Platform.Runtime;

/// <summary>
/// Thread-safe, bounded rolling text log writer for local diagnostics (%LOCALAPPDATA%\GamepadlyDesktop\desktop.log).
/// Automatically rotates to a single backup file (.1) when size exceeds <see cref="MaxBytesPerFile"/> and never throws
/// back into the application UI or hot input path.
/// </summary>
public sealed class RollingFileLogger : IDisposable
{
    public const long DefaultMaxBytesPerFile = 256 * 1024;

    private readonly string _filePath;
    private readonly string _backupPath;
    private readonly long _maxBytesPerFile;
    private readonly object _gate = new();
    private bool _disposed;

    public string FilePath => _filePath;

    public RollingFileLogger(string filePath, long maxBytesPerFile = DefaultMaxBytesPerFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        _backupPath = filePath + ".1";
        _maxBytesPerFile = Math.Max(4096, maxBytesPerFile);
    }

    public static string ResolveDefaultLogPath(string settingsFilePath)
    {
        string? dir = Path.GetDirectoryName(settingsFilePath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GamepadlyDesktop");
        }
        return Path.Combine(dir, "desktop.log");
    }

    public void WriteLine(string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return;
        }

        string formatted = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
        lock (_gate)
        {
            if (_disposed) return;

            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                RotateIfNeededLocked();
                File.AppendAllText(_filePath, formatted, Encoding.UTF8);
            }
            catch
            {
                // Non-fatal: AV locks, read-only portable folders, or disk-full must never interrupt controller bridging.
            }
        }
    }

    private void RotateIfNeededLocked()
    {
        try
        {
            var info = new FileInfo(_filePath);
            if (!info.Exists || info.Length < _maxBytesPerFile)
            {
                return;
            }

            File.Move(_filePath, _backupPath, overwrite: true);
        }
        catch
        {
            // Ignore rotation contention; next write will either succeed or retry.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }
}
