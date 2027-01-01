using System;
using System.Net;
using System.Net.Http;
using P42.Serilog.QuickLog;

namespace P42.Uno.Serilog.QuickLog.Internal;

/// <summary>
/// Exceptions that are not worth bothering the user about
/// </summary>
internal static class EventFilter
{
    public static bool IsIgnored(QLogEventArgs e)
        => e.Exception switch
        {
            OperationCanceledException => true,
            InvalidCastException ex => StackContains(ex, "at Microsoft.UI.Xaml.UIElement.InvokeHandler(Object , RoutedEventArgs )"),
            NotSupportedException ex => StackContains(ex, "System.IAsyncDisposable.DisposeAsync()"),
            HttpRequestException ex => MessageContains(ex,
                "Connection failure", "Connection reset", "net_http_content_stream_copy_error"),
            WebException ex => MessageContains(ex,
                "Unable to resolve host", "Connection reset", "Software caused connection abort"),
#if ANDROID
            Java.Net.SocketException ex => MessageContains(ex, "Connection reset"),
#endif
            _ => false
        };

    private static bool StackContains(Exception ex, string text)
        => ex.StackTrace?.Contains(text, StringComparison.Ordinal) ?? false;

    private static bool MessageContains(Exception ex, params ReadOnlySpan<string> texts)
    {
        foreach (var text in texts)
            if (ex.Message?.Contains(text, StringComparison.Ordinal) ?? false)
                return true;
        return false;
    }
}
