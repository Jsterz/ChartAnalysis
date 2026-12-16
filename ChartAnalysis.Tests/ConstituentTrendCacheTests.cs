using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Tests for Slice 12: the throttled single-flight trend cache behind the
/// heavyweight sparklines. Covers coalescing of concurrent requests for one
/// symbol, the four-request fetch limiter, ten-minute cache expiry through an
/// injected clock, the never-cache-failures retry rule, caller-cancellation
/// semantics, and CancelAll's shutdown guarantees.
/// </summary>
[TestClass]
public sealed class ConstituentTrendCacheTests
{
    private static DailyPrice Price(int day, double close) =>
        new(new DateTime(2026, 1, 1).AddDays(day), close, close, close, close, 1000);

    private static DateTimeOffset Time(int minutes) =>
        new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero).AddMinutes(minutes);

    /// <summary>Awaits <paramref name="action"/> and returns the exception it threw.</summary>
    private static async Task<Exception> ExpectFailureAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            return exception;
        }

        Assert.Fail("The call was expected to throw, but it completed.");
        return null!;
    }

    /// <summary>Polls a condition that may complete on a pool thread; fails after ten seconds.</summary>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("Timed out waiting for the expected condition.");
            }

            await Task.Delay(10);
        }
    }

    // ------------------------------------------------------------ single flight

    [TestMethod]
    public async Task GetClosesAsync_ConcurrentCallsForOneSymbol_ShareASingleFetch()
    {
        var loader = new GatedHistoryLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);

        var first = cache.GetClosesAsync("hk00700");
        // A second caller while the first fetch is still in the air joins it;
        // different casing must still hit the same in-flight request.
        var second = cache.GetClosesAsync("HK00700");

        Assert.AreEqual(1, loader.CallCount, "Concurrent callers must not trigger a second fetch.");
        Assert.IsFalse(first.IsCompleted);
        Assert.IsFalse(second.IsCompleted);

        loader.CompleteCall(0, 321.0);

        var firstCloses = await first;
        var secondCloses = await second;

        Assert.AreEqual(1, loader.CallCount, "Releasing the shared fetch must not start another one.");
        Assert.IsTrue(firstCloses.SequenceEqual(new[] { 321.0, 322.0 }));
        Assert.IsTrue(secondCloses.SequenceEqual(new[] { 321.0, 322.0 }));

        // The successful fetch is cached, so a later row load is free.
        var later = await cache.GetClosesAsync("hk00700");
        Assert.AreEqual(1, loader.CallCount);
        Assert.IsTrue(later.SequenceEqual(new[] { 321.0, 322.0 }));
    }

    // ------------------------------------------------------- concurrency limit

    [TestMethod]
    public async Task GetClosesAsync_ManySymbols_NeverExceedFourConcurrentFetches()
    {
        var loader = new GatedHistoryLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);
        var symbols = Enumerable.Range(1, 5).Select(i => $"hk0000{i}").ToArray();

        var tasks = symbols.Select(symbol => cache.GetClosesAsync(symbol)).ToList();

        // Only four history requests may run at once; the fifth queues behind
        // the limiter instead of hitting the feed.
        Assert.AreEqual(4, loader.CallCount, "The fifth fetch must wait for a limiter slot.");
        Assert.AreEqual(4, loader.MaxConcurrent);
        Assert.IsFalse(tasks[4].IsCompleted);

        // Freeing one slot lets exactly the queued fifth fetch through.
        loader.CompleteCall(0, 100.0);
        await WaitForAsync(() => loader.CallCount == 5);

        Assert.AreEqual(4, loader.MaxConcurrent, "The freed slot must not raise the concurrency high-water mark.");

        for (var i = 1; i < 5; i++)
        {
            loader.CompleteCall(i, 100.0 + i);
        }

        var results = await Task.WhenAll(tasks);

        Assert.AreEqual(5, loader.CallCount);
        Assert.AreEqual(4, loader.MaxConcurrent, "No moment may exceed four in-flight requests.");
        for (var i = 0; i < 5; i++)
        {
            Assert.IsTrue(
                results[i].SequenceEqual(new[] { 100.0 + i, 101.0 + i }),
                $"Symbol {symbols[i]} must receive its own closes, not another row's.");
        }
    }

    // -------------------------------------------------------- ten-minute cache

    [TestMethod]
    public async Task GetClosesAsync_SuccessfulResult_IsCachedForTenMinutesViaInjectedClock()
    {
        var now = Time(0);
        var loader = new ScriptedLoader();
        var cache = new ConstituentTrendCache(loader.Invoke, () => now);

        loader.QueueValues(10.0, 11.0, 12.0);
        var first = await cache.GetClosesAsync("sh600519");

        Assert.AreEqual(1, loader.CallCount);
        Assert.IsTrue(first.SequenceEqual(new[] { 10.0, 11.0, 12.0 }));

        // Nine minutes and 59 seconds later the closes are still fresh.
        now = Time(9).AddSeconds(59);
        var cached = await cache.GetClosesAsync("sh600519");
        Assert.AreEqual(1, loader.CallCount, "A fresh entry must be served from the cache without a fetch.");
        Assert.IsTrue(cached.SequenceEqual(new[] { 10.0, 11.0, 12.0 }));

        // Case-insensitive symbols are the same feed request.
        var upperCased = await cache.GetClosesAsync("SH600519");
        Assert.AreEqual(1, loader.CallCount);
        Assert.IsTrue(upperCased.SequenceEqual(new[] { 10.0, 11.0, 12.0 }));

        // Ten minutes after the fetch the entry is stale and must be refetched.
        now = Time(10);
        loader.QueueValues(20.0, 21.0, 22.0);
        var refreshed = await cache.GetClosesAsync("sh600519");

        Assert.AreEqual(2, loader.CallCount, "An expired entry must trigger a new fetch.");
        Assert.IsTrue(refreshed.SequenceEqual(new[] { 20.0, 21.0, 22.0 }));
    }

    // ---------------------------------------------------- never cache failures

    [TestMethod]
    public async Task GetClosesAsync_EmptyResult_IsReturnedButNeverCached()
    {
        var loader = new ScriptedLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);
        loader.QueueEmpty();
        loader.QueueValues(5.0, 6.0);

        var first = await cache.GetClosesAsync("usAAPL");
        Assert.AreEqual(0, first.Count, "The empty payload must still reach the caller (blank sparkline).");

        // An empty result is not cached: the next row load retries the feed.
        var second = await cache.GetClosesAsync("usAAPL");
        Assert.AreEqual(2, loader.CallCount, "An empty result must be retried, not replayed.");
        Assert.IsTrue(second.SequenceEqual(new[] { 5.0, 6.0 }));

        // The good payload is cached once it arrives.
        var third = await cache.GetClosesAsync("usAAPL");
        Assert.AreEqual(2, loader.CallCount);
        Assert.IsTrue(third.SequenceEqual(new[] { 5.0, 6.0 }));
    }

    [TestMethod]
    public async Task GetClosesAsync_FailedFetch_PropagatesAndRetriesOnNextCall()
    {
        var loader = new ScriptedLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);
        loader.QueueFailure();
        loader.QueueValues(1.0, 2.0);

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => cache.GetClosesAsync("usGS"));

        // Failures are never cached: the next call fetches again.
        var second = await cache.GetClosesAsync("usGS");
        Assert.AreEqual(2, loader.CallCount, "A failed fetch must be retried on the next call.");
        Assert.IsTrue(second.SequenceEqual(new[] { 1.0, 2.0 }));
    }

    [TestMethod]
    public async Task GetClosesAsync_FewerThanTwoFiniteCloses_IsNotCached()
    {
        var loader = new ScriptedLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);

        // Two rows but only one finite close: useless for a sparkline, so it is
        // handed back uncached and the next call refetches.
        loader.QueueValues(double.NaN, 5.0);
        var first = await cache.GetClosesAsync("hk00005");
        Assert.AreEqual(2, first.Count);
        Assert.IsTrue(double.IsNaN(first[0]), "The raw non-finite close must reach the caller untouched.");

        loader.QueueValues(7.0, 8.0);
        var second = await cache.GetClosesAsync("hk00005");
        Assert.AreEqual(2, loader.CallCount, "A single finite close must not be cached.");
        Assert.IsTrue(second.SequenceEqual(new[] { 7.0, 8.0 }));

        var third = await cache.GetClosesAsync("hk00005");
        Assert.AreEqual(2, loader.CallCount);
        Assert.IsTrue(third.SequenceEqual(new[] { 7.0, 8.0 }));
    }

    // ------------------------------------------------------ caller cancellation

    [TestMethod]
    public async Task GetClosesAsync_CallerCancellation_AbandonsOnlyThatCaller()
    {
        var loader = new GatedHistoryLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);
        using var caller = new CancellationTokenSource();

        var abandoned = cache.GetClosesAsync("hk00700", caller.Token);
        var survivor = cache.GetClosesAsync("hk00700");
        Assert.AreEqual(1, loader.CallCount);

        caller.Cancel();

        var failure = await ExpectFailureAsync(() => abandoned);
        Assert.IsInstanceOfType(failure, typeof(OperationCanceledException));
        Assert.IsTrue(abandoned.IsCanceled);

        // The caller left, but the shared fetch was not cancelled and the
        // surviving caller still gets the result.
        Assert.AreEqual(1, loader.CallCount, "Caller cancellation must not cancel the shared fetch.");
        Assert.IsFalse(survivor.IsCompleted);

        loader.CompleteCall(0, 42.0);
        var survivorCloses = await survivor;
        Assert.IsTrue(survivorCloses.SequenceEqual(new[] { 42.0, 43.0 }));

        // The fetch still landed in the cache even though one caller left.
        var latecomer = await cache.GetClosesAsync("hk00700");
        Assert.AreEqual(1, loader.CallCount);
        Assert.IsTrue(latecomer.SequenceEqual(new[] { 42.0, 43.0 }));
    }

    [TestMethod]
    public async Task GetClosesAsync_AlreadyCancelledCaller_ThrowsWithoutStartingAFetch()
    {
        var loader = new GatedHistoryLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);
        using var caller = new CancellationTokenSource();
        caller.Cancel();

        var failure = await ExpectFailureAsync(() => cache.GetClosesAsync("hk00700", caller.Token));

        Assert.IsInstanceOfType(failure, typeof(OperationCanceledException));
        Assert.AreEqual(0, loader.CallCount, "A cancelled caller must not start shared work.");
    }

    // ------------------------------------------------------------------ CancelAll

    [TestMethod]
    public async Task CancelAll_CancelsEveryInFlightFetch()
    {
        var loader = new GatedHistoryLoader(honorCancellation: true);
        var cache = new ConstituentTrendCache(loader.Invoke);

        var first = cache.GetClosesAsync("hk00700");
        var second = cache.GetClosesAsync("usAAPL");
        Assert.AreEqual(2, loader.CallCount);

        cache.CancelAll();

        var firstFailure = await ExpectFailureAsync(() => first);
        var secondFailure = await ExpectFailureAsync(() => second);

        Assert.IsInstanceOfType(firstFailure, typeof(OperationCanceledException));
        Assert.IsInstanceOfType(secondFailure, typeof(OperationCanceledException));
        Assert.IsTrue(first.IsCanceled);
        Assert.IsTrue(second.IsCanceled);
    }

    [TestMethod]
    public async Task CancelAll_PreventsStaleCompletionsFromBeingCached()
    {
        // This loader ignores its cancellation token, so an in-air fetch can
        // only "finish" when the test releases its gate after CancelAll.
        var loader = new GatedHistoryLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);

        var stale = cache.GetClosesAsync("hk00700");
        Assert.AreEqual(1, loader.CallCount);

        cache.CancelAll();
        loader.CompleteCall(0, 99.0);

        // The stale values are neither delivered nor cached.
        var failure = await ExpectFailureAsync(() => stale);
        Assert.IsInstanceOfType(failure, typeof(OperationCanceledException));

        var fresh = cache.GetClosesAsync("hk00700");
        Assert.AreEqual(2, loader.CallCount, "A post-shutdown call must fetch again, not read the stale cache.");

        loader.CompleteCall(1, 77.0);
        var freshCloses = await fresh;
        Assert.IsTrue(freshCloses.SequenceEqual(new[] { 77.0, 78.0 }));

        // The fresh result is cached normally; the instance stays usable.
        var after = await cache.GetClosesAsync("hk00700");
        Assert.AreEqual(2, loader.CallCount);
        Assert.IsTrue(after.SequenceEqual(new[] { 77.0, 78.0 }));
    }

    // ------------------------------------------------------------- input shaping

    [TestMethod]
    public async Task GetClosesAsync_TrimsSymbolsAndIgnoresBlankOnes()
    {
        var loader = new ScriptedLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);
        loader.QueueValues(1.0, 2.0);

        var closes = await cache.GetClosesAsync("  hk00700  ");
        Assert.AreEqual("hk00700", loader.Symbols.Single(), "The loader must receive the trimmed symbol.");
        Assert.IsTrue(closes.SequenceEqual(new[] { 1.0, 2.0 }));

        // Blank and null symbols never touch the feed.
        Assert.AreEqual(0, (await cache.GetClosesAsync("   ")).Count);
        Assert.AreEqual(0, (await cache.GetClosesAsync(null!)).Count);
        Assert.AreEqual(1, loader.CallCount);
    }

    [TestMethod]
    public async Task GetClosesAsync_OrdersAscendingAndCapsAtTheThirtyMostRecentCloses()
    {
        var loader = new ScriptedLoader();
        var cache = new ConstituentTrendCache(loader.Invoke);

        // 35 rows delivered newest-first, closes 35..1: the cache must return
        // the 30 most recent sessions in ascending order (6..35).
        loader.Queue(() => Enumerable.Range(0, 35).Select(i => Price(34 - i, 35 - i)).ToArray());

        var closes = await cache.GetClosesAsync("hk00700");

        Assert.AreEqual(30, closes.Count);
        Assert.AreEqual(6.0, closes[0], "The oldest kept close must come first.");
        Assert.AreEqual(35.0, closes[^1], "The newest close must come last.");
        for (var i = 1; i < closes.Count; i++)
        {
            Assert.IsTrue(closes[i] > closes[i - 1], "Closes must be sorted ascending.");
        }

        // The shaped result is a cacheable success.
        await cache.GetClosesAsync("hk00700");
        Assert.AreEqual(1, loader.CallCount);
    }

    // --------------------------------------------------------------- loader wiring

    [TestMethod]
    public void CreateLoader_WiresThirtyTradingDaysForProduction()
    {
        Assert.AreEqual(30, ConstituentTrendCache.TradingDays);

        // The delegate binds StockQuoteService.GetDailyHistoryAsync with the
        // sparkline's window without capturing a stale symbol.
        var loader = ConstituentTrendCache.CreateLoader(new StockQuoteService());
        Assert.IsNotNull(loader);
    }

    // ------------------------------------------------------------------ test doubles

    /// <summary>
    /// Test double for the history loader: every call parks on a manual gate so
    /// the test decides when (and whether) each fetch completes, while tracking
    /// the high-water mark of concurrently running calls. Gates use default
    /// (inline) continuations so releasing one from the test thread completes
    /// the whole downstream pipeline deterministically.
    /// </summary>
    private sealed class GatedHistoryLoader
    {
        private readonly bool _honorCancellation;
        private readonly object _gate = new();
        private readonly List<string> _symbols = new();
        private readonly List<TaskCompletionSource<IReadOnlyList<DailyPrice>>> _gates = new();
        private int _concurrent;
        private int _maxConcurrent;

        public GatedHistoryLoader(bool honorCancellation = false) =>
            _honorCancellation = honorCancellation;

        public int CallCount
        {
            get
            {
                lock (_gate)
                {
                    return _symbols.Count;
                }
            }
        }

        public int MaxConcurrent
        {
            get
            {
                lock (_gate)
                {
                    return _maxConcurrent;
                }
            }
        }

        public Task<IReadOnlyList<DailyPrice>> Invoke(string symbol, CancellationToken cancellationToken)
        {
            TaskCompletionSource<IReadOnlyList<DailyPrice>> gate;
            lock (_gate)
            {
                _symbols.Add(symbol);
                _concurrent++;
                _maxConcurrent = Math.Max(_maxConcurrent, _concurrent);
                gate = new TaskCompletionSource<IReadOnlyList<DailyPrice>>();
                _gates.Add(gate);
            }

            if (_honorCancellation)
            {
                cancellationToken.Register(() => gate.TrySetCanceled(cancellationToken));
            }

            // A call counts as active until its gate resolves. The wrapper propagates
            // the gate's outcome verbatim (result, cancellation, fault) so the cache
            // observes the original exception instead of a ContinueWith-wrapped
            // AggregateException when the gate is cancelled.
            var wrapper = new TaskCompletionSource<IReadOnlyList<DailyPrice>>();
            _ = gate.Task.ContinueWith(
                completed =>
                {
                    lock (_gate)
                    {
                        _concurrent--;
                    }

                    if (completed.IsCompletedSuccessfully)
                    {
                        wrapper.TrySetResult(completed.Result);
                    }
                    else if (completed.IsCanceled)
                    {
                        wrapper.TrySetCanceled();
                    }
                    else
                    {
                        wrapper.TrySetException(completed.Exception!.InnerExceptions);
                    }
                },
                TaskContinuationOptions.ExecuteSynchronously);
            return wrapper.Task;
        }

        public void CompleteCall(int index, double close) =>
            // Two rows (two finite closes) so a completed call is cacheable, matching
            // the production payloads the cache is designed to keep for ten minutes.
            _gates[index].TrySetResult(new[]
            {
                Price(index, close),
                Price(index + 1000, close + 1),
            });
    }

    /// <summary>
    /// Test double that runs a scripted sequence of responses (values, empties,
    /// failures) synchronously, one step per call. Exhausting the script yields
    /// an empty payload so an unexpected extra fetch shows up as a short result.
    /// </summary>
    private sealed class ScriptedLoader
    {
        private readonly Queue<Func<IReadOnlyList<DailyPrice>>> _steps = new();

        public int CallCount { get; private set; }

        public List<string> Symbols { get; } = new();

        public ScriptedLoader Queue(Func<IReadOnlyList<DailyPrice>> step)
        {
            _steps.Enqueue(step);
            return this;
        }

        public ScriptedLoader QueueValues(params double[] closes) =>
            Queue(() => closes.Select((close, index) => Price(index, close)).ToArray());

        public ScriptedLoader QueueEmpty() =>
            Queue(() => Array.Empty<DailyPrice>());

        public ScriptedLoader QueueFailure() =>
            Queue(() => throw new InvalidOperationException("history feed unavailable"));

        public Task<IReadOnlyList<DailyPrice>> Invoke(string symbol, CancellationToken cancellationToken)
        {
            CallCount++;
            Symbols.Add(symbol);
            var step = _steps.Count > 0 ? _steps.Dequeue() : static () => Array.Empty<DailyPrice>();
            return Task.FromResult(step());
        }
    }
}
