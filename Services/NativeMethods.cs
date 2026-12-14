using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ChartAnalysis.Services;

internal static class NativeMethods
{
    public const int DwmwaExtendedFrameBounds = 9;
    public const int DwmwaCloaked = 14;
    // DWM immersive dark mode (Windows 10 1809+): dark native title bar, as in System Monitor.
    public const int DwmwaUseImmersiveDarkMode = 20;
    // Explicit caption/text colours (Windows 11): pin the title bar to the gray panel theme.
    public const int DwmwaCaptionColor = 35;
    public const int DwmwaTextColor = 36;
    public const int SwRestore = 9;
    public const int SwShow = 5;
    public const int SwMinimize = 6;
    public const int SwMaximize = 3;
    public const int SwShowNormal = 1;

    public const uint SwpNoMove = 0x0002;
    public const uint SwpNoZOrder = 0x0004;
    public const uint SwpNoActivate = 0x0010;

    // Virtual desktop bounds. Parking a window just beyond the right edge keeps it visible to
    // its process (unlike minimizing it) while no monitor can show it.
    public const int SmXVirtualScreen = 76;
    public const int SmYVirtualScreen = 77;
    public const int SmCxVirtualScreen = 78;
    public const int SmCyVirtualScreen = 79;

    // Forces a window that paused while covered to paint its current content.
    public const uint RdwInvalidate = 0x0001;
    public const uint RdwAllChildren = 0x0080;
    public const uint RdwUpdatenow = 0x0100;

    public const int GwlExStyle = -20;
    // Prevents a window state change (restore/maximize) from taking focus from the user.
    public const long WsExNoActivate = 0x08000000L;

    // WINDOWPLACEMENT.Flags: the window should be restored to maximized, not normal.
    public const int WpfRestoreToMaximized = 0x0002;
    public const uint FlashwTray = 2;
    public const uint FlashwAll = 3;
    public const uint FlashwTimer = 4;
    public const uint FlashwTimerNoFg = 12;
    public const uint PwRenderFullContent = 2;
    public const int WhKeyboardLl = 13;
    public const int WhMouseLl = 14;

    // Low-level hook messages. Only the pointer movement is allowed through while capturing.
    public const int WmKeyDown = 0x0100;
    public const int WmKeyUp = 0x0101;
    public const int WmSysKeyDown = 0x0104;
    public const int WmSysKeyUp = 0x0105;
    public const int WmMouseMove = 0x0200;
    public const int WmLButtonDown = 0x0201;
    public const int WmLButtonUp = 0x0202;
    public const int WmRButtonDown = 0x0204;
    public const int WmRButtonUp = 0x0205;
    public const int WmMButtonDown = 0x0207;
    public const int WmMButtonUp = 0x0208;
    public const int WmMouseWheel = 0x020A;
    public const int WmXButtonDown = 0x020B;
    public const int WmXButtonUp = 0x020C;
    public const int WmMouseHWheel = 0x020E;

    // 0 = not attempted yet, 1 = attempted (set once via Interlocked.Exchange
    // so concurrent first calls cannot race the DPI switch).
    private static int _dpiAttempted;

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct FlashWindowInfo
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;
    }

    /// <summary>
    /// Mirrors WINDOWPLACEMENT. Save and restore it to leave a window exactly as it was after a
    /// silent capture, including its restored/minimized/maximized state and normal position.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPlacement
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public Point MinPosition;
        public Point MaxPosition;
        public Rect NormalPosition;
    }

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    public static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    // GetCurrentThreadId is exported by kernel32.dll, not user32.dll.
    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    public static extern bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacement lpwndpl);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPlacement(IntPtr hWnd, ref WindowPlacement lpwndpl);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    /// <summary>Reads a window style/long value on both 32-bit and 64-bit processes.</summary>
    public static long GetWindowLong(IntPtr hWnd, int nIndex)
    {
        return IntPtr.Size == 8
            ? GetWindowLongPtr64(hWnd, nIndex).ToInt64()
            : GetWindowLong32(hWnd, nIndex);
    }

    /// <summary>Writes a window style/long value on both 32-bit and 64-bit processes.</summary>
    public static void SetWindowLong(IntPtr hWnd, int nIndex, long value)
    {
        if (IntPtr.Size == 8)
        {
            SetWindowLongPtr64(hWnd, nIndex, new IntPtr(value));
        }
        else
        {
            SetWindowLong32(hWnd, nIndex, unchecked((int)value));
        }
    }

    [DllImport("user32.dll")]
    public static extern bool FlashWindowEx(ref FlashWindowInfo pwfi);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    /// <summary>
    /// Gives a window the System Monitor title-bar theme: immersive dark mode plus an
    /// explicit gray caption (#262626, the panel gray) with white caption text.
    /// Best effort: older Windows versions ignore the colour attributes.
    /// </summary>
    public static void TryApplyDarkGrayTitleBar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var dark = 1;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

            // COLORREF is 0x00BBGGRR; the grays/white here are symmetric so byte order is moot.
            var caption = 0x262626;
            DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref caption, sizeof(int));

            var text = unchecked((int)0xFFFFFF);
            DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref text, sizeof(int));
        }
        catch
        {
            // Best effort only (pre-Windows 10 1809 has no immersive dark mode).
        }
    }

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out Rect pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    public static extern int DwmGetWindowAttributeInt(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    /// <summary>Waits for the desktop compositor to finish presenting the pending frame.</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    /// <summary>
    /// PER_MONITOR_AWARE_V2 keeps screen coordinates and bitmap pixels aligned on multi-monitor setups.
    /// Safe to call more than once; failures are ignored because the manifest may already set DPI mode.
    /// </summary>
    public static void TryEnableDpiAwareness()
    {
        // Interlocked flag: two threads racing on startup cannot both run the
        // switch (the loser would needlessly fail the call after the winner
        // already changed the process's DPI awareness).
        if (Interlocked.Exchange(ref _dpiAttempted, 1) == 1) return;

        try
        {
            // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 == (IntPtr)(-4)
            if (!SetProcessDpiAwarenessContext(new IntPtr(-4)))
            {
                SetProcessDPIAware();
            }
        }
        catch
        {
            // Best effort only.
        }
    }
}
