using System;
using System.IO;
using System.Threading;
using System.Windows;
using ChartAnalysis.Controls;
using ChartAnalysis.Services;

namespace ChartAnalysis;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\ChartAnalysis.SingleInstance";
    private const string ActivateEventName = @"Local\ChartAnalysis.Activate";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private Thread? _activateListener;
    private volatile bool _shuttingDown;
    private SettingsService? _settings;

    public SettingsService SettingsService => _settings!;

    public TrayIcon? Tray { get; private set; }

    public MainWindow? Shell { get; private set; }

    public App()
    {
        // Must happen before windows are created so screen coordinates match captured pixels.
        NativeMethods.TryEnableDpiAwareness();

        // Safety net: put back any window parked for auto mode if the app is terminated
        // without its normal close path running.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            WindowCaptureService.RestoreStagedWindows();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // One instance at a time: a second launch wakes the running instance (shows and
        // focuses its window) and exits before touching settings or the tray.
        if (!TryAcquireSingleInstance())
        {
            SignalExistingInstance();
            Shutdown();
            return;
        }

        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnMainWindowClose;

        DispatcherUnhandledException += (_, args) =>
        {
            if (MainWindow is null)
            {
                MessageBox.Show(
                    args.Exception.Message + Environment.NewLine + Environment.NewLine +
                    "The window could not be opened, so the app will now close.",
                    AppInfo.AppName,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                args.Handled = true;
                Shutdown(1);
                return;
            }

            MessageBox.Show(
                args.Exception.Message,
                AppInfo.AppName,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        try
        {
            // App-wide auto-hide scrollbars: the ScrollViewer class handlers must be
            // registered before any window content loads.
            AutoHideScrollBehavior.Register();

            _settings = new SettingsService();
            var settings = _settings.Load();
            ThemeManager.Apply(settings.Theme);
            StartupManager.Apply(settings.RunAtStartup);

            Shell = new MainWindow(_settings);
            MainWindow = Shell;

            Tray = new TrayIcon();
            Tray.OpenRequested += () => Dispatcher.BeginInvoke(new Action(() => Shell?.ShowFromTrayOrActivate()));
            Tray.CaptureRequested += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                Shell?.ShowFromTrayOrActivate();
                Shell?.RequestCaptureFromTray();
            }));
            Tray.ExitRequested += () => Dispatcher.BeginInvoke(new Action(ExitApplication));

            StartActivationListener();
            Shell.Show();
        }
        catch (Exception ex)
        {
            // A failure before the window is visible must not leave a windowless process
            // holding the single-instance mutex and blocking the next launch.
            var logPath = Path.Combine(AppContext.BaseDirectory, "startup-error.log");
            try
            {
                File.WriteAllText(
                    logPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex.GetType().FullName}: {ex.Message}{Environment.NewLine}{ex.StackTrace}{Environment.NewLine}");
            }
            catch
            {
                // Best effort only; the message box below still reports the failure.
            }

            MessageBox.Show(
                AppInfo.AppName + " could not start." + Environment.NewLine + Environment.NewLine +
                ex.Message + Environment.NewLine + Environment.NewLine +
                "Details were written to:" + Environment.NewLine + logPath,
                AppInfo.AppName,
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Shutdown(1);
        }
    }

    private bool TryAcquireSingleInstance()
    {
        bool createdNew;
        try
        {
            _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            // The named mutex exists but cannot be opened (e.g. another session/user owns it).
            return false;
        }

        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            return false;
        }

        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        }
        catch
        {
            // Activation signalling is best effort; the single-instance guarantee still holds.
            _activateEvent = null;
        }

        return true;
    }

    /// <summary>Tells the already-running instance to show and focus its window.</summary>
    private static void SignalExistingInstance()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var existing = EventWaitHandle.OpenExisting(ActivateEventName);
                existing.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // The first instance may still be creating its activation event.
                Thread.Sleep(50);
            }
            catch
            {
                return;
            }
        }
    }

    private void StartActivationListener()
    {
        if (_activateEvent is null) return;

        _activateListener = new Thread(() =>
        {
            while (!_shuttingDown)
            {
                bool signaled;
                try
                {
                    signaled = _activateEvent.WaitOne(200);
                }
                catch
                {
                    break;
                }

                if (signaled && !_shuttingDown)
                {
                    Dispatcher.BeginInvoke(new Action(() => Shell?.ShowFromTrayOrActivate()));
                }
            }
        })
        {
            IsBackground = true,
            Name = "ChartAnalysis.ActivationListener"
        };
        _activateListener.Start();
    }

    public void ExitApplication()
    {
        try
        {
            Shell?.ForceClose();
        }
        catch
        {
            // Ignore errors while tearing down.
        }

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shuttingDown = true;
        try
        {
            _activateEvent?.Set();
        }
        catch
        {
            // Ignore.
        }

        try
        {
            _activateListener?.Join(500);
        }
        catch
        {
            // Ignore.
        }

        _activateEvent?.Dispose();
        _activateEvent = null;
        Tray?.Dispose();
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        base.OnExit(e);
    }
}
