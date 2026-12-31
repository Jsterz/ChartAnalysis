using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class MarketDatabaseHourlyVolumeTests
{
    [TestMethod]
    public async Task GetOrSyncAsync_FreshHourlyCachedRowsWithoutPositiveVolume_ReturnsTtlCache()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            store.Initialize();
            store.UpsertBars(
                symbol.Key,
                MarketDataStore.Hourly,
                new[] { Bar(0, 10, 0), Bar(1, 11, 0) },
                "OldSource");
            store.SaveSyncState(
                symbol.Key, MarketDataStore.Hourly, "OldSource", DateTime.UtcNow, 9.1, null);

            var fresh = new ChartSourceBars(
                "Eastmoney", new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, false, 9.5);
            var fake = new FakeFetcher(new[] { fresh });
            var sync = new MarketDatabaseSync(store, fake);

            var result = await sync.GetOrSyncAsync(symbol, MarketDataStore.Hourly, null);

            Assert.AreEqual(0, fake.Calls, "Fresh hourly cache must be returned within its TTL regardless of volume.");
            Assert.IsNotNull(result);
            Assert.AreEqual("OldSource", result!.Source);
            Assert.AreEqual(2, result.Bars.Count);
            Assert.AreEqual(0d, result.Bars[0].Volume);
            Assert.AreEqual(0d, result.Bars[1].Volume);
            Assert.AreEqual(9.1d, result.PreviousClose);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_ZeroVolumePrimary_ReceivesCachedVolumeByTimestamp()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            store.Initialize();
            store.UpsertBars(
                symbol.Key,
                MarketDataStore.Hourly,
                new[] { Bar(0, 10, 100), Bar(1, 11, 200) },
                "Eastmoney");
            store.SaveSyncState(
                symbol.Key, MarketDataStore.Hourly, "Eastmoney", DateTime.UtcNow, 9.1, null);

            var yahoo = new ChartSourceBars(
                "Yahoo Finance",
                new[]
                {
                    new PriceBar(BaseTime.AddHours(0), 10, 15, 9, 12, 0),
                    new PriceBar(BaseTime.AddHours(1), 11, 16, 10, 13, 0),
                },
                false,
                9.5);
            var fake = new FakeFetcher(new[] { yahoo });
            var sync = new MarketDatabaseSync(store, fake);

            var result = await sync.GetOrSyncAsync(
                symbol, MarketDataStore.Hourly, null, forceFullRefresh: true);

            Assert.AreEqual(1, fake.Calls);
            Assert.IsNotNull(result);
            Assert.AreEqual("Yahoo Finance", result!.Source);
            Assert.AreEqual(100d, result.Bars[0].Volume);
            Assert.AreEqual(200d, result.Bars[1].Volume);
            Assert.AreEqual(12d, result.Bars[0].Close);
            Assert.AreEqual(13d, result.Bars[1].Close);
            Assert.AreEqual(9.5d, result.PreviousClose);

            var stored = store.ReadBars(symbol.Key, MarketDataStore.Hourly);
            Assert.AreEqual(100d, stored.Single(bar => bar.Time == BaseTime.AddHours(0)).Volume);
            Assert.AreEqual(200d, stored.Single(bar => bar.Time == BaseTime.AddHours(1)).Volume);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetSeriesAsync_HourlyZeroVolumeValue_IsReusedFromServiceCache()
    {
        ChartMergedDataService.ResetCaches();
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var dbPath = NewDbPath();
        try
        {
            var zeroVolume = new ChartSourceBars(
                "Yahoo Finance", new[] { Bar(0, 10, 0), Bar(1, 11, 0) }, false, 9.1);
            var positive = new ChartSourceBars(
                "Eastmoney", new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, false, 9.2);
            var fake = new FakeFetcher(new[] { zeroVolume }, new[] { positive });
            var store = new MarketDataStore(dbPath);
            var service = new ChartMergedDataService(new MarketDatabaseSync(store, fake));

            var first = await service.GetSeriesAsync(symbol, ChartTimeframe.OneMonth, market: null);
            Assert.IsNotNull(first);
            Assert.AreEqual(1, fake.Calls);

            // Expire the database TTL cache so only the service cache can serve the second call.
            store.SaveSyncState(
                symbol.Key,
                MarketDataStore.Hourly,
                "Yahoo Finance",
                DateTime.UtcNow.AddDays(-1),
                9.1,
                null);

            var second = await service.GetSeriesAsync(symbol, ChartTimeframe.OneMonth, market: null);
            Assert.IsNotNull(second);
            StringAssert.StartsWith(second!.Source, "Yahoo Finance");
            var cachedHistoryBars = second.Bars
                .Where(bar => bar.Time == BaseTime.AddHours(0) || bar.Time == BaseTime.AddHours(1))
                .ToList();
            Assert.AreEqual(2, cachedHistoryBars.Count);
            Assert.IsTrue(cachedHistoryBars.All(bar => bar.Volume == 0));
            Assert.AreEqual(1, fake.Calls, "Zero-volume hourly value must be reused from the service cache within the TTL.");
        }
        finally
        {
            ChartMergedDataService.ResetCaches();
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_FreshDailyCachedRowsWithoutVolume_StillUseTtlCache()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            store.Initialize();
            store.UpsertBars(
                symbol.Key,
                MarketDataStore.Daily,
                new[] { Bar(0, 10, 0), Bar(1, 11, 0) },
                "OldSource");
            store.SaveSyncState(
                symbol.Key, MarketDataStore.Daily, "OldSource", DateTime.UtcNow, 9.1, null);

            var fresh = new ChartSourceBars(
                "Eastmoney", new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, false, 9.5);
            var fake = new FakeFetcher(new[] { fresh });
            var sync = new MarketDatabaseSync(store, fake);

            var result = await sync.GetOrSyncAsync(symbol, MarketDataStore.Daily, null);

            Assert.AreEqual(0, fake.Calls);
            Assert.IsNotNull(result);
            Assert.AreEqual("OldSource", result!.Source);
            Assert.AreEqual(2, result.Bars.Count);
            Assert.IsTrue(result.Bars.All(bar => bar.Volume == 0));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    private static readonly DateTime BaseTime = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);

    private static PriceBar Bar(int hourOffset, double close, double volume) =>
        new(BaseTime.AddHours(hourOffset), close, close + 1, close - 1, close, volume);

    private static string NewDbPath() =>
        Path.Combine(
            Path.GetTempPath(),
            "ChartAnalysisHourlyVolumeTests-" + Guid.NewGuid().ToString("N"),
            "marketdata.db");

    private static void Cleanup(string dbPath)
    {
        var directory = Path.GetDirectoryName(dbPath);
        if (string.IsNullOrEmpty(directory)) return;

        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch
        {
        }
    }

    private sealed class FakeFetcher : IMarketHistoryFetcher
    {
        private readonly Queue<IReadOnlyList<ChartSourceBars>> _results;

        public FakeFetcher(params IReadOnlyList<ChartSourceBars>[] results)
        {
            _results = new Queue<IReadOnlyList<ChartSourceBars>>(results);
        }

        public int Calls { get; private set; }

        public Task<IReadOnlyList<ChartSourceBars>> FetchCandidatesAsync(
            ChartSymbol symbol,
            string interval,
            MarketIndex? market,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                _results.Count > 0
                    ? _results.Dequeue()
                    : (IReadOnlyList<ChartSourceBars>)Array.Empty<ChartSourceBars>());
        }
    }
}
