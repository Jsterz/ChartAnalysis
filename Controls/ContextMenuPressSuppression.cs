using System.Windows.Input;

namespace ChartAnalysis.Controls;

/// <summary>
/// Tracks the suppression of the context menu that a control's attached
/// <see cref="System.Windows.Controls.ContextMenu"/> would open on the release of
/// the right press that just dismissed that control's open menu.
///
/// The suppression belongs to the mouse gesture that started it, never to a later
/// one: it is cleared when that gesture ends (right-button release), when any mouse
/// press or key press starts a new gesture, and when the owning window is
/// deactivated. A release that never reaches the window (drag-off, or release while
/// the pointer is outside) therefore cannot leave a stale suppression that would
/// swallow a later keyboard Shift+F10 / Apps context-menu gesture.
/// </summary>
public sealed class ContextMenuPressSuppression
{
    private bool _suppressing;

    /// <summary>True while the dismissing right press is still in flight.</summary>
    public bool IsSuppressing => _suppressing;

    /// <summary>
    /// Start of any mouse press. Drops a suppression whose gesture end was never
    /// delivered, so the new gesture is never affected by the previous one.
    /// </summary>
    public void OnMouseDown() => _suppressing = false;

    /// <summary>
    /// A right press on the menu's own target while that menu was open: the release
    /// of this press must not reopen the attached context menu.
    /// </summary>
    public void OnDismissingRightPress() => _suppressing = true;

    /// <summary>
    /// Start of any key press. Keyboard context-menu gestures (Shift+F10, Apps key)
    /// are never swallowed by a suppression left over from a mouse gesture.
    /// </summary>
    public void OnKeyDown() => _suppressing = false;

    /// <summary>Window deactivated: no gesture is in flight any more.</summary>
    public void OnDeactivated() => _suppressing = false;

    /// <summary>
    /// Mouse release. Returns true when the release must be consumed so the attached
    /// context menu stays closed; the suppression always ends with a right release.
    /// </summary>
    public bool OnMouseUp(MouseButton button)
    {
        var consume = _suppressing && button == MouseButton.Right;
        if (button == MouseButton.Right)
        {
            _suppressing = false;
        }
        return consume;
    }

    /// <summary>
    /// Context-menu opening. Returns true when this opening is the release of the
    /// dismissing right press and must be cancelled; the suppression is consumed.
    /// </summary>
    public bool OnContextMenuOpening()
    {
        if (!_suppressing)
        {
            return false;
        }
        _suppressing = false;
        return true;
    }
}
