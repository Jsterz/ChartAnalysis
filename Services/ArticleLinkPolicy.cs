using System;

namespace ChartAnalysis.Services;

/// <summary>
/// Validates and normalizes article links before they are fetched or opened in the
/// system browser. Only absolute <c>http</c> and <c>https</c> URIs with a host are allowed.
/// </summary>
public static class ArticleLinkPolicy
{
    public const string MissingLinkError = "This headline has no article link.";
    public const string InvalidLinkError = "This headline's link can't be opened here.";

    public static bool TryNormalize(string? raw, out Uri? uri, out string error)
    {
        uri = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = MissingLinkError;
            return false;
        }

        var trimmed = raw.Trim();
        Uri? parsed;
        try
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out parsed))
            {
                error = InvalidLinkError;
                return false;
            }
        }
        catch (UriFormatException)
        {
            error = InvalidLinkError;
            return false;
        }

        if (parsed is null
            || (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            || string.IsNullOrEmpty(parsed.Host))
        {
            error = InvalidLinkError;
            return false;
        }

        uri = parsed;
        error = string.Empty;
        return true;
    }
}
