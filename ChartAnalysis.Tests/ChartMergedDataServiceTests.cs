using System.IO;
using System.Linq;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartMergedDataServiceTests
{
    private static readonly MarketIndex Hsi = IndexCatalog.FindById("hsi")
        ?? throw new InvalidOperationException("HSI index is missing from the catalog.");

    // 2026-01-02 is a Friday and 2026-01-03 is a Saturday. HKT is UTC+8 with no DST.
    private static DateTime Hkt(int month, int day, int hour, int minute, int second = 0) =>
        new DateTime(2026, month, day, hour, minute, second, DateTimeKind.Utc).AddHours(-8);

    [TestMethod]
    public void ShouldUseRealtime_HsiWindowBoundaries()
    {
        Assert.IsTrue(ChartMergedDataService.ShouldUseRealtime(Hsi, Hkt(1, 2, 10, 0)), "10:00 HKT open");
        Assert.IsTrue(ChartMergedDataService.ShouldUseRealtime(Hsi, Hkt(1, 2, 12, 30)), "12:30 HKT lunch");
        Assert.IsTrue(ChartMergedDataService.ShouldUseRealtime(Hsi, Hkt(1, 2, 16, 0, 30)), "16:00:30 HKT grace");
        Assert.IsFalse(ChartMergedDataService.ShouldUseRealtime(Hsi, Hkt(1, 2, 16, 1, 0)), "16:01 HKT past grace");
        Assert.IsFalse(ChartMergedDataService.ShouldUseRealtime(Hsi, Hkt(1, 3, 10, 0)), "Saturday");
    }

    [TestMethod]
    public void ShouldUseRealtime_NullMarket_IsFalse()
    {
        Assert.IsFalse(ChartMergedDataService.ShouldUseRealtime(null, Hkt(1, 2, 10, 0)));
    }

    [TestMethod]
    public void ToSourceBars_CopiesSeriesMetadataAndRealtimeFlag()
    {
        var bars = new[]
        {
            new PriceBar(new DateTime(2026, 1, 2, 9, 30, 0), 100, 102, 99, 101, 10),
        };
        var series = new ChartSeries(
            "HSI",
            "Hang Seng Index",
            ChartTimeframe.OneMinute,
            bars,
            "Eastmoney",
            new DateTime(2026, 1, 2, 1, 31, 0, DateTimeKind.Utc),
            isIntraday: true,
            barMinutes: 1,
            previousClose: 99.5);

        var realtime = ChartMergedDataService.ToSourceBars(series, isRealtime: true);
        var history = ChartMergedDataService.ToSourceBars(series, isRealtime: false);

        Assert.IsNotNull(realtime);
        Assert.AreEqual("Eastmoney", realtime!.Source);
        Assert.IsTrue(realtime.IsRealtime);
        Assert.AreEqual(99.5, realtime.PreviousClose);
        Assert.AreSame(bars, realtime.Bars);
        Assert.IsNotNull(history);
        Assert.IsFalse(history!.IsRealtime);
        Assert.IsNull(ChartMergedDataService.ToSourceBars(null, isRealtime: true));
    }

    [TestMethod]
    public void ShouldUseClosedFiveMinuteHistory_OnlyForClosedOneDay()
    {
        Assert.IsTrue(ChartMergedDataService.ShouldUseClosedFiveMinuteHistory(ChartTimeframe.OneDay, true));
        Assert.IsFalse(ChartMergedDataService.ShouldUseClosedFiveMinuteHistory(ChartTimeframe.OneDay, false));
        Assert.IsFalse(ChartMergedDataService.ShouldUseClosedFiveMinuteHistory(ChartTimeframe.OneMinute, true));
        Assert.IsFalse(ChartMergedDataService.ShouldUseClosedFiveMinuteHistory(ChartTimeframe.ThreeMonths, true));
    }

    [TestMethod]
    public void ShouldFetchOneMinute_OpenMarketClosedOneMinuteAndOneDayCases()
    {
        Assert.IsTrue(ChartMergedDataService.ShouldFetchOneMinute(ChartTimeframe.OneDay, true, false), "Open market");
        Assert.IsTrue(ChartMergedDataService.ShouldFetchOneMinute(ChartTimeframe.OneMinute, false, false), "Closed OneMinute");
        Assert.IsFalse(ChartMergedDataService.ShouldFetchOneMinute(ChartTimeframe.OneDay, false, true), "Closed OneDay with history");
        Assert.IsTrue(ChartMergedDataService.ShouldFetchOneMinute(ChartTimeframe.OneDay, false, false), "Closed OneDay without history");
    }

    [TestMethod]
    public void ShouldFetchOneMinute_DailyAndHourlyFetchEvenClosedWithHistory_FiveMinuteDoesNot()
    {
        Assert.IsTrue(ChartMergedDataService.ShouldFetchOneMinute(ChartTimeframe.ThreeMonths, false, true), "Closed daily with history");
        Assert.IsTrue(ChartMergedDataService.ShouldFetchOneMinute(ChartTimeframe.OneYear, false, true), "Closed daily with history (1Y)");
        Assert.IsTrue(ChartMergedDataService.ShouldFetchOneMinute(ChartTimeframe.OneMonth, false, true), "Closed hourly with history");
        Assert.IsTrue(ChartMergedDataService.ShouldFetchOneMinute(ChartTimeframe.OneMonth, false, false), "Closed hourly without history");
        Assert.IsFalse(ChartMergedDataService.ShouldFetchOneMinute(ChartTimeframe.OneDay, false, true), "Closed 5min with history");
    }

    [TestMethod]
    public void ResetCaches_DoesNotThrow()
    {
        ChartMergedDataService.ResetCaches();
        ChartMergedDataService.ResetCaches();
    }

    [TestMethod]
    public async Task GetSeriesAsync_BlankSymbol_ReturnsNullWithoutFetching()
    {
        var service = new ChartMergedDataService();
        var blank = new ChartSymbol("  ", "Blank", "", "", "");

        var result = await service.GetSeriesAsync(blank, ChartTimeframe.ThreeMonths, Hsi);

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task GetSeriesAsync_Hourly_UsesDatabaseSyncAndCachesResult()
    {
        ChartMergedDataService.ResetCaches();
        var dbPath = Path.Combine(
            Path.GetTempPath(),
            "ChartAnalysisMergedTests-" + Guid.NewGuid().ToString("N"),
            "marketdata.db");
        try
        {
            var bars = new[]
            {
                new PriceBar(new DateTime(2026, 1, 2, 9, 0, 0), 100, 102, 99, 101, 1000),
                new PriceBar(new DateTime(2026, 1, 2, 10, 0, 0), 101, 103, 100, 102, 1000),
                new PriceBar(new DateTime(2026, 1, 2, 11, 0, 0), 102, 104, 101, 103, 1000),
            };
            var fake = new FakeFetcher(new ChartSourceBars("Eastmoney", bars, false, 123.4));
            var service = new ChartMergedDataService(
                new MarketDatabaseSync(new MarketDataStore(dbPath), fake));
            var symbol = ChartSymbolResolver.Resolve("hkHSI");

            var series = await service.GetSeriesAsync(symbol, ChartTimeframe.OneMonth, market: null);

            Assert.IsNotNull(series);
            var historyBars = series!.Bars
                .Where(bar => bar.Time >= new DateTime(2026, 1, 2, 9, 0, 0)
                    && bar.Time <= new DateTime(2026, 1, 2, 11, 0, 0))
                .ToList();
            Assert.AreEqual(3, historyBars.Count);
            Assert.IsTrue(historyBars.All(bar => bar.Volume > 0));
            StringAssert.StartsWith(series.Source, "Eastmoney");
            Assert.AreEqual(123.4, series.PreviousClose);
            Assert.AreEqual(1, fake.Calls);

            var second = await service.GetSeriesAsync(symbol, ChartTimeframe.OneMonth, market: null);

            Assert.IsNotNull(second);
            Assert.AreEqual(1, fake.Calls);
        }
        finally
        {
            var directory = Path.GetDirectoryName(dbPath);
            try
            {
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    [TestMethod]
    public async Task GetCachedAsync_NullFetchWithAllowStaleOnFailure_ReturnsStaleEntry()
    {
        ChartMergedDataService.ResetCaches();
        var key = "one-minute-stale-" + Guid.NewGuid().ToString("N");
        var fetched = CreateRealtimeBars(101);

        var first = await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.Zero,
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(fetched),
            CancellationToken.None);

        Assert.AreSame(fetched, first);
        Assert.AreEqual("Eastmoney", first!.Source);
        Assert.IsTrue(first.IsRealtime);
        Assert.AreEqual(1, first.Bars.Count);

        var second = await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.Zero,
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(null),
            CancellationToken.None,
            allowStaleOnFailure: true);

        Assert.AreSame(fetched, second);
    }

    [TestMethod]
    public async Task GetCachedAsync_NullFetchWithoutAllowStaleOnFailure_ReturnsNull()
    {
        ChartMergedDataService.ResetCaches();
        var key = "one-minute-stale-off-" + Guid.NewGuid().ToString("N");
        var fetched = CreateRealtimeBars(102);

        await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.Zero,
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(fetched),
            CancellationToken.None);

        var second = await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.Zero,
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(null),
            CancellationToken.None);

        Assert.IsNull(second);
    }

    [TestMethod]
    public async Task GetCachedAsync_ForceFullRefresh_InvokesFetchAndReturnsFreshValue()
    {
        ChartMergedDataService.ResetCaches();
        var key = "one-minute-stale-force-" + Guid.NewGuid().ToString("N");
        var initial = CreateRealtimeBars(103);
        var fresh = CreateRealtimeBars(104);
        var calls = 0;

        await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.Zero,
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(initial),
            CancellationToken.None);

        var second = await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.Zero,
            forceFullRefresh: true,
            _ =>
            {
                calls++;
                return Task.FromResult<ChartSourceBars?>(fresh);
            },
            CancellationToken.None,
            allowStaleOnFailure: true);

        Assert.AreEqual(1, calls);
        Assert.AreSame(fresh, second);
    }

    [TestMethod]
    public async Task GetCachedAsync_RejectedFetchWithAllowStaleOnFailure_ReturnsStaleEntry()
    {
        ChartMergedDataService.ResetCaches();
        var key = "one-minute-stale-reject-" + Guid.NewGuid().ToString("N");
        var stale = CreateRealtimeBars(105);
        var rejected = CreateRealtimeBars(200);

        await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.Zero,
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(stale),
            CancellationToken.None);

        var second = await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.Zero,
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(rejected),
            CancellationToken.None,
            accept: bars => bars.Bars[0].Close < 200,
            allowStaleOnFailure: true);

        Assert.AreSame(stale, second);
    }

    [TestMethod]
    public async Task GetCachedAsync_RejectedNonNullFetchWithoutStale_ReturnsNull()
    {
        ChartMergedDataService.ResetCaches();
        var key = "rejected-fetch-" + Guid.NewGuid().ToString("N");
        var rejected = CreateRealtimeBars(210);

        var result = await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.FromMinutes(5),
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(rejected),
            CancellationToken.None,
            accept: bars => bars.Bars[0].Close < 200);

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task GetCachedAsync_NullFetchWithAllowStaleOnFailure_StaleFailsAccept_ReturnsNull()
    {
        ChartMergedDataService.ResetCaches();
        var key = "rejected-stale-" + Guid.NewGuid().ToString("N");
        var stale = CreateRealtimeBars(210);

        await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.FromMinutes(5),
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(stale),
            CancellationToken.None);

        var second = await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.FromMinutes(5),
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(null),
            CancellationToken.None,
            accept: bars => bars.Bars[0].Close < 200,
            allowStaleOnFailure: true);

        Assert.IsNull(second);
    }

    [TestMethod]
    public async Task GetCachedAsync_RejectedFetchWithAllowStaleOnFailure_StaleFailsAccept_ReturnsNull()
    {
        ChartMergedDataService.ResetCaches();
        var key = "rejected-both-" + Guid.NewGuid().ToString("N");
        var stale = CreateRealtimeBars(210);
        var rejected = CreateRealtimeBars(220);

        await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.FromMinutes(5),
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(stale),
            CancellationToken.None);

        var second = await ChartMergedDataService.GetCachedAsync(
            key,
            TimeSpan.FromMinutes(5),
            forceFullRefresh: false,
            _ => Task.FromResult<ChartSourceBars?>(rejected),
            CancellationToken.None,
            accept: bars => bars.Bars[0].Close < 200,
            allowStaleOnFailure: true);

        Assert.IsNull(second);
    }

    [TestMethod]
    public async Task GetSeriesAsync_CachedFiveMinuteFrameWithFlatTail_IsNotServed()
    {
        // 2026-12-31 is a Thursday and a modelled HSI half-day (12:00 HKT close).
        var morningBars = new[]
        {
            new PriceBar(new DateTime(2026, 12, 31, 9, 30, 0), 100, 101, 99, 100.5, 10),
            new PriceBar(new DateTime(2026, 12, 31, 10, 30, 0), 100.5, 102, 100, 101.5, 10),
            new PriceBar(new DateTime(2026, 12, 31, 11, 30, 0), 101.5, 102.5, 101, 102, 10),
        };
        var flatTail = new[]
        {
            new PriceBar(new DateTime(2026, 12, 31, 12, 5, 0), 102, 102, 102, 102, 0),
            new PriceBar(new DateTime(2026, 12, 31, 12, 10, 0), 102, 102, 102, 102, 0),
            new PriceBar(new DateTime(2026, 12, 31, 12, 15, 0), 102, 102, 102, 102, 0),
        };
        var dirtyFrame = new ChartSourceBars("Eastmoney", morningBars.Concat(flatTail).ToArray(), false, 99.5);
        var rejectedFrame = new ChartSourceBars("Eastmoney", flatTail, false, null);
        var cleanRealtime = new ChartSourceBars("Eastmoney", morningBars, true, 99.5);
        var symbol = ChartSymbolResolver.Resolve("hkHSI");

        // The dirty tail is entirely removed by the slice 1 filter, so it is rejected;
        // the morning-only frame still has bars and is accepted.
        Assert.AreEqual(0, ChartFlatBarFilter.Sanitize(rejectedFrame.Bars, Hsi).Count);
        Assert.IsTrue(ChartFlatBarFilter.Sanitize(dirtyFrame.Bars, Hsi).Count > 0);

        ChartMergedDataService.ResetCaches();
        var dbPath = Path.Combine(
            Path.GetTempPath(),
            "ChartAnalysisMergedFlatTail-" + Guid.NewGuid().ToString("N"),
            "marketdata.db");
        try
        {
            // Seed the five-minute cache with a frame whose bars are all removed by the filter.
            await ChartMergedDataService.GetCachedAsync(
                "fivemin|" + symbol.Key,
                TimeSpan.FromMinutes(30),
                forceFullRefresh: false,
                _ => Task.FromResult<ChartSourceBars?>(rejectedFrame),
                CancellationToken.None);

            // Seed the one-minute cache with a clean frame and a long TTL so an open-market
            // run never reaches the network; the cached frame passes the service's filter.
            await ChartMergedDataService.GetCachedAsync(
                "one-minute|" + symbol.Key,
                TimeSpan.FromMinutes(30),
                forceFullRefresh: false,
                _ => Task.FromResult<ChartSourceBars?>(cleanRealtime),
                CancellationToken.None);

            var fake = new FakeFetcher(dirtyFrame);
            var service = new ChartMergedDataService(
                new MarketDatabaseSync(new MarketDataStore(dbPath), fake));

            var series = await service.GetSeriesAsync(symbol, ChartTimeframe.OneDay, Hsi);

            // Unconditional: GetSeriesAsync must return a sanitized series either way.
            Assert.IsNotNull(series, "GetSeriesAsync should return a sanitized series.");
            AssertNoFlatTailOrAfterCloseBar(series!);
            Assert.AreEqual(3, series!.Bars.Count, "Only the three morning bars should survive.");

            // When the market is closed the stale five-minute cache entry is rejected and the
            // fake database sync is refetched; the returned series must not be the cached frame.
            if (!MarketTimeService.IsRealtimeWindow(Hsi, DateTime.UtcNow))
            {
                Assert.AreEqual(1, fake.Calls, "Rejected cached frame must be refetched.");
            }
        }
        finally
        {
            ChartMergedDataService.ResetCaches();
            var directory = Path.GetDirectoryName(dbPath);
            try
            {
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private static void AssertNoFlatTailOrAfterCloseBar(ChartSeries series)
    {
        var bars = series.Bars;
        Assert.IsTrue(bars.Count > 0, "Expected at least one surviving bar.");
        Assert.IsFalse(
            bars.Any(bar => bar.Time >= new DateTime(2026, 12, 31, 12, 0, 0)),
            "Bars at or after the 12:00 HKT half-day close must be dropped.");

        var run = 0;
        foreach (var bar in bars)
        {
            var flat = bar.High <= bar.Low;
            run = flat ? run + 1 : 0;
            Assert.IsTrue(run < 3, $"Found {run} consecutive flat bars ending at {bar.Time:O}.");
        }
    }

    private static ChartSourceBars CreateRealtimeBars(double close)
    {
        var bars = new[]
        {
            new PriceBar(new DateTime(2026, 1, 2, 1, 30, 0, DateTimeKind.Utc), close, close + 1, close - 1, close, 10),
        };
        return new ChartSourceBars("Eastmoney", bars, true, null);
    }

    private sealed class FakeFetcher : IMarketHistoryFetcher
    {
        private readonly IReadOnlyList<ChartSourceBars> _result;

        public FakeFetcher(ChartSourceBars result)
        {
            _result = new[] { result };
        }

        public int Calls { get; private set; }

        public System.Threading.Tasks.Task<IReadOnlyList<ChartSourceBars>> FetchCandidatesAsync(
            ChartSymbol symbol,
            string interval,
            MarketIndex? market,
            System.Threading.CancellationToken cancellationToken = default)
        {
            Calls++;
            return System.Threading.Tasks.Task.FromResult(_result);
        }
    }
}
