namespace ChartAnalysis.Services;

/// <summary>
/// Enforces a single running instance of the app per user session.
///
/// The mutex/event names are fixed strings, deliberately not derived from the
/// executable path or file name: launching a copy of the EXE from a different
/// folder (or under a different name) must still find the instance that is
/// already open. The primary instance owns the mutex for its whole lifetime
/// and listens on the show event; a later launch fails to acquire the mutex,
/// sets the event so the primary brings its window to the front (restoring
/// it from the tray/minimized state), and exits without ever creating a
/// window of its own.
/// </summary>
internal sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = @"Local\ChartAnalysis.SingleInstance";
    private const string ShowEventName = @"Local\ChartAnalysis.SingleInstance.Show";

    // Must match MainWindow.Title in MainWindow.xaml. Used only as a fallback
    // to focus an instance that predates the show-event listener (e.g. an
    // older EXE still running when a newer copy is launched).
    private const string MainWindowTitle = "Chart Analysis AI";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private CancellationTokenSource? _listenCts;
    private bool _ownsMutex;
    private bool _disposed;

    /// <summary>
    /// Tries to become the primary instance. Returns the owning service when
    /// this process is the first (and only) instance; otherwise signals the
    /// running instance to come to the front and returns null.
    /// Must be called on the main/UI thread: the mutex is acquired and
    /// released on that thread.
    /// </summary>
    public static SingleInstanceService? TryBecomePrimary()
    {
        var service = new SingleInstanceService();
        if (service.TryAcquire())
        {
            return service;
        }

        service.Dispose();
        TrySignalExistingInstance();
        return null;
    }

    private bool TryAcquire()
    {
        _mutex = new Mutex(false, MutexName, out _);

        bool acquired;
        try
        {
            acquired = _mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // The previous owner died without releasing the mutex; ownership
            // has been granted to this process anyway.
            acquired = true;
        }

        _ownsMutex = acquired;
        if (!acquired)
        {
            return false;
        }

        // Created only by the primary, after acquiring the mutex, and before
        // its window exists - so a second launch that can open this event
        // knows a listener-capable primary is starting up (AutoReset latches
        // the signal until the listener consumes it).
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        return true;
    }

    /// <summary>
    /// Starts a background listener that invokes <paramref name="showRequested"/>
    /// (on whatever thread this callback marshals to - the app passes a
    /// Dispatcher.BeginInvoke) each time a later launch asks to be shown.
    /// </summary>
    public void StartListening(Action showRequested)
    {
        _listenCts = new CancellationTokenSource();
        var token = _listenCts.Token;
        var showEvent = _showEvent!;

        Task.Run(() =>
        {
            while (!token.IsCancellationRequested)
            {
                bool signaled;
                try
                {
                    // Bounded wait so shutdown is noticed without disposing a
                    // handle another thread may be waiting on.
                    signaled = showEvent.WaitOne(200);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (token.IsCancellationRequested)
                {
                    break;
                }

                if (!signaled)
                {
                    continue;
                }

                try
                {
                    showRequested();
                }
                catch
                {
                    // Keep listening (e.g. the window is mid-shutdown); the
                    // next launch simply signals again.
                }
            }
        }, token);
    }

    /// <summary>
    /// Asks the already-running instance to come to the front: sets its show
    /// event when it has a listener, otherwise falls back to finding its
    /// window by title and focusing it directly. Retries briefly to cover a
    /// primary that has acquired the mutex but not yet created the event or
    /// shown its window.
    /// </summary>
    private static void TrySignalExistingInstance()
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(ShowEventName);
                showEvent.Set();

                // The primary restores its window on the signal, but as a
                // background process it can be blocked by the foreground
                // lock. This process was just launched by the user, so it
                // holds foreground rights: once the window is visible again,
                // help put it in the foreground from here as well.
                TryFocusExistingWindowAfterSignal();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // No listener-capable primary (yet) - try the window fallback.
            }
            catch (UnauthorizedAccessException)
            {
                // Fall through to the window fallback below.
            }

            if (TryFocusExistingWindow())
            {
                return;
            }

            Thread.Sleep(20);
        }
    }

    /// <summary>
    /// Best-effort foregrounding after the show event was set: waits briefly
    /// for the primary to restore a tray-hidden/minimized window, then focuses
    /// it if visible. Never shows a hidden window itself - visibility stays
    /// the primary's job (WPF Show/Hide state) via the event.
    /// </summary>
    private static void TryFocusExistingWindowAfterSignal()
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            var handle = NativeMethods.FindWindow(null, MainWindowTitle);
            if (handle != IntPtr.Zero
                && NativeMethods.IsWindow(handle)
                && NativeMethods.IsWindowVisible(handle))
            {
                TryFocus(handle);
                return;
            }

            Thread.Sleep(20);
        }
    }

    private static bool TryFocusExistingWindow()
    {
        var handle = NativeMethods.FindWindow(null, MainWindowTitle);
        if (handle == IntPtr.Zero || !NativeMethods.IsWindow(handle))
        {
            return false;
        }

        if (NativeMethods.IsIconic(handle))
        {
            NativeMethods.ShowWindow(handle, NativeMethods.SwRestore);
        }
        else
        {
            NativeMethods.ShowWindow(handle, NativeMethods.SwShow);
        }

        TryFocus(handle);
        return true;
    }

    private static void TryFocus(IntPtr handle)
    {
        try
        {
            WindowCaptureService.FocusWindow(handle);
        }
        catch
        {
            // Best effort only; never crash either process over focusing.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _listenCts?.Cancel();
        _listenCts?.Dispose();
        _listenCts = null;

        _showEvent?.Dispose();
        _showEvent = null;

        if (_mutex is not null)
        {
            if (_ownsMutex)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Not owned (anymore) - nothing to release.
                }
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }
}
