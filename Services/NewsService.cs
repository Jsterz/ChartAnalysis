using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <param name="Items">Merged headlines, newest first, at most <see cref="NewsService.MaxItems"/>.</param>
/// <param name="Errors">Per-feed errors (empty when every feed succeeded).</param>
/// <param name="SuccessfulFeeds">How many feeds returned data.</param>
public sealed record NewsFetchResult (
  IReadOnlyList<NewsItem> Items,
  IReadOnlyList<string> Errors,
  int SuccessfulFeeds);

/// <summary>
/// Fetches the latest market headlines from public RSS feeds (no API key
/// needed), merges them with what is already shown, de-duplicates by link
/// and keeps at most <see cref="MaxItems"/> entries, newest first. Only
/// entries less than 24 hours old are kept. A feed that fails does not
/// lose the others or the existing headlines.
/// </summary>
public static class NewsService {
  public const int MaxItems = 100;

  private static readonly (string Name, string Url)[] Feeds = [
    ("CNBC", "https://www.cnbc.com/id/100003114/device/rss/rss.html"),
    ("MarketWatch", "https://feeds.marketwatch.com/marketwatch/topstories/"),
    ("NYT Business", "https://rss.nytimes.com/services/xml/rss/nyt/Business.xml"),
    ("Al Jazeera", "https://www.aljazeera.com/xml/rss/all.xml"),
    ("Yahoo Finance", "https://finance.yahoo.com/news/rssindex"),
    ("BBC Business", "https://feeds.bbci.co.uk/news/business/rss.xml"),
    ("Investing.com", "https://www.investing.com/rss/news.rss"),
    ("Seeking Alpha", "https://seekingalpha.com/market_currents.xml"),
    ("Nasdaq", "https://www.nasdaq.com/feed/rssoutbound?category=Markets"),
    ("Google News Business", "https://news.google.com/rss/search?q=business+when:1d&hl=en-US&gl=US&ceid=US:en"),
    ("Google News Hang Seng", "https://news.google.com/rss/search?q=%22Hang+Seng%22+OR+%22Hong+Kong+stocks%22+when:1d&hl=en-US&gl=US&ceid=US:en"),
  ];

  /// <summary>Feed names in the same order as <see cref="Feeds"/> (for tests and docs).</summary>
  public static IReadOnlyList<string> FeedNames { get; } = Feeds.Select (feed => feed.Name).ToArray ();

  /// <summary>Feed URLs in the same order as <see cref="Feeds"/> (for tests and docs).</summary>
  public static IReadOnlyList<string> FeedUrls { get; } = Feeds.Select (feed => feed.Url).ToArray ();

  private static readonly HttpClient Http = CreateHttpClient ();

  private static readonly ConditionalHttpCache ConditionalCache = new ();

  internal static void ResetConditionalCacheForTests () => ConditionalCache.Clear ();

  private static HttpClient CreateHttpClient () {
    var client = new HttpClient { Timeout = TimeSpan.FromSeconds (20) };
    // Browser UA: some feed hosts reject generic/scripted user agents.
    client.DefaultRequestHeaders.UserAgent.ParseAdd (
      "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
    client.DefaultRequestHeaders.Accept.ParseAdd ("application/rss+xml");
    return client;
  }

  public static Task<NewsFetchResult> FetchAsync (
    IEnumerable<NewsItem> existing,
    CancellationToken cancellationToken = default,
    bool forceRefresh = false) =>
    FetchAsync (existing, Http, cancellationToken, forceRefresh);

  internal static async Task<NewsFetchResult> FetchAsync (
    IEnumerable<NewsItem> existing,
    HttpClient httpClient,
    CancellationToken cancellationToken = default,
    bool forceRefresh = false) {
    var merged = new Dictionary<string, NewsItem> (StringComparer.OrdinalIgnoreCase);
    foreach (var item in existing) {
      merged.TryAdd (KeyOf (item), item);
    }

    var results = await Task.WhenAll (
      Feeds.Select (feed => FetchFeedAsync (
        httpClient, feed.Name, feed.Url, cancellationToken, forceRefresh)))
      .ConfigureAwait (false);

    foreach (var (items, _) in results) {
      foreach (var item in items) {
        // Fresh copy from the feed wins over the retained existing entry.
        merged[KeyOf (item)] = item;
      }
    }

    // Only entries less than 24 hours old (allow 1h of future clock skew).
    var now = DateTimeOffset.Now;
    var mergedItems = merged.Values
      .Where (item => item.Published >= now.AddHours (-24) && item.Published <= now.AddHours (1))
      .OrderByDescending (item => item.Published)
      .Take (MaxItems)
      .ToList ();

    var errors = results
      .Where (result => result.Error is not null)
      .Select (result => result.Error!)
      .ToList ();

    return new NewsFetchResult (mergedItems, errors, results.Count (result => result.Error is null));
  }

  // Linkless items fall back to a title key; the source name is included so
  // different stories sharing a title (or the same title from two feeds) do
  // not merge into one row.
  private static string KeyOf (NewsItem item) =>
    !string.IsNullOrWhiteSpace (item.Link)
      ? item.Link.Trim ()
      : $"title:{item.Source}:{item.Title.Trim ()}";

  // Only failures that can heal on their own are retried: request timeouts,
  // the entire 5xx server range and connection-level faults. A 404 or any
  // other permanent status code fails the feed immediately - retrying just
  // burns the cycle's time budget.
  private static bool IsTransientStatus (HttpStatusCode statusCode) =>
    statusCode == HttpStatusCode.RequestTimeout
      || ((int)statusCode >= 500 && (int)statusCode <= 599);

  private static async Task<(IReadOnlyList<NewsItem> Items, string? Error)> FetchFeedAsync (
    HttpClient httpClient, string feedName, string url, CancellationToken cancellationToken,
    bool forceRefresh) {
    Exception? lastError = null;
    for (var attempt = 0; attempt < 2; attempt++) {
      try {
        // HttpClient.Timeout does not cover a streamed body read, so the read
        // gets its own hard 30s deadline through a linked token. That token is
        // applied to the network copy - the only await that can actually block
        // on a stalled feed; the parse afterwards works on an in-memory copy,
        // so the deadline cannot be outrun by parsing.
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource (cancellationToken);
        readCts.CancelAfter (TimeSpan.FromSeconds (30));

        ConditionalHttpEntry? cachedEntry = ConditionalCache.TryGet (url, out var entry)
          ? entry
          : null;
        using var request = new HttpRequestMessage (HttpMethod.Get, url);
        ConditionalHttpCache.ApplyHeaders (request, cachedEntry, forceRefresh);

        using var response = await httpClient.SendAsync (
          request, HttpCompletionOption.ResponseHeadersRead, readCts.Token)
          .ConfigureAwait (false);

        var now = DateTimeOffset.UtcNow;
        if (ConditionalHttpCache.IsNotModified (response)) {
          // 304: unchanged feed - keep validators, refresh the check time.
          if (cachedEntry is not null) {
            ConditionalCache.Set (url, ConditionalHttpCache.Touch (cachedEntry, now));
          }
          return ([], null);
        }

        if (!response.IsSuccessStatusCode) {
          if (!IsTransientStatus (response.StatusCode)) {
            // Permanent status (404, 410, …): retrying cannot help - fail now.
            return ([], $"{feedName}: HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
          }
          // Transient status: fall through to the single retry below.
          lastError = new HttpRequestException (
            $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
        }
        else {
          // Copy the body to memory with the deadline token FIRST. XDocument's
          // stream parser only polls the token between reader operations, so
          // parsing straight off the network could block mid-read forever;
          // the token-aware byte copy is what the 30s cap can actually
          // interrupt, and an in-memory MemoryStream needs no token at all.
          var body = await response.Content.ReadAsByteArrayAsync (readCts.Token)
            .ConfigureAwait (false);
          var hash = ConditionalHttpCache.HashContent (body);
          if (!forceRefresh && cachedEntry?.ContentHash == hash) {
            // Same body despite a 200: skip parsing and just refresh the check time.
            ConditionalCache.Set (url, ConditionalHttpCache.Touch (cachedEntry!, now));
            return ([], null);
          }
          using var bodyStream = new MemoryStream (body);
          var document = XDocument.Load (bodyStream, LoadOptions.None);
          var items = Parse (document, feedName);
          ConditionalCache.Set (url, ConditionalHttpCache.CreateEntry (response, hash, now));
          return (items, null);
        }
      }
      catch (HttpRequestException ex) {
        // Connection, DNS and HTTP-level transport failures are transient.
        lastError = ex;
      }
      catch (IOException ex) {
        // Stream-level transport failures (connection reset mid-read) are transient.
        lastError = ex;
      }
      catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
        // The 30s read deadline (or the HttpClient timeout) fired, not the
        // caller: a stalled feed is transient, so it gets the one retry.
        lastError = new TimeoutException ($"{feedName}: feed read timed out");
      }
      catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
        throw;
      }
      catch (Exception ex) {
        // Anything else (malformed XML, unexpected parse/programming errors)
        // is permanent for this feed: report immediately - no retry, no delay.
        return ([], $"{feedName}: {ex.Message}");
      }
      if (attempt == 0) {
        await Task.Delay (1200, cancellationToken).ConfigureAwait (false);
      }
    }
    return ([], $"{feedName}: {lastError?.Message}");
  }

  // Supports both RSS 2.0 (<item>) and Atom (<entry>) feeds. Element lookup
  // is by local name so feed-specific XML namespaces do not matter.
  private static List<NewsItem> Parse (XDocument document, string feedName) {
    var source = SourceNameOf (document, feedName);
    var items = new List<NewsItem> ();

    foreach (var entry in document.Descendants ()
               .Where (e => e.Name.LocalName is "item" or "entry")) {
      var title = CleanText (ChildValue (entry, "title") ?? "");
      if (title.Length == 0) continue;

      items.Add (new NewsItem {
        Title = title,
        Link = LinkOf (entry),
        Source = source,
        Summary = Truncate (
          CleanText (StripHtml (ChildValue (entry, "description")
                                  ?? ChildValue (entry, "summary")
                                  ?? ChildValue (entry, "content")
                                  ?? "")),
          1500),
        Published = ParseDate (ChildValue (entry, "pubDate")
                               ?? ChildValue (entry, "published")
                               ?? ChildValue (entry, "updated")),
      });
    }

    return items;
  }

  private static string SourceNameOf (XDocument document, string feedName) {
    var channelTitle = document.Descendants ()
      .FirstOrDefault (e => e.Name.LocalName == "channel")
      ?.Elements ()
      .FirstOrDefault (e => e.Name.LocalName == "title")
      ?.Value?
      .Trim ();
    // Prefer the short curated feed name over long channel titles.
    return !string.IsNullOrWhiteSpace (channelTitle) && channelTitle.Length <= 30
      ? channelTitle
      : feedName;
  }

  private static string? ChildValue (XElement entry, string localName) =>
    entry.Elements ()
      .FirstOrDefault (e => e.Name.LocalName == localName)
      ?.Value;

  private static string LinkOf (XElement entry) {
    var linkElement = entry.Elements ()
      .FirstOrDefault (e => e.Name.LocalName == "link");
    if (linkElement is null) return "";
    // RSS puts the URL in the element text, Atom in an href attribute.
    var href = linkElement.Attribute ("href")?.Value;
    return (string.IsNullOrWhiteSpace (href) ? linkElement.Value : href).Trim ();
  }

  private static DateTimeOffset ParseDate (string? value) {
    if (!string.IsNullOrWhiteSpace (value) &&
        DateTimeOffset.TryParse (value, CultureInfo.InvariantCulture,
          DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var parsed)) {
      return parsed;
    }
    return DateTimeOffset.Now;
  }

  private static string StripHtml (string html) =>
    Regex.Replace (html, "<[^>]+>", " ", RegexOptions.None, TimeSpan.FromSeconds (1));

  private static string CleanText (string text) {
    var decoded = WebUtility.HtmlDecode (text);
    return Regex.Replace (decoded, @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds (1)).Trim ();
  }

  private static string Truncate (string text, int maxLength) =>
    text.Length <= maxLength ? text : text[..maxLength].TrimEnd () + "…";
}
