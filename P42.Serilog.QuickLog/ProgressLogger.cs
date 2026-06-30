using System.Runtime.CompilerServices;
using System.Threading;

namespace P42.Serilog.QuickLog;

public class ProgressLogger : BaseValueLogger<double>
{

    #region Properties
        
    protected override string ToStringSupplement
    {
        get
        {
            var result = $"Progress: [{(Value >= 0 ? Value.ToString("P0") : "INDETERMINATE")}]";
            return result ;
        }
    }

    // ReSharper disable once MemberCanBePrivate.Global
    public readonly double CompleteValue;
        
    #endregion
        
    

    #region Construction
#pragma warning disable CA1068
    public ProgressLogger(
#pragma warning restore CA1068
        string title, 
        string messageTemplate, 
        object?[]? parameters = null,
        double startValue = 0,
        double endValue = 1,
        CancellationToken token = default, 
        string callerClass = "", 
        [CallerMemberName] string callerMethod = "", 
        [CallerLineNumber] int lineNumber = 0) :
        base(LogLevel.Progress, title, messageTemplate, parameters, startValue, token, callerClass, callerMethod, lineNumber)
    {
        CompleteValue = endValue;
    }
        
#pragma warning disable CA1068
    public ProgressLogger(
#pragma warning restore CA1068
        string messageTemplate, 
        object?[]? parameters = null,
        double startValue = 0,
        double endValue = 1,
        CancellationToken token = default, 
        string callerClass = "", 
        [CallerMemberName] string callerMethod = "", 
        [CallerLineNumber] int lineNumber = 0) :
        this(string.Empty, messageTemplate, parameters, startValue, endValue, token, callerClass, callerMethod, lineNumber)
    {
    }

    #endregion


    #region Methods

    protected override bool IsValueCompletedTest(double value)
        => value >= CompleteValue;
        
    #endregion
        
}