using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
                bool changed;
                Semaphore.Wait();
                try
                {
                    var storedValue = (T?)AttachedPropertiesStore.GetValueOrDefault("QLogBaseValue");
                    AttachedPropertiesStore["QLogBaseValue"] = value;
                    changed = !Equals(value, storedValue);
                    // Serilog enumerates AttachedProperties: must happen under the lock
                    if (changed)
                        QLog.WriteToSerilog(this);
                }
                finally
                {
                    Semaphore.Release();
                }

                // Subscribers run outside the lock (SemaphoreSlim is not reentrant: a handler reading Value would deadlock)
                if (changed)
                    QLog.RaiseLogged(this);
                WeakValueEventManager.RaiseEvent(this, value, nameof(ValueChanged));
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
            }
            finally
            {
                Semaphore.Release();
            }
            QLog.RaiseLogged(this);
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

        #endregion


        #region Fields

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
        }

        protected virtual void OnInitialize(T? value)
        {
            Value = value;
        }
        #endregion


    }
}