using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace ChartAnalysis.Controls;

/// <summary>
/// App-wide auto-hide scrollbars (Slice 17). <see cref="Register"/> is called
/// once from App.OnStartup, before the main window exists, so the ScrollViewer
/// class handlers below see every scroller created afterwards: the main
/// results and Settings viewers, the Newsfeed list inners, the combo-box popup
/// viewers, and the text viewers inside PromptResponseWindow (the ScrollViewer
/// nested in the TextBox template is an ordinary ScrollViewer and receives the
/// same class handlers).
/// </summary>
/// <remarks>
/// At idle, bars configured Auto or Visible are folded to Hidden - Hidden
/// still allows wheel/keyboard/drag scrolling, unlike Disabled, which is left
/// exactly as the app configured it. Bars reappear only for the signature of
/// actual scrolling: a finite nonzero offset change with no content/viewport
/// resize in the same event. Content-size-only changes, wheel attempts at a
/// scroll boundary, and layout-caused offset clamps (folding a bar resizes
/// the viewport, wrapped content re-flows, and the offset gets clamped at the
/// bottom) all stay silent - without that last rule the bars would flash on
/// and off forever while resting at the bottom of wrapped text. Bars fold
/// away again 700 ms after the last offset change; while a thumb or drag
/// holds mouse capture the fold is postponed and the timeout restarts.
/// All per-viewer bookkeeping lives in an attached property on the viewer
/// itself, never in a static registry, and Unloaded stops the timer, restores
/// the configured visibilities, and clears the state, so nothing keeps an
/// unloaded viewer reachable. A bubbling ScrollChanged from a nested viewer
/// (a Newsfeed inner, a combo-box popup, the viewer inside a TextBox
/// template) is ignored by every ancestor viewer: only the viewer that
/// actually scrolled reveals its bars. The existing overlay scrollbar
/// templates and the scroll offsets themselves are never touched.
/// </remarks>
public static class AutoHideScrollBehavior
{
    /// <summary>
    /// Attached opt-out: set to true on a list or scroller whose scrollbar must stay visible
    /// whenever its content overflows instead of folding away at idle. Inherited by child
    /// ScrollViewers so setting it on the owning ListView/ListBox covers its inner scroller.
    /// </summary>
    public static readonly DependencyProperty KeepScrollBarVisibleProperty = DependencyProperty.RegisterAttached(
        "KeepScrollBarVisible",
        typeof(bool),
        typeof(AutoHideScrollBehavior),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetKeepScrollBarVisible(DependencyObject element) =>
        (bool)element.GetValue(KeepScrollBarVisibleProperty);

    public static void SetKeepScrollBarVisible(DependencyObject element, bool value) =>
        element.SetValue(KeepScrollBarVisibleProperty, value);
    /// <summary>Idle delay after the last offset change before bars fold away again.</summary>
    internal static readonly TimeSpan HideDelay = TimeSpan.FromMilliseconds(700);

    /// <summary>Serializes Register's check-then-set so racing callers cannot double-register.</summary>
    private static readonly object _registrationLock = new();

    private static bool _registered;

    /// <summary>Per-viewer state, attached to the viewer itself so no static field ever roots one.</summary>
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State",
        typeof(ViewerState),
        typeof(AutoHideScrollBehavior),
        new PropertyMetadata(null));

    /// <summary>
    /// Registers the ScrollViewer class handlers for Loaded, Unloaded and
    /// ScrollChanged. Called exactly once, from App.OnStartup before the main
    /// window is created (idempotent, so tests can call it too), which means
    /// no ScrollViewer in the process can load ahead of the behavior.
    /// </summary>
    /// <remarks>
    /// The check-then-set is synchronized and the flag flips only after all
    /// three registrations succeed: concurrent callers can never race past
    /// the check and install a duplicate handler set, and a registration
    /// that throws leaves the flag down, so the next call retries instead of
    /// being permanently locked out of a half-installed behavior.
    /// </remarks>
    internal static void Register()
    {
        lock (_registrationLock)
        {
            if (_registered) return;

            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler(OnViewerLoaded));
            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                FrameworkElement.UnloadedEvent,
                new RoutedEventHandler(OnViewerUnloaded));
            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler(OnViewerScrollChanged));

            _registered = true;
        }
    }

    // ------------------------------------------------------------ class handlers

    private static void OnViewerLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ScrollViewer viewer) return;
        if (GetKeepScrollBarVisible(viewer)) return;
        // First sight of the viewer: remember what the style/template
        // configured, then apply the idle state right away.
        Hide(viewer);
    }

    private static void OnViewerUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ScrollViewer viewer) return;
        Detach(viewer);
    }

    private static void OnViewerScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer viewer) return;
        if (GetKeepScrollBarVisible(viewer)) return;
        // ScrollChanged bubbles, so this class handler also runs on every
        // ScrollViewer ANCESTOR of the viewer that actually scrolled:
        // sender is the ancestor, the deltas belong to the inner viewer
        // (newsfeed inners inside the results viewer, combo-box popup
        // viewers, the viewer nested in a TextBox template). Without the
        // guard, scrolling the inner one would reveal the outer viewer's
        // bars and restart its idle timer for a scroll it never
        // performed. OriginalSource names the viewer that raised the
        // event and, unlike Source, is never re-pointed when the route
        // crosses a logical-tree boundary, so only the owner handles it.
        if (!ReferenceEquals(e.OriginalSource, viewer)) return;
        HandleScrollChanged(
            viewer,
            e.VerticalChange,
            e.HorizontalChange,
            e.ExtentHeightChange,
            e.ExtentWidthChange,
            e.ViewportHeightChange,
            e.ViewportWidthChange);
    }

    // ---------------------------------------------------------- idle fold/restore

    /// <summary>
    /// Applies the idle state: bars configured Auto or Visible fold away to
    /// Hidden (which keeps wheel/keyboard/drag scrolling alive); Disabled and
    /// already-Hidden bars keep their configured value, because switching
    /// Disabled to Hidden would silently re-enable scrolling.
    /// </summary>
    internal static void Hide(ScrollViewer viewer)
    {
        var state = EnsureState(viewer);
        if (IsFoldable(state.OriginalVertical))
        {
            viewer.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        }
        if (IsFoldable(state.OriginalHorizontal))
        {
            viewer.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        }
    }

    /// <summary>
    /// Restores the bars the app configured as Auto/Visible - the state an
    /// actual offset change reveals. Disabled/Hidden originals are never
    /// forced up.
    /// </summary>
    internal static void Show(ScrollViewer viewer) =>
        ShowBars(viewer, EnsureState(viewer), vertical: true, horizontal: true);

    private static void ShowBars(ScrollViewer viewer, ViewerState state, bool vertical, bool horizontal)
    {
        if (vertical && IsFoldable(state.OriginalVertical))
        {
            viewer.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, state.OriginalVertical);
        }
        if (horizontal && IsFoldable(state.OriginalHorizontal))
        {
            viewer.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, state.OriginalHorizontal);
        }
    }

    /// <summary>Auto/Visible bars participate in the hide/show cycle; Hidden and Disabled do not.</summary>
    private static bool IsFoldable(ScrollBarVisibility visibility) =>
        visibility is ScrollBarVisibility.Auto or ScrollBarVisibility.Visible;

    // -------------------------------------------------------------- reveal logic

    /// <summary>
    /// ScrollChanged pipeline, taking the raw event deltas so tests can drive
    /// it directly (ScrollChangedEventArgs has no public constructor on
    /// .NET 10). Reveals only the bars on axes that actually moved, then
    /// restarts the 700 ms idle timer. Pure offset movement only - see
    /// <see cref="IsOffsetChange"/>; layout noise returns without touching
    /// anything.
    /// </summary>
    internal static void HandleScrollChanged(
        ScrollViewer viewer,
        double verticalChange = 0,
        double horizontalChange = 0,
        double extentHeightChange = 0,
        double extentWidthChange = 0,
        double viewportHeightChange = 0,
        double viewportWidthChange = 0)
    {
        if (GetKeepScrollBarVisible(viewer)) return;
        var state = EnsureState(viewer);

        if (!IsOffsetChange(verticalChange, horizontalChange, extentHeightChange, extentWidthChange, viewportHeightChange, viewportWidthChange))
        {
            // Content-size-only changes and wheel attempts at a scroll
            // boundary: not user scrolling, nothing to reveal.
            return;
        }

        ShowBars(viewer, state, vertical: IsFiniteNonZero(verticalChange), horizontal: IsFiniteNonZero(horizontalChange));
        RestartHideTimer(viewer, state);
    }

    /// <summary>
    /// Pure offset-change predicate behind the reveal decision (exposed for
    /// tests). True only when a scroll offset moved by a finite nonzero amount
    /// with no content/viewport resize in the same change - the signature of
    /// wheel, keyboard, thumb-drag and drag scrolling. Zero deltas,
    /// non-finite deltas, layout-only changes (extent/viewport movement with
    /// the offsets at rest) and layout-caused clamps (an offset change bundled
    /// with a resize, as produced by folded bars re-wrapping content, or by
    /// content streaming in) are all rejected, so bars appear only for
    /// scrolling the user actually performed and never flash on and off at
    /// rest.
    /// </summary>
    internal static bool IsOffsetChange(
        double verticalChange,
        double horizontalChange,
        double extentHeightChange = 0,
        double extentWidthChange = 0,
        double viewportHeightChange = 0,
        double viewportWidthChange = 0)
    {
        if (!IsFiniteNonZero(verticalChange) && !IsFiniteNonZero(horizontalChange))
        {
            return false;
        }
        return !IsLayoutSizeChange(extentHeightChange, extentWidthChange, viewportHeightChange, viewportWidthChange);
    }

    /// <summary>True when any content or viewport dimension changed alongside the offset move.</summary>
    private static bool IsLayoutSizeChange(
        double extentHeightChange,
        double extentWidthChange,
        double viewportHeightChange,
        double viewportWidthChange) =>
        IsFiniteNonZero(extentHeightChange) || IsFiniteNonZero(extentWidthChange) ||
        IsFiniteNonZero(viewportHeightChange) || IsFiniteNonZero(viewportWidthChange);

    private static bool IsFiniteNonZero(double value) =>
        value != 0.0 && !double.IsNaN(value) && !double.IsInfinity(value);

    // --------------------------------------------------------------- idle timer

    /// <summary>
    /// Idle-delay expiry for a viewer: while a thumb/drag still holds mouse
    /// capture linked to the viewer, the bars stay up and the 700 ms window
    /// restarts; otherwise the bars fold away again.
    /// </summary>
    /// <remarks>
    /// The real timer stops itself before delegating here (see
    /// <see cref="OnHideTimerTick"/>), so a tick that finds the state gone -
    /// Detach ran between ticks - always ends with its timer dead and its
    /// closure no longer rooting the viewer, never with a repeating timer
    /// ticking on a viewer nobody manages. A detaching state is equally
    /// hands-off: the fold/restore cycle Detach is driving must be the last
    /// word, so no tick may restart a timer for it.
    /// </remarks>
    internal static void HandleHideTick(ScrollViewer viewer)
    {
        if (viewer.GetValue(StateProperty) is not ViewerState state) return;
        if (state.Detaching) return;

        if (ShouldPostponeHide(viewer, Mouse.Captured))
        {
            RestartHideTimer(viewer, state);
            return;
        }

        // The fold kills the timer outright (the next reveal creates a
        // fresh one) instead of parking a stopped instance on the state.
        StopHideTimer(state);
        Hide(viewer);
    }

    /// <summary>
    /// True while the captured element can still scroll this viewer: a thumb,
    /// track button or dragged content inside it, or a host control whose tree
    /// contains it (text-selection drags capture the TextBox, not the
    /// ScrollViewer nested in its template). Anything else never postpones.
    /// </summary>
    internal static bool ShouldPostponeHide(ScrollViewer viewer, IInputElement? captured)
    {
        if (captured is not DependencyObject capturedNode) return false;
        return IsAncestorOrSelf(capturedNode, viewer)   // capture on a host of this viewer
            || IsAncestorOrSelf(viewer, capturedNode);   // capture inside this viewer
    }

    private static void RestartHideTimer(ScrollViewer viewer, ViewerState state)
    {
        // Detach has claimed this viewer: never (re)start a timer for it.
        if (state.Detaching) return;

        var timer = state.HideTimer;
        if (timer is null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = HideDelay };
            // Only a running timer roots the viewer (through the dispatcher's
            // timer list); Unloaded stops it and clears the state, so the
            // viewer and this closure become collectable together. The tick
            // stops its own timer before running the decision, so a tick
            // that lands after Detach cleared the state cannot leave a
            // running timer behind - nothing would ever stop it, and this
            // closure would keep rooting the viewer tick after tick.
            timer.Tick += (_, _) => OnHideTimerTick(viewer, timer);
            state.HideTimer = timer;
        }
        timer.Stop();
        timer.Start();
    }

    /// <summary>
    /// Real DispatcherTimer tick: the firing timer is stopped unconditionally
    /// before the fold decision runs. The postpone path restarts it (Stop +
    /// Start is a restart), the fold path leaves it stopped with the
    /// reference dropped, and a tick on a state-less (detached) viewer ends
    /// right there - the timer never survives a tick unmanaged.
    /// </summary>
    private static void OnHideTimerTick(ScrollViewer viewer, DispatcherTimer timer)
    {
        timer.Stop();
        HandleHideTick(viewer);
    }

    /// <summary>Stops the idle timer and drops the reference; the next reveal creates a fresh one.</summary>
    private static void StopHideTimer(ViewerState state)
    {
        state.HideTimer?.Stop();
        state.HideTimer = null;
    }

    // ------------------------------------------------------------- state/unload

    /// <summary>
    /// Unload path: stops the idle timer, puts the app-configured
    /// visibilities back, and drops the attached state entirely so neither a
    /// timer tick nor a static field can keep the unloaded viewer alive. A
    /// later reload captures fresh originals through Loaded.
    /// </summary>
    /// <remarks>
    /// Reentrancy-hardened: the state is marked detaching - and its timer
    /// stopped and dropped - BEFORE the visibilities are restored, because
    /// the restore can re-enter the reveal pipeline (a ScrollChanged from
    /// the layout pass it invalidates, a stray Show), and a re-entrant
    /// reveal must not create or restart a timer for a viewer that is on
    /// its way out; a running timer's Tick closure would root it forever.
    /// The attached state is cleared only after the restore, while every
    /// re-entrant caller still finds the guarded state instead of capturing
    /// a fresh one mid-restore.
    /// </remarks>
    internal static void Detach(ScrollViewer viewer)
    {
        if (viewer.GetValue(StateProperty) is not ViewerState state) return;
        if (state.Detaching) return;   // a re-entrant Detach is already in progress

        state.Detaching = true;
        StopHideTimer(state);
        ShowBars(viewer, state, vertical: true, horizontal: true);
        viewer.ClearValue(StateProperty);
    }

    /// <summary>
    /// Returns the per-viewer state, capturing the app-configured visibilities
    /// on first touch so every later Hide/Show round-trips exactly those
    /// values.
    /// </summary>
    private static ViewerState EnsureState(ScrollViewer viewer)
    {
        if (viewer.GetValue(StateProperty) is ViewerState existing) return existing;

        var state = new ViewerState
        {
            OriginalVertical = viewer.VerticalScrollBarVisibility,
            OriginalHorizontal = viewer.HorizontalScrollBarVisibility,
        };
        viewer.SetValue(StateProperty, state);
        return state;
    }

    /// <summary>Walks visual (then logical) parents; works before the tree has ever been rendered.</summary>
    private static bool IsAncestorOrSelf(DependencyObject ancestor, DependencyObject node)
    {
        for (var current = node; current is not null; current = GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }
        return false;
    }

    private static DependencyObject? GetParent(DependencyObject node)
    {
        if (node is Visual or Visual3D)
        {
            var visualParent = VisualTreeHelper.GetParent(node);
            if (visualParent is not null) return visualParent;
        }
        return node is FrameworkContentElement contentElement ? contentElement.Parent : LogicalTreeHelper.GetParent(node);
    }

    /// <summary>Per-viewer bookkeeping, stored on the viewer itself.</summary>
    private sealed class ViewerState
    {
        /// <summary>Vertical bar visibility as the app/style/template configured it.</summary>
        public ScrollBarVisibility OriginalVertical;

        /// <summary>Horizontal bar visibility as the app/style/template configured it.</summary>
        public ScrollBarVisibility OriginalHorizontal;

        /// <summary>Idle-delay timer; restarted by reveals, stopped by folds and by Unloaded.</summary>
        public DispatcherTimer? HideTimer;

        /// <summary>
        /// True while Detach is restoring the configured visibilities;
        /// blocks every timer (re)start for a viewer that is going away.
        /// </summary>
        public bool Detaching;
    }
}
