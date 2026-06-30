using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace P42.Serilog.QuickLog
{
    public class QLogEventArgs : EventArgs
    {
        internal const string TitleMarker = "{Title}⁞";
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
        public readonly List<object?> Parameters;
        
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


        protected virtual string ToStringSupplement { get; } = "";
        
        private MessageTemplateTextFormatter? Formatter => field ??= new MessageTemplateTextFormatter(MessageTemplate);

        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="logLevel"></param>
        /// <param name="exception"></param>
        /// <param name="title"></param>
        /// <param name="messageTemplate"></param>
        /// <param name="parameters"></param>
        /// <param name="callerClass"></param>
        /// <param name="callerMethod"></param>
        /// <param name="lineNumber"></param>
        public QLogEventArgs(LogLevel logLevel, Exception? exception, string title, string messageTemplate, object?[]? parameters, string callerClass, string callerMethod, int lineNumber)
        {
            Level = logLevel;
            Exception = exception;
            Title = title;
            var builder = new StringBuilder();
            if (!string.IsNullOrEmpty(Title))
                builder.Append(TitleMarker);
            MessageTemplate = builder.Append(messageTemplate)
                .Append("{NewLine}{CallerClass}.{CallerMethod}:{CallerLineNumber}{NewLine}{Exception}")
                .ToString();
            Parameters = new List<object?>(parameters ?? []);
            Parameters.Insert(0, Title);
            Parameters.Add(callerClass);
            Parameters.Add(callerMethod);
            Parameters.Add(lineNumber);
            CallerClass = callerClass;
            CallerMethod = callerMethod;
            CallerLineNumber= lineNumber;
        }

        public LogEvent AsSerilogEvent()
        {
            // Snapshot the parameters array to avoid races with concurrent mutation.
            var snapshot = Parameters.ToArray();

            if (!global::Serilog.Log.Logger.BindMessageTemplate(MessageTemplate, snapshot, out var parsedTemplate, out var boundProperties))
            {
                var exception = new Exception("Cannot acquire Serilog Event");
                throw exception;
            }
            var currentActivity = System.Diagnostics.Activity.Current;
            return new LogEvent(
                DateTimeOffset.Now,
                Level.ToSerilogLevel(),
                Exception,
                parsedTemplate,
                boundProperties,
                currentActivity?.TraceId ?? default,
                currentActivity?.SpanId ?? default);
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