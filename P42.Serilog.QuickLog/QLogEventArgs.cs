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
    /// A snapshot of the attached properties, copied under Semaphore: safe to enumerate while another thread
    /// changes Value or Status.  Do not read while holding Semaphore.
    /// </summary>
    public IReadOnlyDictionary<string, object?> AttachedProperties
    {
        get
        {
            Exception? internalException;
            Semaphore.Wait();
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
                Semaphore.Release();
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

        
    // Not disposed: SemaphoreSlim only allocates an OS handle when AvailableWaitHandle is accessed, which never happens here.
    protected readonly SemaphoreSlim Semaphore = new(1, 1);
    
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
    /// QLog.Log(logger): write under Semaphore, raise Logged with a snapshot.
    /// </summary>
    internal virtual void Log()
    {
        LogInternalError(QLog.ToSerilog(this));
        QLog.RaiseLoggedEvent(null, this);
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
    /// <remarks>Enumerates <see cref="AttachedPropertiesStore"/> directly (not <see cref="AttachedProperties"/>, which
    /// takes Semaphore): a value logger must call this while holding Semaphore.</remarks>
    /// <returns>The exception thrown, if any.  Not logged here: a value logger calls this under Semaphore,
    /// and logging raises QLog.Logged, whose handlers may read the logger (SemaphoreSlim is not reentrant).  Pass it
    /// to <see cref="LogInternalError"/> after releasing Semaphore.</returns>
    internal Exception? ToSerilog()
    {
        if (Level == LogLevel.None)
            return null;
        
        try
        {
            if (AsSerilogEvent(global::Serilog.Log.Logger) is not { } serilogEvent)
                return null;

            ILogger? logger = null;
            foreach (var property in AttachedPropertiesStore)
            {
                var isSimpleType = IsSimpleType(property.Value);
                logger = logger?.ForContext(property.Key, property.Value ?? "null", !isSimpleType) ??
                         global::Serilog.Log.ForContext(property.Key, property.Value ?? "null", !isSimpleType);
            }

            if (logger == null)
                global::Serilog.Log.Write(serilogEvent);
            else
                logger.Write(serilogEvent);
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

    /// <summary>
    /// Log an exception the library caught internally.  Raises QLog.Logged: never call while holding Semaphore.
    /// </summary>
    internal void LogInternalError(Exception? ex)
    {
        if (ex is null || IsInternalError)
            return;
        try { QLog.InternalError(ex); } catch { /* logging should never block the caller */ }
    }
}