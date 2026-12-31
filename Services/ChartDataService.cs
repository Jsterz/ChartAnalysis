using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Fetches multi-source chart series (Eastmoney, Tencent) and live Eastmoney/Tencent
/// quotes for the chart view, and merges live quotes into an existing series.
/// </summary>
public sealed class ChartDataService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(5);
    // The first-ranked source gets one retry with a shorter timeout so the worst case
    // (5 s + 0.25 s + 4 s + 5 s = 14.25 s) stays inside ChartView's 20 s request CTS.
    private static readonly TimeSpan RetryAttemptTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);
    private static readonly ConcurrentDictionary<string, StickySourceState> StickySources =
        new(StringComparer.Ordinal);

    internal readonly record struct StickySourceState(string Source, int ConsecutiveFailures);

    internal static void ResetStickySources() => StickySources.Clear();

    internal static IReadOnlyList<string> BuildSourceOrder(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        string? stickySource)
    {
        var baseOrder = new[] { "Eastmoney", "Tencent" };
        var filtered = new List<string>(baseOrder.Length);
        foreach (var source in baseOrder)
        {
            if (IsSourceAvailable(symbol, source, timeframe)) filtered.Add(source);
        }

        if (stickySource is "Eastmoney" or "Tencent")
        {
            var index = filtered.IndexOf(stickySource);
            if (index > 0)
            {
                filtered.RemoveAt(index);
                filtered.Insert(0, stickySource);
            }
        }

        return filtered;
    }

    private static bool IsSourceAvailable(ChartSymbol symbol, string source, ChartTimeframe timeframe) => source switch
    {
        "Eastmoney" => !string.IsNullOrWhiteSpace(symbol.EastmoneySymbol)
            && timeframe is ChartTimeframe.OneMinute or ChartTimeframe.OneDay or ChartTimeframe.FiveDays or ChartTimeframe.OneMonth,
        "Tencent" => !string.IsNullOrWhiteSpace(symbol.TencentSymbol),
        _ => false,
    };

    internal static string? NextStickySource(
        string? currentSource,
        int consecutiveFailures,
        string? succeededSource)
    {
        var succeededIsStickyCapable = succeededSource is "Eastmoney" or "Tencent";
        var currentIsBlank = string.IsNullOrWhiteSpace(currentSource);
        if (succeededIsStickyCapable
            && (currentIsBlank
                || succeededSource == currentSource
                || consecutiveFailures >= 2))
        {
            return succeededSource;
        }

        return currentSource;
    }

    internal static int NextFailureCount(string? currentSource, int failures, string attemptedSource) =>
        attemptedSource == currentSource ? failures + 1 : failures;

    /// <summary>
    /// Only the first-ranked candidate from <see cref="BuildSourceOrder"/> is retried once
    /// after a failed attempt; every other candidate gets a single attempt.
    /// </summary>
    internal static bool ShouldRetryCandidate(int candidateIndex) => candidateIndex == 0;

    /// <summary>
    /// Decides whether <paramref name="quote"/> can be merged into <paramref name="series"/>.
    /// Intraday series (<see cref="ChartTimeframe.OneMinute"/>,
    /// <see cref="ChartTimeframe.OneDay"/>, <see cref="ChartTimeframe.FiveDays"/> and the
    /// hourly <see cref="ChartTimeframe.OneMonth"/>) require the quote source to match the
    /// series source; non-intraday series (daily or coarser timeframes) accept a quote from
    /// any source because the quote only refreshes the latest bar's price.
    /// </summary>
    internal static bool CanApplyLiveQuote(ChartSeries series, ChartQuote quote) =>
        !series.IsIntraday
        || string.Equals(series.Source, quote.Source, StringComparison.OrdinalIgnoreCase);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ChartAnalysis/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://finance.qq.com/");
        return client;
    }

    /// <summary>
    /// Loads a chart series for the requested symbol and timeframe. Candidates come from
    /// <see cref="BuildSourceOrder"/>, which returns Eastmoney and/or Tencent (Eastmoney
    /// first, filtered by availability). A process-wide sticky source per symbol and
    /// timeframe is tried first: Eastmoney/Tencent successes become sticky, and a sticky
    /// source is only replaced by the other Eastmoney/Tencent source after at least two
    /// consecutive failures. The first-ranked
    /// candidate is retried once (after a short delay, with a capped 4 s timeout) when its
    /// first attempt fails, before falling back to the remaining candidates; the retry is
    /// counted as a single failure if it also fails, and a retry success behaves exactly
    /// like a normal success of that source. Returns null when the symbol key is blank or
    /// every eligible source fails or yields fewer than two bars (the sticky state is left
    /// unchanged in that case).
    /// </summary>
    public async Task<ChartSeries?> GetSeriesAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;
        if (timeframe == ChartTimeframe.OneMinute) return await GetOneMinuteSeriesAsync(symbol, cancellationToken);

        var key = symbol.Key + "|" + timeframe;
        StickySourceState? sticky = StickySources.TryGetValue(key, out var existing) ? existing : null;
        var currentSource = sticky?.Source;
        var failures = sticky?.ConsecutiveFailures ?? 0;

        var candidates = BuildSourceOrder(symbol, timeframe, currentSource);
        for (var candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
        {
            var sourceName = candidates[candidateIndex];
            var series = await FetchSeriesBySourceAsync(
                sourceName, symbol, timeframe, cancellationToken);
            if (series is null && ShouldRetryCandidate(candidateIndex))
            {
                await Task.Delay(RetryDelay, cancellationToken);
                series = await FetchSeriesBySourceAsync(
                    sourceName,
                    symbol,
                    timeframe,
                    cancellationToken,
                    RetryAttemptTimeout);
            }

            if (series is null)
            {
                failures = NextFailureCount(currentSource, failures, sourceName);
                continue;
            }

            var nextSource = NextStickySource(currentSource, failures, sourceName);
            var swapped = !string.Equals(nextSource, currentSource, StringComparison.Ordinal);
            var succeededSticky = string.Equals(sourceName, currentSource, StringComparison.Ordinal);
            var nextFailures = swapped || succeededSticky ? 0 : failures;
            if (!string.IsNullOrWhiteSpace(nextSource))
            {
                StickySources[key] = new StickySourceState(nextSource, nextFailures);
            }

            return series;
        }

        return null;
    }

    internal static ChartSourceBars? ToSourceBars(ChartSeries? series) =>
        series is null ? null : new ChartSourceBars(series.Source, series.Bars, false, series.PreviousClose);

    private async Task<ChartSeries?> GetOneMinuteSeriesAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken)
    {
        var key = symbol.Key + "|" + ChartTimeframe.OneMinute;
        StickySourceState? sticky = StickySources.TryGetValue(key, out var existing) ? existing : null;
        var currentSource = sticky?.Source;
        var failures = sticky?.ConsecutiveFailures ?? 0;

        Task<ChartSourceBars?> eastmoneyTask = string.IsNullOrWhiteSpace(symbol.EastmoneySymbol)
            ? Task.FromResult<ChartSourceBars?>(null)
            : FetchEastmoneyOneMinuteAsync(symbol, cancellationToken);
        Task<ChartSourceBars?> tencentTask = string.IsNullOrWhiteSpace(symbol.TencentSymbol)
            ? Task.FromResult<ChartSourceBars?>(null)
            : FetchTencentOneMinuteAsync(symbol, cancellationToken);
        ChartFreeSourceService? yahooService = string.IsNullOrWhiteSpace(symbol.YahooSymbol)
            ? null
            : new ChartFreeSourceService();
        Task<ChartSourceBars?> yahooTask = yahooService is null
            ? Task.FromResult<ChartSourceBars?>(null)
            : FetchYahooOneMinuteAsync(yahooService, symbol, cancellationToken);

        var results = await Task.WhenAll(eastmoneyTask, tencentTask, yahooTask);
        var sources = new ChartSourceBars?[] { results[0], results[1], results[2] };
        var primary = ChartOneMinuteMerger.SelectPrimary(sources);
        if (primary is null) return null;

        var donors = new List<ChartSourceBars?>();
        for (var i = 0; i < sources.Length; i++)
        {
            if (sources[i] is not null && !ReferenceEquals(sources[i], primary)) donors.Add(sources[i]);
        }

        var merged = ChartOneMinuteMerger.Merge(primary, donors, ChartOneMinuteMerger.MaxOneMinuteBars);

        if (currentSource is "Eastmoney" or "Tencent")
        {
            var currentResult = currentSource == "Eastmoney" ? sources[0] : sources[1];
            if (currentResult is null)
            {
                failures = NextFailureCount(currentSource, failures, currentSource);
            }
        }

        var nextSource = NextStickySource(currentSource, failures, primary.Source);
        var swapped = !string.Equals(nextSource, currentSource, StringComparison.Ordinal);
        var succeededSticky = string.Equals(primary.Source, currentSource, StringComparison.Ordinal);
        var nextFailures = swapped || succeededSticky ? 0 : failures;
        if (!string.IsNullOrWhiteSpace(nextSource))
        {
            StickySources[key] = new StickySourceState(nextSource, nextFailures);
        }

        return new ChartSeries(
            symbol.Key,
            symbol.DisplayName,
            ChartTimeframe.OneMinute,
            merged.Bars,
            merged.Source,
            DateTime.UtcNow,
            isIntraday: true,
            barMinutes: 1,
            previousClose: merged.PreviousClose);
    }

    private static async Task<ChartSourceBars?> FetchEastmoneyOneMinuteAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken)
    {
        var series = await TrySourceAsync(
            token => FetchEastmoneySeriesAsync(symbol, ChartTimeframe.OneMinute, token),
            cancellationToken);
        return ToSourceBars(NormalizeSeriesToTimeframe(series, ChartTimeframe.OneMinute));
    }

    private static async Task<ChartSourceBars?> FetchTencentOneMinuteAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken)
    {
        var klineSeries = await TrySourceAsync(
            token => FetchTencentSeriesAsync(symbol, ChartTimeframe.OneMinute, token),
            cancellationToken);
        var mkline = ToSourceBars(NormalizeSeriesToTimeframe(klineSeries, ChartTimeframe.OneMinute));

        ChartSourceBars? minute = null;
        try
        {
            using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            sourceCts.CancelAfter(SourceTimeout);
            using var response = await Http.GetAsync(
                BuildTencentMinuteUrl(symbol),
                HttpCompletionOption.ResponseHeadersRead,
                sourceCts.Token);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(sourceCts.Token);
            var bars = ChartParsers.ParseTencentMinuteBars(json, symbol.TencentSymbol, 1);
            if (bars.Count >= 1) minute = new ChartSourceBars("Tencent", bars, false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            minute = null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            minute = null;
        }

        var useMklinePrimary = mkline is { Bars.Count: > 0 };
        var primary = useMklinePrimary ? mkline : minute;
        if (primary is null) return null;
        var donor = useMklinePrimary ? minute : mkline;
        var combined = donor is null
            ? primary
            : ChartOneMinuteMerger.Merge(
                primary,
                new ChartSourceBars?[] { donor },
                ChartOneMinuteMerger.MaxOneMinuteBars);
        return combined.Bars.Count >= 2 ? combined : null;
    }

    private static async Task<ChartSourceBars?> FetchYahooOneMinuteAsync(
        ChartFreeSourceService service,
        ChartSymbol symbol,
        CancellationToken cancellationToken)
    {
        using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sourceCts.CancelAfter(SourceTimeout);
        try
        {
            return await service.GetYahooOneMinuteAsync(symbol, sourceCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Normalizes a fetched series to the requested timeframe's bar granularity: returns null
    /// for a null series, leaves daily/coarser requests unchanged, rejects series whose bars
    /// are coarser than the requested intraday granularity, and aggregates finer intraday bars.
    /// </summary>
    internal static ChartSeries? NormalizeSeriesToTimeframe(ChartSeries? series, ChartTimeframe timeframe)
    {
        if (series is null) return null;
        var targetMinutes = ChartTimeframes.BarMinutes(timeframe);
        if (targetMinutes <= 0) return series;

        var normalized = ChartBarAggregator.NormalizeToBarMinutes(series.Bars, targetMinutes);
        if (normalized is null) return null;
        if (timeframe == ChartTimeframe.OneMinute && !ChartParsers.HasCandleRange(normalized))
        {
            return null;
        }

        if (ReferenceEquals(normalized, series.Bars)) return series;
        return series.WithBars(normalized, series.PreviousClose);
    }

    /// <summary>
    /// Decides whether <paramref name="known"/> can be refreshed incrementally from its own
    /// source. Returns false when a full refresh is forced, when there is no known series,
    /// when its symbol key or timeframe differs from the request, when it has fewer than two
    /// bars, or when its source is blank or not available for the symbol and timeframe;
    /// otherwise returns true.
    /// </summary>
    internal static bool CanUpdateIncrementally(
        ChartSeries? known,
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        bool forceFullRefresh)
    {
        if (forceFullRefresh) return false;
        if (known is null) return false;
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return false;
        if (!string.Equals(known.Symbol, symbol.Key, StringComparison.Ordinal)) return false;
        if (known.Timeframe != timeframe) return false;
        if (known.Bars.Count < 2) return false;
        if (string.IsNullOrWhiteSpace(known.Source)) return false;

        return IsSourceAvailable(symbol, known.Source, timeframe);
    }

    /// <summary>
    /// Refreshes a series incrementally when possible: when <see cref="CanUpdateIncrementally"/>
    /// is true, the known source is asked for a delta (retried once after
    /// <see cref="RetryDelay"/> with <see cref="RetryAttemptTimeout"/> on the first failure),
    /// and a successful delta is merged into <paramref name="known"/> via
    /// <see cref="ChartSeriesDelta.Merge"/>, keeping the known source and previous close
    /// without mutating <paramref name="known"/>, and updating the sticky source state with the
    /// same success rules as <see cref="GetSeriesAsync"/>. Otherwise, or when the delta fetch
    /// fails, falls back to a full <see cref="GetSeriesAsync"/> failover.
    /// </summary>
    public async Task<ChartSeries?> GetSeriesUpdateAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        ChartSeries? known,
        bool forceFullRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!CanUpdateIncrementally(known, symbol, timeframe, forceFullRefresh))
        {
            return await GetSeriesAsync(symbol, timeframe, cancellationToken);
        }

        var key = symbol.Key + "|" + timeframe;
        StickySourceState? sticky = StickySources.TryGetValue(key, out var existing) ? existing : null;
        var currentSource = sticky?.Source;
        var failures = sticky?.ConsecutiveFailures ?? 0;

        var sourceName = known!.Source;
        var delta = await FetchSeriesBySourceAsync(
            sourceName,
            symbol,
            timeframe,
            cancellationToken,
            known: known);
        if (delta is null)
        {
            failures = NextFailureCount(currentSource, failures, sourceName);
            await Task.Delay(RetryDelay, cancellationToken);
            delta = await FetchSeriesBySourceAsync(
                sourceName,
                symbol,
                timeframe,
                cancellationToken,
                RetryAttemptTimeout,
                known);
        }

        if (delta is null)
        {
            // Count both failed delta attempts against the sticky source so the fallback
            // full refresh rotates away from a failing sticky source without delay.
            failures = NextFailureCount(currentSource, failures, sourceName);
            if (!string.IsNullOrWhiteSpace(currentSource))
            {
                StickySources[key] = new StickySourceState(currentSource, failures);
            }

            return await GetSeriesAsync(symbol, timeframe, cancellationToken);
        }

        var merged = ChartSeriesDelta.Merge(known, delta);
        var nextSource = NextStickySource(currentSource, failures, sourceName);
        var swapped = !string.Equals(nextSource, currentSource, StringComparison.Ordinal);
        var succeededSticky = string.Equals(sourceName, currentSource, StringComparison.Ordinal);
        var nextFailures = swapped || succeededSticky ? 0 : failures;
        if (!string.IsNullOrWhiteSpace(nextSource))
        {
            StickySources[key] = new StickySourceState(nextSource, nextFailures);
        }

        return merged;
    }

    private static Task<ChartSeries?> FetchSeriesBySourceAsync(
        string sourceName,
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null,
        ChartSeries? known = null) => sourceName switch
    {
        "Eastmoney" => TrySourceAsync(
            token => FetchEastmoneySeriesAsync(symbol, timeframe, token, known), cancellationToken, timeout),
        "Tencent" => TrySourceAsync(
            token => FetchTencentSeriesAsync(symbol, timeframe, token, known), cancellationToken, timeout),
        _ => Task.FromResult<ChartSeries?>(null),
    };

    /// <summary>
    /// Fetches the latest quote for the symbol, trying Eastmoney first when the symbol has
    /// an Eastmoney mapping and falling back to Tencent. Returns null when all applicable
    /// sources are blank or fail; caller cancellation is rethrown.
    /// </summary>
    public Task<ChartQuote?> GetLiveQuoteAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken = default) =>
        GetLiveQuoteAsync(symbol, preferredSource: "", cancellationToken);

    /// <summary>
    /// Fetches the latest quote for the symbol. When <paramref name="preferredSource"/> is
    /// <c>"Tencent"</c> and the symbol has a Tencent mapping, Tencent is tried before
    /// Eastmoney; otherwise Eastmoney is tried first with a Tencent fallback. Returns null
    /// when all applicable sources are blank or fail; caller cancellation is rethrown.
    /// </summary>
    public async Task<ChartQuote?> GetLiveQuoteAsync(
        ChartSymbol symbol,
        string preferredSource,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null) return null;

        var tencentFirst = string.Equals(preferredSource, "Tencent", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(symbol.TencentSymbol);
        if (tencentFirst)
        {
            var tencent = await TryQuoteAsync(
                token => FetchTencentQuoteAsync(symbol, token),
                cancellationToken);
            if (tencent is not null) return tencent;

            if (string.IsNullOrWhiteSpace(symbol.EastmoneySymbol)) return null;

            return await TryQuoteAsync(
                token => FetchEastmoneyQuoteAsync(symbol, token),
                cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(symbol.EastmoneySymbol))
        {
            var eastmoney = await TryQuoteAsync(
                token => FetchEastmoneyQuoteAsync(symbol, token),
                cancellationToken);
            if (eastmoney is not null) return eastmoney;
        }

        if (string.IsNullOrWhiteSpace(symbol.TencentSymbol)) return null;

        return await TryQuoteAsync(
            token => FetchTencentQuoteAsync(symbol, token),
            cancellationToken);
    }

    /// <summary>
    /// Merges a live quote into a series, returning a new <see cref="ChartSeries"/>.
    /// The last bar's close is replaced and its range extended; intraday series append a
    /// new bar when the quote time is at or past the next bar boundary. Older bars are
    /// never dropped.
    /// </summary>
    public static ChartSeries ApplyLiveQuote(ChartSeries series, ChartQuote quote)
    {
        ArgumentNullException.ThrowIfNull(series);

        var previousClose = series.PreviousClose ?? quote.PreviousClose;
        var price = quote.Price;
        var bars = new List<PriceBar>(series.Bars);

        if (bars.Count == 0)
        {
            bars.Add(new PriceBar(
                quote.Time ?? DateTime.Now,
                price,
                price,
                price,
                price,
                0d));
        }
        else
        {
            var last = bars[^1];
            bars[^1] = last with
            {
                Close = price,
                High = Math.Max(last.High, price),
                Low = Math.Min(last.Low, price),
            };

            if (series.BarMinutes > 0
                && quote.Time is { } quoteTime
                && quoteTime >= last.Time.AddMinutes(series.BarMinutes))
            {
                bars.Add(new PriceBar(quoteTime, price, price, price, price, 0d));
            }
        }

        return new ChartSeries(
            series.Symbol,
            series.DisplayName,
            series.Timeframe,
            bars,
            series.Source,
            DateTime.UtcNow,
            series.IsIntraday,
            series.BarMinutes,
            previousClose,
            series.IsRealtimeFed);
    }

    internal static string BuildTencentKlineUrl(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        int? countOverride = null)
    {
        var period = ChartTimeframes.TencentPeriod(timeframe);
        var count = countOverride is > 0
            ? countOverride.Value.ToString(CultureInfo.InvariantCulture)
            : ChartTimeframes.TencentBarCount(timeframe).ToString(CultureInfo.InvariantCulture);
        return ChartTimeframes.IsIntraday(timeframe)
            ? "https://ifzq.gtimg.cn/appstock/app/kline/mkline?param="
              + symbol.TencentSymbol + "," + period + ",," + count
            : "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param="
              + symbol.TencentSymbol + "," + period + ",,," + count + ",qfq";
    }

    internal static string BuildTencentQuoteUrl(ChartSymbol symbol) =>
        "https://qt.gtimg.cn/q=" + symbol.TencentSymbol;

    /// <summary>
    /// Builds the Tencent multi-day real-time minute feed URL (1-minute points for the
    /// last several sessions) used for 5-minute intraday bars when the minute-kline
    /// endpoint returns no rows.
    /// </summary>
    internal static string BuildTencentMinuteUrl(ChartSymbol symbol) =>
        "https://ifzq.gtimg.cn/appstock/app/day/query?code=" + symbol.TencentSymbol;

    internal static string BuildEastmoneyKlineUrl(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        int? lmtOverride = null)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.EastmoneySymbol)) return "";

        var (klt, lmt) = timeframe switch
        {
            ChartTimeframe.OneMinute => ("1", "1000"),
            ChartTimeframe.OneDay => ("5", "100"),
            ChartTimeframe.FiveDays => ("15", "400"),
            ChartTimeframe.OneMonth => ("60", "120"),
            _ => ("", ""),
        };
        if (klt.Length == 0) return "";

        var limit = lmtOverride is > 0
            ? lmtOverride.Value.ToString(CultureInfo.InvariantCulture)
            : lmt;

        return "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid="
            + Uri.EscapeDataString(symbol.EastmoneySymbol)
            + "&klt=" + klt
            + "&fqt=0&lmt=" + limit
            + "&end=20500101&fields1=f1,f2,f3,f4,f5,f6"
            + "&fields2=f51,f52,f53,f54,f55,f56,f57,f58";
    }

    internal static string BuildEastmoneyQuoteUrl(ChartSymbol symbol)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.EastmoneySymbol)) return "";

        return "https://push2.eastmoney.com/api/qt/stock/get?secid="
            + Uri.EscapeDataString(symbol.EastmoneySymbol)
            + "&fltt=2&fields=f43,f44,f45,f46,f57,f58,f60,f86,f169,f170";
    }

    private static async Task<ChartSeries?> TrySourceAsync(
        Func<CancellationToken, Task<ChartSeries?>> fetch,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sourceCts.CancelAfter(timeout ?? SourceTimeout);
        try
        {
            return await fetch(sourceCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<ChartQuote?> TryQuoteAsync(
        Func<CancellationToken, Task<ChartQuote?>> fetch,
        CancellationToken cancellationToken)
    {
        using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sourceCts.CancelAfter(SourceTimeout);
        try
        {
            return await fetch(sourceCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<ChartSeries?> FetchEastmoneySeriesAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken,
        ChartSeries? known = null)
    {
        var useDelta = UseDelta(known, "Eastmoney");
        var url = useDelta
            ? BuildEastmoneyKlineUrl(
                symbol,
                timeframe,
                ChartSeriesDelta.RequestBarCount(timeframe, known!.Bars[^1].Time, DateTime.Now))
            : BuildEastmoneyKlineUrl(symbol, timeframe);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Referer", "https://quote.eastmoney.com/");
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        using var response = await Http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var series = ChartParsers.ParseEastmoneyKline(json, symbol, timeframe, DateTime.UtcNow);
        var minBars = useDelta ? 1 : 2;
        return series is not null && series.Bars.Count >= minBars ? series : null;
    }

    private static bool UseDelta(ChartSeries? known, string source) =>
        known is not null
        && known.Bars.Count > 0
        && string.Equals(known.Source, source, StringComparison.OrdinalIgnoreCase);

    private static async Task<ChartQuote?> FetchEastmoneyQuoteAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildEastmoneyQuoteUrl(symbol));
        request.Headers.TryAddWithoutValidation("Referer", "https://quote.eastmoney.com/");
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        using var response = await Http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        return ChartParsers.ParseEastmoneyQuote(json);
    }

    private static async Task<ChartQuote?> FetchTencentQuoteAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(
            BuildTencentQuoteUrl(symbol),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var text = Encoding.Latin1.GetString(bytes);
        return ChartParsers.ParseTencentQuote(text, symbol.TencentSymbol);
    }

    private static async Task<ChartSeries?> FetchTencentSeriesAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken,
        ChartSeries? known = null)
    {
        var useDelta = UseDelta(known, "Tencent");
        var minBars = useDelta ? 1 : 2;
        var klineUrl = useDelta
            ? BuildTencentKlineUrl(
                symbol,
                timeframe,
                ChartSeriesDelta.RequestBarCount(timeframe, known!.Bars[^1].Time, DateTime.Now))
            : BuildTencentKlineUrl(symbol, timeframe);
        using (var response = await Http.GetAsync(
            klineUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var klineBars = ChartParsers.ParseTencentKline(
                json,
                symbol.TencentSymbol,
                ChartTimeframes.TencentPeriod(timeframe));
            if (klineBars.Count >= minBars)
            {
                return new ChartSeries(
                    symbol.Key,
                    symbol.DisplayName,
                    timeframe,
                    klineBars,
                    "Tencent",
                    DateTime.UtcNow,
                    ChartTimeframes.IsIntraday(timeframe),
                    ChartTimeframes.BarMinutes(timeframe));
            }
        }

        // The minute-kline endpoint returns no rows for some instruments (e.g. HSI 5min);
        // the multi-day minute feed still carries real-time 1-minute points that aggregate
        // into the requested intraday bars.
        if (timeframe is not (ChartTimeframe.OneDay or ChartTimeframe.FiveDays)) return null;

        using var minuteResponse = await Http.GetAsync(
            BuildTencentMinuteUrl(symbol),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        minuteResponse.EnsureSuccessStatusCode();
        var minuteJson = await minuteResponse.Content.ReadAsStringAsync(cancellationToken);
        var bars = ChartParsers.ParseTencentMinuteBars(
                minuteJson,
                symbol.TencentSymbol,
                ChartTimeframes.BarMinutes(timeframe))
            .TakeLast(ChartTimeframes.TencentBarCount(timeframe))
            .ToList();
        if (bars.Count < minBars || !ChartParsers.HasCandleRange(bars)) return null;

        return new ChartSeries(
            symbol.Key,
            symbol.DisplayName,
            timeframe,
            bars,
            "Tencent",
            DateTime.UtcNow,
            ChartTimeframes.IsIntraday(timeframe),
            ChartTimeframes.BarMinutes(timeframe));
    }
}
