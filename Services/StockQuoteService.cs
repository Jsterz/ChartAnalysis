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
/// Fetches quotes and daily OHLC history for Hong Kong, US and mainland China
/// listings from Tencent's public endpoints only (the <c>qt.gtimg.cn</c> batch quote
/// feed and the <c>fqkline</c> daily history feed). No other provider is tried.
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

        // Tencent's public batch quote endpoint is the only quote source.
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

    /// <summary>
    /// Loads daily OHLC history for one quote-feed symbol (HK, US or mainland China)
    /// from Tencent's <c>fqkline</c> endpoint only. Returns an empty list when Tencent
    /// yields nothing. The returned list is in ascending date order.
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

        // The source gets a bounded slice of the caller's overall budget so a
        // black-holed endpoint cannot consume the whole request.
        var best = await TryHistorySourceAsync(
            "Tencent",
            token => FetchTencentDailyHistoryAsync(symbol, tradingDays, token),
            errors,
            cancellationToken);
        if (best.Count > 0) return best;
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "Daily-history request failed (" + string.Join("; ", errors) + ").");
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
