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
    private const int MaxReports = 50;      // an error in a loop must not fill memory, or the clipboard
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly DispatcherQueue _dispatcher;
    private readonly SemaphoreSlim _wake = new(0);
    private volatile Window _window;
    private volatile QLogUnoOptions _options;
    private volatile ApplicationDescription _application;

    // Guarded by _lock
    private readonly Lock _lock = new();
    private readonly List<PermissionLogger> _permissions = [];
    private readonly List<ProgressLogger> _progresses = [];
    private readonly List<string> _previousReports;
    private readonly List<string> _currentReports = [];
    private int _omittedReports;
    private bool _isTerminating;            // a Fatal event was logged: leave the reports for the next session

    // The dialog now shown.  UI thread only.
    private ContentDialog? _dialog;
    private object? _dialogLogger;
    private bool _isDialogOpened;
    private bool _isHiding;

    public DialogPresenter(Window window, QLogUnoOptions options)
    {
        _window = window;
        _options = options;
        _application = ApplicationDescription.Create(options);
        _dispatcher = window.DispatcherQueue;
        _previousReports = CrashReportStore.Load();
    }

    public void Configure(Window window, QLogUnoOptions options)
    {
        _window = window;
        _application = ApplicationDescription.Create(options);
        _options = options;
    }

    public void Start() => _dispatcher.TryEnqueue(() => _ = RunAsync());


    #region QLog event handlers (any thread)

    public void OnLogged(object? sender, QLogEventArgs e)
    {
        var options = _options;
        if ((e.Level & options.ReportLevels) == 0)
            return;

        var isFatal = (e.Level & LogLevel.Fatal) != 0;
        try
        {
            if (!isFatal && (EventFilter.IsIgnored(e) || options.ShouldReport?.Invoke(e) == false))
                return;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);    // ShouldReport threw: report the event
        }

        lock (_lock)
        {
            if (!isFatal && _currentReports.Count >= MaxReports)
            {
                _omittedReports++;
                return;
            }
        }

        // Not under the lock: calls the application's AdditionalInformation
        var report = CrashReportBuilder.DescribeEvent(e, options, _application);
        lock (_lock)
        {
            _currentReports.Add(report);
            _isTerminating |= isFatal;
            if (_isTerminating)
                SaveUnlocked();
        }
        OnChanged();
    }

    public void OnVisibilityChanged(object? sender, bool isVisible)
    {
        // Loggers are removed by PruneUnlocked
        if (isVisible)
            lock (_lock)
            {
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

    private void SaveUnlocked() => CrashReportStore.Save([.. _previousReports, .. _currentReports]);

    private void PruneUnlocked()
    {
        _permissions.RemoveAll(p => !IsWaiting(p));
        _progresses.RemoveAll(p => !IsWaiting(p));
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

        bool isObsolete;
        lock (_lock)
        {
            PruneUnlocked();
            isObsolete = _dialogLogger switch
            {
                PermissionLogger permission => !_permissions.Contains(permission),
                ProgressLogger progress => !_progresses.Contains(progress) || _permissions.Count > 0 || HasReportsUnlocked,
                _ => false
            };
        }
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
        PermissionLogger? permission;
        ProgressLogger? progress;
        bool hasReports;
        lock (_lock)
        {
            PruneUnlocked();
            permission = _permissions.FirstOrDefault();
            progress = _progresses.FirstOrDefault();
            hasReports = HasReportsUnlocked;
        }
        if (permission is null && progress is null && !hasReports)
            return false;

        // WinUI throws if the application is showing a ContentDialog, but Uno would show this one over it
        if (_window.Content?.XamlRoot is not { } xamlRoot || IsContentDialogOpen(xamlRoot))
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
        var options = _options;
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
        var options = _options;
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
        var options = _options;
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
            SaveUnlocked();
        }
        if (result is not (ContentDialogResult.Primary or ContentDialogResult.Secondary))
            return;

        var application = _application;
        var document = CrashReportBuilder.BuildDocument(previous, current, omitted, options, application);
        if (result == ContentDialogResult.Primary)
            ReportSharing.Copy(document);
        else
            ReportSharing.Share(_window, $"{application.Name} CRASH REPORT", document);
    }

    #endregion
}
