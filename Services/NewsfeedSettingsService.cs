using System.IO;
using System.Text.Json;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>Loads/saves <see cref="NewsfeedSettings"/> as JSON in %AppData%\Newsfeed\settings.json.</summary>
public static class NewsfeedSettingsService {
  // Hoisted: JsonSerializerOptions is safe to reuse (its cached type metadata
  // is the expensive part), so every save no longer rebuilds the options.
  private static readonly JsonSerializerOptions SerializerOptions = new () { WriteIndented = true };

  public static string SettingsFilePath => Path.Combine (
    Environment.GetFolderPath (Environment.SpecialFolder.ApplicationData),
    "Newsfeed",
    "settings.json");

  public static NewsfeedSettings Load () {
    try {
      if (File.Exists (SettingsFilePath)) {
        var json = File.ReadAllText (SettingsFilePath);
        var settings = JsonSerializer.Deserialize<NewsfeedSettings> (json);
        if (settings is not null && settings.Version <= NewsfeedSettings.CurrentVersion) {
          settings.SanitizeRefreshInterval ();
          return settings;
        }
      }
    }
    catch {
      // Corrupt/unreadable settings file: fall back to defaults.
    }
    return new NewsfeedSettings ();
  }

  public static void Save (NewsfeedSettings settings) {
    settings.Version = NewsfeedSettings.CurrentVersion;
    var json = JsonSerializer.Serialize (settings, SerializerOptions);
    // Atomic swap: a crash mid-write keeps the previous file intact.
    AtomicJsonFile.WriteAllText (SettingsFilePath, json);
  }
}
