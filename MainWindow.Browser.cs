using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using ChartAnalysis.Services;
using Microsoft.Web.WebView2.Core;

namespace ChartAnalysis
{
    public partial class MainWindow
    {
        private bool _articleBrowserActive;
        private bool _articleBrowserInitialized;
        private bool _articleBrowserInitializing;
        private string? _articleBrowserUrl;
        private CoreWebView2Environment? _browserEnvironment;

        private async void ArticleBrowserButton_Click(object sender, RoutedEventArgs e)
        {
            if (_articleBrowserActive)
            {
                ShowArticleSummaryView();
                return;
            }

            // Only validated http(s) links reach the embedded browser.
            if (!ArticleLinkPolicy.TryNormalize(OpenArticleExternallyButton.Tag as string, out var uri, out var error))
            {
                ArticleReaderModeBadge.Visibility = Visibility.Visible;
                ArticleReaderStatusText.Visibility = Visibility.Visible;
                ArticleReaderModeText.Text = "UNAVAILABLE";
                ArticleReaderStatusText.Text = error;
                ArticleReaderBodyText.Text = string.Empty;
                return;
            }

            await ShowEmbeddedArticleAsync(uri!.AbsoluteUri);
        }

        private async System.Threading.Tasks.Task ShowEmbeddedArticleAsync(string url)
        {
            // A second click while initialisation is still pending must not enter the
            // init block again (which would attach duplicate CoreWebView2 handlers).
            if (_articleBrowserInitializing) return;

            try
            {
                if (!_articleBrowserInitialized)
                {
                    _articleBrowserInitializing = true;
                    try
                    {
                        var userDataFolder = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "ChartAnalysis",
                            "WebView2");
                        var environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                        _browserEnvironment = environment;
                        await ArticleWebView.EnsureCoreWebView2Async(environment);

                        var settings = ArticleWebView.CoreWebView2.Settings;
                        settings.AreDevToolsEnabled = false;
                        settings.AreDefaultContextMenusEnabled = false;
                        settings.IsStatusBarEnabled = false;
                        settings.AreDefaultScriptDialogsEnabled = false;
                        settings.IsWebMessageEnabled = false;

                        ArticleWebView.CoreWebView2.NavigationStarting += (_, args) =>
                        {
                            args.Cancel = !EmbeddedBrowserPolicy.IsAllowedNavigation(args.Uri);
                        };
                        ArticleWebView.CoreWebView2.NewWindowRequested += (_, args) =>
                        {
                            args.Handled = true;
                        };
                        ArticleWebView.CoreWebView2.DownloadStarting += (_, args) =>
                        {
                            args.Cancel = true;
                            args.Handled = true;
                        };
                        ArticleWebView.CoreWebView2.PermissionRequested += (_, args) =>
                        {
                            args.State = CoreWebView2PermissionState.Deny;
                        };
                        ArticleWebView.CoreWebView2.NavigationCompleted += async (_, args) =>
                        {
                            // Ignore stale completions after the user left browser view,
                            // and cancelled navigations superseded by a newer article.
                            if (!_articleBrowserActive) return;
                            if (args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                            if (!args.IsSuccess)
                            {
                                ShowArticleSummaryView();
                                ArticleReaderStatusText.Visibility = Visibility.Visible;
                                ArticleReaderStatusText.Text = "The page couldn't be loaded in the app browser. Use Open in browser ↗ instead.";
                                return;
                            }

                            var completedUrl = _articleBrowserUrl;
                            await ArticleWebView.CoreWebView2.ExecuteScriptAsync(EmbeddedBrowserContentPolicy.ContentCleanupScript);
                            await Task.Delay(1200);
                            if (_articleBrowserActive && _articleBrowserUrl == completedUrl)
                            {
                                await ArticleWebView.CoreWebView2.ExecuteScriptAsync(EmbeddedBrowserContentPolicy.ContentCleanupScript);
                            }
                        };

                        ArticleWebView.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                        ArticleWebView.CoreWebView2.WebResourceRequested += (_, args) =>
                        {
                            if (EmbeddedBrowserContentPolicy.IsBlockedRequest(args.Request.Uri))
                            {
                                args.Response = _browserEnvironment!.CreateWebResourceResponse(null, 403, "Blocked", "");
                            }
                        };
                        await ArticleWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                            EmbeddedBrowserContentPolicy.ContentCleanupScript);

                        _articleBrowserInitialized = true;
                    }
                    finally
                    {
                        _articleBrowserInitializing = false;
                    }
                }

                ArticleWebView.CoreWebView2.Navigate(url);
                ArticleWebView.Visibility = Visibility.Visible;
                ArticleReaderScroll.Visibility = Visibility.Collapsed;
                _articleBrowserActive = true;
                ArticleBrowserButton.Content = "Summary view";
                _articleBrowserUrl = url;
            }
            catch
            {
                // WebView2 runtime missing or initialisation failed: stay in summary view.
                // _articleBrowserInitialized is only set after handlers are attached, so a
                // failed init retries cleanly while a post-init failure never re-subscribes.
                ArticleWebView.Visibility = Visibility.Collapsed;
                ArticleReaderScroll.Visibility = Visibility.Visible;
                ArticleReaderStatusText.Visibility = Visibility.Visible;
                ArticleReaderStatusText.Text = "The in-app browser isn't available on this PC. Use Open in browser ↗ instead.";
                ArticleBrowserButton.Content = "Browser view";
                _articleBrowserActive = false;
            }
        }

        private void ShowArticleSummaryView()
        {
            ArticleWebView.Visibility = Visibility.Collapsed;
            ArticleReaderScroll.Visibility = Visibility.Visible;
            _articleBrowserActive = false;
            ArticleBrowserButton.Content = "Browser view";
        }

        private void DisposeEmbeddedArticleBrowser()
        {
            ArticleWebView?.Dispose();
        }
    }
}
