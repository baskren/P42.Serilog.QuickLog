using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace P42.Serilog.QuickLog;

/// <summary>
/// A thread-safe event whose subscribers are held weakly: subscribing does not keep the handler's target alive.
/// </summary>
/// <remarks>
/// Add, Remove and Raise may be called from any thread at the same time.  The subscription list is read and
/// changed only under a lock, but handlers are called after it is released.  So a handler may subscribe or
/// unsubscribe (on this event or any other), or block on another thread that does, without deadlocking.
/// <para>
/// Raise calls the handlers that were subscribed when it took its copy of the list: a handler added during a raise
/// is first called by the next raise, and one removed during a raise may still be called by the raise in progress.
/// </para>
/// <para>
/// Instance-method handlers are held by a weak reference to their target and called through a delegate created
/// for each raise.  A lambda that captures variables is kept alive only by its (hidden) closure object, so it can
/// be garbage collected and silently stop receiving events.  Static-method handlers have no target to collect and
/// are held strongly.
/// </para>
/// </remarks>
internal sealed class WeakEvent<TEventArgs>
{
    /// <summary>
    /// Either <see cref="Strong"/> (a static-method handler) or <see cref="Target"/> and <see cref="Method"/>
    /// (an instance-method handler, held weakly).
    /// </summary>
    private readonly record struct Subscription(
        EventHandler<TEventArgs>? Strong,
        WeakReference<object>? Target,
        MethodInfo? Method);

    private readonly Lock _lock = new();
    private readonly List<Subscription> _subscriptions = [];
    private int _pruneCount = MinPruneCount;    // Add removes dead subscriptions when there are more than this
    private const int MinPruneCount = 16;

    /// <summary>
    /// Subscribe <paramref name="handler"/> (every delegate in its invocation list).  Null is ignored, as with a
    /// field-like event.
    /// </summary>
    public void Add(EventHandler<TEventArgs>? handler)
    {
        if (handler is null)
            return;

        var invocationList = handler.GetInvocationList();
        var subscriptions = new Subscription[invocationList.Length];
        for (var i = 0; i < invocationList.Length; i++)
        {
            var single = (EventHandler<TEventArgs>)invocationList[i];
            // A static method (even one closed over its first argument) has no target that dies with the
            // subscriber: hold it strongly.
            subscriptions[i] = single.Method.IsStatic || single.Target is null
                ? new Subscription(single, null, null)
                : new Subscription(null, new WeakReference<object>(single.Target), single.Method);
        }

        lock (_lock)
        {
            _subscriptions.AddRange(subscriptions);
            // An event that is never raised must not collect dead subscriptions.  Only checked each time the list has
            // doubled, so adding many live ones stays fast.
            if (_subscriptions.Count > _pruneCount)
                RemoveDeadUnlocked();
        }
    }

    /// <summary>
    /// Unsubscribe <paramref name="handler"/>: as with a field-like event, removes the most recently added matching
    /// subscription of each delegate in its invocation list.  Null, or a handler that is not subscribed, is ignored.
    /// </summary>
    public void Remove(EventHandler<TEventArgs>? handler)
    {
        if (handler is null)
            return;

        var invocationList = handler.GetInvocationList();
        lock (_lock)
        {
            for (var i = invocationList.Length - 1; i >= 0; i--)
            {
                var single = (EventHandler<TEventArgs>)invocationList[i];
                for (var j = _subscriptions.Count - 1; j >= 0; j--)
                {
                    if (!Matches(_subscriptions[j], single))
                        continue;
                    _subscriptions.RemoveAt(j);
                    break;
                }
            }

            RemoveDeadUnlocked();
        }
    }

    /// <summary>
    /// Call every live subscriber, in subscription order, without holding the lock.
    /// </summary>
    /// <remarks>
    /// Every handler is called even if one throws.  Afterward, a single exception is rethrown (with its original
    /// stack trace); several are thrown together in an <see cref="AggregateException"/>.
    /// </remarks>
    public void Raise(object? sender, TEventArgs args)
    {
        EventHandler<TEventArgs>[] handlers;
        lock (_lock)
        {
            if (_subscriptions.Count == 0)
                return;

            // Build the delegates under the lock: each holds its target strongly, so none can be collected between
            // here and its call.  No user code runs here.
            var live = new List<EventHandler<TEventArgs>>(_subscriptions.Count);
            var anyDead = false;
            foreach (var subscription in _subscriptions)
            {
                if (subscription.Strong is { } strong)
                    live.Add(strong);
                else if (subscription.Target!.TryGetTarget(out var target))
                    live.Add((EventHandler<TEventArgs>)Delegate.CreateDelegate(
                        typeof(EventHandler<TEventArgs>), target, subscription.Method!));
                else
                    anyDead = true;
            }

            if (anyDead)
                RemoveDeadUnlocked();
            handlers = [.. live];
        }

        List<Exception>? exceptions = null;
        foreach (var handler in handlers)
        {
            try
            {
                handler(sender, args);
            }
            catch (Exception ex)
            {
                (exceptions ??= []).Add(ex);
            }
        }

        if (exceptions is null)
            return;
        if (exceptions.Count == 1)
            ExceptionDispatchInfo.Throw(exceptions[0]);
        throw new AggregateException(exceptions);
    }

    /// <summary>
    /// Only call while holding the lock.
    /// </summary>
    private void RemoveDeadUnlocked()
    {
        _subscriptions.RemoveAll(s => s.Target is { } weak && !weak.TryGetTarget(out _));
        _pruneCount = Math.Max(MinPruneCount, _subscriptions.Count * 2);
    }

    private static bool Matches(Subscription subscription, EventHandler<TEventArgs> handler)
    {
        if (subscription.Strong is { } strong)
            return strong == handler;   // delegate equality: same method, same (closed-over) target
        return subscription.Method == handler.Method
               && subscription.Target!.TryGetTarget(out var target)
               && ReferenceEquals(target, handler.Target);
    }
}
