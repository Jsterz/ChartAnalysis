using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ChartAnalysis.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Tests for Slice 17: the app-wide auto-hide scrollbar behavior. The pure
/// offset-change predicate is checked with plain doubles; every check that
/// touches WPF objects runs on a dedicated STA thread (WPF dependency
/// properties cannot safely be touched from the MTA threads the test host
/// uses), covering the Hide/Show round-trip, the Disabled exemption, the
/// reveal pipeline behind ScrollChanged, the idle-fold decision with and
/// without mouse capture, the unload cleanup, Register's thread-safe
/// idempotency, a hide-tick landing after Detach, and end-to-end passes
/// through the real class handlers with a shown window - flat and nested,
/// the nested one proving that scrolling an inner viewer never reveals or
/// timeout-restarts an ancestor viewer's bars.
/// </summary>
[TestClass]
public sealed class AutoHideScrollBehaviorTests
{
    // ------------------------------------------------------------- STA plumbing

    /// <summary>Runs the WPF checks on a fresh STA thread and rethrows any failure on the test thread.</summary>
    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>Pumps the STA thread's dispatcher so layout, Loaded and DispatcherTimer ticks can run.</summary>
    private static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static ScrollViewer NewViewer(ScrollBarVisibility vertical, ScrollBarVisibility horizontal) => new()
    {
        VerticalScrollBarVisibility = vertical,
        HorizontalScrollBarVisibility = horizontal,
    };

    [TestMethod]
    public void KeepScrollBarVisible_AttachedProperty_DefaultsFalseAndRoundTrips()
    {
        RunOnSta(() =>
        {
            var viewer = NewViewer(ScrollBarVisibility.Auto, ScrollBarVisibility.Auto);
            Assert.IsFalse(AutoHideScrollBehavior.GetKeepScrollBarVisible(viewer));

            AutoHideScrollBehavior.SetKeepScrollBarVisible(viewer, true);
            Assert.IsTrue(AutoHideScrollBehavior.GetKeepScrollBarVisible(viewer));

            AutoHideScrollBehavior.SetKeepScrollBarVisible(viewer, false);
            Assert.IsFalse(AutoHideScrollBehavior.GetKeepScrollBarVisible(viewer));
        });
    }

    // --------------------------------------------------- Hide/Show state machine

    [TestMethod]
    public void Hide_ThenShow_RestoresConfiguredVisibilities()
    {
        RunOnSta(() =>
        {
            foreach (var configured in new[] { ScrollBarVisibility.Auto, ScrollBarVisibility.Visible })
            {
                var viewer = NewViewer(configured, configured);
                AutoHideScrollBehavior.Hide(viewer);
                Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility,
                    $"idle folds a vertical {configured} bar away");
                Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.HorizontalScrollBarVisibility,
                    $"idle folds a horizontal {configured} bar away");
                AutoHideScrollBehavior.Show(viewer);
                Assert.AreEqual(configured, viewer.VerticalScrollBarVisibility,
                    "Show restores the configured vertical visibility");
                Assert.AreEqual(configured, viewer.HorizontalScrollBarVisibility,
                    "Show restores the configured horizontal visibility");
            }
        });
    }

    [TestMethod]
    public void Hide_LeavesExplicitlyHiddenBarsAlone()
    {
        RunOnSta(() =>
        {
            var viewer = NewViewer(ScrollBarVisibility.Hidden, ScrollBarVisibility.Hidden);
            AutoHideScrollBehavior.Hide(viewer);
            Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility);
            AutoHideScrollBehavior.Show(viewer);
            Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility,
                "a bar the app hid on purpose is never forced up by scrolling");
        });
    }

    [TestMethod]
    public void Hide_PreservesDisabledScrolling()
    {
        RunOnSta(() =>
        {
            var disabled = NewViewer(ScrollBarVisibility.Disabled, ScrollBarVisibility.Disabled);
            AutoHideScrollBehavior.Hide(disabled);
            Assert.AreEqual(ScrollBarVisibility.Disabled, disabled.VerticalScrollBarVisibility,
                "vertical Disabled must stay Disabled - Hidden would silently re-enable scrolling");
            Assert.AreEqual(ScrollBarVisibility.Disabled, disabled.HorizontalScrollBarVisibility);
            AutoHideScrollBehavior.Show(disabled);
            Assert.AreEqual(ScrollBarVisibility.Disabled, disabled.VerticalScrollBarVisibility);
            Assert.AreEqual(ScrollBarVisibility.Disabled, disabled.HorizontalScrollBarVisibility);

            var mixed = NewViewer(ScrollBarVisibility.Auto, ScrollBarVisibility.Disabled);
            AutoHideScrollBehavior.Hide(mixed);
            Assert.AreEqual(ScrollBarVisibility.Hidden, mixed.VerticalScrollBarVisibility,
                "the Auto side still folds");
            Assert.AreEqual(ScrollBarVisibility.Disabled, mixed.HorizontalScrollBarVisibility,
                "the Disabled side is untouched");
            AutoHideScrollBehavior.Show(mixed);
            Assert.AreEqual(ScrollBarVisibility.Auto, mixed.VerticalScrollBarVisibility);
            Assert.AreEqual(ScrollBarVisibility.Disabled, mixed.HorizontalScrollBarVisibility);
        });
    }

    // ------------------------------------------------ pure offset-change predicate

    [TestMethod]
    public void IsOffsetChange_RejectsZeroLayoutOnlyAndNonFiniteChanges()
    {
        // Zero movement never reveals, with or without content/viewport growth.
        Assert.IsFalse(AutoHideScrollBehavior.IsOffsetChange(0, 0), "no movement");
        Assert.IsFalse(
            AutoHideScrollBehavior.IsOffsetChange(0, 0, extentHeightChange: 400, viewportHeightChange: 50),
            "content-size-only change");

        // Non-finite deltas count as no movement.
        Assert.IsFalse(AutoHideScrollBehavior.IsOffsetChange(double.NaN, 0), "NaN vertical change");
        Assert.IsFalse(AutoHideScrollBehavior.IsOffsetChange(0, double.PositiveInfinity), "infinite horizontal change");

        // Pure offset movement - wheel, keyboard, thumb and drag scrolling - reveals.
        Assert.IsTrue(AutoHideScrollBehavior.IsOffsetChange(12, 0), "vertical movement");
        Assert.IsTrue(AutoHideScrollBehavior.IsOffsetChange(0, -2.5), "horizontal movement");
        Assert.IsTrue(AutoHideScrollBehavior.IsOffsetChange(-1, 4), "diagonal movement");

        // Offset changes bundled with a resize in the same event are
        // layout-caused: folded bars re-wrapping content and clamping the
        // offset at the bottom, or streamed content growth. Revealing on
        // those would flash the bars on and off forever at the bottom of
        // wrapped content.
        Assert.IsFalse(
            AutoHideScrollBehavior.IsOffsetChange(-30, 0, extentHeightChange: -30, viewportWidthChange: 10),
            "visibility-toggle clamp");
        Assert.IsFalse(
            AutoHideScrollBehavior.IsOffsetChange(0, 6, extentWidthChange: 6),
            "horizontal re-wrap clamp");
    }

    [TestMethod]
    public void HideDelay_Is700Milliseconds()
    {
        Assert.AreEqual(TimeSpan.FromMilliseconds(700), AutoHideScrollBehavior.HideDelay,
            "the plan pins the idle delay to 700 ms");
    }

    // ------------------------------------------------------- reveal pipeline

    [TestMethod]
    public void HandleScrollChanged_PureOffsetMovement_RevealsOnlyTheMovedBar()
    {
        RunOnSta(() =>
        {
            var viewer = NewViewer(ScrollBarVisibility.Auto, ScrollBarVisibility.Auto);
            AutoHideScrollBehavior.Hide(viewer);

            AutoHideScrollBehavior.HandleScrollChanged(viewer, verticalChange: 12);
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility,
                "vertical movement reveals the vertical bar");
            Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.HorizontalScrollBarVisibility,
                "the horizontal bar stays folded");

            AutoHideScrollBehavior.HandleScrollChanged(viewer, horizontalChange: 8);
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.HorizontalScrollBarVisibility,
                "horizontal movement reveals the horizontal bar");
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility,
                "the vertical bar stays up from the earlier movement");

            // Content-size-only growth and wheel attempts at a boundary never reveal.
            AutoHideScrollBehavior.Hide(viewer);
            AutoHideScrollBehavior.HandleScrollChanged(
                viewer, 0, 0, extentHeightChange: 500, viewportHeightChange: 60);
            Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility,
                "content-size-only change reveals nothing");
            AutoHideScrollBehavior.HandleScrollChanged(viewer, verticalChange: 0);
            Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility,
                "wheel attempt at a scroll boundary reveals nothing");

            AutoHideScrollBehavior.Detach(viewer);   // stops the idle timer the reveals restarted
        });
    }

    [TestMethod]
    public void HandleScrollChanged_NeverRevealsDisabledBars()
    {
        RunOnSta(() =>
        {
            var viewer = NewViewer(ScrollBarVisibility.Disabled, ScrollBarVisibility.Disabled);
            AutoHideScrollBehavior.HandleScrollChanged(viewer, verticalChange: 10);
            Assert.AreEqual(ScrollBarVisibility.Disabled, viewer.VerticalScrollBarVisibility,
                "a Disabled bar is never revealed");
            Assert.AreEqual(ScrollBarVisibility.Disabled, viewer.HorizontalScrollBarVisibility);
            AutoHideScrollBehavior.Detach(viewer);
        });
    }

    // --------------------------------------------------------- idle fold window

    [TestMethod]
    public void HandleHideTick_WithoutCapture_FoldsBarsBack()
    {
        RunOnSta(() =>
        {
            var viewer = NewViewer(ScrollBarVisibility.Auto, ScrollBarVisibility.Disabled);
            AutoHideScrollBehavior.Hide(viewer);
            AutoHideScrollBehavior.HandleScrollChanged(viewer, verticalChange: 20);
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility,
                "scrolling shows the bar");

            // Mouse.Captured is null on a bare STA thread, so the tick folds.
            AutoHideScrollBehavior.HandleHideTick(viewer);

            Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility,
                "after the idle delay the bar folds away again");
            Assert.AreEqual(ScrollBarVisibility.Disabled, viewer.HorizontalScrollBarVisibility);
            AutoHideScrollBehavior.Detach(viewer);
        });
    }

    [TestMethod]
    public void ShouldPostponeHide_OnlyForCaptureLinkedToTheViewer()
    {
        RunOnSta(() =>
        {
            var viewer = NewViewer(ScrollBarVisibility.Auto, ScrollBarVisibility.Disabled);
            var host = new Grid();
            host.Children.Add(viewer);
            var unrelated = new Grid();
            var content = new StackPanel();
            viewer.Content = content;

            Assert.IsFalse(AutoHideScrollBehavior.ShouldPostponeHide(viewer, null),
                "no capture never postpones");
            Assert.IsFalse(AutoHideScrollBehavior.ShouldPostponeHide(viewer, unrelated),
                "capture elsewhere never postpones");
            Assert.IsTrue(AutoHideScrollBehavior.ShouldPostponeHide(viewer, host),
                "capture on a host whose tree contains the viewer postpones (drag-select in a text viewer captures the TextBox, not the nested viewer)");
            Assert.IsTrue(AutoHideScrollBehavior.ShouldPostponeHide(viewer, content),
                "capture inside the viewer postpones (thumb, track buttons, dragged content)");
        });
    }

    // ------------------------------------------------------------ unload cleanup

    [TestMethod]
    public void Detach_RestoresConfiguredVisibilitiesAndAllowsFreshCapture()
    {
        RunOnSta(() =>
        {
            var viewer = NewViewer(ScrollBarVisibility.Auto, ScrollBarVisibility.Visible);
            AutoHideScrollBehavior.Hide(viewer);
            AutoHideScrollBehavior.Detach(viewer);
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility,
                "unloading puts the configured vertical visibility back");
            Assert.AreEqual(ScrollBarVisibility.Visible, viewer.HorizontalScrollBarVisibility,
                "unloading puts the configured horizontal visibility back");

            // A later reload must capture fresh originals, not the folded values.
            AutoHideScrollBehavior.Hide(viewer);
            Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility);
            AutoHideScrollBehavior.Show(viewer);
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility);
            Assert.AreEqual(ScrollBarVisibility.Visible, viewer.HorizontalScrollBarVisibility);
        });
    }

    [TestMethod]
    public void HandleHideTick_AfterDetach_NeverFoldsTheRestoredBars()
    {
        RunOnSta(() =>
        {
            var viewer = NewViewer(ScrollBarVisibility.Auto, ScrollBarVisibility.Disabled);
            AutoHideScrollBehavior.HandleScrollChanged(viewer, verticalChange: 15);   // reveals and starts the idle timer
            AutoHideScrollBehavior.Detach(viewer);
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility,
                "Detach restores the configured visibility");

            // A tick whose timer was already firing when Detach ran finds
            // no state and must be a pure no-op: the restored bars stay
            // up, and no timer is (re)started for a viewer nobody owns
            // anymore.
            AutoHideScrollBehavior.HandleHideTick(viewer);
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility,
                "a state-less tick never folds the restored bars");
        });
    }

    // --------------------------------------------- end-to-end through the class handlers

    [TestMethod]
    public void ClassHandlers_FoldBarsAtIdleAndRevealOnRealScrolling()
    {
        RunOnSta(() =>
        {
            AutoHideScrollBehavior.Register();   // idempotent; the same call App.OnStartup makes

            var viewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            var rows = new StackPanel();
            for (var i = 0; i < 80; i++)
            {
                rows.Children.Add(new TextBlock { Text = "row " + i });
            }
            viewer.Content = rows;

            // The test host runs this scenario on a secondary STA dispatcher,
            // where WPF only dispatches class handlers for the direct Loaded
            // event when the element also carries at least one instance
            // handler for it (on the app's main STA thread, which is what
            // production uses, the class handlers fire unconditionally). The
            // no-op instance handler makes the real class handler run here
            // too; it changes nothing else.
            viewer.Loaded += (_, _) => { };

            var window = new Window
            {
                Content = viewer,
                Width = 220,
                Height = 260,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.ToolWindow,
            };
            try
            {
                window.Show();
                Pump(TimeSpan.FromMilliseconds(400));

                Assert.IsTrue(viewer.ScrollableHeight > 0, "fixture must actually be scrollable");
                Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility,
                    "the Loaded class handler folds the bar at idle");

                viewer.ScrollToVerticalOffset(60);   // pure offset movement, like wheel/keyboard/drag
                Pump(TimeSpan.FromMilliseconds(120));
                Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility,
                    "actual scrolling reveals the bar");

                Pump(TimeSpan.FromMilliseconds(900));   // past the 700 ms idle delay
                Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility,
                    "700 ms without offset changes folds the bar again");
            }
            finally
            {
                window.Close();
                Pump(TimeSpan.FromMilliseconds(100));   // let Unloaded run its Detach
            }
        });
    }

    [TestMethod]
    public void Register_ConcurrentAndRepeatedCalls_NeverThrowOrDoubleRegister()
    {
        RunOnSta(() =>
        {
            // No priming call first: when this test is the first to touch
            // the behavior, the racers below contend for the actual
            // installation instead of a no-op fast path.
            Exception? failure = null;
            var racers = new Thread[4];
            for (var i = 0; i < racers.Length; i++)
            {
                racers[i] = new Thread(() =>
                {
                    try
                    {
                        for (var n = 0; n < 8; n++)
                        {
                            AutoHideScrollBehavior.Register();
                        }
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                });
                racers[i].SetApartmentState(ApartmentState.STA);
                racers[i].Start();
            }
            foreach (var racer in racers) racer.Join();
            Assert.IsNull(failure, "Register must be safe to call from concurrent threads");

            // Whichever racer won, exactly one installation exists now; the
            // call below is the same idempotent one App.OnStartup makes.
            AutoHideScrollBehavior.Register();

            // The single installed handler set still behaves: a full
            // fold/reveal round-trip on a fresh viewer.
            var viewer = NewViewer(ScrollBarVisibility.Auto, ScrollBarVisibility.Disabled);
            AutoHideScrollBehavior.Hide(viewer);
            Assert.AreEqual(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility,
                "the installed pipeline still folds at idle");
            AutoHideScrollBehavior.HandleScrollChanged(viewer, verticalChange: 12);
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility,
                "the installed pipeline still reveals on offset movement");
            AutoHideScrollBehavior.Detach(viewer);
            Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility,
                "the installed pipeline still restores on unload");
        });
    }

    [TestMethod]
    public void ClassHandlers_NestedViewerScrollingNeverTouchesTheOuterBars()
    {
        RunOnSta(() =>
        {
            AutoHideScrollBehavior.Register();

            // The inner viewer scrolls its own tall content from inside the
            // outer viewer's content - the shape of the Newsfeed inners
            // inside the results viewer, or of any text viewer nested in
            // another scroller.
            var innerRows = new StackPanel();
            for (var i = 0; i < 60; i++)
            {
                innerRows.Children.Add(new TextBlock { Text = "inner " + i });
            }
            var inner = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Height = 120,
                Content = innerRows,
            };

            var outerRows = new StackPanel();
            for (var i = 0; i < 80; i++)
            {
                outerRows.Children.Add(new TextBlock { Text = "outer " + i });
            }
            outerRows.Children.Add(inner);
            var outer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = outerRows,
            };

            // Same secondary-dispatcher quirk as the end-to-end test above:
            // class handlers for the direct Loaded event fire only when the
            // element also carries an instance handler for it.
            inner.Loaded += (_, _) => { };
            outer.Loaded += (_, _) => { };

            var window = new Window
            {
                Content = outer,
                Width = 240,
                Height = 300,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.ToolWindow,
            };
            try
            {
                window.Show();
                Pump(TimeSpan.FromMilliseconds(400));

                Assert.IsTrue(inner.ScrollableHeight > 0, "inner fixture must be scrollable");
                Assert.IsTrue(outer.ScrollableHeight > 0, "outer fixture must be scrollable");
                Assert.AreEqual(ScrollBarVisibility.Hidden, inner.VerticalScrollBarVisibility,
                    "the inner bar folds at idle");
                Assert.AreEqual(ScrollBarVisibility.Hidden, outer.VerticalScrollBarVisibility,
                    "the outer bar folds at idle");

                // Scroll the inner viewer. Its ScrollChanged bubbles up
                // through the outer viewer's class handler carrying the
                // INNER viewer's deltas; the outer must ignore it: no
                // reveal of its bars.
                inner.ScrollToVerticalOffset(40);
                Pump(TimeSpan.FromMilliseconds(120));
                Assert.AreEqual(ScrollBarVisibility.Auto, inner.VerticalScrollBarVisibility,
                    "scrolling the inner viewer reveals the inner bar");
                Assert.AreEqual(ScrollBarVisibility.Hidden, outer.VerticalScrollBarVisibility,
                    "the inner viewer's scroll must not reveal the outer bar");

                // Idle: both fold back.
                Pump(TimeSpan.FromMilliseconds(900));
                Assert.AreEqual(ScrollBarVisibility.Hidden, inner.VerticalScrollBarVisibility,
                    "the inner bar folds after the idle delay");
                Assert.AreEqual(ScrollBarVisibility.Hidden, outer.VerticalScrollBarVisibility,
                    "the outer bar stays folded");

                // Scroll the outer viewer: its own event must reveal its
                // own bar.
                outer.ScrollToVerticalOffset(80);
                Pump(TimeSpan.FromMilliseconds(400));
                Assert.AreEqual(ScrollBarVisibility.Auto, outer.VerticalScrollBarVisibility,
                    "scrolling the outer viewer reveals the outer bar");
                Assert.AreEqual(ScrollBarVisibility.Hidden, inner.VerticalScrollBarVisibility,
                    "the inner bar is untouched by the outer viewer's scroll");

                // Timeout-restart half of the defect: the outer viewer was
                // revealed ~400 ms ago. Scrolling the inner viewer now must
                // not restart the outer viewer's 700 ms window, so the
                // outer bar folds on its own original schedule even though
                // the inner viewer scrolled 400 ms ago and is still up.
                inner.ScrollToVerticalOffset(80);
                Pump(TimeSpan.FromMilliseconds(500));
                Assert.AreEqual(ScrollBarVisibility.Auto, inner.VerticalScrollBarVisibility,
                    "the inner viewer's own bar is up on its own idle window");
                Assert.AreEqual(ScrollBarVisibility.Hidden, outer.VerticalScrollBarVisibility,
                    "an inner viewer's scroll must not restart the outer viewer's idle timer");
            }
            finally
            {
                window.Close();
                Pump(TimeSpan.FromMilliseconds(100));   // let Unloaded run its Detach
            }
        });
    }
}
