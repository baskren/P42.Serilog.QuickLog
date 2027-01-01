using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace P42.Serilog.QuickLog;

public class QLogEventArgs : EventArgs
{
    #region  Properties

    /// <summary>
    /// Level of Message
    /// </summary>
    public LogLevel Level { get; internal set; }

    /// <summary>
    /// Method that created message
    /// </summary>
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    // ReSharper disable once MemberCanBePrivate.Global
    public object? CallerClass { get; private set; }

    /// <summary>
    /// Exception passed to message
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    // ReSharper disable once MemberCanBeProtected.Global
    public Exception? Exception { get; internal set; }

    /// <summary>
    /// Title text
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    public string Title { get; }

    /// <summary>
    /// Message text
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    // ReSharper disable once PropertyCanBeMadeInitOnly.Global
    // ReSharper disable once MemberCanBeProtected.Global
    public string MessageTemplate { get; protected set; }

    /// <summary>
    /// Message Parameters (can be used as inputs to MessageTemplate if Serilog formatted)
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    // ReSharper disable once PropertyCanBeMadeInitOnly.Global
    // ReSharper disable once MemberCanBeProtected.Global
    public IReadOnlyList<object?> MessageParameters { get; }
        
    // ReSharper disable once MemberCanBePrivate.Global
    /// <summary>
    /// A snapshot of the attached properties, copied under StateLock: safe to enumerate while another thread
    /// changes Value or Status.
    /// </summary>
    public IReadOnlyDictionary<string, object?> AttachedProperties
    {
        get
        {
            Exception? internalException;
            StateLock.Enter();
            try
            {
                return new Dictionary<string, object?>(AttachedPropertiesStore);
            }
            catch (Exception ex)
            {
                internalException = ex;
            }
            finally
            {
                StateLock.Exit();
            }

            LogInternalError(internalException);
            return new Dictionary<string, object?>();
        }
    }
        

    #endregion


    #region  Fields
    /// <summary>
    /// Backing store for <see cref="AttachedProperties"/>.  Value loggers read and write it only under their lock.
    /// </summary>
    private protected readonly Dictionary<string, object?> AttachedPropertiesStore;
    
        
    /// <summary>
    /// Method that created message
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    public string CallerMethod { get; private set; }

    /// <summary>
    /// Line number in file that created message
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    public int CallerLineNumber { get; private set; }
    
    internal bool IsInternalError { get; set; }

        
    private MessageTemplateTextFormatter? Formatter => field ??= new MessageTemplateTextFormatter(MessageTemplate);

        
    /// <summary>
    /// Guards a value logger's state.  Reentrant, because user code runs while it is held (getters of objects Serilog
    /// destructures, T.Equals, sinks) and may read this logger.  Never await, or wait for another thread, while holding it.
    /// </summary>
    protected readonly Lock StateLock = new();
    
    #endregion
        
        
    #region  Constructors
    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="logLevel"></param>
    /// <param name="exception"></param>
    /// <param name="title"></param>
    /// <param name="messageTemplate">Serilog Message Template</param>
    /// <param name="messageParameters">Serilog Message Template Parameters</param>
    /// <param name="attachedProperties">Non-message properties</param>
    /// <param name="callerClass"></param>
    /// <param name="callerMethod"></param>
    /// <param name="lineNumber"></param>
    [MessageTemplateFormatMethod("messageTemplate")]
    public QLogEventArgs(LogLevel logLevel, Exception? exception, string title, string messageTemplate, object?[]? messageParameters, Dictionary<string,object?>? attachedProperties, string callerClass, string callerMethod, int lineNumber)
    {
        Level = logLevel;
        Exception = exception;
        Title = title;
        MessageTemplate = messageTemplate;
        // Copy: AsReadOnly() would only wrap the caller's array, which the caller may still change
        MessageParameters = messageParameters is null ? [] : [.. messageParameters];
        CallerClass = callerClass;
        CallerMethod = callerMethod;
        CallerLineNumber= lineNumber;

        // Copy: never write into (or share) the caller's dictionary - loggers add keys to it and lock around it
        AttachedPropertiesStore = attachedProperties is null
            ? new Dictionary<string, object?>()
            : new Dictionary<string, object?>(attachedProperties);
        AttachedPropertiesStore.TryAdd("QLogLevel", Level.ToString());
        AttachedPropertiesStore.TryAdd("QLogTitle", title);
        AttachedPropertiesStore.TryAdd("CallerClass", callerClass);
        AttachedPropertiesStore.TryAdd("CallerMethod", callerMethod);
        AttachedPropertiesStore.TryAdd("CallerLineNumber", lineNumber);
    }

    /// <summary>
    /// Copy constructor
    /// </summary>
    internal QLogEventArgs(QLogEventArgs source)
    {
        Level = source.Level;
        Exception = source.Exception;
        Title = source.Title;
        MessageTemplate = source.MessageTemplate;
        MessageParameters = source.MessageParameters;   // immutable copy: safe to share
        CallerClass = source.CallerClass;
        CallerMethod = source.CallerMethod;
        CallerLineNumber = source.CallerLineNumber;
        AttachedPropertiesStore = new Dictionary<string, object?>(source.AttachedPropertiesStore);
    }
    #endregion

        
    #region  Methods

    /// <summary>
    /// QLog.Log(logger): write under StateLock, raise Logged with a snapshot.
    /// </summary>
    internal virtual void Log()
    {
        var serilogException = QLog.ToSerilog(this);
        LogInternalError(serilogException);
        try
        {
            // Before flushing: a handler may save a crash report, which must not wait for a slow sink
            QLog.RaiseLoggedEvent(null, this);
        }
        finally
        {
            // The process may be about to die.  Not done for value loggers: they write under StateLock, which a sink
            // may be waiting for.
            if ((Level & LogLevel.Fatal) != 0)
                SerilogWriter.Flush(QLog.DefaultFlushTimeout);
        }
    }

    /// <summary>
    /// A sink-less logger, used only to bind message templates for ToString() when Log.Logger is not configured
    /// (the default SilentLogger's BindMessageTemplate always returns false).
    /// </summary>
    private static readonly ILogger TemplateBinder = new LoggerConfiguration().CreateLogger();

    /// <returns>null if <paramref name="binder"/> cannot bind the message template (e.g. Log.Logger not configured)</returns>
    private LogEvent? AsSerilogEvent(ILogger binder)
    {
        // ReSharper disable once TemplateIsNotCompileTimeConstantProblem
        if (!binder.BindMessageTemplate(MessageTemplate, [.. MessageParameters], out var parsedTemplate,
                out var boundProperties))
            return null;

        var seriEvent = new LogEvent(
            DateTimeOffset.Now,
            Level.ToSerilogLevel(),
            Exception,
            parsedTemplate,
            boundProperties,
            Activity.Current?.TraceId ?? default,
            Activity.Current?.SpanId ?? default);

        return seriEvent;
            
    }

    private static bool IsSimpleType(object? obj)
    {
        if (obj == null)
            return false;
        var type = obj.GetType();
        // Handle Nullable<T> if passed via reflection/boxing
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive 
               || type.IsEnum
               || type == typeof(string)
               || type == typeof(decimal)
               || type == typeof(DateTime)
               || type == typeof(DateTimeOffset)
               || type == typeof(TimeSpan)
               || type == typeof(Guid);
    }

    /// <summary>
    /// Write to Serilog's Log.Logger.  Does nothing if Log.Logger is not configured (nowhere to write to).
    /// </summary>
    /// <remarks>Enumerates <see cref="AttachedPropertiesStore"/> directly (not a copy): a value
    /// logger must call this while holding StateLock.  Values are captured (destructured) here, on the calling thread;
    /// the sinks run on <see cref="SerilogWriter"/>'s thread, so a slow one does not block the caller.  Entries are
    /// queued in order, and before anything awaiting the logger resumes.</remarks>
    /// <returns>The exception thrown, if any.  Not logged here: a value logger calls this under StateLock, and
    /// logging raises QLog.Logged, whose handlers must not run under it.  Pass it to <see cref="LogInternalError"/>
    /// after releasing StateLock.</returns>
    internal Exception? ToSerilog()
    {
        if (Level == LogLevel.None)
            return null;
        
        try
        {
            var logger = global::Serilog.Log.Logger;
            if (AsSerilogEvent(logger) is not { } serilogEvent)
                return null;

            foreach (var property in AttachedPropertiesStore)
            {
                var isSimpleType = IsSimpleType(property.Value);
                logger = logger.ForContext(property.Key, property.Value ?? "null", !isSimpleType);
            }

            SerilogWriter.Write(logger, serilogEvent);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
        
    /// <summary>
    /// ToString override
    /// </summary>
    /// <returns></returns>
    public override string ToString()
    {
        if (Formatter == null)
            return "Cannot acquire Serilog Formatter";
            
        if ((AsSerilogEvent(global::Serilog.Log.Logger) ?? AsSerilogEvent(TemplateBinder)) is not { } serilogEvent)
            return MessageTemplate;

        var textWriter = new StringWriter();
        Formatter.Format(serilogEvent, textWriter);
        return textWriter.ToString();
    }
        
    #endregion


    #region Action dispatch

    // Events waiting to be raised, whether a thread is raising them, and whether the constructor is still running
    // (events are held until it finishes); all guarded by lock (_pendingActions).  The queue is created on first use:
    // plain entries and snapshots never queue anything, so they do not pay for it.
    private Queue<(Action raise, int threadId)>? _pendingActions;
    private bool _dispatchingActions;
    private bool _dispatchSuspended;
    private int _dispatcherThreadId;    // the thread raising events; 0 if none, or if it is the thread pool dispatcher
    private int _dispatcherOwnCount;    // how many of the waiting events were queued by that thread

    private Queue<(Action raise, int threadId)> PendingActions => LazyInitializer.EnsureInitialized(ref _pendingActions);

    /// <summary>
    /// Queue an event to be raised by <see cref="DispatchActions"/>.  Call while holding StateLock, so events are
    /// queued in the same order as the state changes they report.
    /// </summary>
    protected void EnqueueAction(Action raise)
    {
        var threadId = Environment.CurrentManagedThreadId;
        var pendingActions = PendingActions;
        lock (pendingActions)
        {
            pendingActions.Enqueue((raise, threadId));
            if (threadId == _dispatcherThreadId)
                _dispatcherOwnCount++;
        }
    }

    /// <summary>
    /// Raise queued events, in order, without holding any lock.  Call after releasing StateLock.
    /// </summary>
    /// <remarks>
    /// Only one thread raises this instance's events at a time: if another thread (or a handler further up this
    /// thread's stack) is already dispatching, this returns at once and the new events are raised after the ones
    /// before them.  So handlers never see events out of order, nor run reentrantly, and a handler may block on
    /// another thread that changes the logger without deadlocking.  The cost: under contention, an event may be
    /// raised on a different thread, after the setter that caused it has returned.
    /// A thread raises events only until its own have been raised (including those queued by the handlers it calls);
    /// any that other threads queued after them are handed to the thread pool, so a thread that changes the logger
    /// once is never kept busy by others that change it continuously.
    /// If a handler throws, the exception is logged (as an internal error) and the remaining events are still
    /// raised; nothing is rethrown.
    /// While dispatch is suspended (<see cref="SuspendActions"/>), events are only queued.
    /// </remarks>
    protected void DispatchActions()
    {
        // Reached from user code that runs under the lock (e.g. a getter or sink that sets Value): the outer call
        // dispatches after it releases the lock.
        if (StateLock.IsHeldByCurrentThread)
            return;

        // Nothing was ever queued.  An action queued after this read is dispatched by the thread that queued it.
        if (Volatile.Read(ref _pendingActions) is not { } pendingActions)
            return;

        var threadId = Environment.CurrentManagedThreadId;
        lock (pendingActions)
        {
            if (_dispatchingActions || _dispatchSuspended || pendingActions.Count == 0)
                return;
            _dispatchingActions = true;
            _dispatcherThreadId = threadId;
            _dispatcherOwnCount = 0;
            foreach (var pending in pendingActions)
                if (pending.threadId == threadId)
                    _dispatcherOwnCount++;
        }

        RaisePending(pendingActions, threadId);
    }

    /// <summary>
    /// Raise events until none are waiting or, if <paramref name="threadId"/> is not 0, until none of that thread's
    /// are: the thread pool then raises the rest.  Only call as the current dispatcher.
    /// </summary>
    private void RaisePending(Queue<(Action raise, int threadId)> pendingActions, int threadId)
    {
        while (true)
        {
            (Action raise, int threadId) pending;
            lock (pendingActions)
            {
                if (pendingActions.Count == 0)
                {
                    _dispatcherThreadId = 0;
                    _dispatchingActions = false;
                    return;
                }
                if (threadId != 0 && _dispatcherOwnCount == 0)
                {
                    _dispatcherThreadId = 0;    // _dispatchingActions stays true: the pool is now the dispatcher
                    break;
                }
                pending = pendingActions.Dequeue();
                if (threadId != 0 && pending.threadId == threadId)
                    _dispatcherOwnCount--;
            }
            try
            {
                pending.raise();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LogInternalError(ex);
            }
        }

        // Unsafe: do not flow this thread's ExecutionContext into handlers for other threads' events
        ThreadPool.UnsafeQueueUserWorkItem(_ => RaisePending(pendingActions, 0), null);
    }

    /// <summary>
    /// Hold queued events (they are only queued) until <see cref="ResumeActions"/>.
    /// </summary>
    private protected void SuspendActions()
    {
        var pendingActions = PendingActions;
        lock (pendingActions)
            _dispatchSuspended = true;
    }

    /// <summary>
    /// End <see cref="SuspendActions"/> and raise the events queued meanwhile.  Call without holding StateLock.
    /// </summary>
    private protected void ResumeActions()
    {
        var pendingActions = PendingActions;
        lock (pendingActions)
            _dispatchSuspended = false;

        DispatchActions();
    }

    #endregion


    /// <summary>
    /// Log an exception the library caught internally.  Raises QLog.Logged, so if this thread still
    /// holds StateLock (a nested call from user code), it is queued for <see cref="DispatchActions"/> instead.
    /// </summary>
    internal void LogInternalError(Exception? ex)
    {
        if (ex is null || IsInternalError)
            return;
        if (StateLock.IsHeldByCurrentThread)
        {
            EnqueueAction(() => QLog.InternalError(ex));
            return;
        }
        try { QLog.InternalError(ex); } catch { /* logging should never block the caller */ }
    }
}