using System;
using System.Drawing;
using WinForms = System.Windows.Forms;

namespace ChartAnalysis;

/// <summary>
/// Minimal tray icon: left-click or double-click restores the main window, right-click
/// opens the menu with Open, Analyze and Exit.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Font _boldMenuFont;
    private readonly Icon? _ownedIcon;
    private bool _disposed;

    /// <summary>Show / restore the main window.</summary>
    public event Action? OpenRequested;

    /// <summary>Run an analysis (window is restored first).</summary>
    public event Action? AnalyzeRequested;

    /// <summary>Really exit the application (bypasses minimize-on-close).</summary>
    public event Action? ExitRequested;

    public TrayIcon()
    {
        _menu = new WinForms.ContextMenuStrip();

        var openItem = new WinForms.ToolStripMenuItem($"Open {AppInfo.AppName}")
        {
            Font = new Font(_menu.Font, FontStyle.Bold)
        };
        _boldMenuFont = openItem.Font;
        openItem.Click += (_, _) => OpenRequested?.Invoke();

        var analyzeItem = new WinForms.ToolStripMenuItem("Analyze");
        analyzeItem.Click += (_, _) => AnalyzeRequested?.Invoke();

        var exitItem = new WinForms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(openItem);
        _menu.Items.Add(analyzeItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _ownedIcon = LoadAppIcon();
        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _ownedIcon ?? SystemIcons.Application,
            Text = AppInfo.AppName,
            Visible = true,
            ContextMenuStrip = _menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) OpenRequested?.Invoke();
        };

        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) OpenRequested?.Invoke();
        };

        // Clicking an alert toast (entry alert from the tray) restores the window.
        _notifyIcon.BalloonTipClicked += (_, _) => OpenRequested?.Invoke();
    }

    public void SetToolTip(string text)
    {
        if (_disposed) return;
        // NotifyIcon.Text rejects anything over 63 chars on many Windows versions.
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = message;
            _notifyIcon.BalloonTipIcon = WinForms.ToolTipIcon.Info;
            _notifyIcon.ShowBalloonTip(5000);
        }
        catch
        {
            // Balloons are cosmetic only.
        }
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                var icon = Icon.ExtractAssociatedIcon(exe);
                if (icon is not null)
                {
                    var clone = (Icon)icon.Clone();
                    icon.Dispose();
                    return clone;
                }
            }
        }
        catch
        {
            // Fall through to the generic icon.
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _boldMenuFont.Dispose();
        _ownedIcon?.Dispose();
    }
}
