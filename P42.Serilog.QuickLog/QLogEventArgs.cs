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
        /// Non-message properties
        /// </summary>
        // ReSharper disable once MemberCanBePrivate.Global
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        // ReSharper disable once PropertyCanBeMadeInitOnly.Global
        // ReSharper disable once MemberCanBeProtected.Global
        public readonly Dictionary<string, object?> AttachedProperties;
        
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
            AttachedProperties = attachedProperties is null
                ? new Dictionary<string, object?>()
                : new Dictionary<string, object?>(attachedProperties);
            AttachedProperties.TryAdd("QLogLevel", Level.ToString());
            AttachedProperties.TryAdd("QLogTitle", title);
            AttachedProperties.TryAdd("CallerClass", callerClass);
            AttachedProperties.TryAdd("CallerMethod", callerMethod);
            AttachedProperties.TryAdd("CallerLineNumber", lineNumber);
        }

        private LogEvent AsSerilogEvent()
        {
            // ReSharper disable once TemplateIsNotCompileTimeConstantProblem
            if (!Log.BindMessageTemplate(MessageTemplate, [.. MessageParameters], out var parsedTemplate,
                    out var boundProperties))
                throw new Exception("Cannot acquire Serilog Event");
            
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

        public void ToSerilog()
        {
            ILogger? logger=null;
            foreach (var property in AttachedProperties)
            {
                var isSimpleType = IsSimpleType(property.Value);
                logger = logger?.ForContext(property.Key, property.Value ?? "null", !isSimpleType) ??
                         Log.ForContext(property.Key, property.Value ?? "null", !isSimpleType);
            }

            var serilogEvent = AsSerilogEvent();
            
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
            
            var textWriter = new StringWriter();
            Formatter.Format(AsSerilogEvent(), textWriter);
            return textWriter.ToString();
        }
        
        
    }
}