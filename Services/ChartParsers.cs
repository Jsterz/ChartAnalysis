using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Pure parsers for the chart view's market-data payloads: Eastmoney kline/quote JSON,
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
    /// Returns true only when <paramref name="bars"/> is a real candle series: at least two
    /// bars, every bar has finite OHLC values with a valid high/low/open/close ordering, and
    /// at least one bar has a non-zero high-low range (a series of single-price points is not
    /// a candle series).
    /// </summary>
    internal static bool HasCandleRange(IReadOnlyList<PriceBar> bars)
    {
        if (bars is null || bars.Count < 2) return false;

        var hasRange = false;
        foreach (var bar in bars)
        {
            if (!double.IsFinite(bar.Open)
                || !double.IsFinite(bar.High)
                || !double.IsFinite(bar.Low)
                || !double.IsFinite(bar.Close)
                || bar.High < bar.Low
                || bar.Low > bar.Open
                || bar.Low > bar.Close
                || bar.High < bar.Open
                || bar.High < bar.Close)
            {
                return false;
            }

            if (bar.High > bar.Low) hasRange = true;
        }

        return hasRange;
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

    /// <summary>
    /// Parses a keyless Yahoo Finance chart response (<c>chart.result[0].timestamp</c> plus
    /// <c>indicators.quote[0]</c> open/high/low/close/volume) into ascending exchange-local
    /// bars using <c>meta.gmtoffset</c> (seconds, default 0). Daily bars are stamped at
    /// midnight; intraday bars keep the exchange-local minute. Entries with missing/null
    /// OHLC, non-positive open/close or high below low are skipped; null volume becomes 0.
    /// Duplicate timestamps keep the last row. Returns null when malformed or no valid rows.
    /// </summary>
    public static IReadOnlyList<PriceBar>? ParseYahooChart(string json, bool daily)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "chart", out var chart)
                || chart.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(chart, "result", out var result)
                || result.ValueKind != JsonValueKind.Array
                || result.GetArrayLength() == 0)
            {
                return null;
            }

            var first = result[0];
            if (first.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(first, "timestamp", out var timestamps)
                || timestamps.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var offsetSeconds = 0.0;
            if (TryGetPropertyIgnoreCase(first, "meta", out var meta)
                && meta.ValueKind == JsonValueKind.Object
                && TryGetPropertyIgnoreCase(meta, "gmtoffset", out var offsetElement)
                && TryReadDouble(offsetElement, out var parsedOffset)
                && double.IsFinite(parsedOffset))
            {
                offsetSeconds = parsedOffset;
            }

            if (!TryGetPropertyIgnoreCase(first, "indicators", out var indicators)
                || indicators.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(indicators, "quote", out var quotes)
                || quotes.ValueKind != JsonValueKind.Array
                || quotes.GetArrayLength() == 0
                || quotes[0].ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var quote = quotes[0];
            if (!TryGetPropertyIgnoreCase(quote, "open", out var opens)
                || opens.ValueKind != JsonValueKind.Array
                || !TryGetPropertyIgnoreCase(quote, "high", out var highs)
                || highs.ValueKind != JsonValueKind.Array
                || !TryGetPropertyIgnoreCase(quote, "low", out var lows)
                || lows.ValueKind != JsonValueKind.Array
                || !TryGetPropertyIgnoreCase(quote, "close", out var closes)
                || closes.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var hasVolumes = TryGetPropertyIgnoreCase(quote, "volume", out var volumes)
                && volumes.ValueKind == JsonValueKind.Array;

            var byTime = new Dictionary<DateTime, PriceBar>();
            var count = timestamps.GetArrayLength();
            for (var i = 0; i < count; i++)
            {
                if (!TryReadArrayDouble(timestamps, i, out var timestamp)
                    || !double.IsFinite(timestamp))
                {
                    continue;
                }

                if (!TryReadArrayDouble(opens, i, out var open)
                    || !TryReadArrayDouble(highs, i, out var high)
                    || !TryReadArrayDouble(lows, i, out var low)
                    || !TryReadArrayDouble(closes, i, out var close))
                {
                    continue;
                }

                if (!double.IsFinite(open) || !double.IsFinite(high)
                    || !double.IsFinite(low) || !double.IsFinite(close)
                    || open <= 0 || close <= 0 || high < low)
                {
                    continue;
                }

                var volume = 0.0;
                if (hasVolumes && i < volumes.GetArrayLength())
                {
                    var volumeElement = volumes[i];
                    if (volumeElement.ValueKind != JsonValueKind.Null
                        && volumeElement.ValueKind != JsonValueKind.Undefined)
                    {
                        if (!TryReadDouble(volumeElement, out volume) || !double.IsFinite(volume))
                        {
                            continue;
                        }
                    }
                }

                if (timestamp < MinUnixSeconds || timestamp > MaxUnixSeconds) continue;

                DateTime local;
                try
                {
                    var utc = DateTimeOffset.FromUnixTimeSeconds((long)timestamp).UtcDateTime
                        .AddSeconds(offsetSeconds);
                    local = DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
                }
                catch (ArgumentOutOfRangeException)
                {
                    continue;
                }

                if (daily)
                {
                    local = DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified);
                }
                else
                {
                    local = new DateTime(
                        local.Year, local.Month, local.Day, local.Hour, local.Minute, 0,
                        DateTimeKind.Unspecified);
                }

                byTime[local] = new PriceBar(local, open, high, low, close, volume);
            }

            if (byTime.Count == 0) return null;

            return byTime.Values.OrderBy(bar => bar.Time).ToList();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Parses a Stooq daily CSV response (<c>Date,Open,High,Low,Close,Volume</c>) into
    /// ascending bars stamped at midnight with invariant culture. The header row is skipped,
    /// missing volume defaults to 0, and invalid rows are skipped. Returns null when no valid
    /// rows exist.
    /// </summary>
    public static IReadOnlyList<PriceBar>? ParseStooqDaily(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return null;

        try
        {
            var lines = csv.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var bars = new List<PriceBar>();
            var skippedHeader = false;
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;

                if (!skippedHeader)
                {
                    skippedHeader = true;
                    continue;
                }

                var fields = line.Split(',');
                if (fields.Length < 5) continue;

                if (!DateTime.TryParseExact(
                        fields[0].Trim(),
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var date)
                    && !DateTime.TryParse(
                        fields[0].Trim(),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out date))
                {
                    continue;
                }

                if (!TryParsePositive(fields[1], out var open)
                    || !TryParsePositive(fields[2], out var high)
                    || !TryParsePositive(fields[3], out var low)
                    || !TryParsePositive(fields[4], out var close)
                    || high < low)
                {
                    continue;
                }

                var volume = 0.0;
                if (fields.Length > 5 && !string.IsNullOrWhiteSpace(fields[5]))
                {
                    if (!TryParseFinite(fields[5], out volume)) continue;
                }

                bars.Add(new PriceBar(
                    DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified),
                    open,
                    high,
                    low,
                    close,
                    volume));
            }

            if (bars.Count == 0) return null;

            return bars.OrderBy(bar => bar.Time).ToList();
        }
        catch
        {
            return null;
        }
    }

    private static bool TryReadArrayDouble(JsonElement array, int index, out double value)
    {
        value = 0;
        if (array.ValueKind != JsonValueKind.Array || index < 0 || index >= array.GetArrayLength())
        {
            return false;
        }

        var element = array[index];
        if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
        {
            return false;
        }

        return TryReadDouble(element, out value);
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
