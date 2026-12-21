using System.Windows;
using System.Windows.Input;
using ChartAnalysis.Services;

namespace ChartAnalysis;

/// <summary>Themed confirmation dialog with Cancel and OK actions.</summary>
public partial class ConfirmDialog : Window
{
    private ConfirmDialog(string heading, string message)
    {
        InitializeComponent();
        HeadingText.Text = heading;
        MessageText.Text = message;
        SourceInitialized += (_, _) => WindowTheme.ApplyTitleBar(this);
        Loaded += (_, _) => Focus();
    }

    /// <summary>Shows the dialog owned by <paramref name="owner"/>; returns true only when OK is pressed.</summary>
    public static bool Show(Window owner, string heading, string message)
    {
        var dialog = new ConfirmDialog(heading, message) { Owner = owner };
        return dialog.ShowDialog() == true;
    }

    private void ConfirmDialog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
        else if (e.Key == Key.Enter || e.Key == Key.Return)
        {
            e.Handled = true;
            DialogResult = true;
        }
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
