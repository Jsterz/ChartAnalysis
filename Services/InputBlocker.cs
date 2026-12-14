using System.Threading;

namespace ChartAnalysis.Services;

/// <summary>
/// Temporarily swallows key presses and mouse-button/wheel events system-wide with low-level hooks.
/// This keeps stray clicks, scrolling and key presses from changing the target window while its
/// snapshot is being taken. Pointer movement is deliberately left alone so the cursor stays
/// responsive. Hooks are removed on dispose; a failsafe timer releases input after the requested
/// freeze window even if the capture never finishes, and Windows itself stops calling a stalled
/// low-level hook.
/// </summary>
internal sealed class InputBlocker : IDisposable
{
    private readonly NativeMethods.HookProc _hookProc;
    private readonly IntPtr _keyboardHook;
    private readonly IntPtr _mouseHook;
    private readonly Timer? _failsafeTimer;
    private volatile bool _active = true;
    private bool _disposed;

    public InputBlocker(TimeSpan freezeDuration)
    {
        // One callback is enough: the same proc receives both keyboard and mouse notifications.
        _hookProc = HookCallback;
        var module = NativeMethods.GetModuleHandle(null);

        // Each hook is installed in its own try so a failure installing one
        // (e.g. the keyboard hook) does not skip attempting the other; half the
        // protection is still better than none, and a capture must work with
        // whatever hooks could be installed.
        try
        {
            _keyboardHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WhKeyboardLl, _hookProc, module, 0);
        }
        catch
        {
            // Input protection is best effort. A capture must still work without it.
            _keyboardHook = IntPtr.Zero;
        }

        try
        {
            _mouseHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WhMouseLl, _hookProc, module, 0);
        }
        catch
        {
            // Input protection is best effort. A capture must still work without it.
            _mouseHook = IntPtr.Zero;
        }

        if (_keyboardHook == IntPtr.Zero && _mouseHook == IntPtr.Zero) return;

        if (freezeDuration <= TimeSpan.Zero)
        {
            _active = false;
            return;
        }

        _failsafeTimer = new Timer(
            _ => _active = false,
            null,
            freezeDuration,
            Timeout.InfiniteTimeSpan);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // Returning a non-zero value consumes the event before any application (including ours)
        // sees it. Mouse movement is allowed so the cursor does not freeze; keys, mouse buttons and
        // wheel events are still consumed. Once inactive, everything flows through normally even if
        // unhooking was delayed.
        if (nCode >= 0 && _active && wParam.ToInt32() != NativeMethods.WmMouseMove)
        {
            return new IntPtr(1);
        }

        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _active = false;
        _failsafeTimer?.Dispose();

        if (_keyboardHook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_keyboardHook);
        if (_mouseHook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_mouseHook);
    }
}
