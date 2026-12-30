using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Loads a news article's readable text and, when AI is configured, summarizes it into
/// concise bullet points. Falls back to the article text, the feed description, or an
/// unavailable status when fetching, extraction or summarization fails.
/// </summary>
public sealed class ArticleSummaryService
{
    public const int FetchTimeoutSeconds = 20;
    public const int MaxBodyBytes = 2 * 1024 * 1024;
    public const int SummaryTimeoutSeconds = 45;
    public const int MaxSummaryInputCharacters = 12000;

    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";

    private const string SummarySystemPrompt =
        "You summarize news articles for a market reader. Write 3-5 concise bullet points that preserve the key facts, " +
        "numbers, and names from the article. Do not add outside facts or speculation. Use plain text only, with no " +
        "Markdown formatting, headings, or code fences.";

    // Timeout is infinite on the shared client: each request enforces its own deadline
    // through a linked CancellationTokenSource (20s fetch, 45s summary).
    private static readonly HttpClient Http = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public async Task<ArticleReadResult> ReadAsync(
        NewsItem item,
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        if (!ArticleLinkPolicy.TryNormalize(item.Link, out var uri, out var error))
        {
            return new ArticleReadResult(string.Empty, ArticleReadMode.Unavailable, error);
        }

        string html;
        try
        {
            html = await FetchWithRetryAsync(uri!, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ArticleFetchStatusException ex)
        {
            return BuildFailure(item, uri!, ex.StatusCode, ex.Body);
        }
        catch (Exception)
        {
            return BuildFailure(item, uri!, null, null);
        }

        string text;
        try
        {
            text = ArticleTextExtractor.Extract(html);
        }
        catch (Exception)
        {
            return BuildFailure(item, uri!, null, html);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return BuildFailure(item, uri!, null, html);
        }

        if (!IsAiConfigured(settings))
        {
            return new ArticleReadResult(text, ArticleReadMode.Article, "Showing the article text.");
        }

        try
        {
            var summary = await SummarizeAsync(item.Title, text, settings, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(summary))
            {
                return new ArticleReadResult(summary, ArticleReadMode.Summary, "Summarized with AI.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Fall through to the article text below.
        }

        return new ArticleReadResult(
            text,
            ArticleReadMode.Article,
            "AI summary unavailable; showing the article text.");
    }

    private static bool IsAiConfigured(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiBaseUrl) || string.IsNullOrWhiteSpace(settings.Model))
        {
            return false;
        }

        return !AiAnalysisService.RequiresApiKey(settings.ApiBaseUrl)
               || !string.IsNullOrWhiteSpace(settings.ApiKey);
    }

    private static ArticleReadResult BuildFailure(NewsItem item, Uri uri, int? statusCode, string? html)
    {
        if (!string.IsNullOrWhiteSpace(item.Summary))
        {
            return new ArticleReadResult(
                item.Summary,
                ArticleReadMode.RssSummary,
                "Full article couldn't be loaded; showing the feed description.");
        }

        if (statusCode is int code && ArticleFetchClassifier.IsBotChallenge(code, html))
        {
            return new ArticleReadResult(
                ArticleFetchClassifier.BrowserHint,
                ArticleReadMode.Blocked,
                ArticleFetchClassifier.DescribeStatus(uri.Host, code, html));
        }

        if (statusCode is null && !string.IsNullOrWhiteSpace(html))
        {
            string description;
            try
            {
                description = ArticleTextExtractor.ExtractDescription(html);
            }
            catch (Exception)
            {
                description = string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(description))
            {
                return new ArticleReadResult(
                    description,
                    ArticleReadMode.RssSummary,
                    "Full article couldn't be loaded; showing the page description.");
            }
        }

        return new ArticleReadResult(
            ArticleFetchClassifier.BrowserHint,
            ArticleReadMode.Unavailable,
            ArticleFetchClassifier.DescribeStatus(uri.Host, statusCode, html));
    }

    private static async Task<string> FetchWithRetryAsync(Uri uri, CancellationToken cancellationToken)
    {
        const int retryDelayMilliseconds = 900;
        var attempt = 0;

        while (true)
        {
            try
            {
                return await FetchHtmlAsync(uri, cancellationToken).ConfigureAwait(false);
            }
            catch (ArticleFetchStatusException ex) when (
                attempt == 0
                && !ArticleFetchClassifier.IsBotChallenge(ex.StatusCode, ex.Body)
                && ArticleFetchClassifier.IsTransientStatus(ex.StatusCode))
            {
                attempt++;
                await Task.Delay(retryDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt == 0 && ex is HttpRequestException or IOException)
            {
                attempt++;
                await Task.Delay(retryDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string> FetchHtmlAsync(Uri uri, CancellationToken cancellationToken)
    {
        // HttpClient.Timeout does not cover a streamed body read, so the whole fetch
        // gets a hard deadline through a linked token.
        using var fetchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        fetchCts.CancelAfter(TimeSpan.FromSeconds(FetchTimeoutSeconds));

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd(BrowserUserAgent);
        request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml");
        request.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        using var response = await Http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, fetchCts.Token)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = string.Empty;
            try
            {
                await using var errorStream = await response.Content
                    .ReadAsStreamAsync(fetchCts.Token)
                    .ConfigureAwait(false);
                using var errorBuffer = new MemoryStream();
                var errorChunk = new byte[16 * 1024];
                while (errorBuffer.Length < MaxBodyBytes)
                {
                    var read = await errorStream.ReadAsync(errorChunk, fetchCts.Token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    var remaining = (int)(MaxBodyBytes - errorBuffer.Length);
                    errorBuffer.Write(errorChunk, 0, Math.Min(read, remaining));
                }

                errorBody = Encoding.UTF8.GetString(errorBuffer.GetBuffer(), 0, (int)errorBuffer.Length);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (fetchCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errorBody = string.Empty;
            }

            throw new ArticleFetchStatusException((int)response.StatusCode, errorBody);
        }

        var declaredLength = response.Content.Headers.ContentLength;
        if (declaredLength.HasValue && declaredLength.Value > MaxBodyBytes)
        {
            throw new InvalidOperationException("Article response exceeded the maximum allowed size.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(fetchCts.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, fetchCts.Token).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            if (buffer.Length + read > MaxBodyBytes)
            {
                throw new InvalidOperationException("Article response exceeded the maximum allowed size.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static async Task<string> SummarizeAsync(
        string headline,
        string articleText,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        var endpoint = AiAnalysisService.BuildEndpoint(settings.ApiBaseUrl);
        var truncated = TruncateSafely(articleText, MaxSummaryInputCharacters);

        var userPrompt = $"Headline: {headline}\n\nArticle text:\n{truncated}";

        var messages = new object[]
        {
            new Dictionary<string, object?>
            {
                ["role"] = "system",
                ["content"] = SummarySystemPrompt
            },
            new Dictionary<string, object?>
            {
                ["role"] = "user",
                ["content"] = userPrompt
            }
        };

        var body = new Dictionary<string, object?>
        {
            ["model"] = settings.Model.Trim(),
            ["messages"] = messages
        };

        using var summaryCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        summaryCts.CancelAfter(TimeSpan.FromSeconds(SummaryTimeoutSeconds));

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };

        if (AiAnalysisService.RequiresApiKey(settings.ApiBaseUrl)
            && !string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
        }

        using var response = await Http.SendAsync(request, summaryCts.Token).ConfigureAwait(false);
        var responseBody = await response.Content.ReadAsStringAsync(summaryCts.Token).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"AI API returned {(int)response.StatusCode} {response.ReasonPhrase}.");
        }

        var content = ExtractMessageContent(responseBody)?.Trim();
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException("The AI API response did not contain any message content.");
        }

        return content;
    }

    private static string TruncateSafely(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var cut = maxLength;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return text[..cut];
    }

    private static string ExtractMessageContent(string responseBody)
    {
        using var document = JsonDocument.Parse(responseBody);
        var root = document.RootElement;

        if (!root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            return string.Empty;
        }

        var first = choices[0];
        if (!first.TryGetProperty("message", out var message)
            || message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        return content.GetString() ?? string.Empty;
    }

    private sealed class ArticleFetchStatusException : Exception
    {
        public ArticleFetchStatusException(int statusCode, string body)
            : base($"Article request returned HTTP {statusCode}.")
        {
            StatusCode = statusCode;
            Body = body;
        }

        public int StatusCode { get; }

        public string Body { get; }
    }
}
