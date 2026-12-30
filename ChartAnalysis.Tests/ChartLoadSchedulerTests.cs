using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartLoadSchedulerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [TestMethod]
    public void LoadPriority_ShorterTimeframesComeFirst()
    {
        Assert.AreEqual(0, ChartTimeframes.LoadPriority(ChartTimeframe.OneDay));
        Assert.IsTrue(ChartTimeframes.LoadPriority(ChartTimeframe.OneDay)
            < ChartTimeframes.LoadPriority(ChartTimeframe.OneMonth));
        Assert.IsTrue(ChartTimeframes.LoadPriority(ChartTimeframe.OneMonth)
            < ChartTimeframes.LoadPriority(ChartTimeframe.ThreeMonths));
    }

    [TestMethod]
    public async Task RunAsync_LowerPriorityNumberRunsFirst()
    {
        var scheduler = new ChartLoadScheduler();
        var order = new List<int>();
        var orderGate = new object();
        var blockerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBlocker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var blocker = scheduler.RunAsync(0, async _ =>
        {
            blockerStarted.TrySetResult();
            await releaseBlocker.Task.ConfigureAwait(false);
            return 0;
        });
        await blockerStarted.Task.WaitAsync(Timeout).ConfigureAwait(false);

        Task<int> Enqueue(int priority) => scheduler.RunAsync(priority, _ =>
        {
            lock (orderGate) order.Add(priority);
            return Task.FromResult(priority);
        });

        var t3 = Enqueue(3);
        var t2 = Enqueue(2);
        var t1 = Enqueue(1);

        releaseBlocker.TrySetResult();
        await Task.WhenAll(blocker, t1, t2, t3).WaitAsync(Timeout).ConfigureAwait(false);

        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, order);
    }

    [TestMethod]
    public async Task RunAsync_SameTurnEnqueues_RunShortestFirstEvenWhenQueuedLast()
    {
        var scheduler = new ChartLoadScheduler();
        var order = new List<int>();
        var orderGate = new object();

        Task<int> Enqueue(int priority) => scheduler.RunAsync(priority, _ =>
        {
            lock (orderGate) order.Add(priority);
            return Task.FromResult(priority);
        });

        var t3 = Enqueue(3);
        var t2 = Enqueue(2);
        var t0 = Enqueue(0);

        await Task.WhenAll(t3, t2, t0).WaitAsync(Timeout).ConfigureAwait(false);

        CollectionAssert.AreEqual(new[] { 0, 2, 3 }, order);
    }

    [TestMethod]
    public async Task RunAsync_SamePriority_KeepsEnqueueOrder()
    {
        var scheduler = new ChartLoadScheduler();
        var order = new List<int>();
        var orderGate = new object();

        Task<int> Enqueue(int id) => scheduler.RunAsync(2, _ =>
        {
            lock (orderGate) order.Add(id);
            return Task.FromResult(id);
        });

        var t1 = Enqueue(1);
        var t2 = Enqueue(2);
        var t3 = Enqueue(3);

        await Task.WhenAll(t1, t2, t3).WaitAsync(Timeout).ConfigureAwait(false);

        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, order);
    }

    [TestMethod]
    public async Task RunAsync_RunsOneWorkAtATime()
    {
        var scheduler = new ChartLoadScheduler();
        var active = 0;
        var maxActive = 0;
        var gate = new object();

        Task<int> Enqueue(int id) => scheduler.RunAsync(id % 3, async _ =>
        {
            var now = Interlocked.Increment(ref active);
            lock (gate)
            {
                if (now > maxActive) maxActive = now;
            }

            await Task.Delay(10).ConfigureAwait(false);
            Interlocked.Decrement(ref active);
            return id;
        });

        var tasks = Enumerable.Range(0, 8).Select(Enqueue).ToArray();
        await Task.WhenAll(tasks).WaitAsync(Timeout).ConfigureAwait(false);

        Assert.AreEqual(1, maxActive);
    }

    [TestMethod]
    public async Task RunAsync_CancelledWhileQueued_NeverRunsAndCompletesCanceled()
    {
        var scheduler = new ChartLoadScheduler();
        var blockerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBlocker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var blocker = scheduler.RunAsync(0, async _ =>
        {
            blockerStarted.TrySetResult();
            await releaseBlocker.Task.ConfigureAwait(false);
            return 0;
        });
        await blockerStarted.Task.WaitAsync(Timeout).ConfigureAwait(false);

        using var cts = new CancellationTokenSource();
        var ran = false;
        var queued = scheduler.RunAsync(1, _ =>
        {
            ran = true;
            return Task.FromResult(1);
        }, cts.Token);
        var sentinel = scheduler.RunAsync(2, _ => Task.FromResult(2));

        cts.Cancel();

        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => queued)
            .WaitAsync(Timeout).ConfigureAwait(false);

        releaseBlocker.TrySetResult();
        await Task.WhenAll(blocker, sentinel).WaitAsync(Timeout).ConfigureAwait(false);

        Assert.IsFalse(ran);
    }

    [TestMethod]
    public async Task RunAsync_AlreadyCancelledToken_ReturnsCanceledWithoutRunningOrEnqueueing()
    {
        var scheduler = new ChartLoadScheduler();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var ran = false;
        var task = scheduler.RunAsync(0, _ =>
        {
            ran = true;
            return Task.FromResult(1);
        }, cts.Token);

        Assert.IsTrue(task.IsCanceled);
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => task)
            .WaitAsync(Timeout).ConfigureAwait(false);

        var sentinel = await scheduler.RunAsync(0, _ => Task.FromResult(7))
            .WaitAsync(Timeout).ConfigureAwait(false);
        Assert.AreEqual(7, sentinel);
        Assert.IsFalse(ran);
    }

    [TestMethod]
    public async Task RunAsync_WorkThrowsOperationCanceledWithCancelledToken_CompletesCanceledAndNextItemRuns()
    {
        var scheduler = new ChartLoadScheduler();
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var cancelledWork = scheduler.RunAsync(0, async ct =>
        {
            started.TrySetResult();
            cts.Cancel();
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            return 1;
        }, cts.Token);
        await started.Task.WaitAsync(Timeout).ConfigureAwait(false);

        var next = scheduler.RunAsync(1, _ => Task.FromResult(42));

        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => cancelledWork)
            .WaitAsync(Timeout).ConfigureAwait(false);

        var result = await next.WaitAsync(Timeout).ConfigureAwait(false);
        Assert.AreEqual(42, result);
    }

    [TestMethod]
    public async Task RunAsync_WorkException_PropagatesAndNextItemStillRuns()
    {
        var scheduler = new ChartLoadScheduler();

        var failing = scheduler.RunAsync<int>(0, _ => throw new InvalidOperationException("boom"));
        var next = scheduler.RunAsync(1, _ => Task.FromResult(42));

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => failing)
            .WaitAsync(Timeout).ConfigureAwait(false);

        var result = await next.WaitAsync(Timeout).ConfigureAwait(false);
        Assert.AreEqual(42, result);
    }

    [TestMethod]
    public async Task RunAsync_ResultIsReturnedToCaller()
    {
        var scheduler = new ChartLoadScheduler();

        var result = await scheduler.RunAsync(0, _ => Task.FromResult("ok"))
            .WaitAsync(Timeout).ConfigureAwait(false);

        Assert.AreEqual("ok", result);
    }
}
