using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

public sealed class QuoteSnapshot
{
    public QuoteSnapshot(
        IReadOnlyDictionary<string, double> changePercents,
        DateTime? asOf,
        IReadOnlyList<string>? errors = null)
    {
        ChangePercents = changePercents;
        AsOf = asOf;
        Errors = errors ?? Array.Empty<string>();
    }

    /// <summary>Change percentage keyed by the quote feed symbol (for example <c>hk00700</c>).</summary>
    public IReadOnlyDictionary<string, double> ChangePercents { get; }

    public DateTime? AsOf { get; }

    /// <summary>
    /// Error notes for requests that succeeded but yielded nothing usable (empty when every
    /// quote parsed). Follows the per-feed errors pattern of <see cref="NewsFetchResult.Errors"/>
    /// so the UI can surface a silent layout change at the quote provider.
    /// </summary>
    public IReadOnlyList<string> Errors { get; }
}

/// <summary>
/// Fetches delayed quotes and daily OHLC history for Hong Kong, US and mainland China
/// listings. Tencent's public endpoints are tried first; when they fail or return
/// nothing usable, Yahoo Finance and Stooq are used as fallbacks so a single provider
/// outage does not leave the heavyweight list or daily chart blank.
/// </summary>
public sealed class StockQuoteService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly Regex QuoteLine =
        new(@"v_(?<symbol>[A-Za-z0-9._]+)=""(?<data>[^""]*)""", RegexOptions.Compiled);
    private static readonly Regex QuoteSymbolPattern =
        new(@"^[A-Za-z]{2}[A-Za-z0-9._-]+$", RegexOptions.Compiled);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ChartAnalysis/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://finance.qq.com/");
        return client;
    }

    public async Task<QuoteSnapshot> GetChangePercentsAsync(
        IEnumerable<string> quoteSymbols,
        CancellationToken cancellationToken = default)
    {
        var symbols = quoteSymbols
            .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
            .Select(symbol => symbol.Trim())
            .Where(symbol => QuoteSymbolPattern.IsMatch(symbol))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (symbols.Count == 0)
        {
            return new QuoteSnapshot(new Dictionary<string, double>(), null);
        }

        var errors = new List<string>();

        // 1. Tencent's public batch quote endpoint.
        try
        {
            var tencent = await FetchTencentQuotesAsync(symbols, cancellationToken);
            if (tencent.ChangePercents.Count > 0)
            {
                return tencent;
            }

            errors.AddRange(tencent.Errors);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            errors.Add("Tencent quotes: " + ex.Message);
        }

        // 2. Yahoo Finance batch quote, then per-symbol chart fallback.
        try
        {
            var yahoo = await FetchYahooQuotesAsync(symbols, cancellationToken);
            if (yahoo.ChangePercents.Count > 0)
            {
                return yahoo;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            errors.Add("Yahoo quotes: " + ex.Message);
        }

        // 3. Stooq per-symbol CSV quotes (US and Hong Kong).
        try
        {
            var stooq = await FetchStooqQuotesAsync(symbols, cancellationToken);
            if (stooq.ChangePercents.Count > 0)
            {
                return stooq;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            errors.Add("Stooq quotes: " + ex.Message);
        }

        return new QuoteSnapshot(
            new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase),
            null,
            errors.Count > 0
                ? errors
                : new[] { "No quote provider returned data for the requested symbols." });
    }

    private static async Task<QuoteSnapshot> FetchTencentQuotesAsync(
        IReadOnlyList<string> symbols,
        CancellationToken cancellationToken)
    {
        var url = "https://qt.gtimg.cn/q=" + string.Join(",", symbols);
        using var response = await Http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var text = Encoding.Latin1.GetString(bytes);

        var changes = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        DateTime? asOf = null;

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = QuoteLine.Match(line);
            if (!match.Success) continue;

            var fields = match.Groups["data"].Value.Split('~');
            if (fields.Length <= 32) continue;
            if (!double.TryParse(
                    fields[32],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var changePercent))
            {
                continue;
            }

            changes[match.Groups["symbol"].Value] = changePercent;

            if (fields.Length > 30
                && DateTime.TryParseExact(
                    fields[30].Trim(),
                    "yyyy/MM/dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var quoteTime)
                && (asOf is null || quoteTime > asOf.Value))
            {
                asOf = quoteTime;
            }
        }

        // Tencent's quote line format is positional; if the layout changes, the loop
        // above silently parses nothing. A non-empty response that yielded 0 of the
        // requested symbols is reported as an error entry (the NewsFetchResult
        // per-feed errors pattern) so the UI can say the feed broke instead of
        // showing what looks like an empty market.
        IReadOnlyList<string>? errors = null;
        if (changes.Count == 0 && text.Trim().Length > 0)
        {
            errors = new[]
            {
                $"Tencent returned data but none of the {symbols.Count} requested quotes could "
                + "be parsed - the quote format may have changed."
            };
        }

        return new QuoteSnapshot(changes, asOf, errors);
    }

    private static async Task<QuoteSnapshot> FetchYahooQuotesAsync(
        IReadOnlyList<string> symbols,
        CancellationToken cancellationToken)
    {
        var yahooToOriginal = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var symbol in symbols)
        {
            var yahoo = ToYahooSymbol(symbol);
            if (yahoo is not null && !yahooToOriginal.ContainsKey(yahoo))
            {
                yahooToOriginal[yahoo] = symbol;
            }
        }

        if (yahooToOriginal.Count == 0)
        {
            return new QuoteSnapshot(new Dictionary<string, double>(), null);
        }

        var changes = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        DateTime? asOf = null;

        // Yahoo's v7 batch quote endpoint still works without a crumb for many symbols.
        try
        {
            var url = "https://query1.finance.yahoo.com/v7/finance/quote?symbols="
                + Uri.EscapeDataString(string.Join(",", yahooToOriginal.Keys));
            using var response = await Http.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                if (document.RootElement.TryGetProperty("quoteResponse", out var quoteResponse)
                    && TryGetPropertyIgnoreCase(quoteResponse, "result", out var results)
                    && results.ValueKind == JsonValueKind.Array)
                {
                    foreach (var quote in results.EnumerateArray())
                    {
                        var yahooSymbol = GetStringIgnoreCase(quote, "symbol");
                        if (string.IsNullOrWhiteSpace(yahooSymbol)
                            || !yahooToOriginal.TryGetValue(yahooSymbol, out var original))
                        {
                            continue;
                        }

                        double? percent = TryGetDouble(quote, "regularMarketChangePercent");
                        if (percent is null)
                        {
                            var price = TryGetDouble(quote, "regularMarketPrice");
                            var previous = TryGetDouble(quote, "regularMarketPreviousClose");
                            if (price is not null && previous is > 0)
                            {
                                percent = (price.Value - previous.Value) / previous.Value * 100d;
                            }
                        }

                        if (percent is not null && double.IsFinite(percent.Value))
                        {
                            changes[original] = percent.Value;
                        }

                        var marketTime = TryGetDouble(quote, "regularMarketTime");
                        if (marketTime is > 0)
                        {
                            var time = DateTimeOffset.FromUnixTimeSeconds((long)marketTime.Value).UtcDateTime;
                            if (asOf is null || time > asOf.Value) asOf = time;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Batch endpoint unavailable: fall through to the per-symbol chart endpoint.
        }

        if (changes.Count > 0)
        {
            return new QuoteSnapshot(changes, asOf);
        }

        // Per-symbol Yahoo chart endpoint: meta carries the current price and previous close.
        using var limiter = new SemaphoreSlim(6, 6);
        var tasks = yahooToOriginal.Select(async pair =>
        {
            await limiter.WaitAsync(cancellationToken);
            try
            {
                var result = await FetchYahooChartQuoteAsync(pair.Key, cancellationToken);
                if (result is null) return;
                lock (changes)
                {
                    changes[pair.Value] = result.Value.Percent;
                    if (result.Value.Time is { } time && (asOf is null || time > asOf.Value))
                    {
                        asOf = time;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // One symbol's failure must not hide the other symbols' quotes.
            }
            finally
            {
                limiter.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);
        return new QuoteSnapshot(changes, asOf);
    }

    private static async Task<(double Percent, DateTime? Time)?> FetchYahooChartQuoteAsync(
        string yahooSymbol,
        CancellationToken cancellationToken)
    {
        var url = "https://query1.finance.yahoo.com/v8/finance/chart/"
            + Uri.EscapeDataString(yahooSymbol)
            + "?interval=1d&range=5d";
        using var response = await Http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!document.RootElement.TryGetProperty("chart", out var chart)
            || !TryGetPropertyIgnoreCase(chart, "result", out var results)
            || results.ValueKind != JsonValueKind.Array
            || results.GetArrayLength() == 0)
        {
            return null;
        }

        var result = results[0];
        if (!TryGetPropertyIgnoreCase(result, "meta", out var meta)) return null;

        var price = TryGetDouble(meta, "regularMarketPrice");
        var previous = TryGetDouble(meta, "chartPreviousClose") ?? TryGetDouble(meta, "previousClose");
        DateTime? time = null;
        var marketTime = TryGetDouble(meta, "regularMarketTime");
        if (marketTime is > 0)
        {
            time = DateTimeOffset.FromUnixTimeSeconds((long)marketTime.Value).UtcDateTime;
        }

        if (price is > 0 && previous is > 0)
        {
            return ((price.Value - previous.Value) / previous.Value * 100d, time);
        }

        // No usable meta change: derive from the last two closes in the chart payload.
        var closes = ReadYahooCloses(result);
        if (closes.Count >= 2)
        {
            var last = closes[^1];
            var prior = closes[^2];
            if (prior > 0)
            {
                return ((last - prior) / prior * 100d, time);
            }
        }

        return null;
    }

    private static async Task<QuoteSnapshot> FetchStooqQuotesAsync(
        IReadOnlyList<string> symbols,
        CancellationToken cancellationToken)
    {
        var stooqToOriginal = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var symbol in symbols)
        {
            var stooq = ToStooqSymbol(symbol);
            if (stooq is not null && !stooqToOriginal.ContainsKey(stooq))
            {
                stooqToOriginal[stooq] = symbol;
            }
        }

        var changes = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (stooqToOriginal.Count == 0)
        {
            return new QuoteSnapshot(changes, null);
        }

        using var limiter = new SemaphoreSlim(6, 6);
        var tasks = stooqToOriginal.Select(async pair =>
        {
            await limiter.WaitAsync(cancellationToken);
            try
            {
                var url = "https://stooq.com/q/d/l/?s="
                    + Uri.EscapeDataString(pair.Key)
                    + "&i=d";
                using var response = await Http.GetAsync(
                    url,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);
                if (!response.IsSuccessStatusCode) return;
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                var prices = ParseStooqCsv(text);
                if (prices.Count < 2) return;
                var last = prices[^1];
                var prior = prices[^2];
                if (prior.Close > 0)
                {
                    lock (changes)
                    {
                        changes[pair.Value] = (last.Close - prior.Close) / prior.Close * 100d;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Best-effort fallback source.
            }
            finally
            {
                limiter.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);
        return new QuoteSnapshot(changes, null);
    }

    /// <summary>
    /// Loads daily OHLC history for one quote-feed symbol (HK, US or mainland China)
    /// with a multi-source fallback chain: Tencent, then Yahoo Finance, then Stooq.
    /// The returned list is in ascending date order.
    /// </summary>
    public async Task<IReadOnlyList<DailyPrice>> GetDailyHistoryAsync(
        string quoteSymbol,
        int tradingDays = 180,
        CancellationToken cancellationToken = default)
    {
        var symbol = (quoteSymbol ?? string.Empty).Trim();
        if (!QuoteSymbolPattern.IsMatch(symbol))
        {
            throw new InvalidOperationException("Invalid quote symbol.");
        }

        tradingDays = Math.Clamp(tradingDays, 30, 640);
        var errors = new List<string>();

        // Each provider gets a bounded slice of the caller's overall budget so one
        // black-holed endpoint cannot consume the whole request and starve the fallbacks.
        var best = await TryHistorySourceAsync(
            "Tencent",
            token => FetchTencentDailyHistoryAsync(symbol, tradingDays, token),
            errors,
            cancellationToken);
        if (best.Count >= 2) return best;

        var yahoo = await TryHistorySourceAsync(
            "Yahoo",
            token => FetchYahooDailyHistoryAsync(symbol, tradingDays, token),
            errors,
            cancellationToken);
        if (yahoo.Count > best.Count) best = yahoo;
        if (best.Count >= 2) return best;

        var stooq = await TryHistorySourceAsync(
            "Stooq",
            token => FetchStooqDailyHistoryAsync(symbol, tradingDays, token),
            errors,
            cancellationToken);
        if (stooq.Count > best.Count) best = stooq;
        if (best.Count >= 2) return best;

        if (best.Count > 0) return best;
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "All daily-history providers failed (" + string.Join("; ", errors) + ").");
        }

        return Array.Empty<DailyPrice>();
    }

    private static readonly TimeSpan HistorySourceTimeout = TimeSpan.FromSeconds(4);

    private static async Task<IReadOnlyList<DailyPrice>> TryHistorySourceAsync(
        string name,
        Func<CancellationToken, Task<IReadOnlyList<DailyPrice>>> fetch,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sourceCts.CancelAfter(HistorySourceTimeout);
        try
        {
            return await fetch(sourceCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            errors.Add(name + ": timed out");
            return Array.Empty<DailyPrice>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            errors.Add(name + ": " + ex.Message);
            return Array.Empty<DailyPrice>();
        }
    }

    private static async Task<IReadOnlyList<DailyPrice>> FetchTencentDailyHistoryAsync(
        string symbol,
        int tradingDays,
        CancellationToken cancellationToken)
    {
        var prices = await FetchTencentDailyHistoryOnceAsync(symbol, tradingDays, cancellationToken);

        // Tencent's US history feed expects the exchange suffix (for example
        // usAAPL.OQ or usGS.N) while its quote feed uses the bare ticker.
        if (prices.Count >= 3
            || !symbol.StartsWith("us", StringComparison.OrdinalIgnoreCase))
        {
            return prices;
        }

        foreach (var suffix in new[] { ".OQ", ".N" })
        {
            var alternate = await FetchTencentDailyHistoryOnceAsync(
                symbol + suffix,
                tradingDays,
                cancellationToken);
            if (alternate.Count > prices.Count)
            {
                prices = alternate;
            }

            if (prices.Count >= 3) break;
        }

        return prices;
    }

    private static async Task<IReadOnlyList<DailyPrice>> FetchTencentDailyHistoryOnceAsync(
        string symbol,
        int tradingDays,
        CancellationToken cancellationToken)
    {
        var url = "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param="
            + Uri.EscapeDataString(symbol)
            + ",day,,,"
            + tradingDays.ToString(CultureInfo.InvariantCulture)
            + ",qfq";

        using var response = await Http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(
            stream,
            cancellationToken: cancellationToken);

        var root = document.RootElement;
        if (!root.TryGetProperty("data", out var data)
            || !TryGetPropertyIgnoreCase(data, symbol, out var stock))
        {
            return Array.Empty<DailyPrice>();
        }

        if (!stock.TryGetProperty("day", out var series)
            && !stock.TryGetProperty("qfqday", out series))
        {
            return Array.Empty<DailyPrice>();
        }

        if (series.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<DailyPrice>();
        }

        var prices = new List<DailyPrice>(series.GetArrayLength());
        foreach (var row in series.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 6)
            {
                continue;
            }

            if (!DateTime.TryParseExact(
                    row[0].GetString(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date)
                || !TryReadDouble(row[1], out var open)
                || !TryReadDouble(row[2], out var close)
                || !TryReadDouble(row[3], out var high)
                || !TryReadDouble(row[4], out var low)
                || !TryReadDouble(row[5], out var volume))
            {
                continue;
            }

            prices.Add(new DailyPrice(date, open, high, low, close, volume));
        }

        return prices;
    }

    private static async Task<IReadOnlyList<DailyPrice>> FetchYahooDailyHistoryAsync(
        string symbol,
        int tradingDays,
        CancellationToken cancellationToken)
    {
        var yahooSymbol = ToYahooSymbol(symbol);
        if (yahooSymbol is null) return Array.Empty<DailyPrice>();

        var range = tradingDays > 260 ? "2y" : tradingDays > 120 ? "1y" : "6mo";
        var url = "https://query1.finance.yahoo.com/v8/finance/chart/"
            + Uri.EscapeDataString(yahooSymbol)
            + "?interval=1d&range=" + range;

        using var response = await Http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!document.RootElement.TryGetProperty("chart", out var chart)
            || !TryGetPropertyIgnoreCase(chart, "result", out var results)
            || results.ValueKind != JsonValueKind.Array
            || results.GetArrayLength() == 0)
        {
            return Array.Empty<DailyPrice>();
        }

        var result = results[0];
        var offsetSeconds = 0d;
        if (TryGetPropertyIgnoreCase(result, "meta", out var meta)
            && TryGetPropertyIgnoreCase(meta, "gmtoffset", out var offsetElement)
            && offsetElement.TryGetDouble(out var parsedOffset))
        {
            offsetSeconds = parsedOffset;
        }

        var prices = ReadYahooPrices(result, offsetSeconds);
        return prices
            .OrderBy(price => price.Date)
            .TakeLast(tradingDays)
            .ToList();
    }

    private static List<DailyPrice> ReadYahooPrices(JsonElement result, double offsetSeconds)
    {
        var prices = new List<DailyPrice>();
        if (!TryGetPropertyIgnoreCase(result, "timestamp", out var timestamps)
            || timestamps.ValueKind != JsonValueKind.Array
            || !TryGetPropertyIgnoreCase(result, "indicators", out var indicators)
            || !TryGetPropertyIgnoreCase(indicators, "quote", out var quoteArray)
            || quoteArray.ValueKind != JsonValueKind.Array
            || quoteArray.GetArrayLength() == 0)
        {
            return prices;
        }

        var quote = quoteArray[0];
        ReadYahooSeries(quote, "open", out var opens);
        ReadYahooSeries(quote, "high", out var highs);
        ReadYahooSeries(quote, "low", out var lows);
        ReadYahooSeries(quote, "close", out var closes);
        ReadYahooSeries(quote, "volume", out var volumes);

        var index = 0;
        foreach (var timestamp in timestamps.EnumerateArray())
        {
            var i = index++;
            if (!timestamp.TryGetInt64(out var unix) || unix <= 0) continue;
            if (i >= closes.Count || !closes[i].HasValue) continue;

            var close = closes[i]!.Value;
            if (!double.IsFinite(close)) continue;

            var date = DateTimeOffset.FromUnixTimeSeconds(unix)
                .UtcDateTime
                .AddSeconds(offsetSeconds)
                .Date;
            var open = AtOrFallback(opens, i, close);
            var high = AtOrFallback(highs, i, close);
            var low = AtOrFallback(lows, i, close);
            var volume = AtOrFallback(volumes, i, 0d);
            prices.Add(new DailyPrice(date, open, high, low, close, volume));
        }

        return prices;
    }

    private static List<double> ReadYahooCloses(JsonElement result)
    {
        var closes = new List<double>();
        if (!TryGetPropertyIgnoreCase(result, "indicators", out var indicators)
            || !TryGetPropertyIgnoreCase(indicators, "quote", out var quoteArray)
            || quoteArray.ValueKind != JsonValueKind.Array
            || quoteArray.GetArrayLength() == 0)
        {
            return closes;
        }

        ReadYahooSeries(quoteArray[0], "close", out var values);
        foreach (var value in values)
        {
            if (value.HasValue && double.IsFinite(value.Value)) closes.Add(value.Value);
        }

        return closes;
    }

    private static void ReadYahooSeries(JsonElement quote, string name, out List<double?> values)
    {
        values = new List<double?>();
        if (!TryGetPropertyIgnoreCase(quote, name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                values.Add(null);
            }
            else if (TryReadDouble(item, out var number))
            {
                values.Add(double.IsFinite(number) ? number : null);
            }
            else
            {
                values.Add(null);
            }
        }
    }

    private static double AtOrFallback(List<double?> values, int index, double fallback) =>
        index < values.Count && values[index] is { } value ? value : fallback;

    private static async Task<IReadOnlyList<DailyPrice>> FetchStooqDailyHistoryAsync(
        string symbol,
        int tradingDays,
        CancellationToken cancellationToken)
    {
        var stooqSymbol = ToStooqSymbol(symbol);
        if (stooqSymbol is null) return Array.Empty<DailyPrice>();

        var url = "https://stooq.com/q/d/l/?s="
            + Uri.EscapeDataString(stooqSymbol)
            + "&i=d";
        using var response = await Http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        var prices = ParseStooqCsv(text);
        return prices
            .OrderBy(price => price.Date)
            .TakeLast(tradingDays)
            .ToList();
    }

    internal static List<DailyPrice> ParseStooqCsv(string? csv)
    {
        var prices = new List<DailyPrice>();
        if (string.IsNullOrWhiteSpace(csv)) return prices;

        foreach (var rawLine in csv.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("Date", StringComparison.OrdinalIgnoreCase)) continue;

            var columns = line.Split(',');
            if (columns.Length < 5) continue;
            if (!DateTime.TryParseExact(
                    columns[0].Trim(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date))
            {
                continue;
            }

            if (!double.TryParse(columns[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var open)
                || !double.TryParse(columns[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var high)
                || !double.TryParse(columns[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var low)
                || !double.TryParse(columns[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var close))
            {
                continue;
            }

            var volume = columns.Length > 5
                && double.TryParse(columns[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedVolume)
                ? parsedVolume
                : 0d;
            if (!double.IsFinite(close)) continue;

            prices.Add(new DailyPrice(date, open, high, low, close, volume));
        }

        return prices;
    }

    internal static string? ToYahooSymbol(string quoteSymbol)
    {
        var symbol = (quoteSymbol ?? string.Empty).Trim();
        if (symbol.Length < 3) return null;
        var prefix = symbol[..2].ToLowerInvariant();
        var body = symbol[2..];

        switch (prefix)
        {
            case "hk":
                if (int.TryParse(body, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hkCode))
                {
                    return hkCode.ToString("D4", CultureInfo.InvariantCulture) + ".HK";
                }
                return body.Length > 0 ? body + ".HK" : null;
            case "us":
                return body.Length > 0 ? body.ToUpperInvariant().Replace('.', '-') : null;
            case "sh":
                return body.Length > 0 ? body + ".SS" : null;
            case "sz":
                return body.Length > 0 ? body + ".SZ" : null;
            default:
                return null;
        }
    }

    internal static string? ToStooqSymbol(string quoteSymbol)
    {
        var symbol = (quoteSymbol ?? string.Empty).Trim();
        if (symbol.Length < 3) return null;
        var prefix = symbol[..2].ToLowerInvariant();
        var body = symbol[2..];

        return prefix switch
        {
            "us" when body.Length > 0 => body.ToLowerInvariant().Replace('.', '-') + ".us",
            "hk" when body.Length > 0 => body.ToLowerInvariant() + ".hk",
            _ => null
        };
    }

    private static bool TryGetPropertyIgnoreCase(
        JsonElement element,
        string name,
        out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(name, out value))
            {
                return true;
            }

            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string GetStringIgnoreCase(JsonElement element, string name) =>
        TryGetPropertyIgnoreCase(element, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static double? TryGetDouble(JsonElement element, string name) =>
        TryGetPropertyIgnoreCase(element, name, out var value) && TryReadDouble(value, out var number)
            ? number
            : null;

    private static bool TryReadDouble(JsonElement element, out double value)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetDouble(out value);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return double.TryParse(
                element.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value);
        }

        value = 0;
        return false;
    }
}
