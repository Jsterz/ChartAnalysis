using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ChartAnalysis.Services;

/// <summary>
/// Extracts the readable body text from an article HTML document. Removes
/// non-content and navigation blocks, tries every <c>article</c> and
/// <c>main</c> region before the whole document, falls back to JSON-LD
/// <c>articleBody</c> values and caps the result. Also exposes meta
/// description extraction for page-level fallbacks.
/// </summary>
public static class ArticleTextExtractor
{
    public const int MaxLength = 20000;
    public const int MinimumLength = 120;

    private const int MinimumDescriptionLength = 20;
    private const int MaxDescriptionLength = 1500;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    public static readonly string[] BlockTags =
    [
        "script", "style", "noscript", "svg", "template",
        "nav", "header", "footer", "aside", "form",
        "figure", "figcaption", "h1", "h2", "h3", "h4", "h5", "h6",
    ];

    public static readonly string[] NoiseContainerTokens =
    [
        "ad", "ads", "advert", "advertisement", "sponsor", "sponsored",
        "promo", "promotion", "related", "recommended", "newsletter",
        "subscribe", "share", "sharing", "social", "comment", "comments",
        "cookie", "breadcrumb", "outbrain", "taboola", "sidebar",
    ];

    public static readonly string[] RegionTags = ["article", "main"];

    private static readonly Regex NoiseContainerOpenTagRegex = new(
        @"<(?<tag>div|section|aside|ul|ol)\b(?<attrs>(?:""[^""]*""|'[^']*'|[^>""'])*)>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline,
        RegexTimeout);

    private static readonly Regex NoiseContainerCloseTagRegex = new(
        @"</(?<tag>div|section|aside|ul|ol)\s*>",
        RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex NoiseContainerTagRegex = new(
        @"<(?<close>/)?(?<tag>div|section|aside|ul|ol)(?=[\s>/])(?<attrs>(?:""[^""]*""|'[^']*'|[^>""'])*)>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline,
        RegexTimeout);

    public static string Extract(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var cleaned = html;
        foreach (var tag in BlockTags)
        {
            cleaned = RemoveBlock(cleaned, tag);
        }

        cleaned = RemoveNoiseContainers(cleaned);

        foreach (var candidate in BuildCandidates(cleaned))
        {
            var text = ExtractParagraphs(candidate).Trim();
            if (text.Length >= MinimumLength)
            {
                return TruncateAtWord(text, MaxLength);
            }
        }

        var jsonLdBody = ExtractJsonLdArticleBody(html);
        if (jsonLdBody.Length >= MinimumLength)
        {
            return TruncateAtWord(jsonLdBody, MaxLength);
        }

        return string.Empty;
    }

    public static string ExtractDescription(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var matches = Regex.Matches(
            html,
            @"<meta\b(?<attrs>(?:""[^""]*""|'[^']*'|[^>""'])*)>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline,
            RegexTimeout);

        string? description = null;
        string? ogDescription = null;
        string? twitterDescription = null;

        foreach (Match match in matches)
        {
            var attributes = ParseAttributes(match.Groups["attrs"].Value);
            if (!attributes.TryGetValue("content", out var content))
            {
                continue;
            }

            attributes.TryGetValue("name", out var name);
            attributes.TryGetValue("property", out var property);

            if (MatchesMetaKey(name, "description") || MatchesMetaKey(property, "description"))
            {
                description = content;
                break;
            }

            if (ogDescription is null
                && (MatchesMetaKey(name, "og:description") || MatchesMetaKey(property, "og:description")))
            {
                ogDescription = content;
            }

            if (twitterDescription is null
                && (MatchesMetaKey(name, "twitter:description") || MatchesMetaKey(property, "twitter:description")))
            {
                twitterDescription = content;
            }
        }

        var chosen = description ?? ogDescription ?? twitterDescription;
        if (chosen is null)
        {
            return string.Empty;
        }

        var text = DecodeAndCollapse(chosen);
        if (text.Length < MinimumDescriptionLength)
        {
            return string.Empty;
        }

        return text.Length > MaxDescriptionLength
            ? TruncateAtWord(text, MaxDescriptionLength)
            : text;
    }

    public static string RemoveBlock(string html, string tag)
    {
        // Strip self-closing forms first so they cannot pair with a later block's
        // closing tag; repeat until stable so nested same-tag blocks are removed.
        var pattern = $@"<{tag}\b[^>]*?/>|<{tag}\b[^>]*>.*?</{tag}\s*>";
        var current = html;
        while (true)
        {
            var next = Regex.Replace(
                current,
                pattern,
                " ",
                RegexOptions.IgnoreCase | RegexOptions.Singleline,
                RegexTimeout);
            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                return next;
            }
            current = next;
        }
    }

    public static string RemoveNoiseContainers(string html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return html;
        }

        var current = html;
        while (true)
        {
            var next = RemoveNoiseContainerOnce(current);
            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                return next;
            }

            current = next;
        }
    }

    private static string RemoveNoiseContainerOnce(string html)
    {
        var searchIndex = 0;
        while (searchIndex < html.Length)
        {
            var open = NoiseContainerOpenTagRegex.Match(html, searchIndex);
            if (!open.Success)
            {
                return html;
            }

            var tag = open.Groups["tag"].Value;
            var attributes = ParseAttributes(open.Groups["attrs"].Value);
            var isNoise = (attributes.TryGetValue("class", out var classValue) && ContainsNoiseToken(classValue))
                || (attributes.TryGetValue("id", out var idValue) && ContainsNoiseToken(idValue));
            var bodyStart = open.Index + open.Length;
            if (!isNoise)
            {
                searchIndex = bodyStart;
                continue;
            }

            var depth = 1;
            var balancingCloseEnd = -1;
            var scan = NoiseContainerTagRegex.Match(html, bodyStart);
            while (scan.Success)
            {
                if (string.Equals(scan.Groups["tag"].Value, tag, StringComparison.OrdinalIgnoreCase))
                {
                    if (scan.Groups["close"].Success)
                    {
                        depth--;
                        if (depth == 0)
                        {
                            balancingCloseEnd = scan.Index + scan.Length;
                            break;
                        }
                    }
                    else if (!scan.Groups["attrs"].Value.TrimEnd().EndsWith('/'))
                    {
                        depth++;
                    }
                }

                scan = scan.NextMatch();
            }

            int end;
            if (balancingCloseEnd >= 0)
            {
                end = balancingCloseEnd;
            }
            else
            {
                var close = NoiseContainerCloseTagRegex.Match(html, bodyStart);
                while (close.Success && !string.Equals(close.Groups["tag"].Value, tag, StringComparison.OrdinalIgnoreCase))
                {
                    close = close.NextMatch();
                }

                if (!close.Success)
                {
                    searchIndex = bodyStart;
                    continue;
                }

                end = close.Index + close.Length;
            }

            return html[..open.Index] + " " + html[end..];
        }

        return html;
    }

    private static bool ContainsNoiseToken(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var token in NoiseContainerTokens)
        {
            var index = 0;
            while ((index = value.IndexOf(token, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var beforeOk = index == 0 || !char.IsLetterOrDigit(value[index - 1]);
                var tokenEnd = index + token.Length;
                var afterOk = tokenEnd >= value.Length || !char.IsLetterOrDigit(value[tokenEnd]);
                if (beforeOk && afterOk)
                {
                    return true;
                }

                index++;
            }
        }

        return false;
    }

    private static IEnumerable<string> BuildCandidates(string cleaned)
    {
        foreach (var tag in RegionTags)
        {
            var matches = Regex.Matches(
                cleaned,
                $@"<{tag}\b[^>]*>(.*?)</{tag}\s*>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline,
                RegexTimeout);
            foreach (Match match in matches)
            {
                yield return match.Groups[1].Value;
            }
        }

        yield return cleaned;
    }

    private static string ExtractJsonLdArticleBody(string html)
    {
        var matches = Regex.Matches(
            html,
            @"<script\b(?<attrs>(?:""[^""]*""|'[^']*'|[^>""'])*)>(?<body>.*?)</script\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline,
            RegexTimeout);

        foreach (Match match in matches)
        {
            var attributes = ParseAttributes(match.Groups["attrs"].Value);
            if (!attributes.TryGetValue("type", out var type)
                || !string.Equals(type.Trim(), "application/ld+json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var json = match.Groups["body"].Value;
            if (string.IsNullOrWhiteSpace(json))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                foreach (var body in EnumerateArticleBodies(document.RootElement))
                {
                    var text = DecodeAndCollapse(body);
                    if (text.Length >= MinimumLength)
                    {
                        return text;
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed JSON-LD blocks and keep scanning.
            }
        }

        return string.Empty;
    }

    private static IEnumerable<string> EnumerateArticleBodies(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("articleBody") && property.Value.ValueKind == JsonValueKind.String)
                {
                    var value = property.Value.GetString();
                    if (value is not null)
                    {
                        yield return value;
                    }
                }

                foreach (var nested in EnumerateArticleBodies(property.Value))
                {
                    yield return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                foreach (var nested in EnumerateArticleBodies(item))
                {
                    yield return nested;
                }
            }
        }
    }

    private static string ExtractParagraphs(string region)
    {
        var matches = Regex.Matches(
            region,
            @"<p\b[^>]*>(.*?)</p\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline,
            RegexTimeout);

        if (matches.Count == 0)
        {
            return CleanFragment(region);
        }

        var paragraphs = new List<string>();
        foreach (Match match in matches)
        {
            var paragraph = CleanFragment(match.Groups[1].Value);
            if (paragraph.Length >= 20)
            {
                paragraphs.Add(paragraph);
            }
        }

        return string.Join("\n\n", paragraphs);
    }

    public static string CleanFragment(string fragment)
    {
        var withoutTags = Regex.Replace(
            fragment,
            "<[^>]+>",
            " ",
            RegexOptions.None,
            RegexTimeout);
        var decoded = WebUtility.HtmlDecode(withoutTags);
        var collapsed = Regex.Replace(
            decoded,
            @"\s+",
            " ",
            RegexOptions.None,
            RegexTimeout);
        return collapsed.Trim();
    }

    private static string DecodeAndCollapse(string text)
    {
        var decoded = WebUtility.HtmlDecode(text);
        var collapsed = Regex.Replace(
            decoded,
            @"\s+",
            " ",
            RegexOptions.None,
            RegexTimeout);
        return collapsed.Trim();
    }

    private static Dictionary<string, string> ParseAttributes(string text)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;

        while (index < text.Length)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            if (index >= text.Length)
            {
                break;
            }

            if (text[index] == '/' || text[index] == '>')
            {
                index++;
                continue;
            }

            var nameStart = index;
            while (index < text.Length
                && !char.IsWhiteSpace(text[index])
                && text[index] != '='
                && text[index] != '>'
                && text[index] != '/')
            {
                index++;
            }

            var name = text[nameStart..index];
            while (index < text.Length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            var value = string.Empty;
            if (index < text.Length && text[index] == '=')
            {
                index++;
                while (index < text.Length && char.IsWhiteSpace(text[index]))
                {
                    index++;
                }

                if (index < text.Length && (text[index] == '"' || text[index] == '\''))
                {
                    var quote = text[index++];
                    var valueStart = index;
                    while (index < text.Length && text[index] != quote)
                    {
                        index++;
                    }

                    value = text[valueStart..index];
                    if (index < text.Length)
                    {
                        index++;
                    }
                }
                else
                {
                    var valueStart = index;
                    while (index < text.Length
                        && !char.IsWhiteSpace(text[index])
                        && text[index] != '>')
                    {
                        index++;
                    }

                    value = text[valueStart..index];
                }
            }

            if (name.Length > 0 && !attributes.ContainsKey(name))
            {
                attributes[name] = value;
            }
        }

        return attributes;
    }

    private static bool MatchesMetaKey(string? value, string expected)
    {
        return value is not null
            && string.Equals(value.Trim(), expected, StringComparison.OrdinalIgnoreCase);
    }

    public static string TruncateAtWord(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var slice = text[..maxLength];
        var lastBreak = slice.LastIndexOfAny([' ', '\n', '\t', '\r']);
        if (lastBreak > 0)
        {
            slice = slice[..lastBreak];
        }

        return slice.TrimEnd() + "…";
    }
}
