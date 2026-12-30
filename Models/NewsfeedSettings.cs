using System.Text.Json.Serialization;

namespace ChartAnalysis.Models;

/// <summary>
/// Newsfeed settings, persisted in the shared ChartAnalysis.json document beside the
/// executable (see Services/NewsfeedSettingsService.cs). Kept separate from
/// <see cref="AppSettings"/> (the ChartAnalysis AI/capture settings).
/// </summary>
public sealed class NewsfeedSettings {
  /// <summary>On-disk schema version; files from a newer app version are ignored.</summary>
  public const int CurrentVersion = 1;

  /// <summary>Serialized schema version (absent in legacy files, which deserialize as current).</summary>
  public int Version { get; set; } = CurrentVersion;

  /// <summary>Smallest allowed non-zero automatic refresh interval, in seconds.</summary>
  public const int MinRefreshIntervalSeconds = 10;

  /// <summary>Largest allowed automatic refresh interval, in seconds (24 hours).</summary>
  public const int MaxRefreshIntervalSeconds = 86400;

  /// <summary>When the window is minimized, hide it to the tray instead of the taskbar.</summary>
  public bool MinimizeToTray { get; set; } = true;

  /// <summary>Closing the window hides it to the tray instead of exiting.</summary>
  public bool CloseToTray { get; set; }

  /// <summary>Start the app automatically when Windows starts (HKCU Run key).</summary>
  public bool AutoStartOnWindowsStartup { get; set; }

  /// <summary>Automatic news refresh interval in seconds. 0 means no automatic updates.</summary>
  public int RefreshIntervalSeconds { get; set; } = 60;

  /// <summary>
  /// The newsfeed "Important only" filter, selected by default, persisted in ChartAnalysis.json;
  /// files without the property deserialize as true.
  /// </summary>
  public bool ImportantOnly { get; set; } = true;

  public NewsfeedSettings Clone () => (NewsfeedSettings)MemberwiseClone ();

  /// <summary>0 (off) or between 10 seconds and 24 hours is valid.</summary>
  public static bool IsValidRefreshInterval (int seconds) =>
    seconds == 0 ||
    (seconds >= MinRefreshIntervalSeconds && seconds <= MaxRefreshIntervalSeconds);

  /// <summary>Bring a hand-edited/invalid value back into the valid range.</summary>
  public void SanitizeRefreshInterval () {
    if (RefreshIntervalSeconds < 0) {
      RefreshIntervalSeconds = 0;
    }
    else if (RefreshIntervalSeconds != 0 && RefreshIntervalSeconds < MinRefreshIntervalSeconds) {
      RefreshIntervalSeconds = MinRefreshIntervalSeconds;
    }
    else if (RefreshIntervalSeconds > MaxRefreshIntervalSeconds) {
      RefreshIntervalSeconds = MaxRefreshIntervalSeconds;
    }
  }

  /// <summary>Short human-readable form of <see cref="RefreshIntervalSeconds"/>.</summary>
  [JsonIgnore]
  public string RefreshIntervalDisplay {
    get {
      if (RefreshIntervalSeconds == 0) return "off";
      if (RefreshIntervalSeconds < 60) return $"{RefreshIntervalSeconds}s";
      if (RefreshIntervalSeconds % 60 == 0) return $"{RefreshIntervalSeconds / 60}m";
      return $"{RefreshIntervalSeconds / 60}m {RefreshIntervalSeconds % 60}s";
    }
  }
}
