using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace P42.Serilog.QuickLog;

/// <summary>
/// A BaseValueLogger with a terminal state (completed, canceled or faulted).
/// </summary>
/// <remarks>
/// Thread safety: every read or write of AttachedPropertiesStore, and every state transition, happens under
/// <see cref="BaseValueLogger{T}.Semaphore"/>.  The stored status (AttachedPropertiesStore[QLog.StatusKey]) is the
/// single source of truth: a transition out of Pending is claimed under the lock, and in the same critical section
/// the final state is written to Serilog, its events are queued and the TaskCompletionSource is completed, so the two
/// can never disagree, and the final log entry is written before anything awaiting the logger resumes.  Events
/// (ValueChanged, StatusChanged, QLog.Logged) are queued under the lock, in the order of the changes they report, and
/// raised outside it (see <see cref="QLogEventArgs.DispatchActions"/>), because SemaphoreSlim is not reentrant.
/// The completing thread raises them right after it releases the lock, but code awaiting the logger runs on the
/// thread pool and is not ordered with them: subscribe to StatusChanged to act after it is raised.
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
    [CallerMemberName] string callerMethod = "",
    [CallerLineNumber] int lineNumber = 0)  
    : BaseValueLogger<T>(level, title, value, messageTemplate, messageParameters, attachedProperties, callerClass, callerMethod, lineNumber), IDisposable
{
    #region  Properties
    // ReSharper disable once MemberCanBePrivate.Global
    /// <summary>
    /// The Value property uses the AttachedPropertiesStore[QLog.ValueKey] as its backing store and logs changes.
    /// Once Status is no longer Pending, sets are ignored.
    /// </summary>
    public override T? Value
    {
        // ReSharper disable once PropertyCanBeMadeInitOnly.Global
        set => SetValue(value, forceComplete: false);
    }

    /// <summary>
    /// The Status property uses AttachedPropertiesStore[QLog.StatusKey] as its backing store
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
        => AttachedPropertiesStore.GetValueOrDefault(QLog.StatusKey) is ValueLoggerStatus status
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

    private readonly WeakEvent<ValueLoggerStatus> _weakStatusEventManager = new();

    /// <summary>
    /// Raised once, when the logger leaves Pending.  A logger can finish before you subscribe: check Status
    /// (or await WaitCompletedAsync) after subscribing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Handlers run synchronously, on whichever thread made the change: not marshaled to any SynchronizationContext,
    /// so a UI handler must dispatch to the UI thread itself.  If another thread is already raising this logger's
    /// events, that thread raises this one too, after the setter has returned.  When the logger's CancellationToken
    /// is canceled, its events run inside <c>CancellationTokenSource.Cancel()</c>, on the canceling thread.  A
    /// handler that blocks, blocks the code that made the change.
    /// </para>
    /// <para>
    /// Subscriptions are held weakly.  A lambda that captures variables is kept alive only by its (hidden)
    /// closure object, so it can be garbage collected and silently stop receiving events.  Subscribe with an
    /// instance method of an object you keep alive, or keep a reference to the delegate.
    /// </para>
    /// </remarks>
    public event EventHandler<ValueLoggerStatus> StatusChanged
    {
        add => _weakStatusEventManager.Add(value);
        remove => _weakStatusEventManager.Remove(value);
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
    /// stored without calling IsValueCompletedTest.  Events queued here are raised when the base constructor returns.
    /// </summary>
    protected override void OnInitialize(T? value)
    {
        Exception? serilogException = null;
        Exception? internalException = null;
        // ReSharper disable once MethodSupportsCancellation
        Semaphore.Wait();
        try
        {
            AttachedPropertiesStore[QLog.ValueKey] = value;
            AttachedPropertiesStore[QLog.StatusKey] = ValueLoggerStatus.Pending;
            serilogException = QLog.ToSerilog(this);
            var snapshot = new QLogEventArgs(this);
            EnqueueAction(() => QLog.RaiseLoggedEvent(this, snapshot));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            internalException = ex;
        }
        finally
        {
            Semaphore.Release();
            LogInternalError(serilogException);
            LogInternalError(internalException);
        }

        // Register after the initial state is stored: an already-canceled token invokes the callback synchronously.
        // The callback runs inside CancellationTokenSource.Cancel(): event handler exceptions must not escape into it.
        if (_cancellationToken.CanBeCanceled)
            _cancellationRegistration = _cancellationToken.Register(() =>
            {
                try { TrySetCancelled(); }
                catch { /* logging and event handlers should never throw into the canceling code */ }
            });

        // Attached after _cancellationRegistration is assigned, so the continuation never reads it half-written.
        // Events are not raised until the base constructor returns, so a Logged subscriber that completes, cancels
        // or Disposes the logger at once always finds the registration stored.
        _tcs.Task.ContinueWith(t =>
        {
            _ = t.Exception;    // observe a fault, so an un-awaited faulted logger does not raise UnobservedTaskException
            _cancellationRegistration.Unregister();
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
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
        try
        {
            TrySetCancelled();                  // no-op (returns false) if already completed, canceled or faulted
        }
        catch { /* event handler exceptions must not escape Dispose */ }
        _cancellationRegistration.Unregister();    // idempotent; also done by the completion continuation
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
        try
        {
            Exception? serilogException = null;
            Exception? internalException = null;
            (Exception? serilogException, Exception? internalException)? completedExceptions = null;
            // ReSharper disable once MethodSupportsCancellation
            Semaphore.Wait();
            try
            {
                // Checked under the lock: once terminal, no further value can be stored
                if (StatusUnlocked != ValueLoggerStatus.Pending)
                    return false;
                var oldValue = (T?)AttachedPropertiesStore.GetValueOrDefault(QLog.ValueKey);
                var changed = !Equals(value, oldValue);
                AttachedPropertiesStore[QLog.ValueKey] = value;
                if (completed)
                {
                    AttachedPropertiesStore[QLog.StatusKey] = ValueLoggerStatus.RanToCompletion;
                    serilogException = QLog.ToSerilog(this);
                    var snapshot = new QLogEventArgs(this);
                    EnqueueAction(() => QLog.RaiseLoggedEvent(this, snapshot));
                    if (changed)
                        EnqueueAction(() => WeakValueEventManager.Raise(this, value));
                    EnqueueAction(() => _weakStatusEventManager.Raise(this, ValueLoggerStatus.RanToCompletion));
                    _tcs.TrySetResult(value);

                }
                else if (changed)
                {
                    serilogException = QLog.ToSerilog(this);
                    var snapshot = new QLogEventArgs(this);
                    EnqueueAction(() => QLog.RaiseLoggedEvent(this, snapshot));
                    EnqueueAction(() => WeakValueEventManager.Raise(this, value));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (_tcs.Task.IsCompleted || _tcs.Task.IsCanceled || _tcs.Task.IsFaulted)
                    internalException = ex;
                else
                    completedExceptions = CompleteUnlocked(ValueLoggerStatus.Faulted, ex);
            }
            finally
            {
                Semaphore.Release();
                LogInternalError(serilogException);
                LogInternalError(internalException);
                LogInternalError(completedExceptions?.serilogException);
                LogInternalError(completedExceptions?.internalException);
            }

        }
        finally
        {
            // Always dispatch, so queued events are never left waiting for the next change
            DispatchActions();
        }
        return completed;
    }

    /// <summary>
    /// Claim a terminal (non-RanToCompletion) state under the lock and complete the task to match.
    /// </summary>
    private bool TryTerminate(ValueLoggerStatus status, object obj)
    {
        if (obj is not System.Exception && obj is not CancellationToken)
            return false;
        
        try
        {
            (Exception? serilogException, Exception? internalException)? completedExceptions = null;
            // ReSharper disable once MethodSupportsCancellation
            Semaphore.Wait();
            try
            {
                if (StatusUnlocked != ValueLoggerStatus.Pending)
                    return false;
                completedExceptions = CompleteUnlocked(status, obj);
                return true;
            }
            finally
            {
                Semaphore.Release();
                LogInternalError(completedExceptions?.serilogException);
                LogInternalError(completedExceptions?.internalException);
            }
        }
        finally
        {
            DispatchActions();
        }
    }

    /// <summary>
    /// Only call while holding Semaphore, having just claimed <paramref name="status"/>: queue the final events,
    /// write the final state to Serilog, then complete the task - so the log entry is written before anything
    /// awaiting the logger resumes, and the task is completed even if the write throws.
    /// </summary>
    /// <returns>An exception caught while completing: the caller logs it after releasing Semaphore</returns>
    private (Exception? serilogException, Exception? internalException) CompleteUnlocked(ValueLoggerStatus status, object obj)
    {
        if (obj is not System.Exception && obj is not CancellationToken)
            QLog.InternalError(new ArgumentException("obj should be an Exception or CancellationToken"));

        Exception? serilogException = null;
        Exception? internalException = null;
        try
        {
            if (obj is Exception ex)
                Exception = ex;
            AttachedPropertiesStore[QLog.StatusKey] = status;
            var snapshot = new QLogEventArgs(this);
            serilogException = QLog.ToSerilog(this);
            EnqueueAction(() => QLog.RaiseLoggedEvent(this, snapshot));
            EnqueueAction(() => _weakStatusEventManager.Raise(this, status));
            // RunContinuationsAsynchronously: awaiters are queued to the pool, never run inline under the lock
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            internalException = ex;
        }
        finally
        {
            if (obj is Exception ex)
                _tcs.TrySetException(ex);
            else if (obj is CancellationToken ct)
                _tcs.TrySetCanceled(ct);
        }
        return (serilogException, internalException);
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
        => TryTerminate(ValueLoggerStatus.Cancelled, _cancellationToken);

    /// <summary>
    /// Try to fault the logger
    /// </summary>
    /// <param name="exception"></param>
    /// <returns>true if this call faulted the logger</returns>
    // ReSharper disable once MemberCanBeProtected.Global
    public virtual bool TrySetFaulted(Exception exception)
        => TryTerminate(ValueLoggerStatus.Faulted, exception);
    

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
    /// <remarks>
    /// Waits until the logger completes.  To stop waiting without completing the logger, use
    /// <see cref="ShowAsync(CancellationToken)"/>.
    /// </remarks>
    public Task<T?> ShowAsync()
        => ShowAsync(CancellationToken.None);

    /// <summary>
    /// Show a dialog (if attached to UI framework)
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops this call waiting: it throws <see cref="OperationCanceledException"/>, and hides the logger if this call
    /// showed it.  The logger itself stays Pending (to cancel it, use <see cref="TrySetCancelled"/> or Dispose).
    /// </param>
    /// <returns>Completed Value</returns>
    /// <remarks>
    /// Every await uses ConfigureAwait(false): nothing here needs the caller's context, and it keeps a caller that
    /// blocks on the result (e.g. <c>ShowAsync().Wait()</c> on a UI thread) from deadlocking.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled before the
    /// logger completed</exception>
    public async Task<T?> ShowAsync(CancellationToken cancellationToken)
    {
        Exception? serilogException = null;
        bool isPending;
        bool madeVisible;   // true: this call showed the logger, so it must hide it again
        await Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            isPending = StatusUnlocked == ValueLoggerStatus.Pending;
            madeVisible = isPending && !IsVisible;
            if (madeVisible)
            {
                AttachedPropertiesStore[QLog.IsVisibleKey] = IsVisible = true;
                serilogException = QLog.ToSerilog(this);
            }
        }
        finally
        {
            Semaphore.Release();
        }
        DispatchActions();     // ToSerilog only queues the write
        LogInternalError(serilogException);

        if (!isPending)
            return Value;

        Exception? internalException = null;
        var stoppedWaiting = false;   // true: the caller's token ended the wait, not the logger completing
        try
        {
            await WaitCompletedAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Either the logger was canceled (a result, like any other) or the caller's token was
            stoppedWaiting = !_tcs.Task.IsCompleted;
        }
        catch (Exception ex)
        {
            // A fault is reported by Status and Exception: only log an exception that is not the logger's own
            if (madeVisible && Exception != ex)
                internalException = ex;
        }
        finally
        {
            LogInternalError(internalException);
            if (madeVisible)
            {
                serilogException = null;
                // Not canceled with the caller's token: the logger must be hidden even when the caller stopped waiting
                // ReSharper disable once MethodSupportsCancellation
                await Semaphore.WaitAsync().ConfigureAwait(false);
                try
                {
                    AttachedPropertiesStore[QLog.IsVisibleKey] = IsVisible = false;
                    serilogException = QLog.ToSerilog(this);
                }
                finally
                {
                    Semaphore.Release();
                }
                DispatchActions();
                LogInternalError(serilogException);
            }
        }

        if (stoppedWaiting)
            throw new OperationCanceledException(cancellationToken);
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
