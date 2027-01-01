using System;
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
    /// <remarks>Calling it again changes the window and the options.</remarks>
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
        TaskScheduler.UnobservedTaskException += (_, e) => QLog.Error(e.Exception, "TaskScheduler.UnobservedTaskException");
    }

    private static void LogUnhandled(Exception? exception, string message)
    {
        // The same exception can be raised by both events
        if (exception is not null && ReferenceEquals(exception, _lastUnhandled))
            return;
        _lastUnhandled = exception;
        QLog.Fatal(exception, message);
    }
}
