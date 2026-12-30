using System;

namespace ChartAnalysis.Services;

/// <summary>
/// Classifies article fetch failures so the UI can distinguish bot-protected sites
/// from other HTTP or transport errors and retry transient statuses.
/// </summary>
public static class ArticleFetchClassifier
{
    public const string BrowserHint = "Use Open in browser ↗ to read this article.";

    private static readonly string[] BotChallengeMarkers =
    {
        "just a moment",
        "cf-chl",
        "challenge-platform",
        "cf-browser-verification",
        "attention required"
    };

    public static bool IsBotChallenge(int statusCode, string? html)
    {
        if (statusCode is not (403 or 429 or 503) || string.IsNullOrEmpty(html))
        {
            return false;
        }

        foreach (var marker in BotChallengeMarkers)
        {
            if (html.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsTransientStatus(int statusCode)
    {
        return statusCode is 408 or 425 or 429 || (statusCode >= 500 && statusCode <= 599);
    }

    public static string DescribeStatus(string host, int? statusCode, string? html)
    {
        if (statusCode is int code)
        {
            return IsBotChallenge(code, html)
                ? $"{host} blocks automatic article loading (HTTP {code})."
                : $"The article site returned HTTP {code}.";
        }

        return "Article text couldn't be loaded.";
    }
}
