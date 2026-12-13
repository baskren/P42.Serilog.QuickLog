using System;
using System.Collections.Generic;
using System.Threading;

namespace P42.Serilog.QuickLog
{
    public static class QLogExtensions
    {
        public static void LogException(Thread t, Exception e)
        {
            var dict = new Dictionary<string, object?> { { "QLogThread",  t.Name ?? t.ManagedThreadId.ToString() } };
            QLog.Error(e, attachedProperties: dict);
        }

        public static string ExceptionMessageGenerator(this Exception? e, int depth = 0)
        {
            if (e == null)
                return string.Empty;
            
            var prefix = string.Empty;
            for (var i = 0; i < depth; i++)
                prefix = prefix + "INNER ";

            var result = $"{prefix}EXCEPTION: TYPE[{e.GetType()}] MESSAGE:[{e.Message}] : \n{"HELP["+(!string.IsNullOrWhiteSpace(e.HelpLink) ? e.HelpLink + "\n" : null)+"]"} STACK[{e.StackTrace}]\n";
            return result + ExceptionMessageGenerator(e.InnerException, depth + 1);
        }

    }
}