using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using P42.Serilog.QuickLog;
using P42.Uno.Serilog.QuickLog.Internal;

namespace P42.Uno.Serilog.QuickLog;

/// <summary>
/// Shows dialogs for P42.Serilog.QuickLog: crash reports, and the permission and progress dialogs opened by
/// PermissionLogger.ShowAsync() and ProgressLogger.ShowAsync().
/// </summary>
public static class QLogUno
{
    // Also keeps the presenter alive: QLog's events hold their subscribers weakly
    private static DialogPresenter? _presenter;
    private static Exception? _lastUnhandled;

    /// <summary>
    /// Start showing dialogs.  Call it once, on the UI thread, as early as possible in Application.OnLaunched:
    /// events logged and dialogs requested before it are missed.  The dialogs wait until the window has content.
    /// </summary>
    /// <param name="window">The window to show dialogs in</param>
    /// <param name="options">Settings</param>
    /// <remarks>Calling it again changes the window and the options.  The window must be on the same UI thread.</remarks>
    /// <exception cref="InvalidOperationException">Called again on another thread, or with a window of another thread</exception>
    public static void Init(Window window, QLogUnoOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        options ??= new QLogUnoOptions();

        QLog.SilentLevels &= ~options.ReportLevels;

        if (_presenter is not null)
        {
            _presenter.Configure(window, options);
            return;
        }

        _presenter = new DialogPresenter(window, options);
        QLog.Logged += _presenter.OnLogged;
        QLog.VisibilityChanged += _presenter.OnVisibilityChanged;
        _presenter.Start();

        if (!options.CaptureUnhandledExceptions)
            return;
        Application.Current.UnhandledException += (_, e) => LogUnhandled(e.Exception, "Application.UnhandledException");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogUnhandled(e.ExceptionObject as Exception, "AppDomain.UnhandledException");
        // Raised on the finalizer thread, which the application's filters and AdditionalInformation must not hold up
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            var exception = e.Exception;
            ThreadPool.UnsafeQueueUserWorkItem(_ => QLog.Error(exception, "TaskScheduler.UnobservedTaskException"), null);
        };
    }

    private static void LogUnhandled(Exception? exception, string message)
    {
        // The same exception can be raised by both events
        if (ReferenceEquals(Interlocked.Exchange(ref _lastUnhandled, exception), exception) && exception is not null)
            return;
        QLog.Fatal(exception, message);
    }
}
