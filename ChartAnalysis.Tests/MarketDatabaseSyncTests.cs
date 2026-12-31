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
public sealed class MarketDatabaseSyncTests
{
    private const string Interval = MarketDataStore.Hourly;

    [TestMethod]
    public void Select_PrefersLaterVolumeCandidateOverEarlierZeroVolume()
    {
        var yahoo = new ChartSourceBars("Yahoo Finance", new[] { Bar(0, 10, 0), Bar(1, 11, 0) }, false, 9.5);
        var eastmoney = new ChartSourceBars("Eastmoney", new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, false, 9.5);

        var selected = MarketDatabaseSync.Select(new[] { yahoo, eastmoney });

        Assert.AreSame(eastmoney, selected);
    }

    [TestMethod]
    public void Select_NoVolumeCandidates_ReturnsFirstCandidate()
    {
        var first = new ChartSourceBars("Yahoo Finance", new[] { Bar(0, 10, 0), Bar(1, 11, 0) }, false);
        var second = new ChartSourceBars("Stooq", new[] { Bar(0, 10, 0), Bar(1, 11, 0) }, false);

        Assert.AreSame(first, MarketDatabaseSync.Select(new[] { first, second }));
    }

    [TestMethod]
    public void Select_NullEmptyOrSingleBarCandidates_ReturnsNull()
    {
        Assert.IsNull(MarketDatabaseSync.Select(null));
        Assert.IsNull(MarketDatabaseSync.Select(Array.Empty<ChartSourceBars>()));

        var tooShort = new ChartSourceBars("Eastmoney", new[] { Bar(0, 10, 100) }, false);
        Assert.IsNull(MarketDatabaseSync.Select(new[] { tooShort }));
    }

    [TestMethod]
    public void FreshnessTtl_MatchesIntervalAndMarketState()
    {
        Assert.AreEqual(TimeSpan.FromMinutes(10), MarketDatabaseSync.FreshnessTtl("1d", true));
        Assert.AreEqual(TimeSpan.FromHours(6), MarketDatabaseSync.FreshnessTtl("1d", false));

        Assert.AreEqual(TimeSpan.FromMinutes(2), MarketDatabaseSync.FreshnessTtl("60m", true));
        Assert.AreEqual(TimeSpan.FromMinutes(30), MarketDatabaseSync.FreshnessTtl("60m", false));

        Assert.AreEqual(TimeSpan.FromSeconds(30), MarketDatabaseSync.FreshnessTtl("5m", true));
        Assert.AreEqual(TimeSpan.FromMinutes(30), MarketDatabaseSync.FreshnessTtl("5m", false));
    }

    [TestMethod]
    public async Task GetOrSyncAsync_InvalidSymbolOrInterval_ReturnsNullWithoutFetching()
    {
        var dbPath = NewDbPath();
        try
        {
            var fake = new FakeFetcher();
            var sync = new MarketDatabaseSync(new MarketDataStore(dbPath), fake);

            Assert.IsNull(await sync.GetOrSyncAsync(null!, Interval, null));
            Assert.IsNull(await sync.GetOrSyncAsync(ChartSymbolResolver.Resolve(""), Interval, null));
            Assert.IsNull(await sync.GetOrSyncAsync(ChartSymbolResolver.Resolve("hkHSI"), "1h", null));
            Assert.IsNull(await sync.GetOrSyncAsync(ChartSymbolResolver.Resolve("hkHSI"), "1m", null));
            Assert.AreEqual(0, fake.Calls);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_FirstCallPersistsVolumeCandidate_SecondCallUsesDatabase_ForceRefetches()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var yahoo = new ChartSourceBars(
            "Yahoo Finance", new[] { Bar(0, 10, 0), Bar(1, 11, 0) }, false, 9.1);
        var eastmoney = new ChartSourceBars(
            "Eastmoney", new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, false, 9.5);
        var tencent = new ChartSourceBars(
            "Tencent", new[] { Bar(2, 12, 300), Bar(3, 13, 400), Bar(4, 14, 500) }, false, 11.5);

        var fake = new FakeFetcher(null, new[] { yahoo, eastmoney }, new[] { tencent });
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            var sync = new MarketDatabaseSync(store, fake);

            var first = await sync.GetOrSyncAsync(symbol, Interval, null);

            Assert.IsNotNull(first);
            Assert.AreEqual("Eastmoney", first!.Source);
            Assert.IsFalse(first.IsRealtime);
            Assert.AreEqual(9.5, first.PreviousClose);
            Assert.AreEqual(2, first.Bars.Count);
            Assert.IsTrue(first.Bars.Any(bar => bar.Volume > 0));
            Assert.AreEqual(1, fake.Calls);
            Assert.AreEqual(2, store.CountBars(symbol.Key, Interval));

            var state = store.GetSyncState(symbol.Key, Interval);
            Assert.IsNotNull(state);
            Assert.AreEqual("Eastmoney", state!.Source);
            Assert.AreEqual(9.5, state.PreviousClose);
            Assert.IsTrue(state.LastSuccessUtc > DateTime.UtcNow.AddMinutes(-1));

            var runs = store.RecentRuns(symbol.Key, Interval);
            Assert.AreEqual(1, runs.Count);
            Assert.AreEqual("Eastmoney", runs[0].Source);
            Assert.AreEqual("ok", runs[0].Status);
            Assert.AreEqual(2, runs[0].Bars);

            var second = await sync.GetOrSyncAsync(symbol, Interval, null);

            Assert.IsNotNull(second);
            Assert.AreEqual(1, fake.Calls);
            Assert.AreEqual("Eastmoney", second!.Source);
            Assert.AreEqual(9.5, second.PreviousClose);
            CollectionAssert.AreEqual(first.Bars.ToList(), second.Bars.ToList());

            var forced = await sync.GetOrSyncAsync(symbol, Interval, null, forceFullRefresh: true);

            Assert.IsNotNull(forced);
            Assert.AreEqual(2, fake.Calls);
            Assert.AreEqual("Tencent", forced!.Source);
            Assert.AreEqual(3, forced.Bars.Count);
            Assert.AreEqual(5, store.CountBars(symbol.Key, Interval));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_ExpiredState_TriggersNewFetch()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            store.Initialize();
            store.UpsertBars(symbol.Key, Interval, new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, "OldSource");
            store.SaveSyncState(symbol.Key, Interval, "OldSource", DateTime.UtcNow.AddDays(-1), 8.8, null);

            var fresh = new ChartSourceBars(
                "Eastmoney", new[] { Bar(2, 12, 300), Bar(3, 13, 400) }, false, 11.5);
            var fake = new FakeFetcher(null, new[] { fresh });
            var sync = new MarketDatabaseSync(store, fake);

            var result = await sync.GetOrSyncAsync(symbol, Interval, null);

            Assert.AreEqual(1, fake.Calls);
            Assert.IsNotNull(result);
            Assert.AreEqual("Eastmoney", result!.Source);
            Assert.AreEqual(2, result.Bars.Count);
            Assert.AreEqual(11.5, result.PreviousClose);
            Assert.AreEqual(4, store.CountBars(symbol.Key, Interval));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_EmptyFetchWithStoredBars_ReturnsStaleBarsAndKeepsLastSuccess()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            store.Initialize();
            store.UpsertBars(symbol.Key, Interval, new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, "Eastmoney");
            store.SaveSyncState(symbol.Key, Interval, "Eastmoney", DateTime.UtcNow.AddDays(-1), 88.8, null);
            var savedAt = store.GetSyncState(symbol.Key, Interval)!.LastSuccessUtc;

            var fake = new FakeFetcher();
            var sync = new MarketDatabaseSync(store, fake);

            var result = await sync.GetOrSyncAsync(symbol, Interval, null);

            Assert.AreEqual(1, fake.Calls);
            Assert.IsNotNull(result);
            Assert.AreEqual("Eastmoney", result!.Source);
            Assert.AreEqual(88.8, result.PreviousClose);
            Assert.AreEqual(2, result.Bars.Count);
            Assert.IsTrue(result.Bars.Any(bar => bar.Volume > 0));

            Assert.AreEqual(savedAt, store.GetSyncState(symbol.Key, Interval)!.LastSuccessUtc);

            var runs = store.RecentRuns(symbol.Key, Interval);
            Assert.AreEqual(1, runs.Count);
            Assert.AreEqual(string.Empty, runs[0].Source);
            Assert.AreEqual("empty", runs[0].Status);
            Assert.AreEqual(0, runs[0].Bars);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_EmptyFetchWithEmptyDatabase_ReturnsNullAndRecordsEmptyRun()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            var fake = new FakeFetcher();
            var sync = new MarketDatabaseSync(store, fake);

            var result = await sync.GetOrSyncAsync(symbol, Interval, null);

            Assert.AreEqual(1, fake.Calls);
            Assert.IsNull(result);

            var runs = store.RecentRuns(symbol.Key, Interval);
            Assert.AreEqual(1, runs.Count);
            Assert.AreEqual(string.Empty, runs[0].Source);
            Assert.AreEqual("empty", runs[0].Status);
            Assert.AreEqual(0, runs[0].Bars);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_ZeroVolumeOnlyCandidate_StillPersistsAndReturnsIt()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var yahoo = new ChartSourceBars(
            "Yahoo Finance", new[] { Bar(0, 10, 0), Bar(1, 11, 0) }, false, 9.9);
        var fake = new FakeFetcher(null, new[] { yahoo });
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            var sync = new MarketDatabaseSync(store, fake);

            var result = await sync.GetOrSyncAsync(symbol, Interval, null);

            Assert.AreEqual(1, fake.Calls);
            Assert.IsNotNull(result);
            Assert.AreEqual("Yahoo Finance", result!.Source);
            Assert.AreEqual(2, result.Bars.Count);
            Assert.IsTrue(result.Bars.All(bar => bar.Volume == 0));
            Assert.AreEqual(2, store.CountBars(symbol.Key, Interval));
            Assert.AreEqual(0, store.CountBarsWithVolume(symbol.Key, Interval));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_FetchFailure_FallsBackToStoredBars()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            store.Initialize();
            store.UpsertBars(symbol.Key, Interval, new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, "Eastmoney");
            store.SaveSyncState(symbol.Key, Interval, "Eastmoney", DateTime.UtcNow.AddDays(-1), 77.7, null);

            var fake = new FakeFetcher(new InvalidOperationException("network down"));
            var sync = new MarketDatabaseSync(store, fake);

            var result = await sync.GetOrSyncAsync(symbol, Interval, null);

            Assert.AreEqual(1, fake.Calls);
            Assert.IsNotNull(result);
            Assert.AreEqual("Eastmoney", result!.Source);
            Assert.AreEqual(77.7, result.PreviousClose);
            Assert.AreEqual(2, result.Bars.Count);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_StoreUnavailable_StillReturnsFetchedPrimary()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var blockerFile = Path.Combine(
            Path.GetTempPath(), "ChartAnalysisSyncTests-" + Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(blockerFile, "nested", "marketdata.db");
        try
        {
            File.WriteAllText(blockerFile, "not a directory");

            var eastmoney = new ChartSourceBars(
                "Eastmoney", new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, false, 9.5);
            var fake = new FakeFetcher(null, new[] { eastmoney });
            var sync = new MarketDatabaseSync(new MarketDataStore(dbPath), fake);

            var result = await sync.GetOrSyncAsync(symbol, Interval, null);

            Assert.AreEqual(1, fake.Calls);
            Assert.IsNotNull(result);
            Assert.AreEqual("Eastmoney", result!.Source);
            Assert.AreEqual(2, result.Bars.Count);
        }
        finally
        {
            try
            {
                if (File.Exists(blockerFile)) File.Delete(blockerFile);
            }
            catch
            {
            }
        }
    }

    [TestMethod]
    public async Task GetOrSyncAsync_CancelledToken_RethrowsAndDoesNotReturnStaleBars()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var dbPath = NewDbPath();
        try
        {
            var store = new MarketDataStore(dbPath);
            store.Initialize();
            store.UpsertBars(symbol.Key, Interval, new[] { Bar(0, 10, 100), Bar(1, 11, 200) }, "Eastmoney");
            store.SaveSyncState(symbol.Key, Interval, "Eastmoney", DateTime.UtcNow.AddDays(-1), 77.7, null);

            var fake = new FakeFetcher();
            var sync = new MarketDatabaseSync(store, fake);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsExceptionAsync<OperationCanceledException>(
                () => sync.GetOrSyncAsync(symbol, Interval, null, false, cts.Token));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    private static string NewDbPath() =>
        Path.Combine(
            Path.GetTempPath(),
            "ChartAnalysisSyncTests-" + Guid.NewGuid().ToString("N"),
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

    private static PriceBar Bar(int dayOffset, double close, double volume) =>
        new(new DateTime(2026, 1, 1).AddDays(dayOffset), close, close + 1, close - 1, close, volume);

    private sealed class FakeFetcher : IMarketHistoryFetcher
    {
        private readonly Queue<IReadOnlyList<ChartSourceBars>> _results;
        private readonly Exception? _failure;

        public FakeFetcher(Exception? failure = null, params IReadOnlyList<ChartSourceBars>[] results)
        {
            _failure = failure;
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
            if (_failure is not null) throw _failure;

            return Task.FromResult(
                _results.Count > 0
                    ? _results.Dequeue()
                    : (IReadOnlyList<ChartSourceBars>)Array.Empty<ChartSourceBars>());
        }
    }
}
