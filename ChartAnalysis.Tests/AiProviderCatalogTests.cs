using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Contract tests pinning the AI provider dropdown to LocalAiServer's REMOTE API list:
/// 18 prefilled presets in the exact order and URLs, Custom pinned last with a blank
/// base URL, and no local-LLM presets (a local server is set up under Custom instead).
/// </summary>
[TestClass]
public sealed class AiProviderCatalogTests
{
    private static readonly (string DisplayName, string ApiBaseUrl)[] ExpectedPresets =
    {
        ("Anthropic", "https://api.anthropic.com/v1"),
        ("Baseten", "https://inference.baseten.co/v1"),
        ("Cerebras", "https://api.cerebras.ai/v1"),
        ("Cloudflare", "https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/v1"),
        ("DeepSeek", "https://api.deepseek.com/v1"),
        ("Fireworks AI", "https://api.fireworks.ai/inference/v1"),
        ("Gemini", "https://generativelanguage.googleapis.com/v1beta/openai"),
        ("Groq", "https://api.groq.com/openai/v1"),
        ("Mistral AI", "https://api.mistral.ai/v1"),
        ("Modal", "https://inference.us-west.modal.direct/v1"),
        ("Nvidia", "https://integrate.api.nvidia.com/v1"),
        ("OpenAI", "https://api.openai.com/v1"),
        ("OpenCode", "https://opencode.ai/inference/v1"),
        ("OpenRouter", "https://openrouter.ai/api/v1"),
        ("SiliconFlow", "https://api.siliconflow.com/v1"),
        ("Together AI", "https://api.together.xyz/v1"),
        ("Tokenharbor", "https://tokenharbor.ai/v1"),
        ("Z.ai", "https://api.z.ai/api/paas/v4"),
    };

    [TestMethod]
    public void All_WithNoSavedProviders_ReturnsThe18PresetsInOrderFollowedByCustomLast()
    {
        var providers = AiProviderCatalog.All;

        // 18 presets plus the blank Custom entry pinned last.
        Assert.AreEqual(ExpectedPresets.Length + 1, providers.Count);

        for (var i = 0; i < ExpectedPresets.Length; i++)
        {
            var (displayName, apiBaseUrl) = ExpectedPresets[i];
            Assert.AreEqual(displayName, providers[i].DisplayName, $"DisplayName at index {i}.");
            Assert.AreEqual(apiBaseUrl, providers[i].ApiBaseUrl, $"ApiBaseUrl at index {i}.");
        }

        var custom = providers[^1];
        Assert.AreSame(AiProviderCatalog.Custom, custom);
        Assert.AreEqual("Custom", custom.DisplayName);
        Assert.AreEqual(string.Empty, custom.ApiBaseUrl);
    }

    [TestMethod]
    public void Presets_DoNotIncludeLocalLlmEndpoints()
    {
        // A local LLM (e.g. LocalAiServer at http://localhost:8080/v1) is entered manually
        // under Custom, so no preset may point at localhost/loopback.
        foreach (var provider in AiProviderCatalog.All.Where(p => p.DisplayName != "Custom"))
        {
            Assert.IsFalse(
                provider.ApiBaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase)
                || provider.ApiBaseUrl.Contains("127.0.0.1", StringComparison.Ordinal),
                $"{provider.DisplayName} must not be a local LLM preset.");
        }
    }

    [TestMethod]
    public void RequiresApiKey_IsFalseForLocalBaseUrl_AndTrueForRemotePreset()
    {
        Assert.IsFalse(AiAnalysisService.RequiresApiKey("http://localhost:8080/v1"));
        Assert.IsTrue(AiAnalysisService.RequiresApiKey("https://api.openai.com/v1"));
    }
}
