using System;
using Microsoft.Win32;

namespace T3Quota.App;

internal static class LaunchAtLogin
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "t3quota";

    public static bool IsSupported => !string.IsNullOrWhiteSpace(Environment.ProcessPath);

    public static bool IsEnabled
    {
        get
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
                return false;

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                var value = (key?.GetValue(ValueName) as string)?.Trim();
                if (string.IsNullOrWhiteSpace(value))
                    return false;

                var unquoted = value.Trim('"');
                return string.Equals(unquoted, exePath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public static string Subtitle => IsSupported
        ? "Open automatically when you sign in to Windows"
        : "Install t3quota.exe to enable launch at login";

    public static void SetEnabled(bool enabled)
    {
        if (!IsSupported)
            return;

        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Could not open Windows startup registry key.");

        if (enabled)
        {
            var exePath = Environment.ProcessPath!;
            key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
