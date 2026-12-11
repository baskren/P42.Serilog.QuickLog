using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using Serilog.Core;

namespace P42.Serilog.QuickLog
{
    public abstract class BaseValueLogger<T> : QLogEventArgs
    {

        #region Properties


        /// <summary>
        /// The Value property uses the AttachedPropertiesStore["QLogBaseValue"] as its backing store and logs changes
        /// </summary>
        // ReSharper disable once MemberCanBePrivate.Global
        public virtual T? Value
        {
            get
            {
                Semaphore.Wait();
                try
                {
                    return (T?)AttachedPropertiesStore.GetValueOrDefault("QLogBaseValue");
                }
                finally
                {
                    Semaphore.Release();
                }
            }
            // ReSharper disable once PropertyCanBeMadeInitOnly.Global
            set
            {
                Semaphore.Wait();
                try
                {
                    var storedValue = (T?)AttachedPropertiesStore.GetValueOrDefault("QLogBaseValue");
                    AttachedPropertiesStore["QLogBaseValue"] = value;
                    // Serilog enumerates AttachedProperties: must happen under the lock
                    if (!Equals(value, storedValue))
                    {
                        QLog.WriteToSerilog(this);
                        EnqueueEvent(() => QLog.RaiseLogged(this));
                    }
                    EnqueueEvent(() => WeakValueEventManager.RaiseEvent(this, value, nameof(ValueChanged)));
                }
                finally
                {
                    Semaphore.Release();
                }
                DispatchEvents();
            }
        }

        /// <summary>
        /// A snapshot of the attached properties, copied under Semaphore: safe to enumerate while another thread
        /// changes Value or Status.  Do not read while holding Semaphore.
        /// </summary>
        public override IReadOnlyDictionary<string, object?> AttachedProperties
        {
            get
            {
                Semaphore.Wait();
                try
                {
                    return new Dictionary<string, object?>(AttachedPropertiesStore);
                }
                finally
                {
                    Semaphore.Release();
                }
            }
        }

        /// <summary>
        /// Log this instance: the Serilog write (which enumerates AttachedProperties) is done under Semaphore,
        /// the QLog.Logged event is raised after it is released.  Do not call while holding Semaphore.
        /// </summary>
        protected void LogLocked()
        {
            Semaphore.Wait();
            try
            {
                QLog.WriteToSerilog(this);
                EnqueueEvent(() => QLog.RaiseLogged(this));
            }
            finally
            {
                Semaphore.Release();
            }
            DispatchEvents();
        }

        #endregion


        #region Events

        protected readonly AsyncAwaitBestPractices.WeakEventManager<T?> WeakValueEventManager = new();

        /// <summary>
        /// Raised when Value changes.
        /// </summary>
        /// <remarks>
        /// Subscriptions are held weakly.  A lambda that captures variables is kept alive only by its (hidden)
        /// closure object, so it can be garbage collected and silently stop receiving events.  Subscribe with an
        /// instance method of an object you keep alive, or keep a reference to the delegate.
        /// </remarks>
        public event EventHandler<T?> ValueChanged
        {
            add => WeakValueEventManager.AddEventHandler(value);
            remove => WeakValueEventManager.RemoveEventHandler(value);
        }

        /// <summary>
        /// Queue an event to be raised by <see cref="DispatchEvents"/>.  Call while holding Semaphore, so events are
        /// queued in the same order as the state changes they report.
        /// </summary>
        protected void EnqueueEvent(Action raise)
        {
            lock (_pendingEvents)
                _pendingEvents.Enqueue(raise);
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
        protected void DispatchEvents()
        {
            lock (_pendingEvents)
            {
                if (_dispatchingEvents || _dispatchSuspended)
                    return;
                _dispatchingEvents = true;
            }

            ExceptionDispatchInfo? firstException = null;
            while (true)
            {
                Action? raise;
                lock (_pendingEvents)
                {
                    if (!_pendingEvents.TryDequeue(out raise))
                    {
                        _dispatchingEvents = false;
                        break;
                    }
                }
                try
                {
                    raise();
                }
                catch (Exception ex)
                {
                    firstException ??= ExceptionDispatchInfo.Capture(ex);
                }
            }
            firstException?.Throw();
        }

        #endregion


        #region Fields

        // Events waiting to be raised, whether a thread is raising them, and whether the constructor is still
        // running (events are held until it finishes); all guarded by lock (_pendingEvents)
        private readonly Queue<Action> _pendingEvents = new();
        private bool _dispatchingEvents;
        private bool _dispatchSuspended = true;

        //private readonly Lock _lock = new Lock();
        // Not disposed: SemaphoreSlim only allocates an OS handle when AvailableWaitHandle is accessed, which never happens here.
        protected readonly SemaphoreSlim Semaphore = new(1, 1);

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
            OnInitialize(value);

            // Raised last: this is the first time code outside the constructor can reach the logger (including
            // events queued by a cancellation callback that ran on another thread while OnInitialize was running).
            lock (_pendingEvents)
                _dispatchSuspended = false;
            DispatchEvents();
        }

        protected virtual void OnInitialize(T? value)
        {
            Value = value;
        }
        #endregion


    }
}