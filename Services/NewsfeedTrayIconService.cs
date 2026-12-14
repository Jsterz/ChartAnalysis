using System.Drawing;
using Forms = System.Windows.Forms;

namespace ChartAnalysis.Services;

/// <summary>
/// System-tray icon (NotifyIcon) ported from the standalone Newsfeed app.
/// Created on the UI thread, so its events fire on the UI thread.
/// Double-clicking the icon (or "Open ChartAnalysis" in the context
/// menu) raises <see cref="OpenRequested"/>; "Capture &amp; Analyze"
/// raises <see cref="CaptureRequested"/> and "Exit" raises
/// <see cref="ExitRequested"/>. The window itself is hidden/restored
/// by MainWindow according to the Newsfeed settings.
/// </summary>
public sealed class NewsfeedTrayIconService : IDisposable {
  private readonly Forms.NotifyIcon _icon;
  private readonly Forms.ContextMenuStrip _menu;
  private readonly Icon? _ownedIcon;
  // GDI font for the bold menu item; kept in a field so Dispose can free its handle
  // (a ToolStripItem does not dispose the Font assigned to it).
  private readonly Font _boldMenuFont;
  private bool _disposed;

  public event EventHandler? OpenRequested;
  public event EventHandler? CaptureRequested;
  public event EventHandler? ExitRequested;

  public NewsfeedTrayIconService () {
    _menu = new Forms.ContextMenuStrip ();

    var openItem = new Forms.ToolStripMenuItem ("Open ChartAnalysis");
    _boldMenuFont = new Font (openItem.Font, FontStyle.Bold);
    openItem.Font = _boldMenuFont;
    openItem.Click += (_, _) => OpenRequested?.Invoke (this, EventArgs.Empty);

    // WinForms treats a single & as a mnemonic marker (and hides it), so && displays a literal &.
    var captureItem = new Forms.ToolStripMenuItem ("Capture && Analyze");
    captureItem.Click += (_, _) => CaptureRequested?.Invoke (this, EventArgs.Empty);

    var exitItem = new Forms.ToolStripMenuItem ("Exit");
    exitItem.Click += (_, _) => ExitRequested?.Invoke (this, EventArgs.Empty);

    _menu.Items.Add (openItem);
    _menu.Items.Add (captureItem);
    _menu.Items.Add (new Forms.ToolStripSeparator ());
    _menu.Items.Add (exitItem);

    (_ownedIcon) = TryLoadExeIcon (out var icon) ? icon : null;
    _icon = new Forms.NotifyIcon {
      Text = "ChartAnalysis",
      Icon = _ownedIcon ?? SystemIcons.Application,
      ContextMenuStrip = _menu,
      Visible = true,
    };
    _icon.MouseDoubleClick += (_, _) => OpenRequested?.Invoke (this, EventArgs.Empty);
  }

  private static bool TryLoadExeIcon (out Icon? icon) {
    icon = null;
    try {
      var exePath = Environment.ProcessPath;
      if (!string.IsNullOrWhiteSpace (exePath)) {
        var associated = Icon.ExtractAssociatedIcon (exePath);
        if (associated is not null) {
          icon = (Icon)associated.Clone ();
          associated.Dispose ();
          return true;
        }
      }
    }
    catch {
      // Fall through to the shared generic icon.
    }
    return false;
  }

  /// <param name="text">Tooltip text (truncated to the NotifyIcon limit).</param>
  public void SetToolTip (string text) {
    if (_disposed) return;
    // NotifyIcon.Text rejects anything over 63 chars on many Windows versions
    // (the documented limit), so truncate there rather than at 127.
    _icon.Text = text.Length > 63 ? text[..63] : text;
  }

  public void Dispose () {
    if (_disposed) return;
    _disposed = true;
    _icon.Visible = false;
    _icon.Dispose ();
    _menu.Dispose ();
    // Dispose only after the menu that still uses it is gone.
    _boldMenuFont.Dispose ();
    _ownedIcon?.Dispose ();
  }
}
