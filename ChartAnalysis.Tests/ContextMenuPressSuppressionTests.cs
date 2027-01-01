using System.Windows.Input;
using ChartAnalysis.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Regression coverage for the market index picker's dismissal leak: a right press on
/// the heading dismissed the open menu and set a suppression flag that only the
/// Button's ContextMenuOpening (or a later right/middle press) cleared. If that press
/// was released off the heading or outside the window, ContextMenuOpening never fired
/// and the stale flag swallowed the next keyboard (Shift+F10 / Apps) or left-press
/// context-menu gesture. The suppression now ends with the gesture that started it.
/// </summary>
[TestClass]
public sealed class ContextMenuPressSuppressionTests
{
    private static ContextMenuPressSuppression DismissedByRightPress()
    {
        var suppression = new ContextMenuPressSuppression();
        suppression.OnMouseDown();
        suppression.OnDismissingRightPress();
        Assert.IsTrue(suppression.IsSuppressing);
        return suppression;
    }

    [TestMethod]
    public void RightRelease_IsConsumed_AndSuppressionEnds()
    {
        var suppression = DismissedByRightPress();

        Assert.IsTrue(suppression.OnMouseUp(MouseButton.Right));
        Assert.IsFalse(suppression.IsSuppressing);
        Assert.IsFalse(suppression.OnContextMenuOpening());
    }

    [TestMethod]
    public void RightRelease_ConsumesOnlyOneOpening()
    {
        var suppression = DismissedByRightPress();

        Assert.IsTrue(suppression.OnContextMenuOpening());
        Assert.IsFalse(suppression.OnContextMenuOpening());
    }

    [TestMethod]
    public void DragOffRelease_DoesNotLeakIntoKeyboardGesture()
    {
        // Press on the heading, release never routed to the window (drag-off / outside).
        var suppression = DismissedByRightPress();

        // Shift+F10 or the Apps key starts a key gesture: keyboard menus are never suppressed.
        suppression.OnKeyDown();
        Assert.IsFalse(suppression.OnContextMenuOpening());
    }

    [TestMethod]
    public void DragOffRelease_DoesNotLeakIntoNextMousePress()
    {
        var suppression = DismissedByRightPress();

        // The next gesture is a right press on the now closed heading, which should open
        // the attached context menu on its own release.
        suppression.OnMouseDown();
        Assert.IsFalse(suppression.IsSuppressing);
        Assert.IsFalse(suppression.OnMouseUp(MouseButton.Right));
        Assert.IsFalse(suppression.OnContextMenuOpening());
    }

    [TestMethod]
    public void DragOffRelease_DoesNotLeakIntoLeftPressOrDeactivation()
    {
        var fromLeft = DismissedByRightPress();
        fromLeft.OnMouseDown();
        Assert.IsFalse(fromLeft.OnContextMenuOpening());

        var fromDeactivate = DismissedByRightPress();
        fromDeactivate.OnDeactivated();
        Assert.IsFalse(fromDeactivate.IsSuppressing);
        Assert.IsFalse(fromDeactivate.OnContextMenuOpening());
    }

    [TestMethod]
    public void MiddleButton_IsNeverConsumed()
    {
        var suppression = DismissedByRightPress();

        Assert.IsFalse(suppression.OnMouseUp(MouseButton.Middle));
        Assert.IsTrue(suppression.OnMouseUp(MouseButton.Right));
    }

    [TestMethod]
    public void OpeningWithoutDismissingPress_IsNeverCancelled()
    {
        var suppression = new ContextMenuPressSuppression();
        suppression.OnMouseDown();

        Assert.IsFalse(suppression.OnContextMenuOpening());
    }

    // ------------------------------------------------------- MainWindow wiring

    private static string ReadMainWindowCode()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "MainWindow.xaml.cs");
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }
            dir = dir.Parent;
        }

        Assert.Fail("Could not locate MainWindow.xaml.cs above AppContext.BaseDirectory.");
        return null!;
    }

    private static string MethodBody(string code, string signature, string nextSignature)
    {
        var start = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Could not find handler: {signature}");
        var end = code.IndexOf(nextSignature, start + signature.Length, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Could not find end marker: {nextSignature}");
        return code.Substring(start, end - start);
    }

    [TestMethod]
    public void MainWindow_EndsSuppression_OnReleaseKeyPressAndDeactivation()
    {
        var code = ReadMainWindowCode();

        StringAssert.Contains(code, "PreviewMouseUp += MainWindow_PreviewMouseUp;");
        StringAssert.Contains(code, "_marketIndexContextMenuSuppression.OnMouseDown();");

        var nonLeftPress = MethodBody(
            code,
            "private void MainWindow_PreviewMouseNonLeftButtonDown",
            "private void MainWindow_PreviewMouseUp");
        StringAssert.Contains(nonLeftPress, "_marketIndexContextMenuSuppression.OnDismissingRightPress();");
        StringAssert.Contains(nonLeftPress, "e.Handled = true;");

        var leftPress = MethodBody(
            code,
            "private void MainWindow_PreviewMouseLeftButtonDown",
            "private void MainWindow_PreviewMouseNonLeftButtonDown");
        StringAssert.Contains(leftPress, "_marketIndexContextMenuSuppression.OnMouseDown();");

        var mouseUp = MethodBody(
            code,
            "private void MainWindow_PreviewMouseUp",
            "private void MarketIndexPickerButton_ContextMenuOpening");
        StringAssert.Contains(mouseUp, "_marketIndexContextMenuSuppression.OnMouseUp(e.ChangedButton)");
        StringAssert.Contains(mouseUp, "e.Handled = true;");

        var contextMenuOpening = MethodBody(
            code,
            "private void MarketIndexPickerButton_ContextMenuOpening",
            "private void MainWindow_Deactivated");
        StringAssert.Contains(contextMenuOpening, "_marketIndexContextMenuSuppression.OnContextMenuOpening()");

        var deactivated = MethodBody(
            code,
            "private void MainWindow_Deactivated",
            "private void MarketIndexMenu_Opened");
        StringAssert.Contains(deactivated, "_marketIndexContextMenuSuppression.OnDeactivated();");

        var keyDownStart = code.IndexOf("private void MainWindow_PreviewKeyDown", StringComparison.Ordinal);
        Assert.IsTrue(keyDownStart >= 0, "Could not find MainWindow_PreviewKeyDown.");
        var keyDownHead = code.Substring(keyDownStart, Math.Min(900, code.Length - keyDownStart));
        StringAssert.Contains(keyDownHead, "_marketIndexContextMenuSuppression.OnKeyDown();");

        Assert.IsFalse(
            code.Contains("_suppressMarketIndexContextMenuOpen", StringComparison.Ordinal),
            "The one-shot market index context-menu flag must not be reintroduced.");
    }
}
