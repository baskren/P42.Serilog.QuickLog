using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace P42.Serilog.QuickLog
{
    public class QLogEventArgs : EventArgs
    {
        /// <summary>
        /// Level of Message
        /// </summary>
        public LogLevel Level { get; internal set; }

        /// <summary>
        /// Method that created message
        /// </summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        public object? CallerClass { get; private set; }

        /// <summary>
        /// Exception passed to message
        /// </summary>
        // ReSharper disable once MemberCanBePrivate.Global
        public Exception? Exception { get;  }

        public string ExceptionDump => Exception.ExceptionMessageGenerator();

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
        public readonly List<object?> MessageParameters;
        
        /// <summary>
        /// Non-message properties (read-only).
        /// </summary>
        /// <remarks>
        /// A value logger changes its properties from other threads, so it returns a snapshot taken under its lock:
        /// enumerate the returned dictionary freely, but read the property again to see later changes.
        /// </remarks>
        // ReSharper disable once MemberCanBePrivate.Global
        public virtual IReadOnlyDictionary<string, object?> AttachedProperties => AttachedPropertiesStore;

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

        
        private MessageTemplateTextFormatter? Formatter => field ??= new MessageTemplateTextFormatter(MessageTemplate);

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
            MessageParameters = new List<object?>(messageParameters ?? []);
            MessageParameters.Insert(0, Title);
            MessageParameters.Add(callerClass);
            MessageParameters.Add(callerMethod);
            MessageParameters.Add(lineNumber);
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
        /// <remarks>Uses <see cref="AttachedProperties"/>, so a value logger is written from a snapshot.</remarks>
        public void ToSerilog()
            => ToSerilog(AttachedProperties);

        /// <summary>
        /// Write to Serilog straight from the backing store.  A value logger's caller must hold its lock.
        /// </summary>
        internal void ToSerilogFromStore()
            => ToSerilog(AttachedPropertiesStore);

        private void ToSerilog(IEnumerable<KeyValuePair<string, object?>> properties)
        {
            if (AsSerilogEvent(Log.Logger) is not { } serilogEvent)
                return;

            ILogger? logger=null;
            foreach (var property in properties)
            {
                var isSimpleType = IsSimpleType(property.Value);
                logger = logger?.ForContext(property.Key, property.Value ?? "null", !isSimpleType) ??
                         Log.ForContext(property.Key, property.Value ?? "null", !isSimpleType);
            }

            if (logger==null)
                Log.Write(serilogEvent);
            else
                logger.Write(serilogEvent);
        }
        
        /// <summary>
        /// ToString override
        /// </summary>
        /// <returns></returns>
        public override string ToString()
        {
            if (Formatter == null)
                return "Cannot acquire Serilog Formatter";
            
            if ((AsSerilogEvent(Log.Logger) ?? AsSerilogEvent(TemplateBinder)) is not { } serilogEvent)
                return MessageTemplate;

            var textWriter = new StringWriter();
            Formatter.Format(serilogEvent, textWriter);
            return textWriter.ToString();
        }
        
        
    }
}