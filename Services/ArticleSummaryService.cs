using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Loads a news article's readable text from its web page. Uses the extracted body
/// paragraphs, falls back to the page's meta description, and returns an unavailable
/// status when the link is invalid, fetching fails, or no content can be extracted.
/// No AI request is made and no AI settings are required.
/// </summary>
public sealed class ArticleSummaryService
{
    public const int FetchTimeoutSeconds = 20;
    public const int MaxBodyBytes = 2 * 1024 * 1024;

    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";

    // Timeout is infinite on the shared client: each request enforces its own deadline
    // through a linked CancellationTokenSource (20s fetch).
    private static readonly HttpClient Http = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly HttpClient _http;

    public ArticleSummaryService(HttpClient? http = null)
    {
        _http = http ?? Http;
    }

    public async Task<ArticleReadResult> ReadAsync(
        NewsItem item,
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
            return new ArticleReadResult(
                string.Empty,
                ArticleReadMode.Unavailable,
                ArticleFetchClassifier.DescribeStatus(uri!.Host, ex.StatusCode, ex.Body));
        }
        catch (Exception)
        {
            return new ArticleReadResult(
                string.Empty,
                ArticleReadMode.Unavailable,
                ArticleFetchClassifier.DescribeStatus(uri!.Host, null, null));
        }

        string text;
        try
        {
            text = ArticleTextExtractor.Extract(html);
        }
        catch (Exception)
        {
            text = string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            return new ArticleReadResult(text, ArticleReadMode.Article, "Showing the article content.");
        }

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
            return new ArticleReadResult(description, ArticleReadMode.Article, "Showing the article description.");
        }

        return new ArticleReadResult(
            string.Empty,
            ArticleReadMode.Unavailable,
            ArticleFetchClassifier.DescribeStatus(uri!.Host, null, html));
    }

    private async Task<string> FetchWithRetryAsync(Uri uri, CancellationToken cancellationToken)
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

    private async Task<string> FetchHtmlAsync(Uri uri, CancellationToken cancellationToken)
    {
        // HttpClient.Timeout does not cover a streamed body read, so the whole fetch
        // gets a hard deadline through a linked token.
        using var fetchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        fetchCts.CancelAfter(TimeSpan.FromSeconds(FetchTimeoutSeconds));

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd(BrowserUserAgent);
        request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml");
        request.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        using var response = await _http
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
