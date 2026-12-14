using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ChartAnalysis.Services;

namespace ChartAnalysis
{
    /// <summary>
    /// Shows the exact prompt text sent to the AI and the response body returned by the API.
    /// Both are read-only text boxes so everything can be highlighted and copied, each with its
    /// own Copy button above it. The prompt section can also copy the chart screenshot
    /// that accompanied the prompt; that button is disabled when no image was used.
    /// </summary>
    public partial class PromptResponseWindow : Window
    {
        private static readonly JsonSerializerOptions IndentedJsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly DispatcherTimer _feedbackTimer = new();
        private byte[]? _chartPng;

        public PromptResponseWindow(string prompt, string response, byte[]? chartPng)
        {
            InitializeComponent();

            _feedbackTimer.Interval = TimeSpan.FromSeconds(1.4);
            _feedbackTimer.Tick += FeedbackTimer_Tick;

            // OnSourceInitialized runs before the startup location is finalised in some
            // cases, so clamp once more after the window has been laid out.
            Loaded += (_, _) => ClampToWorkArea(new WindowInteropHelper(this).Handle);

            // Release the (potentially full-resolution) chart bytes with the window
            // instead of retaining them for the process lifetime.
            Closed += (_, _) =>
            {
                _feedbackTimer.Stop();
                _chartPng = null;
            };

            UpdateEntry(prompt, response, chartPng);
        }

        /// <summary>Match the main window's gray (#262626) immersive-dark title bar.</summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            NativeMethods.TryApplyDarkGrayTitleBar(handle);

            // CenterOwner can place a dialog taller than the work area above the top of
            // the screen, which hides its title bar and both viewers. Keep the window
            // inside the work area of the monitor it was placed on.
            ClampToWorkArea(handle);
        }

        /// <summary>
        /// Shrinks and repositions the window so it always fits the monitor's working
        /// area. Sizes/positions are in DIPs, matching Window.Width/Height/Top/Left.
        /// </summary>
        private void ClampToWorkArea(IntPtr handle)
        {
            var screen = System.Windows.Forms.Screen.FromHandle(handle);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            if (dpi.DpiScaleX <= 0 || dpi.DpiScaleY <= 0) return;

            var area = screen.WorkingArea;
            var left = area.Left / dpi.DpiScaleX;
            var top = area.Top / dpi.DpiScaleY;
            var right = area.Right / dpi.DpiScaleX;
            var bottom = area.Bottom / dpi.DpiScaleY;

            const double margin = 8;
            var maxWidth = Math.Max(MinWidth, right - left - margin * 2);
            var maxHeight = Math.Max(MinHeight, bottom - top - margin * 2);

            if (Width > maxWidth) Width = maxWidth;
            if (Height > maxHeight) Height = maxHeight;

            if (Left + Width > right - margin) Left = right - margin - Width;
            if (Top + Height > bottom - margin) Top = bottom - margin - Height;
            if (Left < left + margin) Left = left + margin;
            if (Top < top + margin) Top = top + margin;
        }

        /// <summary>
        /// Replaces the displayed exchange. Used when stepping through the analysis history with
        /// the arrow buttons while this window is open.
        /// </summary>
        public void UpdateEntry(string prompt, string response, byte[]? chartPng)
        {
            _chartPng = chartPng;

            PromptBox.Text = prompt;
            ResponseBox.Text = FormatResponse(response);

            CopyChartButton.IsEnabled = IsUsableImage(chartPng);

            // Reset any lingering copy feedback from the previously shown entry.
            _feedbackTimer.Stop();
            CopyPromptButton.Content = "Copy";
            CopyResponseButton.Content = "Copy";
            CopyChartButton.Content = "Copy chart";

            PromptBox.ScrollToHome();
            ResponseBox.ScrollToHome();
        }

        private void CopyPromptButton_Click(object sender, RoutedEventArgs e)
        {
            CopyToClipboard(PromptBox.Text, CopyPromptButton);
        }

        private void CopyResponseButton_Click(object sender, RoutedEventArgs e)
        {
            CopyToClipboard(ResponseBox.Text, CopyResponseButton);
        }

        private void CopyChartButton_Click(object sender, RoutedEventArgs e)
        {
            CopyImageToClipboard(_chartPng, CopyChartButton);
        }

        /// <summary>
        /// Pretty-prints the JSON envelope and turns the escaped \n sequences inside the model's
        /// message content into real line feeds, so the response reads like normal text.
        /// </summary>
        private static string FormatResponse(string response)
        {
            if (string.IsNullOrWhiteSpace(response)) return "(no response captured)";

            var text = response;
            try
            {
                using var document = JsonDocument.Parse(text);
                text = JsonSerializer.Serialize(document.RootElement, IndentedJsonOptions);
            }
            catch
            {
                // Not JSON — keep the body exactly as it arrived.
            }

            return text
                .Replace("\\r\\n", "\n")
                .Replace("\\n", "\n");
        }

        private static bool IsUsableImage(byte[]? png)
        {
            return png is { Length: > 0 };
        }

        private void CopyToClipboard(string text, Button feedbackButton)
        {
            if (string.IsNullOrEmpty(text)) return;

            try
            {
                Clipboard.SetText(text);
                feedbackButton.Content = "Copied";
            }
            catch (Exception)
            {
                // The clipboard can briefly be locked by another process.
                feedbackButton.Content = "Copy failed";
            }

            StartFeedbackTimer();
        }

        private void CopyImageToClipboard(byte[]? png, Button feedbackButton)
        {
            if (png is not { Length: > 0 } bytes) return;

            try
            {
                var image = new BitmapImage();
                using var stream = new MemoryStream(bytes);
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();

                Clipboard.SetImage(image);
                feedbackButton.Content = "Copied";
            }
            catch (Exception)
            {
                // The clipboard can briefly be locked by another process.
                feedbackButton.Content = "Copy failed";
            }

            StartFeedbackTimer();
        }

        private void StartFeedbackTimer()
        {
            _feedbackTimer.Stop();
            _feedbackTimer.Start();
        }

        private void FeedbackTimer_Tick(object? sender, EventArgs e)
        {
            _feedbackTimer.Stop();
            CopyPromptButton.Content = "Copy";
            CopyResponseButton.Content = "Copy";
            CopyChartButton.Content = "Copy chart";
        }

        private void PromptResponseWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }
    }
}
