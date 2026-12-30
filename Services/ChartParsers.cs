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

    private static readonly string[] EastmoneyTimeFormats =
    {
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd",
    };

    private static readonly TimeSpan ChinaStandardTimeOffset = TimeSpan.FromHours(8);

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
    /// Parses a Tencent multi-day minute response (<c>data[symbol].data[]</c> with a
    /// <c>date</c> and <c>HHmm price cumVolume cumAmount</c> rows) into real-time
    /// <paramref name="barMinutes"/> OHLCV bars in exchange local time. Each bucket opens at
    /// its first price, tracks the high/low across the bucket and closes at the last price;
    /// volume is the sum of the per-minute cumulative-volume deltas (reset per day).
    /// Malformed JSON yields an empty list.
    /// </summary>
    public static IReadOnlyList<PriceBar> ParseTencentMinuteBars(
        string json,
        string tencentSymbol,
        int barMinutes = 5)
    {
        if (string.IsNullOrWhiteSpace(json)
            || string.IsNullOrWhiteSpace(tencentSymbol)
            || barMinutes < 1)
        {
            return Array.Empty<PriceBar>();
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "data", out var data)
                || data.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(data, tencentSymbol.Trim(), out var stock)
                || stock.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(stock, "data", out var days)
                || days.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<PriceBar>();
            }

            var bars = new List<PriceBar>();
            foreach (var day in days.EnumerateArray())
            {
                if (day.ValueKind != JsonValueKind.Object
                    || !TryGetPropertyIgnoreCase(day, "date", out var dateElement)
                    || dateElement.ValueKind != JsonValueKind.String
                    || !TryGetPropertyIgnoreCase(day, "data", out var rows)
                    || rows.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var dateText = (dateElement.GetString() ?? string.Empty).Trim();
                if (!DateTime.TryParseExact(
                        dateText,
                        "yyyyMMdd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var date))
                {
                    continue;
                }

                var bucketStart = DateTime.MinValue;
                double open = 0, high = 0, low = 0, close = 0, volume = 0;
                var hasBucket = false;
                double? previousCumulativeVolume = null;

                foreach (var row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.String) continue;

                    var fields = (row.GetString() ?? string.Empty)
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length < 3) continue;

                    if (!DateTime.TryParseExact(
                            dateText + fields[0].Trim(),
                            "yyyyMMddHHmm",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None,
                            out var minute))
                    {
                        continue;
                    }

                    // Row layout: time, price, cumulative volume, cumulative amount.
                    if (!TryParsePositive(fields[1], out var price)) continue;
                    if (!TryParseFinite(fields[2], out var cumulativeVolume)) continue;

                    var minuteVolume = previousCumulativeVolume is { } previous
                        ? Math.Max(0, cumulativeVolume - previous)
                        : Math.Max(0, cumulativeVolume);
                    previousCumulativeVolume = cumulativeVolume;

                    var minuteOfDay = (minute.Hour * 60) + minute.Minute;
                    var bucket = date.AddMinutes((minuteOfDay / barMinutes) * barMinutes);

                    if (!hasBucket || bucket != bucketStart)
                    {
                        if (hasBucket)
                        {
                            bars.Add(new PriceBar(bucketStart, open, high, low, close, volume));
                        }

                        bucketStart = bucket;
                        open = high = low = close = price;
                        volume = minuteVolume;
                        hasBucket = true;
                    }
                    else
                    {
                        high = Math.Max(high, price);
                        low = Math.Min(low, price);
                        close = price;
                        volume += minuteVolume;
                    }
                }

                if (hasBucket)
                {
                    bars.Add(new PriceBar(bucketStart, open, high, low, close, volume));
                }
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

    /// <summary>
    /// Parses an Eastmoney kline response (<c>data.klines</c> strings of
    /// <c>date,open,close,high,low,volume,amount,amplitude</c>) into ascending bars.
    /// Returns null when the JSON is invalid, has no valid bars, or the symbol is null.
    /// </summary>
    public static ChartSeries? ParseEastmoneyKline(
        string json,
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        DateTime fetchedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(json) || symbol is null) return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "data", out var data)
                || data.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(data, "klines", out var klines)
                || klines.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            double? previousClose = null;
            if (TryGetPropertyIgnoreCase(data, "preKPrice", out var preKPrice)
                && TryReadDouble(preKPrice, out var parsedPrevious)
                && double.IsFinite(parsedPrevious)
                && parsedPrevious > 0)
            {
                previousClose = parsedPrevious;
            }

            var bars = new List<PriceBar>(klines.GetArrayLength());
            foreach (var row in klines.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.String) continue;

                var fields = (row.GetString() ?? string.Empty).Split(',');
                if (fields.Length < 6) continue;

                if (!DateTime.TryParseExact(
                        fields[0].Trim(),
                        EastmoneyTimeFormats,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var time))
                {
                    continue;
                }

                // Fields: date, open, close, high, low, volume, amount, amplitude.
                if (!TryParsePositive(fields[1], out var open)
                    || !TryParsePositive(fields[2], out var close)
                    || !TryParsePositive(fields[3], out var high)
                    || !TryParsePositive(fields[4], out var low))
                {
                    continue;
                }

                if (!TryParseFinite(fields[5], out var volume)) continue;

                bars.Add(new PriceBar(
                    DateTime.SpecifyKind(time, DateTimeKind.Unspecified),
                    open,
                    high,
                    low,
                    close,
                    volume));
            }

            if (bars.Count == 0) return null;

            var ordered = bars.OrderBy(bar => bar.Time).ToList();
            return new ChartSeries(
                symbol.Key,
                symbol.DisplayName,
                timeframe,
                ordered,
                "Eastmoney",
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
    /// Parses an Eastmoney quote response (<c>data.f43</c> price, optional <c>f60</c>
    /// previous close and <c>f86</c> Unix-seconds time) into a <see cref="ChartQuote"/>.
    /// Returns null when the data object or a valid price is missing.
    /// </summary>
    public static ChartQuote? ParseEastmoneyQuote(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "data", out var data)
                || data.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(data, "f43", out var priceElement)
                || !TryReadDouble(priceElement, out var price)
                || !double.IsFinite(price)
                || price <= 0)
            {
                return null;
            }

            double? previousClose = null;
            if (TryGetPropertyIgnoreCase(data, "f60", out var previousElement)
                && TryReadDouble(previousElement, out var previous)
                && double.IsFinite(previous)
                && previous > 0)
            {
                previousClose = previous;
            }

            DateTime? time = null;
            if (TryGetPropertyIgnoreCase(data, "f86", out var timeElement)
                && TryReadDouble(timeElement, out var unixValue)
                && double.IsFinite(unixValue)
                && unixValue > 0
                && unixValue >= MinUnixSeconds
                && unixValue <= MaxUnixSeconds - (long)ChinaStandardTimeOffset.TotalSeconds)
            {
                try
                {
                    var unix = (long)unixValue;
                    time = DateTimeOffset.FromUnixTimeSeconds(unix)
                        .ToOffset(ChinaStandardTimeOffset)
                        .DateTime;
                }
                catch (ArgumentOutOfRangeException)
                {
                    time = null;
                }
            }

            return new ChartQuote(price, previousClose, time, "Eastmoney");
        }
        catch
        {
            return null;
        }
    }

    private static bool TryParseFinite(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        return double.TryParse(
                   text.Trim(),
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out value)
               && double.IsFinite(value);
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
