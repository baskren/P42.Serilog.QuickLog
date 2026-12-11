using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace P42.Serilog.QuickLog;

/// <summary>
/// A BaseValueLogger with a terminal state (completed, canceled or faulted).
/// </summary>
/// <remarks>
/// Thread safety: every read or write of AttachedProperties, and every state transition, happens under
/// <see cref="BaseValueLogger{T}.Semaphore"/>.  The stored status (AttachedPropertiesStore["QLogBaseValueStatus"]) is the
/// single source of truth: a transition out of Pending is claimed under the lock, and the TaskCompletionSource is
/// completed in the same critical section, so the two can never disagree.  Events (ValueChanged, StatusChanged,
/// QLog.Logged) are queued under the lock, in the order of the changes they report, and raised outside it (see
/// <see cref="BaseValueLogger{T}.DispatchEvents"/>), because SemaphoreSlim is not reentrant.
/// <para>
/// Lifetime: a logger created with a cancelable token is referenced by that token until the logger completes.
/// Dispose a logger that may be abandoned while still Pending, so a long-lived token does not keep it alive.
/// </para>
/// </remarks>
public class BaseValueStateLogger<T>(
    LogLevel level,
    string title,
    T? value,
    string messageTemplate,
    object?[]? messageParameters = null,
    Dictionary<string, object?>? attachedProperties = null,
    CancellationToken cancellationToken = default,
    string callerClass = "",
    string callerMethod = "",
    int lineNumber = 0)  : BaseValueLogger<T>(level, title, value, messageTemplate, messageParameters, attachedProperties, callerClass, callerMethod, lineNumber), IDisposable
{
    #region  Properties
    // ReSharper disable once MemberCanBePrivate.Global
    /// <summary>
    /// The Value property uses the AttachedPropertiesStore["QLogBaseValue"] as its backing store and logs changes.
    /// Once Status is no longer Pending, sets are ignored.
    /// </summary>
    public override T? Value
    {
        // ReSharper disable once PropertyCanBeMadeInitOnly.Global
        set => SetValue(value, forceComplete: false);
    }

    /// <summary>
    /// The Status property uses AttachedPropertiesStore["QLogBaseValueStatus"] as its backing store
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    // ReSharper disable once MemberCanBeProtected.Global
    public ValueLoggerStatus Status
    {
        get
        {
            Semaphore.Wait();
            try
            {
                return StatusUnlocked;
            }
            finally
            {
                Semaphore.Release();
            }
        }
    }

    /// <summary>
    /// Only call while holding Semaphore
    /// </summary>
    private ValueLoggerStatus StatusUnlocked
        => AttachedPropertiesStore.GetValueOrDefault("QLogBaseValueStatus") is ValueLoggerStatus status
            ? status
            : ValueLoggerStatus.Pending;

    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    /// <summary>
    /// Used by Platform implementation classes
    /// </summary>
    public bool IsVisible
    {
        get => _isVisible;
        private set => _isVisible = value;
    }

    #endregion


    #region Events

    private readonly AsyncAwaitBestPractices.WeakEventManager<ValueLoggerStatus> _weakStatusEventManager = new();

    /// <summary>
    /// Raised once, when the logger leaves Pending.  A logger can finish before you subscribe: check Status
    /// (or await WaitCompletedAsync) after subscribing.
    /// </summary>
    /// <remarks>
    /// Subscriptions are held weakly.  A lambda that captures variables is kept alive only by its (hidden)
    /// closure object, so it can be garbage collected and silently stop receiving events.  Subscribe with an
    /// instance method of an object you keep alive, or keep a reference to the delegate.
    /// </remarks>
    public event EventHandler<ValueLoggerStatus> StatusChanged
    {
        add => _weakStatusEventManager.AddEventHandler(value);
        remove => _weakStatusEventManager.RemoveEventHandler(value);
    }

    #endregion



    #region  Fields

    // Field initializers run before the base constructor, so these are ready when OnInitialize is called from it.
    // RunContinuationsAsynchronously: completing the TCS (done under Semaphore) must never run awaiters inline.
    private readonly TaskCompletionSource<T?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationToken _cancellationToken = cancellationToken;
    private CancellationTokenRegistration _cancellationRegistration;
    private volatile bool _isVisible;

    #endregion


    /// <summary>
    /// Called from the base constructor: the derived constructor body has NOT run yet, so the starting value is
    /// stored without calling IsValueCompletedTest.
    /// </summary>
    protected override void OnInitialize(T? value)
    {
        Semaphore.Wait();
        try
        {
            AttachedPropertiesStore["QLogBaseValue"] = value;
            AttachedPropertiesStore["QLogBaseValueStatus"] = ValueLoggerStatus.Pending;
            QLog.WriteToSerilog(this);
            EnqueueEvent(() => QLog.RaiseLogged(this));
        }
        finally
        {
            Semaphore.Release();
        }

        // Register after the initial state is stored: an already-canceled token invokes the callback synchronously.
        if (_cancellationToken.CanBeCanceled)
            _cancellationRegistration = _cancellationToken.Register(() => TrySetCancelled());

        // ContinueWith (not await) so a canceled/faulted task does not throw and skip the final log/event.
        // Attached after _cancellationRegistration is assigned, so the continuation never reads it half-written.
        _tcs.Task.ContinueWith(t =>
        {
            _ = t.Exception;    // observe a fault, so an un-awaited faulted logger does not raise UnobservedTaskException
            _cancellationRegistration.Dispose();
            try
            {
                Semaphore.Wait();
                try
                {
                    QLog.WriteToSerilog(this);
                    EnqueueEvent(() => QLog.RaiseLogged(this));
                    var status = StatusUnlocked;
                    EnqueueEvent(() => _weakStatusEventManager.RaiseEvent(this, status, nameof(StatusChanged)));
                }
                finally
                {
                    Semaphore.Release();
                }
                DispatchEvents();
            }
            catch { /* logging and event handlers should never throw on a pool thread */ }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        // Raised last: this is the first time code outside the constructor can reach the logger.  A Logged
        // subscriber may complete, cancel or Dispose it at once, so the token registration must already be stored,
        // or the completion would dispose an empty registration and the real one would keep the logger alive.
        DispatchEvents();
    }

    // ReSharper disable once MemberCanBePrivate.Global
    public Task<T?> WaitCompletedAsync() => _tcs.Task;


    #region IDisposable

    /// <summary>
    /// Cancels the logger if it is still Pending, and releases its CancellationToken registration
    /// (which otherwise keeps the logger alive for the token's lifetime).
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
            return;
        TrySetCancelled();                      // no-op (returns false) if already completed, canceled or faulted
        _cancellationRegistration.Dispose();    // idempotent; also done by the completion continuation
    }

    #endregion


    #region Methods

    /// <summary>
    /// Store a value and, if it completes the logger, transition to RanToCompletion - atomically.
    /// </summary>
    /// <returns>true if this call completed the logger</returns>
    private bool SetValue(T? value, bool forceComplete)
    {
        // Evaluated before taking the lock: the test may be user code (ProgressLogger.ValueCompletionTest), which
        // must be free to read Value or Status (SemaphoreSlim is not reentrant).  It decides from `value` alone, so
        // evaluating it outside the lock does not break the atomic store-and-complete below.
        var completed = forceComplete || IsValueCompletedTest(value);
        Semaphore.Wait();
        try
        {
            // Checked under the lock: once terminal, no further value can be stored
            if (StatusUnlocked != ValueLoggerStatus.Pending)
                return false;
            var oldValue = (T?)AttachedPropertiesStore.GetValueOrDefault("QLogBaseValue");
            AttachedPropertiesStore["QLogBaseValue"] = value;
            var changed = !Equals(value, oldValue);
            if (completed)
            {
                AttachedPropertiesStore["QLogBaseValueStatus"] = ValueLoggerStatus.RanToCompletion;
                // Queued before completing the task, so this ValueChanged precedes the continuation's StatusChanged
                if (changed)
                    EnqueueEvent(() => WeakValueEventManager.RaiseEvent(this, value, nameof(ValueChanged)));
                _tcs.TrySetResult(value);   // cannot fail: only the caller that claimed the transition gets here
            }
            else if (changed)
            {
                // The completion is logged by the OnInitialize continuation
                QLog.WriteToSerilog(this);
                EnqueueEvent(() => QLog.RaiseLogged(this));
                EnqueueEvent(() => WeakValueEventManager.RaiseEvent(this, value, nameof(ValueChanged)));
            }
        }
        finally
        {
            Semaphore.Release();
        }

        DispatchEvents();
        return completed;
    }

    /// <summary>
    /// Claim a terminal (non-RanToCompletion) state under the lock and complete the task to match.
    /// </summary>
    private bool TryTerminate(ValueLoggerStatus status, Func<bool> completeTask)
    {
        Semaphore.Wait();
        try
        {
            if (StatusUnlocked != ValueLoggerStatus.Pending)
                return false;
            AttachedPropertiesStore["QLogBaseValueStatus"] = status;
            return completeTask();
        }
        finally
        {
            Semaphore.Release();
        }
    }

    /// <summary>
    /// Try to complete the logger with an arbitrary value
    /// </summary>
    /// <param name="value"></param>
    /// <returns>true if this call completed the logger</returns>
    // ReSharper disable once MemberCanBeProtected.Global
    public virtual bool TrySetCompleteSuccessfully(T? value)
        => SetValue(value, forceComplete: true);

    /// <summary>
    /// Try to cancel the logger
    /// </summary>
    /// <returns>true if this call canceled the logger</returns>
    // ReSharper disable once MemberCanBeProtected.Global
    public virtual bool TrySetCancelled()
        => TryTerminate(ValueLoggerStatus.Cancelled, () => _tcs.TrySetCanceled(_cancellationToken));

    /// <summary>
    /// Try to fault the logger
    /// </summary>
    /// <param name="exception"></param>
    /// <returns>true if this call faulted the logger</returns>
    // ReSharper disable once MemberCanBeProtected.Global
    public virtual bool TrySetFaulted(Exception exception)
        => TryTerminate(ValueLoggerStatus.Faulted, () => _tcs.TrySetException(exception));

    /// <summary>
    /// A test used by derived classes to check if <paramref name="value"/> completes the logger.
    /// Called before <paramref name="value"/> is stored, without holding Semaphore: decide from
    /// <paramref name="value"/>, not from Value (which still holds the previous value).
    /// </summary>
    /// <remarks>
    /// Can be called before the derived constructor body runs (a Logged subscriber or a cancellation callback can
    /// reach the logger from the base constructor): any state it uses must be set by a field initializer.
    /// </remarks>
    /// <param name="value"></param>
    /// <returns></returns>
    protected virtual bool IsValueCompletedTest(T? value)
        => false;

    /// <summary>
    /// Show a dialog (if attached to UI framework)
    /// </summary>
    /// <returns>Completed Value</returns>
    public async Task<T?> ShowAsync()
    {
        try { LogLocked(); } catch { /* logging should never block the caller */ }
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
