namespace ChartAnalysis.Models;

public sealed class WindowInfo
{
    public WindowInfo(
        IntPtr handle,
        string title,
        string processName,
        int processId,
        bool isMinimized = false,
        string? tabTitle = null,
        int tabIndex = -1,
        string? windowTitle = null)
    {
        Handle = handle;
        Title = title;
        ProcessName = processName;
        ProcessId = processId;
        IsMinimized = isMinimized;
        TabTitle = tabTitle;
        TabIndex = tabIndex;
        WindowTitle = string.IsNullOrWhiteSpace(windowTitle) ? title : windowTitle;
    }

    public IntPtr Handle { get; }
    public string Title { get; }
    public string ProcessName { get; }
    public int ProcessId { get; }
    public bool IsMinimized { get; }

    // Populated for entries that represent a single tab inside a window (for example a browser tab).
    // Title then holds the tab title, while WindowTitle keeps the title of the host window.
    public string? TabTitle { get; }
    public int TabIndex { get; }
    public string WindowTitle { get; }

    public bool IsTab => TabTitle is not null;

    public string DisplayName
    {
        get
        {
            var name = IsTab
                ? string.IsNullOrWhiteSpace(ProcessName)
                    ? $"Tab {TabIndex + 1}: {TabTitle}"
                    : $"{ProcessName} — tab {TabIndex + 1}: {TabTitle}"
                : string.IsNullOrWhiteSpace(ProcessName)
                    ? Title
                    : $"{ProcessName} — {Title}";

            return name + (IsMinimized ? " (minimized)" : string.Empty);
        }
    }

    public override string ToString() => DisplayName;
}

public sealed class CaptureResult
{
    public CaptureResult(byte[] pngBytes, string sourceDescription, int width, int height)
    {
        PngBytes = pngBytes;
        SourceDescription = sourceDescription;
        Width = width;
        Height = height;
    }

    public byte[] PngBytes { get; }
    public string SourceDescription { get; }
    public int Width { get; }
    public int Height { get; }
}
