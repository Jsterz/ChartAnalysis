using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace ChartAnalysis.Services;

internal readonly record struct BrowserTabState(string Title, int Index);

/// <summary>
/// Reads and switches browser tabs through Windows UI Automation. Browsers expose their tab strip
/// as a Tab control whose TabItem children have the page titles, which lets ChartAnalysis select a
/// background tab (for example news on tab 2) instead of only seeing the active tab's window title.
/// </summary>
internal static class BrowserTabService
{
    public static IReadOnlyList<string> GetTabTitles(IntPtr windowHandle)
    {
        var titles = new List<string>();

        try
        {
            foreach (var tab in FindTabItems(windowHandle))
            {
                var title = SafeName(tab);
                if (!string.IsNullOrWhiteSpace(title)) titles.Add(title);
            }
        }
        catch (Exception ex) when (IsAccessibilityFailure(ex))
        {
            // A browser that is closing or has accessibility disabled simply has no extra tab entries.
        }

        return titles;
    }

    public static bool ActivateTab(IntPtr windowHandle, string tabTitle, int tabIndex)
    {
        try
        {
            var tabs = FindTabItems(windowHandle);
            if (tabs.Count == 0) return false;

            var match = FindBestMatch(tabs, tabTitle, tabIndex);
            if (match is null) return false;

            if (match.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
            {
                var selectionPattern = (SelectionItemPattern)selection;
                if (!selectionPattern.Current.IsSelected)
                {
                    selectionPattern.Select();
                }

                return true;
            }

            if (match.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
            {
                ((InvokePattern)invoke).Invoke();
                return true;
            }
        }
        catch (Exception ex) when (IsAccessibilityFailure(ex))
        {
            // Capture falls back to the currently visible tab if the tab cannot be activated.
        }

        return false;
    }

    public static BrowserTabState? GetSelectedTab(IntPtr windowHandle)
    {
        try
        {
            var tabs = FindTabItems(windowHandle);
            if (tabs.Count == 0) return null;

            for (var index = 0; index < tabs.Count; index++)
            {
                var tab = tabs[index];
                if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern)
                    && ((SelectionItemPattern)pattern).Current.IsSelected)
                {
                    return new BrowserTabState(SafeName(tab), index);
                }
            }

            // Fallback for providers that do not expose IsSelected: match against the active window title.
            var windowTitle = ReadWindowTitle(windowHandle);
            if (windowTitle.Length > 0)
            {
                for (var index = 0; index < tabs.Count; index++)
                {
                    var name = SafeName(tabs[index]);
                    if (name.Length > 0 && WindowTitleMatchesTab(windowTitle, name))
                    {
                        return new BrowserTabState(name, index);
                    }
                }
            }
        }
        catch (Exception ex) when (IsAccessibilityFailure(ex))
        {
            // Without accessibility data the active tab cannot be identified, so none is restored.
        }

        return null;
    }

    public static bool IsActiveTab(IntPtr windowHandle, string tabTitle)
    {
        try
        {
            var windowTitle = ReadWindowTitle(windowHandle);
            return windowTitle.Length > 0 && WindowTitleMatchesTab(windowTitle, tabTitle);
        }
        catch (Exception ex) when (IsAccessibilityFailure(ex))
        {
            return false;
        }
    }

    private static string ReadWindowTitle(IntPtr windowHandle)
    {
        var length = NativeMethods.GetWindowTextLength(windowHandle);
        if (length <= 0) return string.Empty;

        var builder = new StringBuilder(length + 1);
        NativeMethods.GetWindowText(windowHandle, builder, builder.Capacity);
        return builder.ToString();
    }

    private static AutomationElement? FindBestMatch(
        IReadOnlyList<AutomationElement> tabs,
        string tabTitle,
        int tabIndex)
    {
        // Titles that contain live data (a ticker price, for example) change between the refresh and
        // the capture, so the remembered position is checked first and verified against the title.
        if (tabIndex >= 0 && tabIndex < tabs.Count && TitlesLikelyMatch(SafeName(tabs[tabIndex]), tabTitle))
        {
            return tabs[tabIndex];
        }

        var exact = tabs.FirstOrDefault(tab =>
            string.Equals(SafeName(tab), tabTitle, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        var equivalent = tabs.FirstOrDefault(tab => TitlesLikelyMatch(SafeName(tab), tabTitle));
        if (equivalent is not null) return equivalent;

        // Last resort: use the remembered position when the tab is still there under a changed title.
        return tabIndex >= 0 && tabIndex < tabs.Count ? tabs[tabIndex] : null;
    }

    private static List<AutomationElement> FindTabItems(IntPtr windowHandle)
    {
        var root = AutomationElement.FromHandle(windowHandle);
        if (root is null) return new List<AutomationElement>();

        // Limit the search to the tab strip. Walking every descendant of a browser window would also
        // traverse the whole page, which is slow and can surface page content that looks like tabs.
        var tabControl = root.FindFirst(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Tab));

        if (tabControl is null) return new List<AutomationElement>();

        var items = tabControl.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));

        var tabs = new List<AutomationElement>(items.Count);
        foreach (AutomationElement item in items)
        {
            tabs.Add(item);
        }

        return tabs;
    }

    private static string SafeName(AutomationElement element)
    {
        try
        {
            return element.Current.Name?.Trim() ?? string.Empty;
        }
        catch (Exception ex) when (IsAccessibilityFailure(ex))
        {
            return string.Empty;
        }
    }

    private static bool TitlesLikelyMatch(string first, string second)
    {
        if (string.Equals(first.Trim(), second.Trim(), StringComparison.OrdinalIgnoreCase)) return true;

        // Compare letters only so changing numbers and symbols (live ticker prices) do not break the match.
        var normalizedFirst = LettersOnly(first);
        var normalizedSecond = LettersOnly(second);

        return normalizedFirst.Length > 0
            && string.Equals(normalizedFirst, normalizedSecond, StringComparison.OrdinalIgnoreCase);
    }

    private static bool WindowTitleMatchesTab(string windowTitle, string tabTitle)
    {
        if (TitlesLikelyMatch(windowTitle, tabTitle)) return true;

        // Firefox appends " - Mozilla Firefox" and browsers may append a profile name to the active tab title.
        var normalizedWindow = LettersOnly(windowTitle);
        var normalizedTab = LettersOnly(tabTitle);

        return normalizedTab.Length > 0
            && normalizedWindow.StartsWith(normalizedTab, StringComparison.OrdinalIgnoreCase);
    }

    private static string LettersOnly(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsLetter(character)) builder.Append(character);
        }

        return builder.ToString();
    }

    private static bool IsAccessibilityFailure(Exception exception)
    {
        return exception is ElementNotAvailableException
            or InvalidOperationException
            or COMException
            or UnauthorizedAccessException;
    }
}
