using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Pure parsers for the chart view's market-data payloads: Yahoo Finance chart JSON,
/// Tencent kline JSON and Tencent quote lines. All parsers are defensive: malformed
/// input yields a null result or an empty list instead of throwing.
/// </summary>
public static class ChartParsers
{
    private const long MinUnixSeconds = -62135596800; // 0001-01-01T00:00:00Z
    private const long MaxUnixSeconds = 253402300799; // 9999-12-31T23:59:59Z

    private static readonly Regex TencentQuoteLine =
        new(@"v_(?<symbol>[A-Za-z0-9._]+)=""(?<data>[^""]*)""", RegexOptions.Compiled);

    private static readonly string[] TencentTimeFormats =
    {
        "yyyy-MM-dd",
        "yyyyMMddHHmm",
        "yyyyMMdd",
    };

    private static readonly string[] TencentQuoteTimeFormats =
    {
        "yyyyMMddHHmmss",
        "yyyy/MM/dd HH:mm:ss",
    };

    /// <summary>
    /// Parses a Yahoo Finance v8 chart response into a <see cref="ChartSeries"/>.
    /// Returns null when the JSON is invalid, has no chart result, or yields no bars.
    /// </summary>
    public static ChartSeries? ParseYahooChart(
        string json,
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        DateTime fetchedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "chart", out var chart)
                || !TryGetPropertyIgnoreCase(chart, "result", out var results)
                || results.ValueKind != JsonValueKind.Array
                || results.GetArrayLength() == 0)
            {
                return null;
            }

            var result = results[0];
            if (result.ValueKind != JsonValueKind.Object) return null;

            var offsetSeconds = 0d;
            double? previousClose = null;
            if (TryGetPropertyIgnoreCase(result, "meta", out var meta)
                && meta.ValueKind == JsonValueKind.Object)
            {
                var offset = TryGetDouble(meta, "gmtoffset");
                if (offset is { } parsedOffset
                    && double.IsFinite(parsedOffset)
                    && Math.Abs(parsedOffset) <= 14 * 3600)
                {
                    offsetSeconds = parsedOffset;
                }

                previousClose = TryGetDouble(meta, "chartPreviousClose")
                    ?? TryGetDouble(meta, "previousClose");
                if (previousClose is { } parsedPrevious && !double.IsFinite(parsedPrevious))
                {
                    previousClose = null;
                }
            }

            if (!TryGetPropertyIgnoreCase(result, "timestamp", out var timestamps)
                || timestamps.ValueKind != JsonValueKind.Array
                || !TryGetPropertyIgnoreCase(result, "indicators", out var indicators)
                || !TryGetPropertyIgnoreCase(indicators, "quote", out var quoteArray)
                || quoteArray.ValueKind != JsonValueKind.Array
                || quoteArray.GetArrayLength() == 0)
            {
                return null;
            }

            var quote = quoteArray[0];
            ReadSeries(quote, "open", out var opens);
            ReadSeries(quote, "high", out var highs);
            ReadSeries(quote, "low", out var lows);
            ReadSeries(quote, "close", out var closes);
            ReadSeries(quote, "volume", out var volumes);

            var bars = new List<PriceBar>();
            var index = 0;
            foreach (var timestamp in timestamps.EnumerateArray())
            {
                var i = index++;
                if (!TryReadDouble(timestamp, out var unixValue)
                    || !double.IsFinite(unixValue)
                    || unixValue <= 0
                    || unixValue > MaxUnixSeconds)
                {
                    continue;
                }

                var unix = (long)unixValue;
                if (unix < MinUnixSeconds) continue;
                if (i >= closes.Count || closes[i] is not { } close) continue;
                if (!double.IsFinite(close)) continue;

                var utc = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
                var offsetTicks = (long)Math.Round(offsetSeconds * TimeSpan.TicksPerSecond);
                var adjustedTicks = utc.Ticks + offsetTicks;
                if (adjustedTicks < DateTime.MinValue.Ticks || adjustedTicks > DateTime.MaxValue.Ticks)
                {
                    continue;
                }

                var time = new DateTime(adjustedTicks, DateTimeKind.Unspecified);
                var open = AtOrFallback(opens, i, close);
                var high = AtOrFallback(highs, i, close);
                var low = AtOrFallback(lows, i, close);
                var volume = AtOrFallback(volumes, i, 0d);
                bars.Add(new PriceBar(time, open, high, low, close, volume));
            }

            if (bars.Count == 0) return null;

            var ordered = bars.OrderBy(bar => bar.Time).ToList();
            return new ChartSeries(
                symbol.Key,
                symbol.DisplayName,
                timeframe,
                ordered,
                "Yahoo Finance",
                fetchedAtUtc,
                ChartTimeframes.IsIntraday(timeframe),
                ChartTimeframes.BarMinutes(timeframe),
                previousClose);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Parses a Tencent kline JSON response (<c>data[symbol][periodKey]</c>, falling back
    /// to <c>qfq{periodKey}</c>) into ascending bars. Malformed JSON yields an empty list.
    /// </summary>
    public static IReadOnlyList<PriceBar> ParseTencentKline(
        string json,
        string tencentSymbol,
        string periodKey)
    {
        if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(tencentSymbol))
        {
            return Array.Empty<PriceBar>();
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "data", out var data)
                || !TryGetPropertyIgnoreCase(data, tencentSymbol.Trim(), out var stock)
                || stock.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<PriceBar>();
            }

            var key = string.IsNullOrWhiteSpace(periodKey) ? "day" : periodKey.Trim();
            var candidates = key == "day"
                ? new[] { key, "qfq" + key, "day" }
                : new[] { key, "qfq" + key };
            JsonElement series = default;
            var found = false;
            foreach (var candidate in candidates)
            {
                if (TryGetPropertyIgnoreCase(stock, candidate, out var value)
                    && value.ValueKind == JsonValueKind.Array)
                {
                    series = value;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return Array.Empty<PriceBar>();
            }

            var bars = new List<PriceBar>(series.GetArrayLength());
            foreach (var row in series.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 6)
                {
                    continue;
                }

                if (row[0].ValueKind != JsonValueKind.String
                    || !TryParseTencentTime(row[0].GetString(), out var time))
                {
                    continue;
                }

                // Row layout: [time, open, close, high, low, volume, ...].
                if (!TryReadDouble(row[1], out var open) || !double.IsFinite(open)
                    || !TryReadDouble(row[2], out var close) || !double.IsFinite(close)
                    || !TryReadDouble(row[3], out var high) || !double.IsFinite(high)
                    || !TryReadDouble(row[4], out var low) || !double.IsFinite(low)
                    || !TryReadDouble(row[5], out var volume) || !double.IsFinite(volume))
                {
                    continue;
                }

                bars.Add(new PriceBar(time, open, high, low, close, volume));
            }

            return bars.OrderBy(bar => bar.Time).ToList();
        }
        catch
        {
            return Array.Empty<PriceBar>();
        }
    }

    /// <summary>
    /// Parses one Tencent quote line (<c>v_symbol="field0~field1~..."</c>) into a
    /// <see cref="ChartQuote"/>. Returns null when no valid price is present.
    /// </summary>
    public static ChartQuote? ParseTencentQuote(string text, string quoteSymbol)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var wanted = (quoteSymbol ?? string.Empty).Trim();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = TencentQuoteLine.Match(line);
            if (!match.Success) continue;

            if (wanted.Length > 0
                && !string.Equals(
                    match.Groups["symbol"].Value,
                    wanted,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fields = match.Groups["data"].Value.Split('~');
            if (fields.Length < 31) continue;
            if (!TryParsePositive(fields[3], out var price)) continue;

            double? previousClose = TryParsePositive(fields[4], out var previous) ? previous : null;

            DateTime? time = null;
            if (DateTime.TryParseExact(
                    fields[30].Trim(),
                    TencentQuoteTimeFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var parsedTime))
            {
                time = parsedTime;
            }

            return new ChartQuote(price, previousClose, time, "Tencent");
        }

        return null;
    }

    private static bool TryParseTencentTime(string? token, out DateTime time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(token)) return false;

        return DateTime.TryParseExact(
            token.Trim(),
            TencentTimeFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out time);
    }

    private static bool TryParsePositive(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        return double.TryParse(
                   text.Trim(),
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out value)
               && double.IsFinite(value)
               && value > 0;
    }

    private static void ReadSeries(JsonElement quote, string name, out List<double?> values)
    {
        values = new List<double?>();
        if (!TryGetPropertyIgnoreCase(quote, name, out var array)
            || array.ValueKind != JsonValueKind.Array)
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
