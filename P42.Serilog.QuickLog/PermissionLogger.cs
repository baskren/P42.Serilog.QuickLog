using System.Runtime.CompilerServices;
using System.Threading;

namespace P42.Serilog.QuickLog;


#pragma warning disable CA1068
public class PermissionLogger(
    string title,
    string messageTemplate,
    object?[]? parameters = null,
    CancellationToken cancellationToken = default,
    string callerClass = "",
    [CallerMemberName] string callerMethod = "",
    [CallerLineNumber] int lineNumber = 0)
    : BaseValueLogger<PermissionState>(LogLevel.Permission,
        title,
        messageTemplate,
        parameters,
        PermissionState.Pending,
        cancellationToken,
        callerClass, callerMethod, lineNumber)
{

    #region Properties
        
    public override PermissionState Value
    {
        get => Status switch
        {
            ValueLoggerStatus.Faulted => PermissionState.Unknown,
            ValueLoggerStatus.Cancelled => PermissionState.Cancelled,
            ValueLoggerStatus.Pending => PermissionState.Pending,
            _ => base.Value
        };
#pragma warning disable CS9266 // The '{0}' accessor of property '{1}' should use 'field' because the other accessor is using it.
        set => base.Value = value;
#pragma warning restore CS9266 // The '{0}' accessor of property '{1}' should use 'field' because the other accessor is using it.
    }
        
        

    protected override string ToStringSupplement => $"Permission: [{Value}]";
        
    #endregion
        
        
    public PermissionLogger(
        string messageTemplate,
        object?[]? parameters = null,
        CancellationToken cancellationToken = default,
        string callerClass = "",
        [CallerMemberName] string callerMethod = "",
        [CallerLineNumber] int lineNumber = 0) 
        : this(string.Empty, messageTemplate, parameters, cancellationToken, callerClass, callerMethod, lineNumber)
    { }


    #region Methods
    protected override bool IsValueCompletedTest(PermissionState value)
        => value != PermissionState.Pending;
    #endregion
    
}
    

public enum PermissionState
{
    Unknown,
    Pending,
    Cancelled,
    Denied,
    Granted,
}