using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ChartAnalysis.Services;

public sealed class AiProviderDefinition
{
    public AiProviderDefinition(
        string id,
        string displayName,
        string apiBaseUrl,
        string apiKey,
        string modelsEndpoint,
        IReadOnlyList<string> fallbackModels,
        bool requestJsonMode,
        string preferredModel = "")
    {
        Id = id;
        DisplayName = displayName;
        ApiBaseUrl = apiBaseUrl;
        ApiKey = apiKey;
        ModelsEndpoint = modelsEndpoint;
        FallbackModels = fallbackModels;
        RequestJsonMode = requestJsonMode;
        PreferredModel = preferredModel;
    }

    public string Id { get; }
    public string DisplayName { get; }
    public string ApiBaseUrl { get; }
    public string ApiKey { get; }
    public string ModelsEndpoint { get; }
    public IReadOnlyList<string> FallbackModels { get; }
    public bool RequestJsonMode { get; }
    public string PreferredModel { get; }
}

/// <summary>
/// The providers shown in the dropdown. Saved providers are loaded from ChartAnalysis.json.
/// Built-in names (Gemini, Nvidia, OpenRouter) are available for resolution and auto-fill
/// but only appear in the dropdown once a ChartAnalysis.json file exists. "Custom" is always last.
/// </summary>
public static class AiProviderCatalog
{
    private const string ProviderNamePrefix = "name:";

    private static readonly IReadOnlyList<AiProviderDefinition> BuiltIn = new[]
    {
        new AiProviderDefinition(
            "gemini",
            "Gemini",
            "https://generativelanguage.googleapis.com/v1beta/openai",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true),
        new AiProviderDefinition(
            "nvidia",
            "Nvidia",
            "https://integrate.api.nvidia.com/v1",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true),
        new AiProviderDefinition(
            "openrouter",
            "OpenRouter",
            "https://openrouter.ai/api/v1",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true),
    };

    // Guard for _savedProviders: settings load/save and UI dropdown reads can run on
    // different threads, so the snapshot swap and every read go through this lock.
    private static readonly object SavedProvidersGate = new();

    private static IReadOnlyList<AiProviderDefinition> _savedProviders = Array.Empty<AiProviderDefinition>();

    /// <summary>Saved providers plus "Custom" at the end. Built-in entries are excluded until
    /// a provider is saved — on first launch the dropdown shows just "Custom".</summary>
    public static IReadOnlyList<AiProviderDefinition> All
    {
        get
        {
            // Snapshot the saved list under the lock, then work on the private copy.
            List<AiProviderDefinition> saved;
            lock (SavedProvidersGate)
            {
                saved = new List<AiProviderDefinition>(_savedProviders);
            }

            // Deduplicate by DisplayName in a single pass (first occurrence wins),
            // instead of the old O(n²) copy-then-Remove walk.
            var list = saved
                .DistinctBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            list.Add(Custom);
            return list;
        }
    }

    /// <summary>The blank "Custom" provider used when the list is empty or a name is unknown.</summary>
    public static AiProviderDefinition Custom { get; } = new(
        "custom",
        "Custom",
        string.Empty,
        string.Empty,
        string.Empty,
        Array.Empty<string>(),
        requestJsonMode: true);

    /// <summary>What the dropdown starts with: just Custom and no endpoint or key.</summary>
    public static IReadOnlyList<AiProviderDefinition> Default => new[] { Custom };

    public static AiProviderDefinition Get(string? id)
    {
        return AllForResolution.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
               ?? Custom;
    }

    /// <summary>All known definitions: saved, built-in, and Custom (for resolution).</summary>
    private static IReadOnlyList<AiProviderDefinition> AllForResolution
    {
        get
        {
            // Saved providers come first so they override a built-in with the same name.
            IReadOnlyList<AiProviderDefinition> saved;
            lock (SavedProvidersGate)
            {
                saved = _savedProviders;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<AiProviderDefinition>();
            foreach (var p in saved.Concat(BuiltIn))
            {
                if (seen.Add(p.DisplayName)) list.Add(p);
            }
            list.Add(Custom);
            return list;
        }
    }

    /// <summary>
    /// Resolves a dropdown or saved-file selection. Typed names resolve either as a saved
    /// provider, or "Rename: old" which points at an existing provider under a new name.
    /// Anything else is a new entry that behaves like Custom.
    /// </summary>
    public static AiProviderDefinition Resolve(string? selection)
    {
        var text = (selection ?? string.Empty).Trim();
        if (text.Length == 0) return Custom;

        if (text.StartsWith(ProviderNamePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Get(text[ProviderNamePrefix.Length..]);
        }

        var match = AllForResolution.FirstOrDefault(p =>
            p.Id.Equals(text, StringComparison.OrdinalIgnoreCase)
            || p.DisplayName.Equals(text, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match;

        const string renamePrefix = "rename:";
        if (text.StartsWith(renamePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var target = text[renamePrefix.Length..].Trim();
            var source = AllForResolution.FirstOrDefault(p =>
                p.Id.Equals(target, StringComparison.OrdinalIgnoreCase)
                || p.DisplayName.Equals(target, StringComparison.OrdinalIgnoreCase));

            return source is null ? Custom : Renamed(source, text);
        }

        return Custom;
    }

    /// <summary>
    /// Replaces the providers loaded from ChartAnalysis.json. The built-in providers and Custom are
    /// always available; this only changes the saved-provider list.
    /// </summary>
    public static void SetSavedProviders(IEnumerable<AiProviderDefinition>? providers)
    {
        var replacement = providers?.Where(p => p.Id != "custom").ToList()
                          ?? new List<AiProviderDefinition>();
        // Swap the immutable snapshot under the same lock the readers use, so a
        // concurrent dropdown read never observes a torn or mid-mutation list.
        lock (SavedProvidersGate)
        {
            _savedProviders = replacement;
        }
    }

    private static AiProviderDefinition Renamed(AiProviderDefinition source, string keyword)
    {
        var separator = keyword.IndexOf(':');
        var newName = separator >= 0 && keyword.Length > separator + 1
            ? keyword[(separator + 1)..].Trim()
            : source.DisplayName;

        return new AiProviderDefinition(
            source.Id,
            newName.Length == 0 ? source.DisplayName : newName,
            source.ApiBaseUrl,
            source.ApiKey,
            source.ModelsEndpoint,
            source.FallbackModels,
            source.RequestJsonMode,
            source.PreferredModel);
    }

    /// <summary>Marks a text value as a display name so "Gemini Pro" is not parsed as a command.</summary>
    public static string NamedSelection(string displayName) => ProviderNamePrefix + displayName;
}

public sealed class ModelCatalogResult
{
    public ModelCatalogResult(IReadOnlyList<string> models, bool isLive, string message)
    {
        Models = models;
        IsLive = isLive;
        Message = message;
    }

    public IReadOnlyList<string> Models { get; }
    public bool IsLive { get; }
    public string Message { get; }
}

public sealed class AiProviderService
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    // Model lists are fetched from several async paths (dropdown refresh, settings
    // dialog, startup), so the cache must be safe under concurrent access. GetOrAdd
    // keeps the first successful result and discards the loser of a race instead of
    // letting two threads clobber each other's entries.
    private readonly ConcurrentDictionary<string, ModelCatalogResult> _cache = new();

    /// <summary>
    /// Looks up the chat models a provider's endpoint exposes. Every provider, including the
    /// ones loaded from ChartAnalysis.json, uses the same OpenAI-compatible /models catalogue.
    /// </summary>
    public async Task<ModelCatalogResult> GetCustomVisionModelsAsync(
        string apiBaseUrl,
        string apiKey,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        var modelsUrl = BuildModelsEndpoint(apiBaseUrl);
        if (modelsUrl.Length == 0)
        {
            return new ModelCatalogResult(
                Array.Empty<string>(),
                false,
                "Enter an API base URL to look up models.");
        }

        var cacheKey = "custom:" + modelsUrl;
        if (!forceRefresh && _cache.TryGetValue(cacheKey, out var cached)) return cached;

        ModelCatalogResult result;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
            if (AiAnalysisService.RequiresApiKey(apiBaseUrl) && !string.IsNullOrWhiteSpace(apiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            }

            using var response = await HttpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(cancellationToken));
            var models = new List<string>();

            IEnumerable<JsonElement> entries = Array.Empty<JsonElement>();
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                entries = document.RootElement.EnumerateArray();
            }
            else if (document.RootElement.TryGetProperty("data", out var array)
                     && array.ValueKind == JsonValueKind.Array)
            {
                entries = array.EnumerateArray();
            }

            foreach (var model in entries)
            {
                var id = GetString(model, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (!HasTextOutput(model)) continue;

                models.Add(id);
            }

            // Custom endpoints show every chat model the server exposes, free or paid.
            var distinct = models
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
                .ToList();

            result = distinct.Count > 0
                ? new ModelCatalogResult(distinct, true, $"Loaded {distinct.Count} models from {modelsUrl}.")
                : new ModelCatalogResult(
                    Array.Empty<string>(),
                    false,
                    $"No models were returned by {modelsUrl}. Enter a model name manually.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller cancelled (closing dialog/app): propagate instead of
            // reporting a spurious "could not load models" message.
            throw;
        }
        catch (Exception ex)
        {
            result = new ModelCatalogResult(
                Array.Empty<string>(),
                false,
                $"Could not load models from {modelsUrl}: {ex.Message}. Enter a model name manually.");
        }

        if (result.Models.Count > 0)
        {
            // A forced refresh replaces a stale entry outright; a normal load uses
            // GetOrAdd so two concurrent first fetches share the winner's result
            // instead of the slower one clobbering the faster one.
            if (forceRefresh)
            {
                _cache[cacheKey] = result;
            }
            else
            {
                result = _cache.GetOrAdd(cacheKey, result);
            }
        }

        return result;
    }

    private static string BuildModelsEndpoint(string apiBaseUrl)
    {
        var value = (apiBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (value.Length == 0) return string.Empty;

        const string chatSuffix = "/chat/completions";
        if (value.EndsWith(chatSuffix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^chatSuffix.Length];
        }

        if (value.EndsWith("/models", StringComparison.OrdinalIgnoreCase)) return value;

        if (AiAnalysisService.HasVersionedPath(value)
            || (value.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase)
                && value.Contains("/openai", StringComparison.OrdinalIgnoreCase)))
        {
            return value + "/models";
        }

        return value + "/v1/models";
    }

    private static bool HasTextOutput(JsonElement model)
    {
        var hasOutputField = false;

        if (model.TryGetProperty("output_modalities", out var rootModalities))
        {
            hasOutputField = true;
            if (ContainsValue(rootModalities, "text")) return true;
        }

        if (model.TryGetProperty("architecture", out var architecture)
            && architecture.ValueKind == JsonValueKind.Object
            && architecture.TryGetProperty("output_modalities", out var nestedModalities))
        {
            hasOutputField = true;
            if (ContainsValue(nestedModalities, "text")) return true;
        }

        // Older/proxy responses may omit output modalities; don't filter those out.
        return !hasOutputField;
    }

    private static bool ContainsValue(JsonElement array, string expected)
    {
        if (array.ValueKind != JsonValueKind.Array) return false;

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String
                && item.GetString()?.Equals(expected, StringComparison.OrdinalIgnoreCase) == true)
            {
                return true;
            }
        }

        return false;
    }

    private static string GetString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }
}
