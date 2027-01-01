using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using P42.Serilog.QuickLog;

namespace P42.Uno.Serilog.QuickLog;

/// <summary>
/// The default content of <see cref="QLogUnoOptions.IgnoredReports"/>: events not worth bothering the user about.
/// Each returns true to ignore the event.
/// </summary>
public static class EventFilters
{
    /// <summary>
    /// The exception is an OperationCanceledException (or TaskCanceledException)
    /// </summary>
    public static bool IsCancellation(QLogEventArgs e)
        => e.Exception is OperationCanceledException;

    /// <summary>
    /// The network connection failed or was dropped
    /// </summary>
    public static bool IsConnectionFailure(QLogEventArgs e)
        => e.Exception switch
        {
            HttpRequestException ex => MessageContains(ex,
                "Connection failure", "Connection reset", "net_http_content_stream_copy_error"),
            WebException ex => MessageContains(ex,
                "Unable to resolve host", "Connection reset", "Software caused connection abort"),
#if ANDROID
            Java.Net.SocketException ex => MessageContains(ex, "Connection reset"),
#endif
            _ => false
        };

    /// <summary>
    /// An InvalidCastException that passed through Uno's UIElement.InvokeHandler.  This includes any thrown by the
    /// application's own UI event handlers: remove this filter to have those reported.
    /// </summary>
    public static bool IsInvokeHandlerInvalidCast(QLogEventArgs e)
        => e.Exception is InvalidCastException ex
           && StackContains(ex, "at Microsoft.UI.Xaml.UIElement.InvokeHandler(Object , RoutedEventArgs )");

    /// <summary>
    /// A NotSupportedException from IAsyncDisposable.DisposeAsync
    /// </summary>
    public static bool IsDisposeAsyncNotSupported(QLogEventArgs e)
        => e.Exception is NotSupportedException ex
           && StackContains(ex, "System.IAsyncDisposable.DisposeAsync()");

    private static bool StackContains(Exception ex, string text)
        => ex.StackTrace?.Contains(text, StringComparison.Ordinal) ?? false;

    private static bool MessageContains(Exception ex, params string[] texts)
        => ex.Message is { } message && texts.Any(text => message.Contains(text, StringComparison.Ordinal));
}
