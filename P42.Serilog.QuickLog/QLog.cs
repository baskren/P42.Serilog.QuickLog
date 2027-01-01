using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace P42.Serilog.QuickLog
{
    public static class QLog
    {
        /*
        /// <summary>
        /// Flagged levels will serialize exceptions as JSON (instead of pretty print)
        /// </summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        public static LogLevel SerializeExceptionsToJson { get; set; }

        /// <summary>
        /// Flagged levels will serialize line number to log - since this can tend to be an issue with Android and iOS release builds
        /// </summary>
        public static LogLevel AddLineNumber { get; set; } = LogLevel.Fatal | LogLevel.Error;
        */

        /// <summary>
        /// Flagged levels that will not fire QLog.Logged event
        /// </summary>
        /// <remarks>Set it while starting, on one thread: |= and &amp;= on several threads can undo each other.</remarks>
        // ReSharper disable once MemberCanBePrivate.Global
        public static LogLevel SilentLevels { get; set; } = LogLevel.Fatal | LogLevel.Debug | LogLevel.Information;

        /// <summary>
        /// true (the default): entries are written to Serilog on a background thread, so a slow sink does not block the
        /// code that logs.  At shutdown, call <see cref="CloseAndFlush"/> instead of Serilog's Log.CloseAndFlush(),
        /// which loses entries that are still queued.
        /// false: entries are written on the thread that logs.  Use this with AuditTo sinks, whose exceptions are
        /// otherwise only reported to Serilog's SelfLog.  Setting it to false first waits (up to 5 seconds) until
        /// no entries are queued, so that they stay in order.
        /// </summary>
        /// <remarks>Always written on the thread that logs in a browser, which has no background threads.</remarks>
        public static bool BackgroundWrites
        {
            get => SerilogWriter.IsBackground;
            set => SerilogWriter.IsBackground = value;
        }

        /// <summary>
        /// How many entries were dropped because the background queue was full (sinks slower than logging for too long)
        /// </summary>
        public static long DroppedEntries => SerilogWriter.DroppedCount;

        internal static readonly TimeSpan DefaultFlushTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Wait until every entry logged before this call is written to Serilog's sinks.  Call it, for example, when a
        /// mobile app is suspended.
        /// </summary>
        /// <param name="timeout">Default: 5 seconds</param>
        /// <returns>false if it timed out, or was called from a sink</returns>
        public static bool Flush(TimeSpan? timeout = null)
            => SerilogWriter.Flush(timeout ?? DefaultFlushTimeout);

        /// <summary>
        /// <see cref="Flush"/>, then Serilog's Log.CloseAndFlush().  Call it at shutdown.
        /// </summary>
        /// <param name="timeout">How long to wait for queued entries.  Default: 5 seconds</param>
        /// <returns>false if some queued entries were not written in time: they are lost</returns>
        public static bool CloseAndFlush(TimeSpan? timeout = null)
        {
            var flushed = Flush(timeout);
            global::Serilog.Log.CloseAndFlush();
            return flushed;
        }

        public const string ValueKey = "QLogValue";
        public const string StatusKey = "QLogStatus";
        public const string IsVisibleKey = "QLogIsVisible";

        
        private static readonly WeakEvent<QLogEventArgs> LoggedEventManager = new();
        /// <summary>
        /// Event called when QLog is created
        /// </summary>
        /// <remarks>
        /// For a plain log entry, sender is null and e is the entry.  For a value logger (ProgressLogger,
        /// PermissionLogger, ...), sender is the live logger and e is a snapshot of its state when this entry was
        /// logged: the logger may change on another thread while the handler runs, the snapshot never does.  To act
        /// on the logger (e.g. set a PermissionLogger's Value), use sender: <c>if (sender is PermissionLogger p)</c>.
        /// <para>
        /// Handlers run synchronously, on the thread that logged: not marshaled to any SynchronizationContext, so a UI
        /// handler must dispatch to the UI thread itself.  A handler that blocks, blocks the logging call (e.g.
        /// QLog.Error, or a value logger's constructor or setter).  A value logger's entries are raised like its other
        /// events: if another thread is already raising them, by it or a thread pool thread, and inside
        /// <c>CancellationTokenSource.Cancel()</c> when its token is canceled.  Entries from different loggers or
        /// threads can be raised at the same time: handlers must be thread-safe.
        /// </para>
        /// <para>
        /// Subscriptions are held weakly.  A lambda that captures variables is kept alive only by its (hidden)
        /// closure object, so it can be garbage collected and silently stop receiving events.  Subscribe with an
        /// instance method of an object you keep alive, or keep a reference to the delegate.
        /// </para>
        /// </remarks>
        public static event EventHandler<QLogEventArgs> Logged
        {
            add => LoggedEventManager.Add(value);
            remove => LoggedEventManager.Remove(value);
        }

        private static readonly WeakEvent<bool> VisibilityChangedEventManager = new();
        /// <summary>
        /// Raised when a value logger (ProgressLogger, PermissionLogger, ...) should be shown (true: the first
        /// ShowAsync call started waiting) or hidden (false: the last one stopped, e.g. because the logger completed).
        /// Subscribe to it to attach a UI framework.
        /// </summary>
        /// <remarks>
        /// Sender is the live logger.  Not affected by <see cref="SilentLevels"/>.  Raised like a value logger's other
        /// events: in order, outside its lock, on whichever thread made the change, so a UI handler must dispatch to
        /// the UI thread itself.  Subscriptions are held weakly: see <see cref="Logged"/>.
        /// </remarks>
        public static event EventHandler<bool> VisibilityChanged
        {
            add => VisibilityChangedEventManager.Add(value);
            remove => VisibilityChangedEventManager.Remove(value);
        }

        internal static void RaiseVisibilityChanged(object sender, bool isVisible)
            => VisibilityChangedEventManager.Raise(sender, isVisible);

        /// <summary>
        /// Log entry
        /// </summary>
        /// <param name="args">QLogEventArgs</param>
        /// <exception cref="ArgumentException"></exception>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Log(QLogEventArgs args)
        {
            args.Log();
            return args;
        }

        /// <summary>
        /// Write to Serilog only (no Logged event), enumerating the args backing store directly.  A value logger calls
        /// this while holding its lock, and raises the Logged event after releasing it.
        /// </summary>
        /// <returns>The exception thrown, if any.  Log it (LogInternalError) only after releasing the lock</returns>
        internal static Exception? ToSerilog(QLogEventArgs args)
            => args.ToSerilog();

        /// <summary>
        /// Raise the Logged event only (no Serilog write).
        /// </summary>
        /// <param name="sender">The value logger <paramref name="args"/> is a snapshot of; null for a plain entry</param>
        /// <param name="args">The entry, or a value logger's snapshot</param>
        internal static void RaiseLoggedEvent(object? sender, QLogEventArgs args)
        {
            if (args.Level == LogLevel.None) return;
            if ((args.Level & SilentLevels) == 0)
                LoggedEventManager.Raise(sender, args);
        }

        #region Convenience Methods
        
        #region Verbose

        /// <summary>
        /// Verbose - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Verbose(Exception? ex, string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Verbose, ex, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Verbose - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Verbose(Exception? ex, string message = "", object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Verbose, ex, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Verbose - without Exception
        /// </summary>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Verbose(string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Verbose(null, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber);

        /// <summary>
        /// Verbose - without Exception
        /// </summary>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Verbose(string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Verbose(null, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber);
        #endregion
        
        
        #region Debug
        /// <summary>
        /// Debug - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Debug(Exception? ex, string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Debug, ex, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Debug - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Debug(Exception? ex, string message = "", object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Debug, ex, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Debug - without Exception
        /// </summary>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Debug(string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Debug(null, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber);

        /// <summary>
        /// Debug - without Exception
        /// </summary>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Debug(string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Debug(null, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber);
        #endregion

        
        #region Information
        /// <summary>
        /// Information - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Information(Exception? ex, string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Information, ex, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Information - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Information(Exception? ex, string message = "", object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Information, ex, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Information - without Exception
        /// </summary>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Information(string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Information(null, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber);

        /// <summary>
        /// Information - without Exception
        /// </summary>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Information(string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Information(null, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber);
        #endregion
        
        
        #region Warning
        /// <summary>
        /// Warning - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Warning(Exception? ex, string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Warning, ex, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Warning - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Warning(Exception? ex, string message = "", object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Warning, ex, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Warning - without Exception
        /// </summary>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Warning(string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Warning(null, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber);

        /// <summary>
        /// Warning - without Exception
        /// </summary>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Warning(string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Warning(null, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber);
        #endregion
        
        
        #region Error
        /// <summary>
        /// Error - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Error(Exception? ex, string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Error, ex, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Error - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Error(Exception? ex, string message = "", object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Error, ex, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        internal static QLogEventArgs InternalError(Exception? ex)
        {
            var args = new QLogEventArgs(LogLevel.Error, ex, string.Empty, string.Empty, null, null, string.Empty, string.Empty, 0)
                {
                    IsInternalError = true
                };
            return Log(args);
        }
        
        /// <summary>
        /// Error - without Exception
        /// </summary>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Error(string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Error(null, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber);

        /// <summary>
        /// Error - without Exception
        /// </summary>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Error(string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Error(null, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber);
        #endregion
        
        
        #region Fatal
        /// <summary>
        /// Fatal - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Fatal(Exception? ex, string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Fatal, ex, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Fatal - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs Fatal(Exception? ex, string message = "", object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.Fatal, ex, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// Fatal - without Exception
        /// </summary>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Fatal(string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Fatal(null, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber);

        /// <summary>
        /// Fatal - without Exception
        /// </summary>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs Fatal(string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Fatal(null, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber);
        #endregion
        
        
        #region NotImplemented

        /// <summary>
        /// NotImplemented - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs NotImplemented(Exception? ex, string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.NotImplemented, ex, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// NotImplemented - with Exception
        /// </summary>
        /// <param name="ex"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        // ReSharper disable once MemberCanBePrivate.Global
        public static QLogEventArgs NotImplemented(Exception? ex, string message = "", object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => Log(new QLogEventArgs(LogLevel.NotImplemented, ex, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber));

        /// <summary>
        /// NotImplemented - without Exception
        /// </summary>
        /// <param name="title"></param>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs NotImplemented(string title, string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => NotImplemented(null, title, message, messageParameters, attachedProperties, callerClass, method, lineNumber);

        /// <summary>
        /// NotImplemented - without Exception
        /// </summary>
        /// <param name="message"></param>
        /// <param name="messageParameters"></param>
        /// <param name="attachedProperties"></param>
        /// <param name="callerClass"></param>
        /// <param name="method"></param>
        /// <param name="lineNumber"></param>
        public static QLogEventArgs NotImplemented(string message, object?[]? messageParameters = null, Dictionary<string, object?>? attachedProperties = null, string callerClass = "", [CallerMemberName] string method = "", [CallerLineNumber] int lineNumber = 0)
            => NotImplemented(null, string.Empty, message, messageParameters, attachedProperties, callerClass, method, lineNumber);
        #endregion
        
        
        #endregion

        
        // ReSharper disable once MemberCanBePrivate.Global
        public static string NameOfCallingClass()
        {
            string fullName;
            Type? declaringType;
            var skipFrames = 2;
            do
            {
                //var sf0 = new StackFrame(0, false);
                //var m0 = sf0.GetMethod();
                //var sf1 = new StackFrame(1, false);
                //var m1 = sf1.GetMethod();
                //var sf2 = new StackFrame(2, false);
                var method = new StackFrame(skipFrames, false).GetMethod();
                declaringType = method?.DeclaringType;
                if (declaringType == null)
                    return method?.Name ?? "";

                skipFrames++;
                fullName = declaringType.FullName ?? declaringType.ToString();
            }
            while (declaringType.Module.Name.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase));

            return fullName;
        }

    }
}