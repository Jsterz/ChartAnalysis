using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class MarketDataStoreTests
{
    private static string NewDatabasePath()
    {
        return Path.Combine(
            Path.GetTempPath(),
            "ChartAnalysisDbTests-" + Guid.NewGuid().ToString("N"),
            "marketdata.db");
    }

    private static void DeleteDatabase(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static MarketDataStore CreateInitialized(string databasePath)
    {
        var store = new MarketDataStore(databasePath);
        store.Initialize();
        return store;
    }

    private static PriceBar[] SampleBars()
    {
        var start = new DateTime(2026, 1, 5, 10, 0, 0);
        return new[]
        {
            new PriceBar(start, 10.0, 11.0, 9.5, 10.5, 100),
            new PriceBar(start.AddMinutes(5), 10.5, 12.0, 10.0, 11.5, 200),
            new PriceBar(start.AddMinutes(10), 11.5, 12.5, 11.0, 12.0, 150),
        };
    }

    [TestMethod]
    public void Initialize_CalledTwice_Succeeds()
    {
        var path = NewDatabasePath();
        try
        {
            var store = new MarketDataStore(path);
            Assert.AreEqual(path, store.DatabasePath);

            store.Initialize();
            store.Initialize();

            Assert.IsTrue(File.Exists(path));
            Assert.AreEqual(0, store.CountBars("hkHSI", MarketDataStore.Daily));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void DefaultPath_IsUnderLocalApplicationDataChartAnalysis()
    {
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ChartAnalysis",
            "marketdata.db");
        if (string.IsNullOrWhiteSpace(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)))
        {
            expected = Path.Combine(AppContext.BaseDirectory, "marketdata.db");
        }

        Assert.AreEqual(expected, MarketDataStore.DefaultPath);
    }

    [TestMethod]
    public void UpsertBars_ThenReadBars_RoundTripsOhlcvAndTimes()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);
            var bars = SampleBars();

            var written = store.UpsertBars("hkHSI", MarketDataStore.Daily, bars, "primary",
                new DateTime(2026, 1, 5, 3, 0, 0, DateTimeKind.Utc));

            Assert.AreEqual(3, written);
            Assert.AreEqual(3, store.CountBars("hkHSI", MarketDataStore.Daily));

            var read = store.ReadBars("hkHSI", MarketDataStore.Daily);
            Assert.AreEqual(bars.Length, read.Count);
            for (var i = 0; i < bars.Length; i++)
            {
                Assert.AreEqual(bars[i].Time, read[i].Time);
                Assert.AreEqual(bars[i].Open, read[i].Open, 1e-9);
                Assert.AreEqual(bars[i].High, read[i].High, 1e-9);
                Assert.AreEqual(bars[i].Low, read[i].Low, 1e-9);
                Assert.AreEqual(bars[i].Close, read[i].Close, 1e-9);
                Assert.AreEqual(bars[i].Volume, read[i].Volume, 1e-9);
            }
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void UpsertBars_ReupsertWithZeroVolume_KeepsOldVolumeAndSource_AndPositiveVolumeReplacesBoth()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);
            var bars = SampleBars();
            store.UpsertBars("hkHSI", MarketDataStore.Daily, bars, "primary");

            var first = bars[0];
            store.UpsertBars("hkHSI", MarketDataStore.Daily,
                new[] { new PriceBar(first.Time, 10.2, 11.2, 9.6, 10.8, 0) }, "secondary");

            var afterZeroVolume = store.ReadBars("hkHSI", MarketDataStore.Daily)[0];
            Assert.AreEqual(10.2, afterZeroVolume.Open, 1e-9);
            Assert.AreEqual(10.8, afterZeroVolume.Close, 1e-9);
            Assert.AreEqual(100, afterZeroVolume.Volume, 1e-9);
            CollectionAssert.AreEqual(new[] { "primary" }, store.DistinctSources("hkHSI", MarketDataStore.Daily).ToArray());

            store.UpsertBars("hkHSI", MarketDataStore.Daily,
                new[] { new PriceBar(first.Time, 10.3, 11.3, 9.7, 10.9, 42) }, "secondary");

            var afterVolume = store.ReadBars("hkHSI", MarketDataStore.Daily)[0];
            Assert.AreEqual(42, afterVolume.Volume, 1e-9);
            CollectionAssert.AreEqual(
                new[] { "primary", "secondary" },
                store.DistinctSources("hkHSI", MarketDataStore.Daily).ToArray());
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void UpsertBars_InvalidInputsAndBars_AreSkipped()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);
            var start = new DateTime(2026, 1, 5, 10, 0, 0);
            var bars = new[]
            {
                new PriceBar(start, 10, 11, 9, 10.5, 100),
                new PriceBar(start.AddMinutes(1), 0, 11, 9, 10.5, 100),
                new PriceBar(start.AddMinutes(2), -1, 11, 9, 10.5, 100),
                new PriceBar(start.AddMinutes(3), 10, 8, 9, 10.5, 100),
                new PriceBar(start.AddMinutes(4), 10, 11, 9, double.NaN, 100),
                new PriceBar(start.AddMinutes(5), 10, double.PositiveInfinity, 9, 10.5, 100),
                new PriceBar(start.AddMinutes(6), 10, 11, 9, 10.5, double.NaN),
                new PriceBar(start.AddMinutes(7), 10, 11, 9, 10.5, -5),
            };

            var written = store.UpsertBars("hkHSI", MarketDataStore.Daily, bars, "primary");

            Assert.AreEqual(2, written);
            var read = store.ReadBars("hkHSI", MarketDataStore.Daily);
            Assert.AreEqual(2, read.Count);
            Assert.AreEqual(start, read[0].Time);
            Assert.AreEqual(start.AddMinutes(7), read[1].Time);
            Assert.AreEqual(0, read[1].Volume, 1e-9);

            Assert.AreEqual(0, store.UpsertBars("hkHSI", "15m", bars, "primary"));
            Assert.AreEqual(0, store.UpsertBars("", MarketDataStore.Daily, bars, "primary"));
            Assert.AreEqual(0, store.UpsertBars("hkHSI", MarketDataStore.Daily, bars, "  "));
            Assert.AreEqual(0, store.UpsertBars("hkHSI", MarketDataStore.Daily, Array.Empty<PriceBar>(), "primary"));
            Assert.AreEqual(2, store.CountBars("hkHSI", MarketDataStore.Daily));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void UpsertBars_OneMinuteInterval_IsSupported()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);
            var bars = SampleBars();

            Assert.AreEqual(3, store.UpsertBars("hkHSI", MarketDataStore.OneMinute, bars, "primary"));
            Assert.AreEqual(3, store.CountBars("hkHSI", MarketDataStore.OneMinute));
            CollectionAssert.AreEqual(
                new[] { "1d", "60m", "5m" },
                MarketDataStore.Intervals.ToArray());
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void ReadBars_MaxBars_ReturnsNewestInAscendingOrder()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);
            var bars = SampleBars();
            store.UpsertBars("hkHSI", MarketDataStore.Hourly, bars, "primary");

            var latestTwo = store.ReadBars("hkHSI", MarketDataStore.Hourly, maxBars: 2);

            Assert.AreEqual(2, latestTwo.Count);
            Assert.AreEqual(bars[1].Time, latestTwo[0].Time);
            Assert.AreEqual(bars[2].Time, latestTwo[1].Time);
            Assert.AreEqual(bars[1].Close, latestTwo[0].Close, 1e-9);
            Assert.AreEqual(bars[2].Close, latestTwo[1].Close, 1e-9);
            Assert.AreEqual(3, store.CountBars("hkHSI", MarketDataStore.Hourly));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void CountBarsWithVolume_AndLatestBarTime_ReflectStoredBars()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);
            var start = new DateTime(2026, 1, 5, 10, 0, 0);
            var bars = new[]
            {
                new PriceBar(start, 10, 11, 9, 10.5, 0),
                new PriceBar(start.AddMinutes(5), 10.5, 12, 10, 11.5, 250),
                new PriceBar(start.AddMinutes(10), 11.5, 12.5, 11, 12.0, 0),
            };
            store.UpsertBars("hkHSI", MarketDataStore.FiveMinute, bars, "primary");

            Assert.AreEqual(3, store.CountBars("hkHSI", MarketDataStore.FiveMinute));
            Assert.AreEqual(1, store.CountBarsWithVolume("hkHSI", MarketDataStore.FiveMinute));
            Assert.AreEqual(start.AddMinutes(10), store.LatestBarTime("hkHSI", MarketDataStore.FiveMinute));
            Assert.IsNull(store.LatestBarTime("usAAPL", MarketDataStore.FiveMinute));
            Assert.AreEqual(0, store.CountBars("hkHSI", "bad"));
            Assert.AreEqual(0, store.CountBarsWithVolume("usAAPL", MarketDataStore.FiveMinute));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void SaveSyncState_ThenGetSyncState_RoundTrips()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);
            var success = new DateTime(2026, 1, 5, 3, 4, 5, DateTimeKind.Utc);
            var before = DateTime.UtcNow.AddSeconds(-2);

            store.SaveSyncState("hkHSI", MarketDataStore.Daily, "yahoo", success, 123.45, null);
            var afterFirst = DateTime.UtcNow.AddSeconds(2);

            var state = store.GetSyncState("hkHSI", MarketDataStore.Daily);
            Assert.IsNotNull(state);
            Assert.AreEqual("yahoo", state.Source);
            Assert.AreEqual(success, state.LastSuccessUtc);
            Assert.AreEqual(DateTimeKind.Utc, state.LastSuccessUtc.Kind);
            Assert.AreEqual(DateTimeKind.Utc, state.LastAttemptUtc.Kind);
            Assert.IsTrue(state.LastAttemptUtc >= before && state.LastAttemptUtc <= afterFirst);
            Assert.IsNull(state.Error);
            Assert.AreEqual(123.45, state.PreviousClose);

            var secondSuccess = success.AddHours(1);
            store.SaveSyncState("hkHSI", MarketDataStore.Daily, "stooq", secondSuccess, null, "timeout");

            var updated = store.GetSyncState("hkHSI", MarketDataStore.Daily);
            Assert.IsNotNull(updated);
            Assert.AreEqual("stooq", updated.Source);
            Assert.AreEqual(secondSuccess, updated.LastSuccessUtc);
            Assert.AreEqual("timeout", updated.Error);
            Assert.IsNull(updated.PreviousClose);

            Assert.IsNull(store.GetSyncState("usAAPL", MarketDataStore.Daily));
            Assert.IsNull(store.GetSyncState("hkHSI", "bad"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void DistinctSources_AreOrderedOrdinal()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);
            var start = new DateTime(2026, 1, 5, 10, 0, 0);

            store.UpsertBars("hkHSI", MarketDataStore.Daily,
                new[] { new PriceBar(start, 10, 11, 9, 10.5, 10) }, "zeta");
            store.UpsertBars("hkHSI", MarketDataStore.Daily,
                new[] { new PriceBar(start.AddDays(1), 10, 11, 9, 10.5, 10) }, "Alpha");
            store.UpsertBars("hkHSI", MarketDataStore.Daily,
                new[] { new PriceBar(start.AddDays(2), 10, 11, 9, 10.5, 10) }, "beta");
            store.UpsertBars("hkHSI", MarketDataStore.Daily,
                new[] { new PriceBar(start.AddDays(3), 10, 11, 9, 10.5, 10) }, "Alpha");

            CollectionAssert.AreEqual(
                new[] { "Alpha", "beta", "zeta" },
                store.DistinctSources("hkHSI", MarketDataStore.Daily).ToArray());
            Assert.AreEqual(0, store.DistinctSources("usAAPL", MarketDataStore.Daily).Count);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void RecordSourceRun_ThenRecentRuns_ReturnsNewestFirst()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);

            store.RecordSourceRun("hkHSI", MarketDataStore.Daily, "yahoo", "ok", 10, null);
            store.RecordSourceRun("hkHSI", MarketDataStore.Daily, "stooq", "error", 0, "boom");
            store.RecordSourceRun("hkHSI", MarketDataStore.Daily, "eastmoney", "ok", 12, "done");
            store.RecordSourceRun("hkHSI", MarketDataStore.Hourly, "other", "ok", 1, null);

            var runs = store.RecentRuns("hkHSI", MarketDataStore.Daily);

            Assert.AreEqual(3, runs.Count);
            Assert.AreEqual("eastmoney", runs[0].Source);
            Assert.AreEqual("ok", runs[0].Status);
            Assert.AreEqual(12, runs[0].Bars);
            Assert.AreEqual("done", runs[0].Message);
            Assert.AreEqual("hkHSI", runs[0].Symbol);
            Assert.AreEqual(MarketDataStore.Daily, runs[0].Interval);
            Assert.AreEqual(DateTimeKind.Utc, runs[0].RanAtUtc.Kind);

            Assert.AreEqual("stooq", runs[1].Source);
            Assert.AreEqual("error", runs[1].Status);
            Assert.AreEqual(0, runs[1].Bars);
            Assert.AreEqual("boom", runs[1].Message);

            Assert.AreEqual("yahoo", runs[2].Source);
            Assert.AreEqual(10, runs[2].Bars);
            Assert.IsNull(runs[2].Message);

            Assert.IsTrue(runs[0].RanAtUtc >= runs[2].RanAtUtc);

            var limited = store.RecentRuns("hkHSI", MarketDataStore.Daily, max: 2);
            Assert.AreEqual(2, limited.Count);
            Assert.AreEqual("eastmoney", limited[0].Source);
            Assert.AreEqual("stooq", limited[1].Source);

            Assert.AreEqual(0, store.RecentRuns("usAAPL", MarketDataStore.Daily).Count);
            Assert.AreEqual(0, store.RecentRuns("hkHSI", MarketDataStore.Daily, max: 0).Count);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [TestMethod]
    public void ReadBars_MissingSymbol_ReturnsEmpty()
    {
        var path = NewDatabasePath();
        try
        {
            var store = CreateInitialized(path);

            var bars = store.ReadBars("usAAPL", MarketDataStore.Daily);

            Assert.IsNotNull(bars);
            Assert.AreEqual(0, bars.Count);
            Assert.AreEqual(0, store.ReadBars("", MarketDataStore.Daily).Count);
            Assert.AreEqual(0, store.ReadBars("usAAPL", "bogus").Count);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }
}
