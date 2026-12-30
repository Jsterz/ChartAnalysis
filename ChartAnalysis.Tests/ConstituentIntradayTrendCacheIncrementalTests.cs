using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Tests for Slice 9: the heavyweight sparkline cache keeps the latest merged
/// ChartSeries per symbol so expired entries and retries can request an
/// incremental delta from the chart data service.
/// </summary>
[TestClass]
public sealed class ConstituentIntradayTrendCacheIncrementalTests
{
    private static DateTimeOffset Time(int seconds) =>
        new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero).AddSeconds(seconds);

    private static ChartSeries Series(string symbol, int day, params double[] closes)
    {
        var bars = closes
            .Select((close, index) => new PriceBar(
                new DateTime(2026, 1, 1).AddDays(day).AddMinutes(5 * index),
                close,
                close,
                close,
                close,
                1000))
            .ToArray();
        return new ChartSeries(
            symbol,
            symbol,
            ChartTimeframe.OneDay,
            bars,
            "Yahoo",
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            isIntraday: true,
            barMinutes: 5);
    }

    [TestMethod]
    public async Task FirstCall_ReceivesNullKnownSeries()
    {
        var loader = new RecordingLoader();
        var cache = new ConstituentIntradayTrendCache(loader.Invoke);
        loader.QueueSeries(Series("hk00700", 0, 10.0, 11.0));

        var closes = await cache.GetClosesAsync("hk00700");

        Assert.AreEqual(1, loader.Calls.Count);
        Assert.IsNull(loader.Calls[0].Known, "The first fetch must start with no known series.");
        Assert.IsTrue(closes.SequenceEqual(new[] { 10.0, 11.0 }));
    }

    [TestMethod]
    public async Task ExpiredEntry_TriggersDeltaCallWithStoredSeriesAndReturnsMergedCloses()
    {
        var now = Time(0);
        var loader = new RecordingLoader();
        var cache = new ConstituentIntradayTrendCache(loader.Invoke, () => now);

        var first = Series("hk00700", 0, 10.0, 11.0);
        var merged = Series("hk00700", 1, 12.0, 13.0);
        loader.QueueSeries(first);
        loader.QueueSeries(merged);

        await cache.GetClosesAsync("hk00700");
        now = Time(5);
        var closes = await cache.GetClosesAsync("hk00700");

        Assert.AreEqual(2, loader.Calls.Count, "Expiry must trigger a delta call.");
        Assert.AreSame(first, loader.Calls[1].Known, "The delta call must receive the stored series.");
        Assert.IsTrue(closes.SequenceEqual(new[] { 12.0, 13.0 }));
    }

    [TestMethod]
    public async Task CancelAll_ClearsSeriesMapSoNextCallStartsFromNull()
    {
        var loader = new RecordingLoader();
        var cache = new ConstituentIntradayTrendCache(loader.Invoke);
        loader.QueueSeries(Series("hk00700", 0, 10.0, 11.0));
        loader.QueueSeries(Series("hk00700", 0, 20.0, 21.0));

        await cache.GetClosesAsync("hk00700");
        cache.CancelAll();
        var closes = await cache.GetClosesAsync("hk00700");

        Assert.AreEqual(2, loader.Calls.Count);
        Assert.IsNull(loader.Calls[1].Known, "CancelAll must forget the stored series.");
        Assert.IsTrue(closes.SequenceEqual(new[] { 20.0, 21.0 }));
    }

    [TestMethod]
    public async Task FailedDelta_KeepsKnownSeriesForNextAttempt()
    {
        var now = Time(0);
        var loader = new RecordingLoader();
        var cache = new ConstituentIntradayTrendCache(loader.Invoke, () => now);

        var first = Series("hk00700", 0, 10.0, 11.0);
        var retried = Series("hk00700", 1, 12.0);
        loader.QueueSeries(first);
        loader.QueueFailure();
        loader.QueueSeries(retried);

        await cache.GetClosesAsync("hk00700");
        now = Time(5);

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => cache.GetClosesAsync("hk00700"));

        now = Time(10);
        var closes = await cache.GetClosesAsync("hk00700");

        Assert.AreEqual(3, loader.Calls.Count);
        Assert.AreSame(first, loader.Calls[1].Known);
        Assert.AreSame(first, loader.Calls[2].Known, "A failed delta must keep the last series for the retry.");
        Assert.IsTrue(closes.SequenceEqual(new[] { 12.0 }));
    }

    private sealed class RecordingLoader
    {
        private readonly Queue<Func<string, ChartSeries?, ChartSeries?>> _steps = new();

        public List<(string Symbol, ChartSeries? Known)> Calls { get; } = new();

        public RecordingLoader QueueSeries(ChartSeries series) =>
            Queue((_, _) => series);

        public RecordingLoader QueueFailure() =>
            Queue((_, _) => throw new InvalidOperationException("delta failed"));

        private RecordingLoader Queue(Func<string, ChartSeries?, ChartSeries?> step)
        {
            _steps.Enqueue(step);
            return this;
        }

        public Task<ChartSeries?> Invoke(string symbol, ChartSeries? known, CancellationToken cancellationToken)
        {
            Calls.Add((symbol, known));
            var step = _steps.Count > 0 ? _steps.Dequeue() : (_, _) => null;
            return Task.FromResult(step(symbol, known));
        }
    }
}
