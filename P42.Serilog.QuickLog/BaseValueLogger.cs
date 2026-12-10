using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Serilog.Core;

namespace P42.Serilog.QuickLog
{
    public abstract class BaseValueLogger<T> : QLogEventArgs
    {

        #region Properties

        private T? GetStoredValue()
        {
            if (_tcs.Task.Status == TaskStatus.RanToCompletion)
                return _tcs.Task.Result;
            return (T?)AttachedProperties.GetValueOrDefault("QLogBaseValue");
        }
        
        // ReSharper disable once MemberCanBePrivate.Global
        public virtual T? Value
        {
            get
            {
                try
                {
                    _semaphore.Wait();
                    return GetStoredValue();
                }            
                finally
                {
                    _semaphore.Release();
                }
            }            
            // ReSharper disable once PropertyCanBeMadeInitOnly.Global
            set
            {
                try
                {
                    _semaphore.Wait();
                    var storedValue = GetStoredValue();
                    if (AttachedProperties["QLogBaseValueStatus"] is not ValueLoggerStatus storedStatus)
                        storedStatus = ValueLoggerStatus.Pending;
                    AttachedProperties["QLogBaseValueStatus"] = Status;
                    if (!Equals(value,storedValue) || storedStatus != Status)
                    {
                        AttachedProperties["QLogBaseValue"] = value;
                        QLog.Log(this);
                    }
                }
                finally
                {
                    _semaphore.Release();
                }
                _weakEventManager.RaiseEvent(this, value, nameof(Value));
                if (_tcs.Task.Status == TaskStatus.Running && IsValueCompletedTest(value))
                    _tcs.TrySetResult(value);
            }
        }

        // ReSharper disable once MemberCanBePrivate.Global
        public Task<T?> WaitCompletedAsync() => _tcs.Task;

        // ReSharper disable once MemberCanBePrivate.Global
        // ReSharper disable once MemberCanBeProtected.Global
        public ValueLoggerStatus Status
            =>  _tcs.Task.Status switch
                {
                    TaskStatus.Faulted => ValueLoggerStatus.Faulted,
                    TaskStatus.Canceled => ValueLoggerStatus.Cancelled,
                    TaskStatus.RanToCompletion => ValueLoggerStatus.Complete,
                    _ => ValueLoggerStatus.Pending
                };
        
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        public bool IsVisible { get; set; }
        
        #endregion


        #region Events

        private readonly AsyncAwaitBestPractices.WeakEventManager<T?> _weakEventManager = new();

        public event EventHandler<T?> ValueChanged
        {
            add => _weakEventManager.AddEventHandler(value);
            remove => _weakEventManager.RemoveEventHandler(value);
        }
        #endregion
        

        #region Fields
        private CancellationToken CancellationToken { get; }
        private readonly TaskCompletionSource<T?> _tcs;
        //private readonly Lock _lock = new Lock();
        private readonly SemaphoreSlim _semaphore = new(1, 1);
        #endregion

        
        #region IDisposable

        /// <summary>
        /// Releases the semaphore used for mutual exclusion on the Value property.
        /// </summary>
        public void Dispose()
        {
            try { _semaphore.Dispose(); } catch { /* already disposed or error — ignore */ }
            GC.SuppressFinalize(this);
        }

        ~BaseValueLogger()
        {
            // Defensive: ensure semaphore handle is released even if caller forgets.
            // ReSharper disable once RedundantEmptyFinallyBlock
            try { _semaphore.Dispose(); } finally { }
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
            string messageTemplate,
            object?[]?  messageParameters = null,
            T? startingValue = default,
            Dictionary<string, object?>? attachedProperties = null,
            CancellationToken cancellationToken = default,
            string callerClass = "",
            [CallerMemberName] string callerMethod = "",
            [CallerLineNumber] int lineNumber = 0)
            : base(level, null, title, messageTemplate, messageParameters, attachedProperties, callerClass, callerMethod, lineNumber)
        {
            if (startingValue is null) 
                throw new ArgumentNullException(nameof(startingValue));
            
            // ReSharper disable once VirtualMemberCallInConstructor
            AttachedProperties.Add("QLogValue", Value);
         
            CancellationToken = cancellationToken;
            _tcs = new TaskCompletionSource<T?>(CancellationToken);

            // ReSharper disable once VirtualMemberCallInConstructor
            Value = startingValue;
            
        }
        #endregion

        
        #region Methods
        // ReSharper disable once MemberCanBeProtected.Global
        public virtual bool TrySetComplete(T value)
        {
            if (Status != ValueLoggerStatus.Pending)
                return false;
            Value = value;
            return _tcs.TrySetResult(value);
        }
        
        // ReSharper disable once MemberCanBeProtected.Global
        public virtual bool TrySetCancelled()
            => _tcs.TrySetCanceled(CancellationToken);
        
        // ReSharper disable once MemberCanBeProtected.Global
        public virtual bool TrySetFaulted(Exception exception)
            => _tcs.TrySetException(exception);

        protected virtual bool IsValueCompletedTest(T? value)
            => false;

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
        Complete,
    }

}