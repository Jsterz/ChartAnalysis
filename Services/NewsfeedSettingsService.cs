using System.IO;
using System.Text.Json;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Loads/saves <see cref="NewsfeedSettings"/> in the shared ChartAnalysis.json document
/// beside the executable (see <see cref="ProviderSettingsFile"/>). No files are written
/// outside the app's runtime directory.
/// </summary>
public static class NewsfeedSettingsService {
  public static string SettingsFilePath => ProviderSettingsFile.FilePath;

  public static NewsfeedSettings Load () {
    try {
      var settings = ProviderSettingsFile.LoadNewsfeed ();
      if (settings is not null && settings.Version <= NewsfeedSettings.CurrentVersion) {
        settings.SanitizeRefreshInterval ();
        return settings;
      }
    }
    catch {
      // Corrupt/unreadable settings file: fall back to defaults.
    }
    return new NewsfeedSettings ();
  }

  public static void Save (NewsfeedSettings settings) {
    settings.Version = NewsfeedSettings.CurrentVersion;
    ProviderSettingsFile.SaveNewsfeed (settings);
  }
}
