using System;
using Microsoft.Win32;

namespace ChartAnalysis.Services;

/// <summary>Adds/removes the app from the current user's Run key (open at Windows startup).</summary>
public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ChartAnalysis";
    private const string LegacyValueName = "Newsfeed";

    public static bool Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

            if (key is null) return false;

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return false;
                key.SetValue(ValueName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            // Migrate away from the standalone Newsfeed autostart entry.
            key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            return true;
        }
        catch
        {
            // Registry access can fail on locked-down machines; startup is optional.
            return false;
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is not null;
        }
        catch
        {
            return false;
        }
    }
}
