using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace P42.Serilog.QuickLog;

public class ProgressLogger : BaseValueStateLogger<double>
{

    #region Properties
        

    // ReSharper disable once MemberCanBePrivate.Global
    public Func<bool> ValueCompletionTest { get; }
        
    #endregion
        
    

    #region Construction
#pragma warning disable CA1068
    public ProgressLogger(
#pragma warning restore CA1068
        string title, 
        double startValue,
        Func<bool> valueCompletionTest,
        string messageTemplate, 
        object?[]? messageParameters = null,
        Dictionary<string, object?>? attachedProperties = null,
        CancellationToken token = default, 
        string callerClass = "", 
        [CallerMemberName] string callerMethod = "", 
        [CallerLineNumber] int lineNumber = 0) :
        base(LogLevel.Progress, title, startValue, messageTemplate, messageParameters, attachedProperties, token, callerClass, callerMethod, lineNumber)
    {
        ValueCompletionTest = valueCompletionTest;
    }
        

    #endregion


    #region Methods

    protected override bool IsValueCompletedTest(double value)
        => ValueCompletionTest.Invoke();
        
    
    
    #endregion
        
}