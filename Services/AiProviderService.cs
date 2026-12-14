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
/// The providers shown in the dropdown. Commonly used providers are prefilled with their
/// API base URL and a suggested vision model, so the user only has to enter an API key.
/// Saved providers from ChartAnalysis.json override a prefilled entry with the same name,
/// and the blank "Custom" entry is always pinned last for any other endpoint.
/// </summary>
public static class AiProviderCatalog
{
    private const string ProviderNamePrefix = "name:";

    // Prefilled providers, in alphabetical order. ApiKey is always empty here: the user
    // pastes their own key, and Save persists it in ChartAnalysis.json as a saved override.
    private static readonly IReadOnlyList<AiProviderDefinition> BuiltIn = new[]
    {
        new AiProviderDefinition(
            "anthropic",
            "Anthropic",
            "https://api.anthropic.com/v1",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true,
            preferredModel: "claude-sonnet-4-5"),
        new AiProviderDefinition(
            "gemini",
            "Gemini",
            "https://generativelanguage.googleapis.com/v1beta/openai",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true,
            preferredModel: "gemini-2.5-flash"),
        new AiProviderDefinition(
            "groq",
            "Groq",
            "https://api.groq.com/openai/v1",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true,
            preferredModel: "meta-llama/llama-4-scout-17b-16e-instruct"),
        new AiProviderDefinition(
            "mistral",
            "Mistral",
            "https://api.mistral.ai/v1",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true,
            preferredModel: "mistral-small-latest"),
        new AiProviderDefinition(
            "nvidia",
            "Nvidia",
            "https://integrate.api.nvidia.com/v1",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true,
            preferredModel: "meta/llama-3.2-11b-vision-instruct"),
        new AiProviderDefinition(
            "openai",
            "OpenAI",
            "https://api.openai.com/v1",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true,
            preferredModel: "gpt-4o-mini"),
        new AiProviderDefinition(
            "openrouter",
            "OpenRouter",
            "https://openrouter.ai/api/v1",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true,
            preferredModel: "openrouter/free"),
        new AiProviderDefinition(
            "together",
            "Together",
            "https://api.together.xyz/v1",
            string.Empty,
            string.Empty,
            Array.Empty<string>(),
            requestJsonMode: true,
            preferredModel: "meta-llama/Llama-3.2-11B-Vision-Instruct"),
    };

    // Guard for _savedProviders: settings load/save and UI dropdown reads can run on
    // different threads, so the snapshot swap and every read go through this lock.
    private static readonly object SavedProvidersGate = new();

    private static IReadOnlyList<AiProviderDefinition> _savedProviders = Array.Empty<AiProviderDefinition>();

    /// <summary>Prefilled providers first (a saved entry with the same name replaces the
    /// prefilled one in place, keeping the user's key/model), then any other saved
    /// providers, then "Custom" last.</summary>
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

            var list = new List<AiProviderDefinition>(BuiltIn);
            var extras = new List<AiProviderDefinition>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Saved providers come first conceptually: they override a prefilled entry
            // with the same display name instead of showing up as a duplicate.
            foreach (var provider in saved.DistinctBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                if (!seen.Add(provider.DisplayName)) continue;

                var index = list.FindIndex(p =>
                    p.DisplayName.Equals(provider.DisplayName, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    list[index] = provider;
                }
                else
                {
                    extras.Add(provider);
                }
            }

            list.AddRange(extras);
            if (seen.Add("Custom")) list.Add(Custom);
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

    /// <summary>The default dropdown contents: the prefilled providers plus Custom.</summary>
    public static IReadOnlyList<AiProviderDefinition> Default => All;

    /// <summary>True when the id belongs to a provider saved in ChartAnalysis.json
    /// (as opposed to a prefilled entry the user has not saved yet).</summary>
    public static bool IsSaved(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;

        lock (SavedProvidersGate)
        {
            return _savedProviders.Any(p =>
                p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
                || p.DisplayName.Equals(id, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static AiProviderDefinition Get(string? id)
    {
        return AllForResolution.FirstOrDefault(p =>
                   p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
                   || p.DisplayName.Equals(id, StringComparison.OrdinalIgnoreCase))
               ?? Custom;
    }

    /// <summary>All known definitions: prefilled and saved providers, plus Custom.
    /// Resolution uses the same merged list as the dropdown so a saved entry with a
    /// provider's name wins over the prefilled definition.</summary>
    private static IReadOnlyList<AiProviderDefinition> AllForResolution => All;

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
    /// Replaces the providers loaded from ChartAnalysis.json. The prefilled providers and
    /// Custom are always available on top of the saved list; this only changes the
    /// saved-provider list.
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

    /// <summary>Marks a text value as a display name so "My Provider" is not parsed as a command.</summary>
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
