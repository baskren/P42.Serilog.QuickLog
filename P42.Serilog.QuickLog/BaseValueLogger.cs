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
        /// The Value property uses the AttachedProperties["QLogBaseValue"] as its backing store and logs changes
        /// </summary>
        // ReSharper disable once MemberCanBePrivate.Global
        public virtual T? Value
        {
            get
            {
                try
                {
                    Semaphore.Wait();
                    return (T?)AttachedProperties.GetValueOrDefault("QLogBaseValue");;
                }
                finally
                {
                    Semaphore.Release();
                }
            }
            // ReSharper disable once PropertyCanBeMadeInitOnly.Global
            set
            {
                try
                {
                    Semaphore.Wait();
                    var storedValue = (T?)AttachedProperties.GetValueOrDefault("QLogBaseValue");;
                    AttachedProperties["QLogBaseValue"] = value;
                    if (!Equals(value, storedValue))
                        QLog.Log(this);
                }
                finally
                {
                    Semaphore.Release();
                }

                WeakValueEventManager.RaiseEvent(this, value, nameof(ValueChanged));
            }
        }

        #endregion


        #region Events

        protected readonly AsyncAwaitBestPractices.WeakEventManager<T?> WeakValueEventManager = new();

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
            string messageTemplate,
            object?[]? messageParameters = null,
            T? value = default,
            Dictionary<string, object?>? attachedProperties = null,
            string callerClass = "",
            [CallerMemberName] string callerMethod = "",
            [CallerLineNumber] int lineNumber = 0)
            : base(level, null, title, messageTemplate, messageParameters, attachedProperties, callerClass,
                callerMethod, lineNumber)
        {
            if (value is null)
                throw new ArgumentNullException(nameof(value));
            
            OnInitialize(value);
        }

        protected virtual void OnInitialize(T? value)
        {
            Value = value;
        }
        #endregion


    }
}