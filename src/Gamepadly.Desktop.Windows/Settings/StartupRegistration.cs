using Microsoft.Win32;

namespace Gamepadly.Desktop.Windows.Settings;

/// <summary>
/// Manages per-user Windows login auto-start (HKCU Run key) launching minimized to the system tray.
/// </summary>
public static class StartupRegistration
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GamepadlyDesktop";

    public static bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled, string? executablePath = null)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Cannot open HKCU Run registry key.");

        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        string exe = executablePath ?? Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot resolve executable path.");
        key.SetValue(ValueName, $"\"{exe}\" --minimized", RegistryValueKind.String);
    }
}
