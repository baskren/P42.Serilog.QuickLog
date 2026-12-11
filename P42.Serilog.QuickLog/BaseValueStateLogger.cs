using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace P42.Serilog.QuickLog;

public class BaseValueStateLogger<T>(
    LogLevel level, 
    string title, 
    string messageTemplate, 
    object?[]? messageParameters = null, 
    T? value = default, 
    Dictionary<string, object?>? attachedProperties = null, 
    CancellationToken cancellationToken = default, 
    string callerClass = "", 
    string callerMethod = "", 
    int lineNumber = 0)  : BaseValueLogger<T>(level, title, messageTemplate, messageParameters, value, attachedProperties, callerClass, callerMethod, lineNumber)
{
    #region  Properties
    // ReSharper disable once MemberCanBePrivate.Global
    /// <summary>
    /// The Value property uses the AttachedProperties["QLogBaseValue"] as its backing store and logs changes.
    /// Complete state changes are set here.  
    /// </summary>
    public override T? Value
    {
        get
        {
            try
            {
                Semaphore.Wait();
                return (T?)AttachedProperties.GetValueOrDefault("QLogBaseValue");
            }            
            finally
            {
                Semaphore.Release();
            }
        }            
        // ReSharper disable once PropertyCanBeMadeInitOnly.Global
        set
        {
            if (Status != ValueLoggerStatus.Pending || _tcs.Task.IsCompleted)
                return;
            var oldValue = (T?)AttachedProperties.GetValueOrDefault("QLogBaseValue");
            try
            {
                Semaphore.Wait();
                AttachedProperties["QLogBaseValue"] = value;
                var newStatus = Status;
                if (IsValueCompletedTest(value)) 
                    newStatus = ValueLoggerStatus.RanToCompletion;
                AttachedProperties["QLogBaseValueStatus"] = newStatus;
            }
            finally
            {
                Semaphore.Release();
            }
            if (!Equals(value,oldValue))
                QLog.Log(this);
            if (!Equals(value,oldValue))
                WeakValueEventManager.RaiseEvent(this, value, nameof(ValueChanged));
            if (TaskStatus == ValueLoggerStatus.Pending
                && Status == ValueLoggerStatus.RanToCompletion)
                _tcs.TrySetResult(value);
        }
    }

    /// <summary>
    /// The Status property uses AttachedProperties["QLogBaseValueStatus"] as its backing store
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    public ValueLoggerStatus Status
        => (ValueLoggerStatus)(AttachedProperties.GetValueOrDefault("QLogBaseValueStatus") ??
                               ValueLoggerStatus.Pending);

    private ValueLoggerStatus TaskStatus => _tcs.Task.Status switch
    {
        System.Threading.Tasks.TaskStatus.Faulted => ValueLoggerStatus.Faulted,
        System.Threading.Tasks.TaskStatus.Canceled => ValueLoggerStatus.Cancelled,
        System.Threading.Tasks.TaskStatus.RanToCompletion => ValueLoggerStatus.RanToCompletion,
        _ => ValueLoggerStatus.Pending
    };
    
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    /// <summary>
    /// Used by Platform implementation classes
    /// </summary>
    public bool IsVisible { get; private set; }


    #endregion

    
    #region Events

    private readonly AsyncAwaitBestPractices.WeakEventManager<ValueLoggerStatus> _weakStatusEventManager = new();

    public event EventHandler<ValueLoggerStatus> StatusChanged
    {
        add => _weakStatusEventManager.AddEventHandler(value);
        remove => _weakStatusEventManager.RemoveEventHandler(value);
    }

    #endregion


    
    #region  Fields

    private readonly TaskCompletionSource<T?> _tcs = new(cancellationToken);
    private bool _isCompleteSet;
    
    #endregion
    

    protected override void OnInitialize(T? value)
    {
        Task.Run(async () =>
        {
            await _tcs.Task;
            QLog.Log(this);
            _weakStatusEventManager.RaiseEvent(this, Status, nameof(StatusChanged));
        });
        
        base.OnInitialize(value);
    }

    // ReSharper disable once MemberCanBePrivate.Global
    public Task<T?> WaitCompletedAsync() => _tcs.Task;
    
    
    #region Methods
    /// <summary>
    /// Try to complete the logger with an arbitrary value
    /// </summary>
    /// <param name="value"></param>
    /// <returns></returns>
    // ReSharper disable once MemberCanBeProtected.Global
    public virtual bool TrySetCompleteSuccessfully(T? value)
    {
        if (Status != ValueLoggerStatus.Pending)
            return false;
        _isCompleteSet = true;
        Value = value;
        return _tcs.Task.IsCompletedSuccessfully;
    }

    /// <summary>
    /// Try to cancel the logger
    /// </summary>
    /// <returns></returns>
    // ReSharper disable once MemberCanBeProtected.Global
    public virtual bool TrySetCancelled()
        => Status == ValueLoggerStatus.Pending && _tcs.TrySetCanceled();
    
    
        
    /// <summary>
    /// Try to fault the logger
    /// </summary>
    /// <param name="exception"></param>
    /// <returns></returns>
    // ReSharper disable once MemberCanBeProtected.Global
    public virtual bool TrySetFaulted(Exception exception)
        => Status == ValueLoggerStatus.Pending && _tcs.TrySetException(exception);
    

    /// <summary>
    /// An internal test used by derived classes to check if the Value property is at the completed value
    /// </summary>
    /// <param name="value"></param>
    /// <returns></returns>
    protected virtual bool IsValueCompletedTest(T? value)
        => _isCompleteSet;

    /// <summary>
    /// Show a dialog (if attached to UI framework)
    /// </summary>
    /// <returns>Completed Value</returns>
    public async Task<T?> ShowAsync()
    {
        try { QLog.Log(this); } catch { /* logging should never block the caller */ }
        IsVisible = true;
        try
        {
            await WaitCompletedAsync();
        }
        catch (OperationCanceledException)
        {

        }
        catch (Exception ex)
        {
            try { QLog.Error(ex); } catch { /* logging should never block the caller */ }
        }
        finally
        {
            IsVisible = false;
        }
        return Value;
    }
 
    #endregion
        
}
    
public enum ValueLoggerStatus
{
    Pending,
    Faulted,
    Cancelled,
    RanToCompletion,
}
