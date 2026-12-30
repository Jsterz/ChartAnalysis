using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <param name="Items">Events from the previous local day through Sunday of this week, chronological, next upcoming flagged.</param>
/// <param name="Error">Error detail when no source could be read (existing items retained), else null.</param>
public sealed record CalendarFetchResult (
  IReadOnlyList<CalendarItem> Items,
  string? Error);

/// <summary>
/// Fetches the economic calendar for the window from the start of the
/// previous local day through Sunday of this week: the full previous
/// day, today, and the rest of the week (time, country, impact,
/// actual / expected / prior).
/// Two sources are merged: MQL5's server-rendered calendar list (times
/// in GMT, spanning the surrounding week, no impact levels) provides
/// coverage, and FXEmpire's page JSON (current UTC day, with impact
/// levels) enriches matching events. If both fail, the retained events
/// are re-filtered to the window so nothing stale is shown.
/// </summary>
public static class CalendarService {
  private const string FxEmpireUrl = "https://www.fxempire.com/economic-calendar";
  private const string Mql5Url = "https://www.mql5.com/en/economic-calendar";

  private static readonly HttpClient Http = CreateHttpClient ();

  private static HttpClient CreateHttpClient () {
    var client = new HttpClient { Timeout = TimeSpan.FromSeconds (45) };
    // Browser UA: these pages reject generic/scripted user agents.
    client.DefaultRequestHeaders.UserAgent.ParseAdd (
      "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
    client.DefaultRequestHeaders.Accept.ParseAdd ("text/html");
    return client;
  }

  // Conditional validators/content hashes per source URL (see ConditionalHttpCache).
  private static readonly ConditionalHttpCache ConditionalCache = new ();
  // Last successfully parsed raw items per source URL, so 304 / unchanged / failed
  // fetches can reuse them without re-parsing. Guarded by SourceCacheLock.
  private static readonly object SourceCacheLock = new ();
  private static readonly Dictionary<string, List<CalendarItem>> RawSourceCache = new (StringComparer.Ordinal);

  internal static void ResetCacheForTests () {
    lock (SourceCacheLock) {
      RawSourceCache.Clear ();
    }
    ConditionalCache.Clear ();
  }

  private static bool TryGetCachedItems (string url, out List<CalendarItem> items) {
    lock (SourceCacheLock) {
      if (RawSourceCache.TryGetValue (url, out var cached)) {
        // Clone: InWindow mutates flags on the returned items.
        items = cached.Select (CloneItem).ToList ();
        return true;
      }
    }
    items = [];
    return false;
  }

  private static void StoreCachedItems (string url, List<CalendarItem> items) {
    var copy = items.Select (CloneItem).ToList ();
    lock (SourceCacheLock) {
      RawSourceCache[url] = copy;
    }
  }

  public static Task<CalendarFetchResult> FetchAsync (
    IEnumerable<CalendarItem> existing,
    CancellationToken cancellationToken = default,
    bool forceRefresh = false) =>
    FetchAsync (Http, existing, cancellationToken, forceRefresh);

  internal static async Task<CalendarFetchResult> FetchAsync (
    HttpClient http,
    IEnumerable<CalendarItem> existing,
    CancellationToken cancellationToken = default,
    bool forceRefresh = false) {
    var now = DateTimeOffset.Now;

    // The caller passes its bound rows (ObservableCollection contents).
    // InWindow below mutates IsNext/IsFirstOfDay, and this whole method runs
    // on a background thread - writing those flags straight onto data-bound
    // instances raises PropertyChanged off the UI thread. Cloning first
    // keeps every mutation on service-owned copies; NewsfeedMerge.MergeCalendar
    // still matches rows by (Scheduled, Title) and copies the flags into the
    // bound instances via UpdateFrom on the UI thread, so the merge contract
    // is unchanged.
    var existingItems = existing.Select (CloneItem).ToList ();

    var fxTask = FetchSourceAsync (http, FxEmpireUrl, ParseFxEmpire, "FXEmpire", cancellationToken, forceRefresh);
    var mql5Task = FetchSourceAsync (http, Mql5Url, ParseMql5, "MQL5", cancellationToken, forceRefresh);
    await Task.WhenAll (fxTask, mql5Task).ConfigureAwait (false);
    var (fxItems, fxError) = await fxTask.ConfigureAwait (false);
    var (mql5Items, mql5Error) = await mql5Task.ConfigureAwait (false);

    var errors = string.Join ("; ", new[] { fxError, mql5Error }.OfType<string> ());

    if (fxItems.Count == 0 && mql5Items.Count == 0) {
      // Both sources failed: keep what we already have, re-filtered to the window.
      return new CalendarFetchResult (InWindow (existingItems, now), errors);
    }

    // Cached raw items reused after a failure still count as a failed source:
    // when both failed, report the errors alongside the cached/merged result.
    // When at least one source actually succeeded, no error is reported.
    var resultError = fxError is not null && mql5Error is not null ? errors : null;

    var merged = MergeSources (mql5Items, fxItems);
    var windowed = InWindow (merged, now);

    // Shrink guard: if a source hiccuped and the new window lost most of
    // the previously shown events (or all future events), keep the
    // retained events the fetch no longer returned (fetched items win).
    var existingInWindow = existingItems
      .Where (item => InCalendarWindow (item, now))
      .ToList ();
    var degraded = windowed.Count > 0 && existingInWindow.Count > 0 &&
      (windowed.Count < existingInWindow.Count / 2 ||
       (windowed.All (item => item.Scheduled <= now) &&
        existingInWindow.Any (item => item.Scheduled > now)));
    if (degraded) {
      var byKey = new Dictionary<(DateTimeOffset, string), CalendarItem> ();
      foreach (var item in existingInWindow) {
        byKey[(item.Scheduled, NormalizeTitle (item.Title))] = item;
      }
      foreach (var item in windowed) {
        byKey[(item.Scheduled, NormalizeTitle (item.Title))] = item;
      }
      return new CalendarFetchResult (InWindow (byKey.Values.ToList (), now), resultError);
    }

    return new CalendarFetchResult (windowed, resultError);
  }

  // Only failures that can heal on their own are retried: request timeouts,
  // the entire 5xx server range and connection-level faults. A 404 or an
  // empty parse fails the source immediately - retrying just burns time.
  private static bool IsTransientStatus (HttpStatusCode statusCode) =>
    statusCode == HttpStatusCode.RequestTimeout
      || ((int)statusCode >= 500 && (int)statusCode <= 599);

  private static async Task<(List<CalendarItem> Items, string? Error)> FetchSourceAsync (
    HttpClient http,
    string url,
    Func<string, List<CalendarItem>> parse,
    string sourceName,
    CancellationToken cancellationToken,
    bool forceRefresh) {
    // A transport failure reuses the last parsed raw items when available and
    // still reports the error; without cached items it returns empty.
    bool TryReuseCached (string error, out (List<CalendarItem> Items, string? Error) result) {
      if (TryGetCachedItems (url, out var cached)) {
        result = (cached, error);
        return true;
      }
      result = default;
      return false;
    }

    Exception? lastError = null;
    for (var attempt = 0; attempt < 2; attempt++) {
      try {
        ConditionalCache.TryGet (url, out var entry);
        using var request = new HttpRequestMessage (HttpMethod.Get, url);
        ConditionalHttpCache.ApplyHeaders (request, entry, forceRefresh);
        // Default completion option: the whole body is buffered inside this
        // call, so the HttpClient's 45s timeout keeps covering the read.
        using var response = await http.SendAsync (request, cancellationToken)
          .ConfigureAwait (false);

        if (ConditionalHttpCache.IsNotModified (response)) {
          if (TryGetCachedItems (url, out var cached)) {
            if (entry is not null) {
              ConditionalCache.Set (url,
                ConditionalHttpCache.Touch (entry, DateTimeOffset.UtcNow));
            }
            return (cached, null);
          }
          return ([], $"{sourceName}: HTTP 304 with no cached content");
        }

        if (!response.IsSuccessStatusCode) {
          if (!IsTransientStatus (response.StatusCode)) {
            // Permanent status (404, 410, …): retrying cannot help - fail
            // this source now. (A parse-empty response is handled in the
            // success branch below and also never retried.)
            return ([], $"{sourceName}: HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
          }
          // Transient status: fall through to the single retry below.
          lastError = new HttpRequestException (
            $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
        }
        else {
          var html = await response.Content.ReadAsStringAsync (cancellationToken)
            .ConfigureAwait (false);
          var hash = ConditionalHttpCache.HashContent (Encoding.UTF8.GetBytes (html));

          if (entry is not null &&
              string.Equals (entry.ContentHash, hash, StringComparison.Ordinal)) {
            // Same body as last time: reuse the cached raw items, no parsing.
            if (TryGetCachedItems (url, out var unchanged)) {
              ConditionalCache.Set (url,
                ConditionalHttpCache.CreateEntry (response, hash, DateTimeOffset.UtcNow));
              return (unchanged, null);
            }
            return ([], $"{sourceName}: unchanged content with no cached items");
          }

          var items = parse (html);
          if (items.Count == 0) {
            // Empty parse is an error and must not overwrite the cached raw items.
            return ([], $"{sourceName}: no events parsed");
          }
          StoreCachedItems (url, items);
          ConditionalCache.Set (url,
            ConditionalHttpCache.CreateEntry (response, hash, DateTimeOffset.UtcNow));
          return (items, null);
        }
      }
      catch (HttpRequestException ex) {
        // Connection, DNS and HTTP-level transport failures are transient.
        if (TryReuseCached ($"{sourceName}: {ex.Message}", out var cached)) return cached;
        lastError = ex;
      }
      catch (IOException ex) {
        // Stream-level transport failures (connection reset mid-read) are transient.
        if (TryReuseCached ($"{sourceName}: {ex.Message}", out var cached)) return cached;
        lastError = ex;
      }
      catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
        // The HttpClient timeout fired (not the caller): a slow source is
        // transient, so it gets the one retry.
        if (TryReuseCached ($"{sourceName}: request timed out", out var cached)) return cached;
        lastError = new TimeoutException ($"{sourceName}: request timed out");
      }
      catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
        throw;
      }
      catch (Exception ex) {
        // Anything else (parse/programming errors, malformed page data) is
        // permanent for this source: report immediately - no retry, no delay.
        return ([], $"{sourceName}: {ex.Message}");
      }
      if (attempt == 0) {
        await Task.Delay (1500, cancellationToken).ConfigureAwait (false);
      }
    }
    var error = $"{sourceName}: {lastError?.Message}";
    return TryReuseCached (error, out var fallback) ? fallback : ([], error);
  }

  // MQL5 provides coverage (surrounding week, no impact levels); FXEmpire
  // events enrich matching MQL5 events with impact levels and values, and
  // FXEmpire-only events are added. Matching is by scheduled instant plus
  // country (MQL5 currency code mapped to FXEmpire country) or title.
  // A matched coverage item is removed from the list immediately, so no
  // "used" bookkeeping is needed to avoid matching it twice.
  private static List<CalendarItem> MergeSources (
    List<CalendarItem> coverage, List<CalendarItem> enrichment) {
    var merged = new List<CalendarItem> (coverage);

    foreach (var fx in enrichment) {
      var candidates = merged
        .Where (item => item.Scheduled == fx.Scheduled)
        .ToList ();
      var match = candidates.FirstOrDefault (item =>
                      NormalizeTitle (item.Title) == NormalizeTitle (fx.Title))
                  ?? candidates.FirstOrDefault (item =>
                      CountryNameForCurrency (item.CountryDisplay) == fx.CountryDisplay);
      if (match is null) {
        merged.Add (fx);
        continue;
      }

      merged.Remove (match);
      merged.Add (new CalendarItem {
        Title = fx.Title,
        CountryDisplay = fx.CountryDisplay,
        Impact = fx.Impact,
        Scheduled = fx.Scheduled,
        Actual = !string.IsNullOrWhiteSpace (fx.Actual) ? fx.Actual : match.Actual,
        Forecast = !string.IsNullOrWhiteSpace (fx.Forecast) ? fx.Forecast : match.Forecast,
        Previous = !string.IsNullOrWhiteSpace (fx.Previous) ? fx.Previous : match.Previous,
        Revised = fx.Revised,
        AllDay = fx.AllDay,
        IsPast = fx.IsPast,
      });
    }

    return merged;
  }

  private static string NormalizeTitle (string title) {
    var lowered = title.ToLowerInvariant ().Trim ();
    // Strip a leading currency-code prefix ("JPY, BoJ ...") if present.
    lowered = Regex.Replace (lowered,
      "^(usd|eur|gbp|jpy|aud|nzd|cad|chf|cny|sgd|hkd|sek|nok|dkk|pln|try|zar|mxn|brl|inr|krw|idr|thb|ils|czk|huf)[,\\s]+",
      "");
    return Regex.Replace (lowered, "[^a-z0-9]", "");
  }

  private static string CountryNameForCurrency (string currencyCode) =>
    currencyCode.Trim ().ToUpperInvariant () switch {
      "USD" => "UNITED STATES",
      "EUR" => "EURO ZONE",
      "GBP" => "UNITED KINGDOM",
      "JPY" => "JAPAN",
      "AUD" => "AUSTRALIA",
      "NZD" => "NEW ZEALAND",
      "CAD" => "CANADA",
      "CHF" => "SWITZERLAND",
      "CNY" => "CHINA",
      "SGD" => "SINGAPORE",
      "HKD" => "HONG KONG",
      "SEK" => "SWEDEN",
      "NOK" => "NORWAY",
      "DKK" => "DENMARK",
      "PLN" => "POLAND",
      "TRY" => "TURKEY",
      "ZAR" => "SOUTH AFRICA",
      "MXN" => "MEXICO",
      "BRL" => "BRAZIL",
      "INR" => "INDIA",
      "KRW" => "SOUTH KOREA",
      "IDR" => "INDONESIA",
      "THB" => "THAILAND",
      "ILS" => "ISRAEL",
      "CZK" => "CZECH REPUBLIC",
      "HUF" => "HUNGARY",
      var code => code,
    };

  /// <summary>
  /// True when the event's local date falls in the calendar window: the full
  /// previous day (yesterday 00:00) through Sunday of this week (inclusive).
  /// </summary>
  private static bool InCalendarWindow (CalendarItem item, DateTimeOffset now) {
    var today = now.Date;
    var startDate = today.AddDays (-1);
    var daysUntilSunday = ((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7;
    var endDate = today.AddDays (daysUntilSunday);
    var date = item.Scheduled.Date;
    return date >= startDate && date <= endDate;
  }

  /// <summary>Deep copy of an event's data fields (expansion is UI state and stays on the bound row).</summary>
  private static CalendarItem CloneItem (CalendarItem item) => new () {
    Title = item.Title,
    CountryDisplay = item.CountryDisplay,
    Impact = item.Impact,
    Scheduled = item.Scheduled,
    Actual = item.Actual,
    Forecast = item.Forecast,
    Previous = item.Previous,
    Revised = item.Revised,
    AllDay = item.AllDay,
    IsPast = item.IsPast,
    IsNext = item.IsNext,
    IsFirstOfDay = item.IsFirstOfDay,
  };

  /// <summary>Keep events in the previous-day-to-Sunday window, sort chronologically, flag the next
  /// upcoming shown (important G20) event and the first shown event of each local day.
  /// Writes the IsNext/IsFirstOfDay flags, so it must only ever receive service-owned clones -
  /// never the caller's data-bound instances - because it runs on a background thread.</summary>
  private static List<CalendarItem> InWindow (List<CalendarItem> items, DateTimeOffset now) {
    var window = items
      .Where (item => InCalendarWindow (item, now))
      .GroupBy (item => (item.Scheduled, item.Title))
      .Select (group => group.First ())
      .OrderBy (item => item.Scheduled)
      .ToList ();

    foreach (var item in window) {
      item.IsNext = false;
    }
    // Flag the first event of each local day (midnight-crossing date separator).
    DateTime? currentDate = null;
    foreach (var item in window) {
      if (!item.IsImportantG20) {
        item.IsFirstOfDay = false;
        continue;
      }
      var date = item.Scheduled.Date;
      item.IsFirstOfDay = date != currentDate;
      currentDate = date;
    }
    var next = window.FirstOrDefault (item => item.Scheduled > now && item.IsImportantG20);
    if (next is not null) {
      next.IsNext = true;
    }
    return window;
  }

  // ---- FXEmpire -------------------------------------------------------

  private static List<CalendarItem> ParseFxEmpire (string html) {
    var json = ExtractNextDataJson (html);
    if (json is null) return [];

    using var document = JsonDocument.Parse (json);
    var byId = new Dictionary<string, CalendarItem> ();
    WalkFxEmpire (document.RootElement, byId);
    return byId.Values.ToList ();
  }

  private static string? ExtractNextDataJson (string html) {
    const string marker = "<script id=\"__NEXT_DATA__\"";
    var start = html.IndexOf (marker, StringComparison.Ordinal);
    if (start < 0) return null;
    var tagEnd = html.IndexOf ('>', start);
    if (tagEnd < 0) return null;
    var end = html.IndexOf ("</script>", tagEnd, StringComparison.Ordinal);
    if (end < 0) return null;
    return html[(tagEnd + 1)..end];
  }

  // Recursively finds event objects anywhere in the page data. An event
  // object is identified by having id + date + name + impact properties.
  private static void WalkFxEmpire (JsonElement element, Dictionary<string, CalendarItem> byId) {
    switch (element.ValueKind) {
      case JsonValueKind.Object:
        if (TryParseFxEvent (element, out var key, out var item)) {
          byId[key] = item;
        }
        foreach (var property in element.EnumerateObject ()) {
          WalkFxEmpire (property.Value, byId);
        }
        break;
      case JsonValueKind.Array:
        foreach (var child in element.EnumerateArray ()) {
          WalkFxEmpire (child, byId);
        }
        break;
    }
  }

  private static bool TryParseFxEvent (JsonElement element, out string key, out CalendarItem item) {
    key = "";
    item = null!;
    if (!element.TryGetProperty ("id", out var idProp) ||
        !element.TryGetProperty ("date", out var dateProp) || dateProp.ValueKind != JsonValueKind.String ||
        !element.TryGetProperty ("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String ||
        !element.TryGetProperty ("impact", out var impactProp)) {
      return false;
    }

    var dateText = dateProp.GetString ();
    if (string.IsNullOrWhiteSpace (dateText) ||
        !DateTimeOffset.TryParse (dateText, CultureInfo.InvariantCulture,
          DateTimeStyles.AssumeUniversal, out var scheduledUtc)) {
      return false;
    }

    var impact = impactProp.ValueKind == JsonValueKind.Number && impactProp.TryGetInt32 (out var i)
      ? i switch { 3 => "High", 2 => "Medium", _ => "Low" }
      : "Low";

    key = idProp.ValueKind == JsonValueKind.Number ? idProp.GetRawText () : idProp.ToString ();
    item = new CalendarItem {
      Title = nameProp.GetString ()?.Trim () ?? "",
      CountryDisplay = PrettifyCountry (StringProp (element, "country")),
      Impact = impact,
      // All-day events carry a UTC date; others convert to local time.
      Scheduled = scheduledUtc.ToLocalTime (),
      Actual = StringProp (element, "actual"),
      Forecast = StringProp (element, "forecast"),
      Previous = StringProp (element, "previous"),
      Revised = StringProp (element, "revised"),
      AllDay = BoolProp (element, "allDay"),
      IsPast = scheduledUtc <= DateTimeOffset.Now,
    };
    return item.Title.Length > 0;
  }

  private static string PrettifyCountry (string slug) {
    if (string.IsNullOrWhiteSpace (slug)) return "";
    var title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase (slug.Replace ('-', ' '));
    return title.ToUpperInvariant ();
  }

  // ---- MQL5 (fallback) ------------------------------------------------

  private static readonly Regex Mql5ItemRegex = new (
    @"<div class=""ec-table__item ec-table__item_inline"">(.*?)</div>",
    RegexOptions.Singleline | RegexOptions.Compiled);

  private static readonly Regex Mql5DateRegex = new (
    @"(\d{4})\.(\d{2})\.(\d{2})\s+(\d{2}):(\d{2})", RegexOptions.Compiled);

  private static List<CalendarItem> ParseMql5 (string html) {
    var items = new List<CalendarItem> ();
    foreach (Match match in Mql5ItemRegex.Matches (html)) {
      var text = Regex.Replace (match.Groups[1].Value, "<[^>]+>", " ").Trim ();
      text = WebUtility.HtmlDecode (text);
      text = Regex.Replace (text, @"\s+", " ");

      var dateMatch = Mql5DateRegex.Match (text);
      if (!dateMatch.Success) continue;

      // MQL5 inline times are GMT.
      var scheduledUtc = new DateTimeOffset (
        int.Parse (dateMatch.Groups[1].Value, CultureInfo.InvariantCulture),
        int.Parse (dateMatch.Groups[2].Value, CultureInfo.InvariantCulture),
        int.Parse (dateMatch.Groups[3].Value, CultureInfo.InvariantCulture),
        int.Parse (dateMatch.Groups[4].Value, CultureInfo.InvariantCulture),
        int.Parse (dateMatch.Groups[5].Value, CultureInfo.InvariantCulture),
        0, TimeSpan.Zero);

      // Remainder: "CCY, Title, Actual: X, Forecast: Y, Previous: Z"
      // (any of the value fields may be absent).
      var rest = text[dateMatch.Length..].Trim ().TrimStart (',').Trim ();
      var actual = ValueAfter (rest, "Actual:");
      var forecast = ValueAfter (rest, "Forecast:");
      var previous = ValueAfter (rest, "Previous:");

      var titleEnd = rest.Length;
      foreach (var label in new[] { ", Actual:", ", Forecast:", ", Previous:" }) {
        var idx = rest.IndexOf (label, StringComparison.Ordinal);
        if (idx >= 0) titleEnd = Math.Min (titleEnd, idx);
      }
      var titlePart = rest[..titleEnd].Trim ();
      var comma = titlePart.IndexOf (", ", StringComparison.Ordinal);
      var country = comma >= 0 ? titlePart[..comma].Trim () : "";
      var title = comma >= 0 ? titlePart[(comma + 2)..].Trim () : titlePart;
      if (title.Length == 0) continue;

      items.Add (new CalendarItem {
        Title = title,
        CountryDisplay = country.ToUpperInvariant (),
        Impact = "Unknown",
        Scheduled = scheduledUtc.ToLocalTime (),
        Actual = actual,
        Forecast = forecast,
        Previous = previous,
        IsPast = scheduledUtc <= DateTimeOffset.Now,
      });
    }
    return items;
  }

  private static string ValueAfter (string text, string label) {
    var idx = text.IndexOf (label, StringComparison.Ordinal);
    if (idx < 0) return "";
    var start = idx + label.Length;
    var end = text.IndexOf (", Actual:", start, StringComparison.Ordinal);
    var endF = text.IndexOf (", Forecast:", start, StringComparison.Ordinal);
    var endP = text.IndexOf (", Previous:", start, StringComparison.Ordinal);
    foreach (var candidate in new[] { end, endF, endP }) {
      if (candidate >= 0) end = end < 0 ? candidate : Math.Min (end, candidate);
    }
    var value = end >= 0 ? text[start..end] : text[start..];
    return value.Trim ().TrimEnd (',');
  }

  // ---- JSON helpers ---------------------------------------------------

  private static string StringProp (JsonElement element, string name) {
    if (!element.TryGetProperty (name, out var prop)) return "";
    return prop.ValueKind switch {
      JsonValueKind.String => prop.GetString () ?? "",
      JsonValueKind.Number => prop.GetRawText (),
      _ => "",
    };
  }

  private static bool BoolProp (JsonElement element, string name) =>
    element.TryGetProperty (name, out var prop) && prop.ValueKind == JsonValueKind.True;
}
