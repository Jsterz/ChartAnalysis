using System.Windows;
using ChartAnalysis.Controls;
using ChartAnalysis.Services;

namespace ChartAnalysis
{
    /// <summary>
    /// Interaction logic for App.xaml.
    /// </summary>
    public partial class App : Application
    {
        // Held for the whole process lifetime so the single-instance mutex
        // stays owned; disposed on exit.
        private SingleInstanceService? _singleInstance;

        public App()
        {
            // Must happen before windows are created so screen coordinates match captured pixels.
            NativeMethods.TryEnableDpiAwareness();

            // Safety net: put back any window parked for auto mode if the app is terminated
            // without its normal close path running.
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                Services.WindowCaptureService.RestoreStagedWindows();
        }

        /// <summary>
        /// Single-instance gate, checked before the main window is created: a
        /// second launch (from any EXE path/name) signals this instance to
        /// bring its window to the front and shuts down without ever creating
        /// a window, tray icon or background refresh of its own.
        /// </summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _singleInstance = SingleInstanceService.TryBecomePrimary();
            if (_singleInstance is null)
            {
                Shutdown();
                return;
            }

            // App-wide auto-hide scrollbars (Slice 17): the ScrollViewer class
            // handlers must be registered before any window content loads, so
            // every scroller in the process - the main scrollers, Newsfeed
            // list inners, Settings, combo popups and the PromptResponseWindow
            // text viewers - folds its bars away at idle from the first
            // layout on.
            AutoHideScrollBehavior.Register();

            // Apply the saved colour theme before the main window is created so the
            // first frame already uses the selected palette.
            ThemeManager.Apply(ProviderSettingsFile.LoadTheme());

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            mainWindow.Show();

            _singleInstance.StartListening(() =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (MainWindow is MainWindow window)
                    {
                        window.BringToFrontFromSecondLaunch();
                    }
                })));
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _singleInstance?.Dispose();
            _singleInstance = null;
            base.OnExit(e);
        }
    }
}
