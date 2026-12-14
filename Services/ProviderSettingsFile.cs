using System.IO;
using System.Text.Json;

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
    /// The ChartAnalysis.json used by the running app. The writable copy lives beside the .exe,
    /// so fall back to that directory when a temporary program copy is inside a bundle folder.
    /// </summary>
    public static string FilePath
    {
        get
        {
            var baseDirectory = AppContext.BaseDirectory.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var folder = Directory.GetParent(baseDirectory)?.Name;
            if (string.Equals(folder, "bundle", StringComparison.OrdinalIgnoreCase))
            {
                baseDirectory = Directory.GetParent(baseDirectory)!.FullName;
            }

            return Path.Combine(baseDirectory, FileName);
        }
    }

    /// <summary>
    /// Same folder as the .exe when it is writable, otherwise the per-user application data
    /// folder. Used only when the app has to create the file.
    /// </summary>
    private static string WritablePath
    {
        get
        {
            var path = FilePath;
            try
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                    var probe = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
                    using (File.Create(probe, 1, FileOptions.DeleteOnClose))
                    {
                    }

                    return path;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            var fallback = AppDataPath;
            Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
            return fallback;
        }
    }

    private static string AppDataPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ChartAnalysis",
        FileName);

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
        SaveDocument(new ProviderSettingsDocument
        {
            ActiveProvider = activeProviderId,
            Providers = entries.ToList()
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
        yield return AppDataPath;
    }

    private static IEnumerable<string> LegacyCandidates()
    {
        var localDirectory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(localDirectory))
        {
            yield return Path.Combine(localDirectory, LegacyFileName);
        }

        var fallbackDirectory = Path.GetDirectoryName(AppDataPath);
        if (!string.IsNullOrEmpty(fallbackDirectory))
        {
            yield return Path.Combine(fallbackDirectory, LegacyFileName);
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
            Providers = Order(document.Providers ?? new List<SavedProviderEntry>()).ToList()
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
    }
}
