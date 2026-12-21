using System.IO;
using System.Text.Json;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// One user-provided AI provider stored in ChartAnalysis.json.
/// </summary>
public sealed class SavedProviderEntry
{
    public string Name { get; set; } = string.Empty;
    public string ApiBaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
}

/// <summary>
/// Reads and writes the AI provider list as JSON next to the executable. The file is never
/// created at startup unless an older ChartAnalysis.ini is found, in which case it is migrated
/// to ChartAnalysis.json automatically.
/// </summary>
public static class ProviderSettingsFile
{
    public const string FileName = "ChartAnalysis.json";
    public const string LegacyFileName = "ChartAnalysis.ini";
    public const string CustomSectionName = "custom";
    public const string ActiveProviderKey = "activeProvider";

    // On-disk schema version. Files written by a newer app version are ignored
    // (callers fall back to defaults) instead of being misread.
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    /// <summary>
    /// The ChartAnalysis.json used by the running app: always beside the executable in the
    /// app's runtime directory (<see cref="AppContext.BaseDirectory"/>). No copy is read from
    /// or written to any other directory.
    /// </summary>
    public static string FilePath
    {
        get
        {
            var baseDirectory = AppContext.BaseDirectory.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return Path.Combine(baseDirectory, FileName);
        }
    }

    /// <summary>
    /// The file is always written beside the executable in the app's runtime directory.
    /// No per-user AppData copy is ever created or consulted.
    /// </summary>
    private static string WritablePath => FilePath;

    /// <summary>
    /// Loads every saved provider from ChartAnalysis.json. When only the old
    /// ChartAnalysis.ini exists it is read and migrated to JSON, then returned. A missing or
    /// unreadable file yields an empty list, so the caller can fall back to the blank Custom entry.
    /// </summary>
    public static IReadOnlyList<SavedProviderEntry> Load()
        => ReadDocument().Providers ?? new List<SavedProviderEntry>();

    /// <summary>
    /// Reads the top-level activeProvider value so the app can re-select the provider that was
    /// in use when it last closed. Returns null when the file or value is missing.
    /// </summary>
    public static string? LoadActiveProvider() => ReadDocument().ActiveProvider;

    /// <summary>
    /// Writes the providers as a JSON object, sorted alphabetically with "Custom" always last.
    /// The active provider id is stored alongside them so the next start can re-select it.
    /// Missing parent folders are created.
    /// </summary>
    public static void Save(IEnumerable<SavedProviderEntry> entries, string? activeProviderId = null)
    {
        // Preserve the newsfeed/theme/app sections stored in the same document.
        var existing = ReadDocument();
        SaveDocument(new ProviderSettingsDocument
        {
            ActiveProvider = activeProviderId,
            Providers = entries.ToList(),
            Newsfeed = existing.Newsfeed,
            Theme = existing.Theme,
            App = existing.App
        });
    }

    /// <summary>Loads the newsfeed settings stored in ChartAnalysis.json, or null when absent.</summary>
    public static NewsfeedSettings? LoadNewsfeed() => ReadDocument().Newsfeed;

    /// <summary>
    /// Writes the newsfeed settings into ChartAnalysis.json beside the executable while
    /// preserving any saved providers and the active provider selection.
    /// </summary>
    public static void SaveNewsfeed(NewsfeedSettings settings)
    {
        var existing = ReadDocument();
        if (existing.App is not null)
        {
            existing.App.MinimizeToTrayOnMinimize = settings.MinimizeToTray;
            existing.App.MinimizeToTrayOnClose = settings.CloseToTray;
            existing.App.RunAtStartup = settings.AutoStartOnWindowsStartup;
        }
        SaveDocument(new ProviderSettingsDocument
        {
            ActiveProvider = existing.ActiveProvider,
            Providers = existing.Providers ?? new List<SavedProviderEntry>(),
            Newsfeed = settings,
            Theme = existing.Theme,
            App = existing.App
        });
    }

    /// <summary>Loads the selected colour theme, normalized and falling back to Default.</summary>
    public static string LoadTheme() => ThemeCatalog.Normalize(ReadDocument().Theme);

    /// <summary>
    /// Writes the selected colour theme into ChartAnalysis.json while preserving any saved
    /// providers, the active provider selection and the newsfeed settings.
    /// </summary>
    public static void SaveTheme(string? theme)
    {
        var existing = ReadDocument();
        if (existing.App is not null)
        {
            existing.App.Theme = ThemeCatalog.Normalize(theme);
        }
        SaveDocument(new ProviderSettingsDocument
        {
            ActiveProvider = existing.ActiveProvider,
            Providers = existing.Providers ?? new List<SavedProviderEntry>(),
            Newsfeed = existing.Newsfeed,
            Theme = ThemeCatalog.Normalize(theme),
            App = existing.App
        });
    }

    /// <summary>
    /// Loads the merged shell/app settings from ChartAnalysis.json. Files written before the
    /// AppTemplate shell merge have no app section; their legacy newsfeed/theme values are
    /// mapped so existing user preferences are preserved.
    /// </summary>
    public static AppSettings LoadAppSettings()
    {
        var document = ReadDocument();
        if (document.App is not null)
        {
            document.App.Theme = ThemeCatalog.Normalize(document.App.Theme ?? document.Theme);
            return document.App;
        }

        var settings = new AppSettings();
        if (document.Newsfeed is not null)
        {
            settings.RunAtStartup = document.Newsfeed.AutoStartOnWindowsStartup;
            settings.MinimizeToTrayOnMinimize = document.Newsfeed.MinimizeToTray;
            settings.MinimizeToTrayOnClose = document.Newsfeed.CloseToTray;
        }
        settings.Theme = ThemeCatalog.Normalize(document.Theme);
        return settings;
    }

    /// <summary>
    /// Writes the merged shell/app settings into ChartAnalysis.json beside the executable,
    /// keeping the legacy newsfeed behaviour flags and top-level theme in sync.
    /// </summary>
    public static void SaveAppSettings(AppSettings settings)
    {
        var existing = ReadDocument();
        var newsfeed = existing.Newsfeed ?? new NewsfeedSettings();
        newsfeed.MinimizeToTray = settings.MinimizeToTrayOnMinimize;
        newsfeed.CloseToTray = settings.MinimizeToTrayOnClose;
        newsfeed.AutoStartOnWindowsStartup = settings.RunAtStartup;

        settings.Theme = ThemeCatalog.Normalize(settings.Theme);
        SaveDocument(new ProviderSettingsDocument
        {
            ActiveProvider = existing.ActiveProvider,
            Providers = existing.Providers ?? new List<SavedProviderEntry>(),
            Newsfeed = newsfeed,
            Theme = settings.Theme,
            App = settings
        });
    }

    /// <summary>
    /// Alphabetical order with "Custom" (by section name, case-insensitive) pinned last.
    /// Case-insensitive name duplicates keep only the first entry.
    /// </summary>
    public static IEnumerable<SavedProviderEntry> Order(IEnumerable<SavedProviderEntry> entries)
    {
        var named = entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Name))
            .DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var custom = named
            .Where(e => e.Name.Equals(CustomSectionName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return named
            .Where(e => !e.Name.Equals(CustomSectionName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Concat(custom);
    }

    private static ProviderSettingsDocument ReadDocument()
    {
        foreach (var path in JsonCandidates())
        {
            var document = TryReadJson(path);
            if (document is not null) return document;
        }

        foreach (var path in LegacyCandidates())
        {
            var document = TryReadLegacy(path);
            if (document is null) continue;

            // The old INI is kept as a backup; the app uses JSON from this point on.
            var providers = document.Providers ?? new List<SavedProviderEntry>();
            if (providers.Count > 0 || !string.IsNullOrWhiteSpace(document.ActiveProvider))
            {
                try
                {
                    SaveDocument(document);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // Migration is best-effort; the parsed legacy values are still returned.
                }
            }

            return document;
        }

        return new ProviderSettingsDocument();
    }

    private static IEnumerable<string> JsonCandidates()
    {
        yield return FilePath;
    }

    private static IEnumerable<string> LegacyCandidates()
    {
        var localDirectory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(localDirectory))
        {
            yield return Path.Combine(localDirectory, LegacyFileName);
        }
    }

    private static ProviderSettingsDocument? TryReadJson(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;

            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) return null;

            var document = JsonSerializer.Deserialize<ProviderSettingsDocument>(text, SerializerOptions);
            if (document is null) return null;
            if (document.Version > CurrentVersion) return null;

            document.Providers ??= new List<SavedProviderEntry>();
            return document;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static ProviderSettingsDocument? TryReadLegacy(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;

            var providers = new List<SavedProviderEntry>();
            var document = new ProviderSettingsDocument { Providers = providers };
            SavedProviderEntry? current = null;

            foreach (var rawLine in File.ReadAllLines(path))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    var section = line[1..^1].Trim();
                    if (section.Length == 0) continue;

                    current = new SavedProviderEntry { Name = section };
                    providers.Add(current);
                    continue;
                }

                var separator = line.IndexOf('=');
                if (separator <= 0) continue;

                var key = line[..separator].Trim();
                var value = Unquote(line[(separator + 1)..].Trim());

                if (current is null)
                {
                    if (key.Equals(ActiveProviderKey, StringComparison.OrdinalIgnoreCase))
                    {
                        document.ActiveProvider = value.Length == 0 ? null : value;
                    }
                    continue;
                }

                if (key.Equals("apiBaseUrl", StringComparison.OrdinalIgnoreCase))
                {
                    current.ApiBaseUrl = value;
                }
                else if (key.Equals("apiKey", StringComparison.OrdinalIgnoreCase))
                {
                    current.ApiKey = value;
                }
                else if (key.Equals("model", StringComparison.OrdinalIgnoreCase))
                {
                    current.Model = value;
                }
            }

            return document;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void SaveDocument(ProviderSettingsDocument document)
    {
        var ordered = new ProviderSettingsDocument
        {
            Version = CurrentVersion,
            ActiveProvider = document.ActiveProvider,
            Providers = Order(document.Providers ?? new List<SavedProviderEntry>()).ToList(),
            Newsfeed = document.Newsfeed,
            Theme = document.Theme,
            App = document.App
        };

        var path = WritablePath;
        var json = JsonSerializer.Serialize(ordered, SerializerOptions) + Environment.NewLine;

        // Atomic swap: a crash mid-write keeps the previous file intact.
        AtomicJsonFile.WriteAllText(path, json);
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2
            && ((value[0] == '"' && value[^1] == '"')
                || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        return value;
    }

    private sealed class ProviderSettingsDocument
    {
        public int Version { get; set; } = CurrentVersion;
        public string? ActiveProvider { get; set; }
        public List<SavedProviderEntry>? Providers { get; set; } = new();
        public NewsfeedSettings? Newsfeed { get; set; }
        public string? Theme { get; set; }
        public AppSettings? App { get; set; }
    }
}
