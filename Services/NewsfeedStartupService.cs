using Microsoft.Win32;

namespace ChartAnalysis.Services;

/// <summary>
/// Controls the "start with Windows" entry under
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run. The merged app
/// registers itself as "ChartAnalysis"; the standalone Newsfeed app's
/// legacy "Newsfeed" entry is removed so a moved/merged install does
/// not leave a stale autostart pointing at the old exe.
/// </summary>
public static class NewsfeedStartupService {
  private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
  private const string ValueName = "ChartAnalysis";
  private const string LegacyValueName = "Newsfeed";

  /// <param name="enabled">True to register the current exe, false to remove the entry.</param>
  /// <returns>True if the registry was updated (or already matched), false on failure.</returns>
  public static bool Apply (bool enabled) {
    try {
      var exePath = Environment.ProcessPath;
      if (string.IsNullOrWhiteSpace (exePath)) return false;

      using var key = Registry.CurrentUser.OpenSubKey (RunKeyPath, writable: true)
                      ?? Registry.CurrentUser.CreateSubKey (RunKeyPath);
      if (key is null) return false;

      if (enabled) {
        // Quoted so paths containing spaces survive. Rewritten on every
        // apply so a moved exe (e.g. rebuilt into bin\Release) stays correct.
        key.SetValue (ValueName, $"\"{exePath}\"");
      }
      else {
        key.DeleteValue (ValueName, throwOnMissingValue: false);
      }

      // Migrate away from the standalone Newsfeed autostart entry.
      key.DeleteValue (LegacyValueName, throwOnMissingValue: false);
      return true;
    }
    catch {
      return false;
    }
  }

  public static bool IsEnabled () {
    try {
      using var key = Registry.CurrentUser.OpenSubKey (RunKeyPath, writable: false);
      return key?.GetValue (ValueName) is not null;
    }
    catch {
      return false;
    }
  }
}
