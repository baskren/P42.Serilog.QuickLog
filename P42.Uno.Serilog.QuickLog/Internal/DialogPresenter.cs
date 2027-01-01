using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using P42.Serilog.QuickLog;

namespace P42.Uno.Serilog.QuickLog.Internal;

/// <summary>
/// Shows one dialog at a time: permission requests first, then crash reports, then progress.
/// </summary>
/// <remarks>
/// OnLogged and OnVisibilityChanged are called on any thread: they only change what is guarded by _lock.  Everything
/// else runs on the UI thread.  Never log with QLog here: it would be reported, by this class.
/// </remarks>
internal sealed class DialogPresenter
{
    private const int MaxReports = CrashReportStore.MaxReports;     // an error in a loop must not fill memory, or the clipboard
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly DispatcherQueue _dispatcher;
    private readonly SemaphoreSlim _wake = new(0);
    private volatile Settings _settings;    // replaced as a whole, so no thread sees a mix of old and new

    private sealed record Settings(
        Window Window,
        QLogUnoOptions Options,
        ApplicationDescription Application)
    {
        public static Settings Create(Window window, QLogUnoOptions options)
            => new(window, options, ApplicationDescription.Create(options));
    }

    // Guarded by _saveLock: held while writing the file, so a slow disk never blocks the UI thread's use of _lock.
    // May take _lock while holding it, never the reverse.
    private readonly Lock _saveLock = new();
    private List<string> _savedReports;     // this session's share of the file

    // Guarded by _lock.  Never read a logger's state, or call the application's code, while holding it: another thread
    // may hold that logger's StateLock while it logs, and so be waiting for _lock.
    private readonly Lock _lock = new();
    private readonly List<PermissionLogger> _permissions = [];
    private readonly List<ProgressLogger> _progresses = [];
    private readonly List<string> _previousReports;
    private readonly List<string> _currentReports = [];
    private int _omittedReports;
    private int _unfinishedReports;        // being described, by the threads that logged them: they count for MaxReports
    private int _shownCount;               // VisibilityChanged(true) events received
    private bool _isTerminating;            // a Fatal event was logged: leave the reports for the next session

    // The dialog now shown.  UI thread only.
    private ContentDialog? _dialog;
    private object? _dialogLogger;
    private bool _isDialogOpened;
    private bool _isHiding;

    public DialogPresenter(Window window, QLogUnoOptions options)
    {
        _settings = Settings.Create(window, options);
        _dispatcher = window.DispatcherQueue;
        _previousReports = CrashReportStore.Load();
        _savedReports = [.. _previousReports];
    }

    public void Configure(Window window, QLogUnoOptions options)
    {
        // The dialogs are shown by a loop on the first window's thread, which cannot use another thread's window
        if (!_dispatcher.HasThreadAccess || !window.DispatcherQueue.HasThreadAccess)
            throw new InvalidOperationException("QLogUno.Init must be called on the UI thread of the first window, with a window of that thread");
        _settings = Settings.Create(window, options);
    }

    public void Start() => _dispatcher.TryEnqueue(() => _ = RunAsync());


    #region QLog event handlers (any thread)

    public void OnLogged(object? sender, QLogEventArgs e)
    {
        var settings = _settings;
        var options = settings.Options;
        if ((e.Level & options.ReportLevels) == 0)
            return;

        if ((e.Level & LogLevel.Fatal) != 0)
        {
            AddFatalReport(e, settings);
            return;
        }

        try
        {
            if (options.IgnoredReports.Any(isIgnored => isIgnored(e)))
                return;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);    // a filter threw: report the event
        }

        lock (_lock)
        {
            if (_currentReports.Count + _unfinishedReports >= MaxReports)
            {
                _omittedReports++;
                return;
            }
            _unfinishedReports++;
        }

        string? report = null;
        bool isTerminating;
        try
        {
            report = CrashReportBuilder.DescribeEvent(e, settings.Application)
                     + CrashReportBuilder.DescribeAdditionalInformation(e, options);
        }
        finally
        {
            lock (_lock)
            {
                _unfinishedReports--;
                if (report is not null)
                    _currentReports.Add(report);
                isTerminating = _isTerminating;
            }
        }
        if (isTerminating)
            Save();
        OnChanged();
    }

    private void AddFatalReport(QLogEventArgs e, Settings settings)
    {
        // Saved before calling the application's code, which may never return
        var report = CrashReportBuilder.DescribeEvent(e, settings.Application);
        lock (_lock)
        {
            _isTerminating = true;
            _currentReports.Add(report);
            _omittedReports += CrashReportStore.Trim(_currentReports);
        }
        Save();

        var additionalInformation = CrashReportBuilder.DescribeAdditionalInformation(e, settings.Options);
        if (additionalInformation.Length > 0)
        {
            lock (_lock)
            {
                var index = _currentReports.FindIndex(r => ReferenceEquals(r, report));
                if (index >= 0)
                    _currentReports[index] = report + additionalInformation;
                else
                {
                    // The user has just sent the first part (or many other Fatal events have replaced it)
                    _currentReports.Add(report + additionalInformation);
                    _omittedReports += CrashReportStore.Trim(_currentReports);
                }
            }
            Save();
        }
        OnChanged();
    }

    public void OnVisibilityChanged(object? sender, bool isVisible)
    {
        // Loggers are removed by GetWaiting
        if (isVisible)
            lock (_lock)
            {
                _shownCount++;
                if (sender is PermissionLogger permission && !_permissions.Contains(permission))
                    _permissions.Add(permission);
                else if (sender is ProgressLogger progress && !_progresses.Contains(progress))
                    _progresses.Add(progress);
            }
        OnChanged();
    }

    private void OnChanged()
    {
        _wake.Release();
        _dispatcher.TryEnqueue(HideIfObsolete);
    }

    #endregion


    #region What to show

    /// <summary>
    /// Save the reports the next session must show.  Call without holding _lock.
    /// </summary>
    private void Save()
    {
        lock (_saveLock)
        {
            List<string> reports;
            lock (_lock)
                reports = _isTerminating ? [.. _previousReports, .. _currentReports] : [.. _previousReports];

            // Only the differences: other copies of the application use the same file
            var removed = new List<string>(_savedReports);
            var added = new List<string>();
            foreach (var report in reports)
                if (!removed.Remove(report))
                    added.Add(report);
            if (CrashReportStore.Update(removed, added))
                _savedReports = reports;
        }
    }

    /// <summary>
    /// The loggers that are waiting for the user, and whether there are reports to show.  Forgets the other loggers.
    /// </summary>
    private (List<PermissionLogger> permissions, List<ProgressLogger> progresses, bool hasReports) GetWaiting()
    {
        List<PermissionLogger> permissions;
        List<ProgressLogger> progresses;
        int shownCount;
        lock (_lock)
            (permissions, progresses, shownCount) = ([.. _permissions], [.. _progresses], _shownCount);

        // Not under _lock: waits for the loggers' StateLock
        permissions.RemoveAll(p => !IsWaiting(p));
        progresses.RemoveAll(p => !IsWaiting(p));

        lock (_lock)
        {
            // If one was shown meanwhile, it may be one that was hidden when checked: keep them all.  OnChanged
            // causes another call.
            if (shownCount == _shownCount)
            {
                _permissions.RemoveAll(p => !permissions.Contains(p));
                _progresses.RemoveAll(p => !progresses.Contains(p));
            }
            return (permissions, progresses, HasReportsUnlocked);
        }
    }

    private static bool IsWaiting<T>(BaseValueStateLogger<T> logger)
        => logger is { IsVisible: true, Status: ValueLoggerStatus.Pending };

    private bool HasReportsUnlocked
        => !_isTerminating && _previousReports.Count + _currentReports.Count > 0;

    /// <summary>
    /// Close the dialog if its logger is done, or if a progress dialog must make way for another one
    /// </summary>
    private void HideIfObsolete()
    {
        // Not opened yet: called again by Opened
        if (_dialog is null || !_isDialogOpened || _isHiding)
            return;

        var (permissions, progresses, hasReports) = GetWaiting();
        var isObsolete = _dialogLogger switch
        {
            PermissionLogger permission => !permissions.Contains(permission),
            ProgressLogger progress => !progresses.Contains(progress) || permissions.Count > 0 || hasReports,
            _ => false
        };
        if (!isObsolete)
            return;
        _isHiding = true;
        _dialog.Hide();
    }

    private async Task RunAsync()
    {
        while (true)
        {
            try
            {
                while (await ShowNextAsync()) { }
            }
            catch (Exception ex)
            {
                // Most likely: the application is showing a ContentDialog (only one can be open).  Try again.
                Debug.WriteLine(ex);
                await Task.Delay(RetryDelay);
                continue;
            }
            await _wake.WaitAsync();
        }
        // ReSharper disable once FunctionNeverReturns
    }

    /// <returns>false if there is nothing to show</returns>
    private async Task<bool> ShowNextAsync()
    {
        var (permissions, progresses, hasReports) = GetWaiting();
        var permission = permissions.FirstOrDefault();
        var progress = progresses.FirstOrDefault();
        if (permission is null && progress is null && !hasReports)
            return false;

        // WinUI throws if the application is showing a ContentDialog, but Uno would show this one over it
        if (_settings.Window.Content?.XamlRoot is not { } xamlRoot || IsContentDialogOpen(xamlRoot))
        {
            await Task.Delay(RetryDelay);
            return true;        // look again: what to show may have changed
        }

        if (permission is not null)
            await ShowPermissionAsync(permission, xamlRoot);
        else if (hasReports)
            await ShowReportsAsync(xamlRoot);
        else
            await ShowProgressAsync(progress!, xamlRoot);
        return true;
    }

    private static bool IsContentDialogOpen(XamlRoot xamlRoot)
    {
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
            if (popup.Child is { } child && ContainsContentDialog(child, 4))
                return true;
        return false;
    }

    private static bool ContainsContentDialog(DependencyObject element, int depth)
    {
        if (element is ContentDialog)
            return true;
        if (depth == 0)
            return false;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (ContainsContentDialog(VisualTreeHelper.GetChild(element, i), depth - 1))
                return true;
        return false;
    }

    #endregion


    #region Dialogs

    private static TextBlock CreateText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <returns>null if it was closed by HideIfObsolete, not by the user</returns>
    private async Task<ContentDialogResult?> ShowAsync(ContentDialog dialog, object? logger)
    {
        _dialog = dialog;
        _dialogLogger = logger;
        _isDialogOpened = _isHiding = false;
        dialog.Opened += (_, _) =>
        {
            _isDialogOpened = true;
            HideIfObsolete();
        };
        try
        {
            var result = await dialog.ShowAsync();
            return _isHiding ? null : result;
        }
        finally
        {
            _dialog = null;
            _dialogLogger = null;
        }
    }

    private async Task ShowPermissionAsync(PermissionLogger logger, XamlRoot xamlRoot)
    {
        var options = _settings.Options;
        var result = await ShowAsync(new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = logger.Title,
            Content = new ScrollViewer { Content = CreateText(CrashReportBuilder.MessageOf(logger)) },
            PrimaryButtonText = options.AllowButtonText,
            SecondaryButtonText = options.DenyButtonText
        }, logger);

        switch (result)
        {
            case ContentDialogResult.Primary:
                logger.Value = PermissionState.Granted;
                break;
            case ContentDialogResult.Secondary:
                logger.Value = PermissionState.Denied;
                break;
            case ContentDialogResult.None:
                logger.TrySetCancelled();
                break;
        }
    }

    private async Task ShowProgressAsync(ProgressLogger logger, XamlRoot xamlRoot)
    {
        var options = _settings.Options;
        var view = new ProgressView(logger, _dispatcher);
        try
        {
            var content = new StackPanel { Spacing = 16, MinWidth = 260 };
            content.Children.Add(CreateText(CrashReportBuilder.MessageOf(logger)));
            content.Children.Add(view.Bar);
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = logger.Title,
                Content = content
            };
            if (options.CanCancelProgress)
                dialog.CloseButtonText = options.CancelButtonText;
            else
                dialog.Closing += (_, e) => e.Cancel = !_isHiding;      // e.g. the Escape key

            if (await ShowAsync(dialog, logger) is not null)
                logger.TrySetCancelled();
        }
        finally
        {
            view.Detach();
        }
    }

    private async Task ShowReportsAsync(XamlRoot xamlRoot)
    {
        var (window, options, application) = _settings;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = options.CrashReportTitle,
            Content = new ScrollViewer { Content = CreateText(options.CrashReportMessage) },
            PrimaryButtonText = options.CopyButtonText,
            CloseButtonText = options.CancelButtonText
        };
        if (ReportSharing.IsShareSupported)
            dialog.SecondaryButtonText = options.ShareButtonText;

        var result = await ShowAsync(dialog, null);

        string[] previous, current;
        int omitted;
        lock (_lock)
        {
            // A Fatal event was logged while the dialog was open: declining did not apply to it
            if (result is not (ContentDialogResult.Primary or ContentDialogResult.Secondary) && _isTerminating)
                return;
            // Includes events logged while the dialog was open
            (previous, current, omitted) = ([.. _previousReports], [.. _currentReports], _omittedReports);
            _previousReports.Clear();
            _currentReports.Clear();
            _omittedReports = 0;
        }
        Save();
        if (result is not (ContentDialogResult.Primary or ContentDialogResult.Secondary))
            return;

        var document = CrashReportBuilder.BuildDocument(previous, current, omitted, options, application);
        if (result == ContentDialogResult.Primary)
            ReportSharing.Copy(document);
        else
            ReportSharing.Share(window, $"{application.Name} CRASH REPORT", document);
    }

    #endregion
}
