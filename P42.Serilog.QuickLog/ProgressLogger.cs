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
    public double CompleteValue
    {
        get
        {
            lock(_completeValueLock)
                return field;
        }
        // ReSharper disable once PropertyCanBeMadeInitOnly.Global
        set
        {
            lock(_completeValueLock)
                field = value;
        }
    } = 1.0;
        
    #endregion
        
    
    #region Fields
    private readonly Lock _completeValueLock = new Lock();
    #endregion

    #region Construction
#pragma warning disable CA1068
    public ProgressLogger(
#pragma warning restore CA1068
        string title, 
        string messageTemplate, 
        object?[]? parameters = null,
        CancellationToken token = default, 
        string callerClass = "", 
        [CallerMemberName] string callerMethod = "", 
        [CallerLineNumber] int lineNumber = 0) :
        base(LogLevel.Progress, title, messageTemplate, parameters, 0, token, callerClass, callerMethod, lineNumber)
    {
    }
        
#pragma warning disable CA1068
    public ProgressLogger(
#pragma warning restore CA1068
        string messageTemplate, 
        object?[]? parameters = null,
        CancellationToken token = default, 
        string callerClass = "", 
        [CallerMemberName] string callerMethod = "", 
        [CallerLineNumber] int lineNumber = 0) :
        base(LogLevel.Progress, string.Empty, messageTemplate, parameters, 0, token, callerClass, callerMethod, lineNumber)
    {
    }

    #endregion


    #region Methods

    protected override bool IsValueCompletedTest(double value)
        => value >= CompleteValue;
        
    #endregion
        
}