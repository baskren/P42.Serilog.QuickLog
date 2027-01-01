using System;
using System.Collections.Generic;
using P42.Serilog.QuickLog;
using P42.Uno.Serilog.QuickLog.Internal;

namespace P42.Uno.Serilog.QuickLog;

/// <summary>
/// Settings for <see cref="QLogUno.Init"/>
/// </summary>
public sealed class QLogUnoOptions
{
    #region Report content

    /// <summary>
    /// Called to add application specific information (e.g. the open document) to the report of an event.
    /// </summary>
    /// <remarks>
    /// Called once for each reported event, when it is logged, so it can capture the application's state at the time
    /// of the failure.  So it runs synchronously on the thread that logged: that may not be the UI thread, and the
    /// application may be about to terminate.  Keep it quick, and do not wait for the UI thread.
    /// If it throws, the report says so and is otherwise complete.  It is not called for events that it logs itself.
    /// </remarks>
    public Func<QLogEventArgs, IEnumerable<CrashReportSection>?>? AdditionalInformation { get; set; }

    /// <summary>
    /// Default: Application.Resources["P42_ApplicationTitle"] or, if not set, the entry assembly's name
    /// </summary>
    public string? ApplicationName { get; set; }

    /// <summary>
    /// Default: Application.Resources["P42_ApplicationDisplayVersion"] or, if not set, the entry assembly's version
    /// </summary>
    public string? ApplicationVersion { get; set; }

    /// <summary>
    /// Default: Application.Resources["P42_BuildNumber"], if set
    /// </summary>
    public string? ApplicationBuild { get; set; }

    #endregion


    #region Which events are reported

    /// <summary>
    /// Levels to report to the user.  <see cref="QLogUno.Init"/> removes them from <see cref="QLog.SilentLevels"/>.
    /// </summary>
    public LogLevel ReportLevels { get; set; } =
        LogLevel.Warning | LogLevel.Error | LogLevel.Fatal | LogLevel.NotImplemented;

    /// <summary>
    /// An event is not reported if any of these returns true.  Starts with the filters in <see cref="EventFilters"/>:
    /// add your own, or remove (or Clear) the ones you do not want.
    /// </summary>
    /// <remarks>
    /// Not used for Fatal events, which are always reported.  Filters run on the thread that logged; if one throws,
    /// the event is reported.  The list can be changed at any time, on any thread: changes apply to the events logged
    /// after them.
    /// </remarks>
    public IList<Func<QLogEventArgs, bool>> IgnoredReports { get; } = new CopyOnWriteList<Func<QLogEventArgs, bool>>(
        EventFilters.IsCancellation,
        EventFilters.IsConnectionFailure,
        EventFilters.IsInvokeHandlerInvalidCast,
        EventFilters.IsDisposeAsyncNotSupported);

    /// <summary>
    /// true (the default): log unhandled exceptions as Fatal, and unobserved task exceptions as Error.
    /// Set it to false if the application already does this, or they will be reported twice.
    /// Only read by the first call to <see cref="QLogUno.Init"/>.
    /// </summary>
    public bool CaptureUnhandledExceptions { get; set; } = true;
    
    

    #endregion


    #region Crash report dialog

    /// <summary>
    /// Where the user is asked to email the report
    /// </summary>
    public string? SupportEmail { get; set; }

    /// <summary>Title of the crash report dialog</summary>
    public string CrashReportTitle { get; set; } = "Something went wrong";

    /// <summary>Message of the crash report dialog</summary>
    public string CrashReportMessage { get; set; } =
        "This application ran into a problem.  Would you be willing to email a report, so it can be fixed?\n\n" +
        "Copy the report and paste it into an email, or share it with an app of your choice.  The report includes details about the error, this device and what the application was doing.";

    /// <summary>Text of the crash report dialog's copy button</summary>
    public string CopyButtonText { get; set; } = "Copy";

    /// <summary>Text of the crash report dialog's share button: only shown if the platform supports sharing</summary>
    public string ShareButtonText { get; set; } = "Share";

    #endregion


    #region Permission and progress dialogs

    /// <summary>Text of the permission dialog's button that grants permission</summary>
    public string AllowButtonText { get; set; } = "Allow";

    /// <summary>Text of the permission dialog's button that denies permission</summary>
    public string DenyButtonText { get; set; } = "Deny";

    /// <summary>
    /// Text of the button that closes the crash report dialog, and of the one that cancels a ProgressLogger.
    /// </summary>
    public string CancelButtonText { get; set; } = "Cancel";

    /// <summary>
    /// false: the progress dialog has no Cancel button, and stays open until its ProgressLogger completes.
    /// </summary>
    public bool CanCancelProgress { get; set; } = true;

    #endregion
}
