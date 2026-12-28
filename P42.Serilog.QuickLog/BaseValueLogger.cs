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
                StateLock.Enter();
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
                    StateLock.Exit();
                }
                LogInternalError(internalException);
                return default;
            }
            // ReSharper disable once PropertyCanBeMadeInitOnly.Global
            set
            {
                Exception? serilogException = null;
                Exception? internalException = null;
                StateLock.Enter();
                try
                {
                    var storedValue = (T?)AttachedPropertiesStore.GetValueOrDefault(QLog.ValueKey);
                    AttachedPropertiesStore[QLog.ValueKey] = value;
                    // Serilog enumerates AttachedPropertiesStore: must happen under the lock
                    if (!Equals(value, storedValue))
                    {
                        var snapshot = new QLogEventArgs(this);
                        EnqueueAction(() => QLog.RaiseLoggedEvent(this, snapshot));
                        EnqueueAction(() => WeakValueEventManager.Raise(this, value));
                        serilogException = QLog.ToSerilog(this);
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
                    StateLock.Exit();
                }
                
                LogInternalError(serilogException);
                LogInternalError(internalException);
                DispatchActions();
            }
        }

        /// <summary>
        /// Log this instance: the Serilog write (which enumerates AttachedPropertiesStore) is done under StateLock,
        /// the QLog.Logged event is raised after it is released.  Do not call while holding StateLock.
        /// </summary>
        private void LogLocked()
        {
            Exception? serilogException = null;
            Exception? internalException = null;
            StateLock.Enter();
            try
            {
                var snapshot = new QLogEventArgs(this);
                EnqueueAction(() => QLog.RaiseLoggedEvent(this, snapshot));
                serilogException = QLog.ToSerilog(this);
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
                StateLock.Exit();
            }
            
            LogInternalError(serilogException);
            LogInternalError(internalException);

            DispatchActions();
        }

        /// <summary>
        /// QLog.Log(logger): write under StateLock, raise Logged with a snapshot.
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
        /// events, this one is raised by that thread or a thread pool thread, possibly after the setter has returned.  When the logger's CancellationToken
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
            // Events queued until the constructor has finished: the constructor raises them as it returns.
            SuspendActions();

            OnInitialize(value);

            // Raised last: this is the first time code outside the constructor can reach the logger (including
            // events queued by a cancellation callback that ran on another thread while OnInitialize was running).
            ResumeActions();
        }

        protected virtual void OnInitialize(T? value)
        {
            Value = value;
        }
        #endregion

    }
}