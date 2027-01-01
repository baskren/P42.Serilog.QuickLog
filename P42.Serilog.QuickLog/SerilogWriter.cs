using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Serilog;
using Serilog.Debugging;
using Serilog.Events;

namespace P42.Serilog.QuickLog;

/// <summary>
/// Writes entries to Serilog, in order, on one dedicated background thread, so a slow sink does not block the code
/// that logs.
/// </summary>
/// <remarks>
/// Safe to call while holding a logger's StateLock: Write never waits for a sink (unless BackgroundWrites is off), and
/// no sink or other user code runs under this class's own lock.  Never call Flush while holding a StateLock: a sink
/// may be waiting for it.
/// </remarks>
internal static class SerilogWriter
{
    private const int Capacity = 10_000;
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(2);

    private readonly record struct Entry(ILogger Logger, LogEvent Event, ExecutionContext? Context);

    // Everything below is guarded by Monitor (Gate), except the volatile flag and the Interlocked/Volatile counter
    private static readonly object Gate = new();
    private static readonly Queue<Entry> Entries = new();
    private static Thread? _worker;
    private static long _queuedCount;       // entries ever queued
    private static long _writtenCount;      // entries ever written (or failed): all those up to this number are done
    private static long _unreportedDrops;   // dropped since the queue last recovered
    private static long _droppedCount;
    private static volatile bool _isBackground = true;

    internal static long DroppedCount => Interlocked.Read(ref _droppedCount);

    internal static bool IsBackground
    {
        get => _isBackground;
        set
        {
            lock (Gate)
            {
                // Entries are queued until none are waiting: written directly, they would overtake those
                if (!value)
                    WaitUntilEmpty(QLog.DefaultFlushTimeout);
                _isBackground = value;
            }
        }
    }

    /// <summary>
    /// Only call while holding Gate (released while waiting).  Gives up after the timeout, or if called by a sink.
    /// </summary>
    private static void WaitUntilEmpty(TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (_writtenCount < _queuedCount && Thread.CurrentThread != _worker)
        {
            var remaining = timeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero)
                return;
            Monitor.Wait(Gate, remaining);
        }
    }

    /// <summary>
    /// Queue an entry (or write it now, if background writes are off or the platform has no threads).
    /// </summary>
    internal static void Write(ILogger logger, LogEvent logEvent)
    {
        if (!logger.IsEnabled(logEvent.Level))
            return;

        if (!_isBackground || OperatingSystem.IsBrowser())
        {
            logger.Write(logEvent);
            return;
        }

        // Enrichers run on the worker: the context lets them see the caller's AsyncLocals (e.g. LogContext)
        var entry = new Entry(logger, logEvent, ExecutionContext.Capture());
        var isFirstDrop = false;
        bool isBackground;
        lock (Gate)
        {
            isBackground = _isBackground;       // may have been turned off since it was checked above
            if (!isBackground)
            {
                // Written below, not under Gate
            }
            else if (Entries.Count < Capacity || logEvent.Level == LogEventLevel.Fatal)
            {
                EnsureWorker();
                Entries.Enqueue(entry);
                _queuedCount++;
                Monitor.PulseAll(Gate);     // All: flushing threads wait on the same monitor as the worker
                return;
            }
            else
            {
                isFirstDrop = _unreportedDrops++ == 0;
                Interlocked.Increment(ref _droppedCount);
            }
        }
        if (!isBackground)
            logger.Write(logEvent);
        else if (isFirstDrop)
            Report("QLog: background queue is full ({0} entries), dropping new entries", Capacity);
    }

    /// <summary>
    /// Wait until every entry queued before this call is written.
    /// </summary>
    /// <returns>false if it timed out, or was called by a sink (the worker cannot wait for itself)</returns>
    internal static bool Flush(TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        lock (Gate)
        {
            var target = _queuedCount;
            while (_writtenCount < target)
            {
                if (Thread.CurrentThread == _worker)
                    return false;
                if (timeout == Timeout.InfiniteTimeSpan)
                {
                    Monitor.Wait(Gate);
                    continue;
                }
                var remaining = timeout - stopwatch.Elapsed;
                if (remaining <= TimeSpan.Zero)
                    return false;
                Monitor.Wait(Gate, remaining);
            }
            return true;
        }
    }

    /// <summary>
    /// Only call while holding Gate
    /// </summary>
    private static void EnsureWorker()
    {
        if (_worker is not null)
            return;
        var worker = new Thread(Run) { IsBackground = true, Name = "QLog Serilog writer" };
        worker.UnsafeStart();       // do not flow the first caller's ExecutionContext into the worker
        _worker = worker;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush(ExitTimeout);
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Flush(ExitTimeout);
    }

    private static void Run()
    {
        while (true)
        {
            Entry entry;
            lock (Gate)
            {
                while (Entries.Count == 0)
                    Monitor.Wait(Gate);
                entry = Entries.Dequeue();
            }

            try
            {
                if (entry.Context is null)
                    entry.Logger.Write(entry.Event);
                else
                    ExecutionContext.Run(entry.Context, static state =>
                    {
                        var e = (Entry)state!;
                        e.Logger.Write(e.Event);
                    }, entry);
            }
            catch (Exception ex)
            {
                Report("QLog: background write failed: {0}", ex);
            }

            long drops = 0;
            lock (Gate)
            {
                _writtenCount++;
                if (Entries.Count == 0)
                    (drops, _unreportedDrops) = (_unreportedDrops, 0);
                Monitor.PulseAll(Gate);
            }
            if (drops > 0)
                Report("QLog: background queue has recovered, {0} entries were dropped", drops);
        }
        // ReSharper disable once FunctionNeverReturns
    }

    private static void Report(string format, object arg)
    {
        try { SelfLog.WriteLine(format, arg); } catch { /* the app's SelfLog output must not stop the worker or the caller */ }
    }
}
