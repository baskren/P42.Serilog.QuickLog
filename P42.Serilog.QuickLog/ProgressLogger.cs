using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace P42.Serilog.QuickLog;

public class ProgressLogger : BaseValueStateLogger<double>
{

    #region Properties
        

    // ReSharper disable once MemberCanBePrivate.Global
    public readonly double CompleteValue;
        
    #endregion
        
    

    #region Construction
#pragma warning disable CA1068
    public ProgressLogger(
#pragma warning restore CA1068
        string title, 
        string messageTemplate, 
        object?[]? messageParameters = null,
        double startValue = 0,
        double endValue = 1,
        Dictionary<string, object?>? attachedProperties = null,
        CancellationToken token = default, 
        string callerClass = "", 
        [CallerMemberName] string callerMethod = "", 
        [CallerLineNumber] int lineNumber = 0) :
        base(LogLevel.Progress, title, messageTemplate, messageParameters, startValue, attachedProperties, token, callerClass, callerMethod, lineNumber)
    {
        CompleteValue = endValue;
    }
        
#pragma warning disable CA1068
    public ProgressLogger(
#pragma warning restore CA1068
        string messageTemplate, 
        object?[]? messageParameters = null,
        double startValue = 0,
        double endValue = 1,
        Dictionary<string, object?>? attachedProperties = null,
        CancellationToken token = default, 
        string callerClass = "", 
        [CallerMemberName] string callerMethod = "", 
        [CallerLineNumber] int lineNumber = 0) :
        this(string.Empty, messageTemplate, messageParameters, startValue, endValue, attachedProperties, token, callerClass, callerMethod, lineNumber)
    {
    }

    #endregion


    #region Methods

    protected override bool IsValueCompletedTest(double value)
        => value >= CompleteValue;
        
    #endregion
        
}