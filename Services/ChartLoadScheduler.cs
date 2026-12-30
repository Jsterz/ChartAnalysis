using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ChartAnalysis.Services;

/// <summary>
/// Serializes chart-loading work across all chart panes and starts the shortest pending
/// timeframe first.
/// </summary>
public sealed class ChartLoadScheduler
{
    /// <summary>Shared scheduler used by all chart panes.</summary>
    public static ChartLoadScheduler Shared { get; } = new();

    /// <summary>
    /// Delay applied when the scheduler is idle so items enqueued in the same UI turn are
    /// batched before the lowest-priority one is chosen.
    /// </summary>
    internal static readonly TimeSpan StartSettleDelay = TimeSpan.FromMilliseconds(50);

    private readonly object _gate = new();
    private readonly List<WorkItem> _queue = new();
    private long _nextSequence;
    private bool _running;
    private bool _settling;

    /// <summary>
    /// Queues <paramref name="work"/> and returns a task for its result. At most one work item
    /// runs at a time; the lowest <paramref name="priority"/> number runs first, with enqueue
    /// order breaking ties.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is null.</exception>
    public Task<T> RunAsync<T>(
        int priority,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        if (work is null) throw new ArgumentNullException(nameof(work));

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.IsCancellationRequested)
        {
            tcs.TrySetCanceled(cancellationToken);
            return tcs.Task;
        }

        Func<CancellationToken, Task> execute = async ct =>
        {
            try
            {
                var result = await work(ct).ConfigureAwait(false);
                tcs.TrySetResult(result);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        };

        var item = new WorkItem(
            priority,
            cancellationToken,
            execute,
            () => tcs.TrySetCanceled(cancellationToken));
        bool startSettle;
        lock (_gate)
        {
            item.Sequence = _nextSequence++;
            item.State = WorkItemState.Queued;
            _queue.Add(item);
            startSettle = !_running && !_settling;
            if (startSettle) _settling = true;
        }

        item.SetRegistration(cancellationToken.Register(() => OnQueuedCancelled(item)));

        if (startSettle)
        {
            _ = SettleAndStartAsync();
        }

        return tcs.Task;
    }

    private async Task SettleAndStartAsync()
    {
        await Task.Delay(StartSettleDelay).ConfigureAwait(false);

        WorkItem? next = null;
        lock (_gate)
        {
            _settling = false;
            if (!_running && _queue.Count > 0)
            {
                next = TakeNextLocked();
                _running = true;
            }
        }

        if (next is not null) StartWork(next);
    }

    private void OnQueuedCancelled(WorkItem item)
    {
        bool removed;
        lock (_gate)
        {
            removed = item.State == WorkItemState.Queued;
            if (removed)
            {
                _queue.Remove(item);
                item.State = WorkItemState.Done;
            }
        }

        item.DisposeRegistration();
        if (removed) item.Cancel();
    }

    private WorkItem TakeNextLocked()
    {
        var bestIndex = 0;
        for (var i = 1; i < _queue.Count; i++)
        {
            var candidate = _queue[i];
            var best = _queue[bestIndex];
            if (candidate.Priority < best.Priority
                || (candidate.Priority == best.Priority && candidate.Sequence < best.Sequence))
            {
                bestIndex = i;
            }
        }

        var item = _queue[bestIndex];
        _queue.RemoveAt(bestIndex);
        item.State = WorkItemState.Running;
        return item;
    }

    private void StartWork(WorkItem item)
    {
        item.DisposeRegistration();

        // A token may have been cancelled while the item was queued but before its
        // registration callback could take the lock; never invoke work for such an item.
        if (item.Token.IsCancellationRequested)
        {
            item.Cancel();
            FinishItem(item);
            return;
        }

        _ = Task.Run(() => RunItemAsync(item));
    }

    private async Task RunItemAsync(WorkItem item)
    {
        try
        {
            await item.Execute(item.Token).ConfigureAwait(false);
        }
        finally
        {
            FinishItem(item);
        }
    }

    private void FinishItem(WorkItem item)
    {
        WorkItem? next = null;
        lock (_gate)
        {
            item.State = WorkItemState.Done;
            if (_queue.Count > 0)
            {
                next = TakeNextLocked();
            }
            else
            {
                _running = false;
            }
        }

        if (next is not null) StartWork(next);
    }

    private enum WorkItemState
    {
        Queued,
        Running,
        Done,
    }

    private sealed class WorkItem
    {
        private CancellationTokenRegistration _registration;
        private int _registrationClosed;

        public WorkItem(
            int priority,
            CancellationToken token,
            Func<CancellationToken, Task> execute,
            Action cancel)
        {
            Priority = priority;
            Token = token;
            Execute = execute;
            Cancel = cancel;
        }

        public int Priority { get; }
        public long Sequence { get; set; }
        public CancellationToken Token { get; }
        public Func<CancellationToken, Task> Execute { get; }
        public Action Cancel { get; }
        public WorkItemState State { get; set; }

        public void SetRegistration(CancellationTokenRegistration registration)
        {
            _registration = registration;
            if (Volatile.Read(ref _registrationClosed) != 0)
            {
                registration.Dispose();
            }
        }

        public void DisposeRegistration()
        {
            if (Interlocked.Exchange(ref _registrationClosed, 1) == 0)
            {
                _registration.Dispose();
            }
        }
    }
}
