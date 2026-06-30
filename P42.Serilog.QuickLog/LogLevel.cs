
using System;
using System.Linq;
using Serilog.Events;

namespace P42.Serilog.QuickLog
{
    [Flags]
    public enum LogLevel
    {
        /// <summary>
        /// Does nothing: not sent to Serilog, QLog.Logged not fired
        /// </summary>
        None = 0,
        Verbose = 1,
        Debug = 2,
        Information = 4,
        Warning = 8,
        Error = 16,
        Fatal = 32,
        NotImplemented = 64,
        Completion = 128,
        Permission = 256,
        Progress = 512,
    }

    public static class LogEventLevelExtensions
    {

        public static global::Serilog.Events.LogEventLevel ToSerilogLevel(this LogLevel logLevel)
            => logLevel switch
            {
                LogLevel.Verbose => LogEventLevel.Verbose,
                LogLevel.Debug => LogEventLevel.Debug,
                LogLevel.Information => LogEventLevel.Information,
                LogLevel.Warning => LogEventLevel.Warning,
                LogLevel.Error => LogEventLevel.Error,
                LogLevel.Fatal => LogEventLevel.Fatal,
                LogLevel.NotImplemented => LogEventLevel.Warning,
                LogLevel.Completion => LogEventLevel.Information,
                LogLevel.Permission => LogEventLevel.Information,
                LogLevel.Progress => LogEventLevel.Verbose,
                LogLevel.None => LogEventLevel.Verbose,
                _ => throw new ArgumentOutOfRangeException(nameof(logLevel), logLevel, null)
            };
    }
}

