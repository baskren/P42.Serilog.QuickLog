using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Serilog.Core;

namespace P42.Serilog.QuickLog
{
    public abstract class BaseValueLogger<T> : QLogEventArgs
    {

        #region Properties


        /// <summary>
        /// The Value property uses the AttachedPropertiesStore[QLog.ValueKey] as its backing store and logs changes
        /// </summary>
        // ReSharper disable once MemberCanBePrivate.Global
        public virtual T? Value
        {
            get
            {
                Exception? internalException = null;
                Semaphore.Wait();
                try
                {
                    return (T?)AttachedPropertiesStore.GetValueOrDefault(QLog.ValueKey);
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
                }
                LogInternalError(internalException);
                return default;
            }
            // ReSharper disable once PropertyCanBeMadeInitOnly.Global
            set
            {
                Exception? serilogException = null;
                Exception? internalException = null;
                Semaphore.Wait();
                try
                {
                    var storedValue = (T?)AttachedPropertiesStore.GetValueOrDefault(QLog.ValueKey);
                    AttachedPropertiesStore[QLog.ValueKey] = value;
                    // Serilog enumerates AttachedPropertiesStore: must happen under the lock
                    if (!Equals(value, storedValue))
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
                    internalException = ex;
                }
                finally
                {
                    Semaphore.Release();
                }
                
                LogInternalError(serilogException);
                LogInternalError(internalException);
                DispatchActions();
            }
        }

        /// <summary>
        /// Log this instance: the Serilog write (which enumerates AttachedPropertiesStore) is done under Semaphore,
        /// the QLog.Logged event is raised after it is released.  Do not call while holding Semaphore.
        /// </summary>
        private void LogLocked()
        {
            Exception? serilogException = null;
            Exception? internalException = null;
            Semaphore.Wait();
            try
            {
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
            }
            
            LogInternalError(serilogException);
            LogInternalError(internalException);

            DispatchActions();
        }

        /// <summary>
        /// QLog.Log(logger): write under Semaphore, raise Logged with a snapshot.
        /// </summary>
        internal override void Log()
            => LogLocked();


        #endregion


        #region Events

        private protected readonly WeakEvent<T?> WeakValueEventManager = new();

        /// <summary>
        /// Raised when Value changes.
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
        public event EventHandler<T?> ValueChanged
        {
            add => WeakValueEventManager.Add(value);
            remove => WeakValueEventManager.Remove(value);
        }



        #endregion


        #region Fields

        // Events waiting to be raised, whether a thread is raising them, and whether the constructor is still
        // running (events are held until it finishes); all guarded by lock (_pendingEvents)
        private readonly Queue<Action> _pendingActions = new();
        private bool _dispatchingActions;
        private bool _dispatchSuspended;


        #endregion


        #region Constructor

        // ReSharper disable once MemberCanBeProtected.Global
#pragma warning disable CA1068
        [MessageTemplateFormatMethod("messageTemplate")]
        protected BaseValueLogger(
#pragma warning restore CA1068
            LogLevel level,
            string title,
            T? value,
            string messageTemplate,
            object?[]? messageParameters = null,
            Dictionary<string, object?>? attachedProperties = null,
            string callerClass = "",
            [CallerMemberName] string callerMethod = "",
            [CallerLineNumber] int lineNumber = 0)
            : base(level, null, title, messageTemplate, messageParameters, attachedProperties, callerClass,
                callerMethod, lineNumber)
        {
            _dispatchSuspended = true;
            
            OnInitialize(value);

            // Raised last: this is the first time code outside the constructor can reach the logger (including
            // events queued by a cancellation callback that ran on another thread while OnInitialize was running).
            lock (_pendingActions)
                _dispatchSuspended = false;
            
            DispatchActions();
        }

        protected virtual void OnInitialize(T? value)
        {
            Value = value;
        }
        #endregion

        /// <summary>
        /// Queue an event to be raised by <see cref="DispatchActions"/>.  Call while holding Semaphore, so events are
        /// queued in the same order as the state changes they report.
        /// </summary>
        protected void EnqueueAction(Action raise)
        {
            lock (_pendingActions)
                _pendingActions.Enqueue(raise);
        }

        /// <summary>
        /// Raise queued events, in order, without holding any lock.  Call after releasing Semaphore.
        /// </summary>
        /// <remarks>
        /// Only one thread raises a logger's events at a time: if another thread (or a handler further up this
        /// thread's stack) is already dispatching, this returns at once and that dispatcher raises the new events
        /// after the ones before them.  So handlers never see events out of order, nor run reentrantly, and a
        /// handler may block on another thread that changes the logger without deadlocking.  The cost: under
        /// contention, an event may be raised on a different thread, after the setter that caused it has returned.
        /// If handlers throw, every queued event is still raised; the first exception is then rethrown.
        /// Until the constructor has finished, events are only queued: the constructor raises them as it returns.
        /// </remarks>
        protected void DispatchActions()
        {
            lock (_pendingActions)
            {
                if (_dispatchingActions || _dispatchSuspended)
                    return;
                _dispatchingActions = true;
            }

            while (true)
            {
                Action? raise;
                lock (_pendingActions)
                {
                    if (!_pendingActions.TryDequeue(out raise))
                    {
                        _dispatchingActions = false;
                        break;
                    }
                }
                try
                {
                    raise();
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    LogInternalError(ex);
                }
            }
        }

    }
}