using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

public sealed class WindowCaptureService
{
    // A background tab needs a moment to become the visible, painted tab before a screen capture.
    private const int TabSwitchDelayMs = 250;

    // One- or two-pixel resize nudge used only as a fallback when a window refuses to be moved
    // off-screen.
    private const int WakeNudgePixels = 2;
    private const int WakeNudgeHoldMs = 80;

    // A fully off-screen window stops being composited, so a browser freezes its last frame and a
    // tab switch never appears in the buffer. Leaving a few pixels touching the right edge keeps
    // the window composed and painting while it is practically invisible, even when another
    // window covers that sliver.
    private const int ParkedEdgeSliverPixels = 4;

    // Readiness polling: after a window is brought forward it still needs time to finish painting.
    // Two nearly identical frames mean the content has settled; the timeout keeps a permanently
    // animated window (a video or a running ticker) from stalling the capture forever.
    private const int ReadyPollIntervalMs = 100;
    private const int ReadyMaxWaitMs = 3000;
    private const int ReadyBlankGraceMs = 1500;
    private const int SampleColumns = 24;
    private const int SampleRows = 18;
    private const double StableFrameDifferenceRatio = 0.03;

    // Overall budget for one capture (focus delay + readiness polling + bitmap/PNG work). A
    // target window that stops responding (for example a hung PrintWindow) is abandoned at
    // this point instead of blocking the UI indefinitely; the run reports a timeout.
    private const int CaptureTimeoutMs = 15000;

    // Overall budget for listing windows. Walking UI Automation for every browser tab can
    // block on a busy browser, so enumeration runs on a background thread and gives up
    // (keeping the previous list) once this budget is exhausted.
    private const int EnumerateWindowsTimeoutMs = 5000;

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "chromium", "firefox", "msedge", "opera", "brave", "vivaldi", "iexplore"
    };

    // Windows whose state was temporarily changed by a silent capture, with the placement to restore.
    private static readonly object StagedLock = new();
    private static readonly Dictionary<IntPtr, NativeMethods.WindowPlacement> StagedWindows = new();

    // Windows parked for the whole auto-mode session, with the placement to restore when it stops.
    private static readonly object AutoModeLock = new();
    private static readonly Dictionary<IntPtr, NativeMethods.WindowPlacement> AutoModeWindows = new();

    // Serializes captures so window activation, tab switching and bitmap work for two
    // captures never interleave on the target window.
    private readonly SemaphoreSlim _captureGate = new(1, 1);

    public static bool IsBrowserProcess(string? processName)
    {
        return !string.IsNullOrWhiteSpace(processName) && BrowserProcessNames.Contains(processName);
    }

    /// <summary>
    /// Lists candidate windows on a background thread. Enumeration walks UI Automation for
    /// every browser window, which can block on a busy browser, so callers should prefer this
    /// over the synchronous <see cref="EnumerateWindows"/> on the UI thread. When the budget
    /// (<see cref="EnumerateWindowsTimeoutMs"/>) expires a <see cref="TimeoutException"/> is
    /// thrown and the caller keeps whatever list it already has.
    /// </summary>
    public async Task<IReadOnlyList<WindowInfo>> EnumerateWindowsAsync(
        CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(EnumerateWindowsTimeoutMs));

        var enumerateTask = Task.Run(() => EnumerateWindows(timeoutCts.Token));
        // If the timeout wins the race, the abandoned enumeration may still throw
        // later; observing the exception here (instead of leaving it unobserved)
        // keeps it from surfacing as UnobservedTaskException noise on the
        // finalizer thread.
        ObserveFaults(enumerateTask);
        var completedTask = await Task.WhenAny(
            enumerateTask,
            Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token));

        if (completedTask != enumerateTask)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException(
                "Listing windows timed out - a window or browser did not respond. The existing list was kept.");
        }

        return await enumerateTask;
    }

    public IReadOnlyList<WindowInfo> EnumerateWindows(CancellationToken cancellationToken = default)
    {
        var windows = new List<WindowInfo>();
        var currentPid = Environment.ProcessId;

        // A browser may own several top-level windows; look each process up only once.
        var processNames = new Dictionary<int, string>();

        NativeMethods.EnumWindows((handle, _) =>
        {
            // Returning false stops enumeration, so a cooperative caller (the async
            // enumeration budget, or window closing) can cut a long walk short and
            // still use the windows collected so far.
            if (cancellationToken.IsCancellationRequested) return false;

            if (!NativeMethods.IsWindowVisible(handle)) return true;

            var length = NativeMethods.GetWindowTextLength(handle);
            if (length <= 0) return true;

            var builder = new StringBuilder(length + 1);
            NativeMethods.GetWindowText(handle, builder, builder.Capacity);
            var title = builder.ToString();
            if (string.IsNullOrWhiteSpace(title)) return true;

            NativeMethods.GetWindowThreadProcessId(handle, out var pidRaw);
            var pid = (int)pidRaw;
            if (pid == currentPid) return true;

            if (!processNames.TryGetValue(pid, out var processName))
            {
                processName = string.Empty;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    processName = process.ProcessName;
                }
                catch
                {
                    // Process may have exited between enumeration and lookup.
                }

                processNames[pid] = processName;
            }

            var isMinimized = NativeMethods.IsIconic(handle);
            var bounds = GetWindowBounds(handle);

            // Minimized windows report off-screen placeholder bounds, so skip the size filter for them;
            // CaptureAsync restores the window and measures it again before taking the screenshot.
            if (!isMinimized && (bounds.Width < 120 || bounds.Height < 100)) return true;

            // Browsers only report their active tab in the window title. Add every tab as its own entry
            // so a background tab (news on tab 2, chart on tab 1) can be selected and captured.
            if (!cancellationToken.IsCancellationRequested && IsBrowserProcess(processName))
            {
                var tabTitles = BrowserTabService.GetTabTitles(handle);
                if (tabTitles.Count > 0)
                {
                    for (var index = 0; index < tabTitles.Count; index++)
                    {
                        var tabTitle = tabTitles[index];
                        windows.Add(new WindowInfo(
                            handle,
                            tabTitle,
                            processName,
                            pid,
                            isMinimized,
                            tabTitle: tabTitle,
                            tabIndex: index,
                            windowTitle: title));
                    }

                    return true;
                }
            }

            windows.Add(new WindowInfo(handle, title, processName, pid, isMinimized));
            return true;
        }, IntPtr.Zero);

        return windows
            .OrderByDescending(w => w.ProcessName.Contains("firefox", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(w => w.ProcessName.Contains("chrome", StringComparison.OrdinalIgnoreCase))
            .ThenBy(w => w.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(w => w.WindowTitle, StringComparer.OrdinalIgnoreCase)
            .ThenBy(w => w.TabIndex)
            .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<CaptureResult> CaptureAsync(
        WindowInfo target,
        CaptureMode mode,
        bool bringToFront,
        bool restoreWindowState,
        int focusDelayMs,
        CancellationToken cancellationToken)
    {
        await _captureGate.WaitAsync(cancellationToken);
        try
        {
            return await CaptureAsyncCore(
                target, mode, bringToFront, restoreWindowState, focusDelayMs, cancellationToken);
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private async Task<CaptureResult> CaptureAsyncCore(
        WindowInfo target,
        CaptureMode mode,
        bool bringToFront,
        bool restoreWindowState,
        int focusDelayMs,
        CancellationToken cancellationToken)
    {
        // Watchdog for the whole capture: managed waits observe this token, and the
        // bitmap/PNG work below abandons its wait on it, so a target that stops
        // responding surfaces as a timeout instead of a frozen app.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(CaptureTimeoutMs));
        var effectiveToken = timeoutCts.Token;

        // Remember the window state before this capture so it can be put back exactly as it was:
        // a minimized window stays minimized, a maximized focused window stays maximized and focused.
        var wasMinimized = NativeMethods.IsIconic(target.Handle);
        var wasMaximized = NativeMethods.IsZoomed(target.Handle);
        var previousForeground = NativeMethods.GetForegroundWindow();
        var wasForeground = previousForeground == target.Handle;
        var savedPlacement = GetPlacement(target.Handle);

        if (bringToFront)
        {
            if (wasMinimized)
            {
                NativeMethods.ShowWindow(target.Handle, NativeMethods.SwRestore);
            }
            else
            {
                NativeMethods.ShowWindow(target.Handle, NativeMethods.SwShow);
            }

            NativeMethods.SetForegroundWindow(target.Handle);
        }
        else if (target.IsTab && wasMinimized)
        {
            // A minimized window cannot switch tabs, so restore it even when it should stay in the background.
            NativeMethods.ShowWindow(target.Handle, NativeMethods.SwRestore);
        }

        BrowserTabState? originalTab = null;

        try
        {
            if (target.IsTab)
            {
                // Remember which tab was active so it can be restored after the snapshot.
                originalTab = BrowserTabService.GetSelectedTab(target.Handle);

                var tabTitle = target.TabTitle!;
                if (!BrowserTabService.ActivateTab(target.Handle, tabTitle, target.TabIndex)
                    && !BrowserTabService.IsActiveTab(target.Handle, tabTitle))
                {
                    throw new InvalidOperationException(
                        $"Could not switch '{target.WindowTitle}' to tab '{tabTitle}'. " +
                        "Refresh the window list and try again.");
                }
            }

            var delay = Math.Clamp(focusDelayMs, 0, 5000);
            if (target.IsTab)
            {
                // A background tab needs a moment to become the visible, painted tab before the screenshot.
                delay = Math.Max(delay, TabSwitchDelayMs);
            }

            // Wait for the window to actually finish painting instead of trusting a fixed delay.
            // Screen captures need the window in front; buffer captures can settle in the background.
            var requireForeground = bringToFront && mode == CaptureMode.ForegroundScreen;
            await WaitUntilReadyAsync(target.Handle, mode, requireForeground, delay, effectiveToken);

            var bounds = GetWindowBounds(target.Handle);
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                throw new InvalidOperationException($"Window '{target.Title}' has no visible capture area.");
            }

            // Bitmap capture and PNG encoding are the slow, synchronous part (screen copy,
            // PrintWindow, encoding a full-resolution frame); run them off the UI thread.
            // Window activation/tab switching above stays on the calling thread, under the
            // capture gate, and the restore in the finally below runs only after this
            // capture task has finished, so the two never interleave.
            var capture = await CaptureBitmapToPngAsync(
                () => mode == CaptureMode.PrintWindow
                    ? CaptureWithPrintWindow(target.Handle, bounds)
                    : CaptureFromScreen(bounds),
                effectiveToken);

            var source = mode == CaptureMode.PrintWindow
                ? $"{target.DisplayName} (window buffer)"
                : $"{target.DisplayName} (screen)";

            return new CaptureResult(capture.PngBytes, source, capture.Width, capture.Height);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Capture timed out after {CaptureTimeoutMs / 1000}s - '{target.Title}' did not respond. " +
                "Close or reload that window/tab and try again.");
        }
        finally
        {
            // Put the window back the way it was, also when capture failed or was cancelled.
            if (restoreWindowState)
            {
                // Return to the tab that was active before this snapshot, then restore the window state.
                if (originalTab is { } tabState)
                {
                    BrowserTabService.ActivateTab(target.Handle, tabState.Title, tabState.Index);
                }

                RestoreWindowState(
                    target.Handle,
                    savedPlacement,
                    wasMinimized,
                    wasMaximized,
                    wasForeground,
                    previousForeground);
            }
        }
    }

    /// <summary>
    /// Captures a window through its own window buffer without raising or focusing it. A window
    /// parked for auto mode stays at the desktop edge (only a few invisible pixels on screen) for
    /// the whole session, so it keeps painting and loading data between captures. The only wait is
    /// the user's focus delay; there is no frame-polling loop, so a snapshot stays as quick as the
    /// configured value.
    /// </summary>
    public async Task<CaptureResult> CaptureSilentlyAsync(
        WindowInfo target,
        int focusDelayMs,
        CancellationToken cancellationToken)
    {
        await _captureGate.WaitAsync(cancellationToken);
        try
        {
            return await CaptureSilentlyAsyncCore(target, focusDelayMs, cancellationToken);
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private async Task<CaptureResult> CaptureSilentlyAsyncCore(
        WindowInfo target,
        int focusDelayMs,
        CancellationToken cancellationToken)
    {
        // Same watchdog as CaptureAsyncCore: managed waits observe the timeout token
        // and the bitmap/PNG work abandons its wait on it.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(CaptureTimeoutMs));
        var effectiveToken = timeoutCts.Token;

        var handle = target.Handle;
        var savedPlacement = GetPlacement(handle);

        if (NativeMethods.IsIconic(handle))
        {
            // A minimized window has no rendered frame and restoring it would be visible.
            throw new InvalidOperationException(
                $"'{target.Title}' is minimized. Restore it to capture it silently.");
        }

        var restorePlacement = false;
        var switchedTab = false;
        BrowserTabState? originalTab = null;

        try
        {
            // A window parked for the whole auto-mode session already sits at the desktop edge and
            // stays there between captures; only an ad-hoc silent capture has to park and restore.
            if (!IsParkedForAutoMode(handle)
                && IsEffectivelyOccluded(handle, GetWindowBounds(handle)))
            {
                if (savedPlacement is { } placement
                    && TryParkAtDesktopEdge(handle, placement))
                {
                    restorePlacement = true;
                }
                else
                {
                    // Some windows refuse to leave the desktop; fall back to a resize nudge.
                    await WakeWindowAsync(handle, effectiveToken);
                }
            }

            if (target.IsTab)
            {
                // Switching tabs works through UI Automation and does not need focus.
                originalTab = BrowserTabService.GetSelectedTab(handle);
                switchedTab = originalTab is not { } activeTab || activeTab.Index != target.TabIndex;

                var tabTitle = target.TabTitle!;
                if (!BrowserTabService.ActivateTab(handle, tabTitle, target.TabIndex)
                    && !BrowserTabService.IsActiveTab(handle, tabTitle))
                {
                    throw new InvalidOperationException(
                        $"Could not switch '{target.WindowTitle}' to tab '{tabTitle}'. " +
                        "Refresh the window list and try again.");
                }
            }

            // The window is already restored, parked and painting; the user's focus delay is the
            // only wait before the snapshot.
            var delay = Math.Clamp(focusDelayMs, 0, 5000);
            if (delay > 0)
            {
                await Task.Delay(delay, effectiveToken);
            }

            var bounds = GetWindowBounds(handle);
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                throw new InvalidOperationException($"Window '{target.Title}' has no visible capture area.");
            }

            // PrintWindow, the blank-frame scan and PNG encoding run off the UI thread
            // (see CaptureAsyncCore); parking/tab switching above stays serialized
            // under the capture gate and this capture's finally restores the window.
            var capture = await CaptureBitmapToPngAsync(
                () => CaptureWithPrintWindow(handle, bounds),
                effectiveToken,
                rejectBlankFrame: true);

            return new CaptureResult(
                capture.PngBytes,
                $"{target.DisplayName} (silent window buffer)",
                capture.Width,
                capture.Height);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Capture timed out after {CaptureTimeoutMs / 1000}s - '{target.Title}' did not respond. " +
                "Close or reload that window/tab and try again.");
        }
        finally
        {
            // Switch back only when this capture changed the tab.
            if (switchedTab && originalTab is { } tabState)
            {
                BrowserTabService.ActivateTab(handle, tabState.Title, tabState.Index);
            }

            if (restorePlacement && savedPlacement is { } saved)
            {
                RestorePlacement(handle, saved);
            }
        }
    }

    /// <summary>
    /// Records a window's placement the first time it is captured in auto mode and parks it at the
    /// desktop edge for the rest of the session. The window stays restored (never minimized) and
    /// keeps painting and loading data, including new tab content, while only a few invisible pixels
    /// remain on screen. A minimized window is maximized first so the parked chart has a full-size
    /// layout. Nothing is put back until <see cref="EndAutoModeSession"/> or
    /// <see cref="RestoreStagedWindows"/> runs.
    /// </summary>
    public void ParkForAutoMode(WindowInfo target)
    {
        var handle = target.Handle;
        var saved = GetPlacement(handle);
        if (saved is null) return;

        // A previous instance may have died (kill/crash) while this window was
        // parked, so the placement just read is the parked one, not the user's
        // original. Put the window back on screen first and re-read, otherwise
        // stopping auto mode would "restore" it to the parked edge forever.
        if (!IsParkedForAutoMode(handle) && IsAtParkedEdge(handle, out _))
        {
            RestoreStaleParkedWindow(handle);
            saved = GetPlacement(handle);
            if (saved is null) return;
        }

        lock (AutoModeLock)
        {
            if (AutoModeWindows.ContainsKey(handle)) return;
            AutoModeWindows[handle] = saved.Value;
        }

        // Register before any change so app shutdown can always put the window back.
        lock (StagedLock) StagedWindows[handle] = saved.Value;

        if (NativeMethods.IsIconic(handle))
        {
            // A minimized window is not rendered at all. Show it maximized (without activation)
            // so it becomes an active, full-size page; the original state is restored afterwards.
            var maximize = saved.Value;
            maximize.ShowCmd = NativeMethods.SwMaximize;
            maximize.Flags = 0;

            var shown = WithNoActivate(
                handle,
                () => NativeMethods.SetWindowPlacement(handle, ref maximize));

            if (!shown)
            {
                ForgetAutoModeWindow(handle, saved.Value);
                return;
            }
        }

        // Auto mode can stop while this window is being prepared; never park it after that.
        if (!IsParkedForAutoMode(handle))
        {
            RestorePlacement(handle, saved.Value);
            return;
        }

        if (ParkAtDesktopEdgeNoActivate(handle))
        {
            // Auto mode may have stopped while the window was moving; put it back if so.
            if (!IsParkedForAutoMode(handle))
            {
                RestorePlacement(handle, saved.Value);
            }

            return;
        }

        // The window refused to leave the desktop; leave it where it was and let the per-capture
        // path try a resize nudge instead.
        ForgetAutoModeWindow(handle, saved.Value);
    }

    /// <summary>
    /// Puts every window parked for auto mode back where it was, including its normal, maximized
    /// or minimized state. Called when auto mode stops and when the app closes.
    /// </summary>
    public static void EndAutoModeSession()
    {
        KeyValuePair<IntPtr, NativeMethods.WindowPlacement>[] parked;
        lock (AutoModeLock)
        {
            parked = AutoModeWindows.ToArray();
            AutoModeWindows.Clear();
        }

        foreach (var (handle, placement) in parked)
        {
            if (!NativeMethods.IsWindow(handle)) continue;
            RestorePlacement(handle, placement);
        }
    }

    private static bool IsParkedForAutoMode(IntPtr handle)
    {
        lock (AutoModeLock) return AutoModeWindows.ContainsKey(handle);
    }

    /// <summary>
    /// True when the window sits at the desktop's right edge with only the parked
    /// sliver on screen (the position <see cref="ParkAtDesktopEdgeNoActivate"/>
    /// leaves it in) - as opposed to a window a user deliberately placed there,
    /// which is at most a sliver wide.
    /// </summary>
    private static bool IsAtParkedEdge(IntPtr handle, out NativeMethods.Rect rect)
    {
        rect = default;
        if (!NativeMethods.GetWindowRect(handle, out rect) || rect.Width <= 0)
        {
            return false;
        }

        var virtualLeft = NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen);
        var virtualWidth = NativeMethods.GetSystemMetrics(NativeMethods.SmCxVirtualScreen);
        if (virtualWidth <= 0)
        {
            return false;
        }

        return rect.Width > ParkedEdgeSliverPixels
            && rect.Left >= virtualLeft + virtualWidth - ParkedEdgeSliverPixels - 1;
    }

    /// <summary>
    /// Puts a window found parked at the desktop edge (left behind by a previous
    /// instance that never got to restore it) back fully on screen, clamped into
    /// the virtual desktop around its last normal position. No-op for windows
    /// that are not parked. Also removes any stale staged registration.
    /// </summary>
    public static void RestoreStaleParkedWindow(IntPtr handle)
    {
        if (!NativeMethods.IsWindow(handle)) return;
        if (!IsAtParkedEdge(handle, out var rect)) return;

        lock (StagedLock) StagedWindows.Remove(handle);

        var saved = GetPlacement(handle);
        if (saved is null) return;

        var placement = saved.Value;
        var normal = placement.NormalPosition;
        var width = normal.Right - normal.Left > 0 ? normal.Right - normal.Left : rect.Width;
        var height = normal.Bottom - normal.Top > 0 ? normal.Bottom - normal.Top : rect.Height;

        var virtualLeft = NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen);
        var virtualTop = NativeMethods.GetSystemMetrics(NativeMethods.SmYVirtualScreen);
        var virtualWidth = NativeMethods.GetSystemMetrics(NativeMethods.SmCxVirtualScreen);
        var virtualHeight = NativeMethods.GetSystemMetrics(NativeMethods.SmCyVirtualScreen);
        if (virtualWidth <= 0 || virtualHeight <= 0) return;

        var x = Math.Clamp(normal.Left, virtualLeft, Math.Max(virtualLeft, virtualLeft + virtualWidth - width));
        var y = Math.Clamp(normal.Top, virtualTop, Math.Max(virtualTop, virtualTop + virtualHeight - height));
        placement.NormalPosition = new NativeMethods.Rect { Left = x, Top = y, Right = x + width, Bottom = y + height };

        var corrected = placement;
        WithNoActivate(handle, () => NativeMethods.SetWindowPlacement(handle, ref corrected));
    }

    private static void ForgetAutoModeWindow(IntPtr handle, NativeMethods.WindowPlacement saved)
    {
        lock (AutoModeLock) AutoModeWindows.Remove(handle);
        RestorePlacement(handle, saved);
    }

    /// <summary>
    /// Moves a window so only a few pixels touch the right edge of the desktop, without activating
    /// it. The window stays composed and keeps painting and loading data, including new tab
    /// content, but is effectively invisible; a fully off-screen window would freeze its buffer.
    /// </summary>
    private static bool ParkAtDesktopEdgeNoActivate(IntPtr handle)
    {
        if (!NativeMethods.GetWindowRect(handle, out var bounds)
            || bounds.Width <= 0
            || bounds.Height <= 0)
        {
            return false;
        }

        var virtualLeft = NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen);
        var virtualTop = NativeMethods.GetSystemMetrics(NativeMethods.SmYVirtualScreen);
        var virtualWidth = NativeMethods.GetSystemMetrics(NativeMethods.SmCxVirtualScreen);
        var virtualHeight = NativeMethods.GetSystemMetrics(NativeMethods.SmCyVirtualScreen);
        if (virtualWidth <= 0 || virtualHeight <= 0) return false;

        var parkedX = virtualLeft + virtualWidth - ParkedEdgeSliverPixels;
        var parkedY = virtualTop + Math.Max(0, (virtualHeight - bounds.Height) / 2);

        // A maximized window ignores move requests, so put it into a normal window first. The
        // WS_EX_NOACTIVATE style keeps focus on the user's app for the whole operation.
        if (NativeMethods.IsZoomed(handle))
        {
            var placement = GetPlacement(handle);
            if (placement is null) return false;

            var normal = placement.Value;
            normal.ShowCmd = NativeMethods.SwShowNormal;
            normal.Flags &= ~NativeMethods.WpfRestoreToMaximized;
            normal.NormalPosition = bounds;

            var restored = WithNoActivate(
                handle,
                () => NativeMethods.SetWindowPlacement(handle, ref normal));

            if (!restored) return false;
        }

        var moved = WithNoActivate(
            handle,
            () => NativeMethods.SetWindowPos(
                handle,
                IntPtr.Zero,
                parkedX,
                parkedY,
                bounds.Width,
                bounds.Height,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate));

        // Confirm the window really sits at the desktop edge; some window managers clamp moves.
        var expectedLeft = virtualLeft + virtualWidth - ParkedEdgeSliverPixels;
        if (!moved
            || !NativeMethods.GetWindowRect(handle, out var parked)
            || parked.Left < expectedLeft - 1)
        {
            return false;
        }

        // Ask the window to paint its current content even if it still considers itself occluded.
        WithNoActivate(
            handle,
            () => NativeMethods.RedrawWindow(
                handle,
                IntPtr.Zero,
                IntPtr.Zero,
                NativeMethods.RdwInvalidate
                | NativeMethods.RdwAllChildren
                | NativeMethods.RdwUpdatenow));

        return true;
    }

    /// <summary>
    /// Parks an occluded window at the desktop edge for a single silent capture and restores it
    /// immediately after.
    /// </summary>
    private static bool TryParkAtDesktopEdge(
        IntPtr handle,
        NativeMethods.WindowPlacement saved)
    {
        lock (StagedLock) StagedWindows[handle] = saved;

        if (ParkAtDesktopEdgeNoActivate(handle)) return true;

        // Put back any partially applied change so the caller can fall back to a resize nudge.
        RestorePlacement(handle, saved);
        return false;
    }

    /// <summary>
    /// Resizes the window by a couple of pixels and immediately back. Browsers treat this as a
    /// real repaint request and produce one complete frame, while the change is invisible to the
    /// user (the window is covered and is never activated).
    /// </summary>
    private static async Task WakeWindowAsync(IntPtr handle, CancellationToken cancellationToken)
    {
        var bounds = GetWindowBounds(handle);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            0,
            0,
            bounds.Width,
            bounds.Height + WakeNudgePixels,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);

        try
        {
            // Async delay instead of Thread.Sleep so the UI thread is never parked;
            // the finally still puts the size back if the capture is cancelled.
            await Task.Delay(WakeNudgeHoldMs, cancellationToken);
        }
        finally
        {
            NativeMethods.SetWindowPos(
                handle,
                IntPtr.Zero,
                0,
                0,
                bounds.Width,
                bounds.Height,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        }
    }

    /// <summary>
    /// Runs a window-state change with WS_EX_NOACTIVATE temporarily applied so the change cannot
    /// pull focus away from the user. The previous extended style is always restored.
    /// </summary>
    private static bool WithNoActivate(IntPtr handle, Func<bool> action)
    {
        var previousStyle = NativeMethods.GetWindowLong(handle, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLong(
            handle,
            NativeMethods.GwlExStyle,
            previousStyle | NativeMethods.WsExNoActivate);

        try
        {
            return action();
        }
        finally
        {
            NativeMethods.SetWindowLong(handle, NativeMethods.GwlExStyle, previousStyle);
        }
    }

    /// <summary>
    /// Puts every window whose state was changed for a silent capture back where it belongs.
    /// Normally each capture restores its window itself; this is the safety net for app shutdown
    /// (or a crash during the capture) so no window is left parked at the desktop edge or
    /// un-maximized.
    /// </summary>
    public static void RestoreStagedWindows()
    {
        KeyValuePair<IntPtr, NativeMethods.WindowPlacement>[] pending;
        lock (StagedLock)
        {
            pending = StagedWindows.ToArray();
            StagedWindows.Clear();
        }

        lock (AutoModeLock) AutoModeWindows.Clear();

        foreach (var (handle, placement) in pending)
        {
            if (!NativeMethods.IsWindow(handle)) continue;

            var saved = placement;
            WithNoActivate(handle, () => NativeMethods.SetWindowPlacement(handle, ref saved));
        }
    }

    private static NativeMethods.WindowPlacement? GetPlacement(IntPtr handle)
    {
        var placement = new NativeMethods.WindowPlacement
        {
            Length = Marshal.SizeOf<NativeMethods.WindowPlacement>()
        };

        return NativeMethods.GetWindowPlacement(handle, ref placement) ? placement : null;
    }

    /// <summary>
    /// True when the window is covered by windows that sit above it (for example the maximized
    /// ChartAnalysis window), which makes browsers pause their rendering.
    /// </summary>
    private static bool IsEffectivelyOccluded(IntPtr handle, NativeMethods.Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;

        var area = (long)bounds.Width * bounds.Height;
        // 92% leaves room for shadows and one-pixel border differences.
        var requiredArea = area * 92 / 100;
        long coveredArea = 0;
        var occluded = false;

        // EnumWindows walks top-level windows in Z-order, topmost first, so everything before the
        // target is drawn above it. Reaching the target with less coverage means it is visible.
        NativeMethods.EnumWindows((candidate, _) =>
        {
            if (candidate == handle)
            {
                return false;
            }

            if (!NativeMethods.IsWindowVisible(candidate) || NativeMethods.IsIconic(candidate))
            {
                return true;
            }

            if (IsCloaked(candidate)) return true;

            var rect = GetWindowBounds(candidate);
            if (rect.Width <= 0 || rect.Height <= 0) return true;

            var left = Math.Max(rect.Left, bounds.Left);
            var top = Math.Max(rect.Top, bounds.Top);
            var right = Math.Min(rect.Right, bounds.Right);
            var bottom = Math.Min(rect.Bottom, bounds.Bottom);
            if (right <= left || bottom <= top) return true;

            coveredArea += (long)(right - left) * (bottom - top);
            if (coveredArea >= requiredArea)
            {
                // Enough windows above the target cover it; it is fully hidden even though the
                // enumeration stopped before reaching its own entry.
                occluded = true;
                return false;
            }

            return true;
        }, IntPtr.Zero);

        return occluded;
    }

    private static void RestorePlacement(IntPtr handle, NativeMethods.WindowPlacement saved)
    {
        lock (StagedLock) StagedWindows.Remove(handle);

        if (!NativeMethods.IsWindow(handle)) return;

        // Remember what the user has in front right now; restoring a maximized window can
        // activate it, so suppress activation and give focus back afterwards if needed.
        var foreground = NativeMethods.GetForegroundWindow();

        var restore = saved;
        WithNoActivate(handle, () => NativeMethods.SetWindowPlacement(handle, ref restore));

        if (foreground != IntPtr.Zero
            && foreground != handle
            && NativeMethods.GetForegroundWindow() != foreground)
        {
            NativeMethods.SetForegroundWindow(foreground);
        }
    }

    /// <summary>
    /// True for an all-black frame. Some windows refuse to paint into a window buffer, so the
    /// capture is rejected instead of sending a black image to the AI.
    /// </summary>
    private static bool IsEffectivelyBlank(Bitmap bitmap)
    {
        // A coarse grid is enough: any real chart has axes, labels or candles somewhere.
        var stepX = Math.Max(1, bitmap.Width / 64);
        var stepY = Math.Max(1, bitmap.Height / 64);

        for (var y = 0; y < bitmap.Height; y += stepY)
        {
            for (var x = 0; x < bitmap.Width; x += stepX)
            {
                var color = bitmap.GetPixel(x, y);
                if (color.R > 8 || color.G > 8 || color.B > 8) return false;
            }
        }

        return true;
    }

    /// <summary>
    /// content is sampled repeatedly; two consecutive nearly identical samples are treated as
    /// "fully loaded". A window that never settles (live video, constant animation) is captured
    /// after <see cref="ReadyMaxWaitMs"/> anyway.
    /// </summary>
    private static async Task WaitUntilReadyAsync(
        IntPtr handle,
        CaptureMode mode,
        bool requireForeground,
        int initialDelayMs,
        CancellationToken cancellationToken)
    {
        if (initialDelayMs > 0)
        {
            await Task.Delay(initialDelayMs, cancellationToken);
        }

        var startedAt = Environment.TickCount64;
        var lastBounds = default(NativeMethods.Rect);
        var stableBounds = 0;
        byte[]? previousSample = null;

        while (Environment.TickCount64 - startedAt < ReadyMaxWaitMs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!NativeMethods.IsWindow(handle)) return;

            if (NativeMethods.IsIconic(handle) || IsCloaked(handle))
            {
                await Task.Delay(ReadyPollIntervalMs, cancellationToken);
                continue;
            }

            // Screen captures only match the target while it is the foreground window.
            if (requireForeground && NativeMethods.GetForegroundWindow() != handle)
            {
                await Task.Delay(ReadyPollIntervalMs, cancellationToken);
                continue;
            }

            var bounds = GetWindowBounds(handle);
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                await Task.Delay(ReadyPollIntervalMs, cancellationToken);
                continue;
            }

            var sameBounds = lastBounds.Width > 0 && NearlySameBounds(lastBounds, bounds);
            lastBounds = bounds;
            stableBounds = sameBounds ? stableBounds + 1 : 0;

            // The window may still be moving/resizing (for example while restoring from minimized).
            if (stableBounds < 2)
            {
                await Task.Delay(ReadyPollIntervalMs, cancellationToken);
                continue;
            }

            // Make sure the compositor has presented the latest frame before sampling pixels.
            NativeMethods.DwmFlush();

            // Sampling captures a full frame and scans its pixels; keep that (and the
            // GDI work inside it) off the UI thread, like the real capture.
            var sample = await Task.Run(
                () => TryCaptureSample(handle, bounds, mode), cancellationToken);
            if (sample is null) return; // Sampling unsupported; let the real capture report any error.

            // A blank/white frame usually means the page is still loading. Don't accept two
            // identical blank frames as "ready" during the grace period. This applies to buffer
            // captures too: an occluded browser may report the same empty frame repeatedly.
            var blank = IsNearUniform(sample);
            var withinBlankGrace = Environment.TickCount64 - startedAt < ReadyBlankGraceMs;

            if (!(blank && withinBlankGrace)
                && previousSample is not null
                && DifferenceRatio(previousSample, sample) <= StableFrameDifferenceRatio)
            {
                return;
            }

            previousSample = blank && withinBlankGrace ? null : sample;
            await Task.Delay(ReadyPollIntervalMs, cancellationToken);
        }
    }

    private static bool IsCloaked(IntPtr handle)
    {
        try
        {
            return NativeMethods.DwmGetWindowAttributeInt(
                       handle,
                       NativeMethods.DwmwaCloaked,
                       out var cloaked,
                       sizeof(int)) == 0
                   && cloaked != 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool NearlySameBounds(NativeMethods.Rect first, NativeMethods.Rect second)
    {
        return Math.Abs(first.Left - second.Left) <= 2
               && Math.Abs(first.Top - second.Top) <= 2
               && Math.Abs(first.Width - second.Width) <= 2
               && Math.Abs(first.Height - second.Height) <= 2;
    }

    private static byte[]? TryCaptureSample(IntPtr handle, NativeMethods.Rect bounds, CaptureMode mode)
    {
        try
        {
            using var bitmap = mode == CaptureMode.PrintWindow
                ? CaptureWithPrintWindow(handle, bounds)
                : CaptureFromScreen(bounds);

            return SampleBitmap(bitmap);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reduces a bitmap to a small grid of grey values for cheap frame comparison.</summary>
    private static byte[] SampleBitmap(Bitmap bitmap)
    {
        var samples = new byte[SampleColumns * SampleRows];
        var maxX = Math.Max(1, bitmap.Width - 1);
        var maxY = Math.Max(1, bitmap.Height - 1);

        for (var row = 0; row < SampleRows; row++)
        {
            var y = Math.Min(maxY, (int)((row + 0.5) * bitmap.Height / SampleRows));
            for (var column = 0; column < SampleColumns; column++)
            {
                var x = Math.Min(maxX, (int)((column + 0.5) * bitmap.Width / SampleColumns));
                var color = bitmap.GetPixel(x, y);
                samples[row * SampleColumns + column] = (byte)((color.R + color.G + color.B) / 3);
            }
        }

        return samples;
    }

    private static bool IsNearUniform(byte[] sample)
    {
        var minimum = byte.MaxValue;
        var maximum = byte.MinValue;

        foreach (var value in sample)
        {
            if (value < minimum) minimum = value;
            if (value > maximum) maximum = value;
        }

        return maximum - minimum < 10;
    }

    private static double DifferenceRatio(byte[] first, byte[] second)
    {
        var length = Math.Min(first.Length, second.Length);
        if (length == 0) return 1;

        var different = 0;
        for (var i = 0; i < length; i++)
        {
            if (Math.Abs(first[i] - second[i]) > 12) different++;
        }

        return (double)different / length;
    }

    /// <summary>
    /// Puts the captured window back exactly as it was and hands focus back to the window the
    /// user was working in. Re-maximizing with ShowWindow would activate the captured window, so
    /// the saved placement is restored without activation instead, and the previous foreground
    /// window is then focused explicitly.
    /// </summary>
    private static void RestoreWindowState(
        IntPtr handle,
        NativeMethods.WindowPlacement? savedPlacement,
        bool wasMinimized,
        bool wasMaximized,
        bool wasForeground,
        IntPtr previousForeground)
    {
        if (savedPlacement is { } saved)
        {
            // SetWindowPlacement restores minimized / normal / maximized without stealing focus.
            RestorePlacement(handle, saved);
        }
        else
        {
            // Placement unavailable - fall back to explicit show commands.
            if (wasMinimized)
            {
                NativeMethods.ShowWindow(handle, NativeMethods.SwMinimize);
            }
            else if (wasMaximized)
            {
                NativeMethods.ShowWindow(handle, NativeMethods.SwMaximize);
            }
        }

        if (wasForeground)
        {
            // The chart window itself had focus before the capture; give it straight back.
            FocusWindow(handle);
            return;
        }

        // The capture brought this window forward. Give focus back to whatever the user was using.
        if (previousForeground != IntPtr.Zero && previousForeground != handle)
        {
            FocusWindow(previousForeground);
        }
    }

    /// <summary>
    /// SetForegroundWindow is blocked for background processes by the Windows foreground lock, so
    /// a plain call often only flashes the taskbar. Try the direct call first, then the classic
    /// AttachThreadInput workaround, and finally a tap of the Alt key (which counts as user input
    /// and unlocks SetForegroundWindow).
    /// </summary>
    internal static void FocusWindow(IntPtr target)
    {
        if (target == IntPtr.Zero || !NativeMethods.IsWindow(target)) return;
        if (NativeMethods.GetForegroundWindow() == target) return;

        if (NativeMethods.SetForegroundWindow(target)
            && NativeMethods.GetForegroundWindow() == target)
        {
            return;
        }

        var currentThread = NativeMethods.GetCurrentThreadId();
        var foreground = NativeMethods.GetForegroundWindow();
        var foregroundThread = foreground != IntPtr.Zero
            ? NativeMethods.GetWindowThreadProcessId(foreground, out _)
            : 0;

        var attached = foregroundThread != 0
                       && foregroundThread != currentThread
                       && NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);

        try
        {
            if (NativeMethods.SetForegroundWindow(target)
                && NativeMethods.GetForegroundWindow() == target)
            {
                return;
            }

            const byte vkMenu = 0x12;      // Alt
            const uint keyeventfKeyup = 0x0002;
            NativeMethods.keybd_event(vkMenu, 0, 0, UIntPtr.Zero);
            NativeMethods.SetForegroundWindow(target);
            NativeMethods.keybd_event(vkMenu, 0, keyeventfKeyup, UIntPtr.Zero);
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    private static NativeMethods.Rect GetWindowBounds(IntPtr handle)
    {
        var size = Marshal.SizeOf<NativeMethods.Rect>();
        if (NativeMethods.DwmGetWindowAttribute(
                handle,
                NativeMethods.DwmwaExtendedFrameBounds,
                out var extended,
                size) == 0 && extended.Width > 0 && extended.Height > 0)
        {
            return extended;
        }

        NativeMethods.GetWindowRect(handle, out var fallback);
        return fallback;
    }

    private static Bitmap CaptureFromScreen(NativeMethods.Rect bounds)
    {
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(
                bounds.Left,
                bounds.Top,
                0,
                0,
                new Size(bounds.Width, bounds.Height),
                CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static Bitmap CaptureWithPrintWindow(IntPtr handle, NativeMethods.Rect bounds)
    {
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.Black);
            var hdc = graphics.GetHdc();
            try
            {
                if (!NativeMethods.PrintWindow(handle, hdc, NativeMethods.PwRenderFullContent))
                {
                    throw new InvalidOperationException(
                        "PrintWindow could not capture this window. Try 'Foreground screen' mode instead.");
                }
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static byte[] ToPng(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    /// <summary>
    /// Runs a bitmap capture plus PNG encoding on a thread-pool thread and returns the
    /// encoded bytes with the frame size. The wait is watch-dogged by
    /// <paramref name="cancellationToken"/>: a target stuck inside PrintWindow cannot be
    /// interrupted, but the caller stops waiting (and restores the window) instead of
    /// freezing the UI, and the timeout surfaces as an <see cref="OperationCanceledException"/>
    /// for the capture watchdog to translate.
    /// </summary>
    private static async Task<(byte[] PngBytes, int Width, int Height)> CaptureBitmapToPngAsync(
        Func<Bitmap> captureBitmap,
        CancellationToken cancellationToken,
        bool rejectBlankFrame = false)
    {
        var captureTask = Task.Run(() =>
        {
            using var bitmap = captureBitmap();

            if (rejectBlankFrame && IsEffectivelyBlank(bitmap))
            {
                throw new InvalidOperationException(
                    "The window buffer returned an empty frame for this window.");
            }

            return (PngBytes: ToPng(bitmap), Width: bitmap.Width, Height: bitmap.Height);
        });
        // Same as EnumerateWindowsAsync: if the watchdog wins, make sure the
        // abandoned capture task's exception is observed rather than raised as
        // UnobservedTaskException noise when it is finally collected.
        ObserveFaults(captureTask);

        var completedTask = await Task.WhenAny(
            captureTask,
            Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken));

        if (completedTask != captureTask)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("The window did not respond while its image was being captured.");
        }

        return await captureTask;
    }

    /// <summary>
    /// Marks a possibly-abandoned task's exception as observed. When a watchdog timeout wins
    /// <c>Task.WhenAny</c>, the losing task keeps running; without this continuation its
    /// eventual exception would surface as UnobservedTaskException noise on the finalizer
    /// thread instead of being silently discarded.
    /// </summary>
    private static void ObserveFaults(Task task)
    {
        _ = task.ContinueWith(
            static t => _ = t.Exception,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }
}
