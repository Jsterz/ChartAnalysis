using System;

namespace ChartAnalysis.Services;

public static class EmbeddedBrowserPolicy
{
    public static bool IsAllowedNavigation(string? uri)
    {
        if (uri is null)
        {
            return false;
        }

        if (string.Equals(uri.Trim(), "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        return parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps;
    }
}
