using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using P42.Serilog.QuickLog;
using P42.Uno.Serilog.QuickLog;
using static QuickLogUiTests.TestContext;

namespace QuickLogUiTests;

public static class CrashReportTests
{
    private static readonly CrashReportSection Section = new("ACTIVE DOCUMENT", "line one\nline two");

    public static IReadOnlyList<(string, Func<TestContext, Task>)> All =>
    [
        ("crash report: content of the document", Content),
#if __WASM__
        ("crash report: Copy", Copy),
#endif
        ("crash report: AdditionalInformation throws", AdditionalInformationThrows),
        ("crash report: AdditionalInformation logs", AdditionalInformationLogs),
        ("crash report: many errors, one dialog", ManyErrors),
#if !__WASM__
        ("crash report: many errors at once, on many threads", ManyThreads),
        ("crash report: AdditionalInformation logs on another thread", AdditionalInformationLogsElsewhere),
        ("crash report: unobserved task exception", UnobservedTaskException),
        ("saved reports: changed by several copies at once", ConcurrentUpdates),
#endif
        ("saved reports: those of another copy are kept", OtherCopy),
        ("saved reports: limited over several sessions", LimitedReports),
        ("filters: defaults ignore", DefaultFilters),
        ("filters: add", AddFilter),
        ("filters: remove a default", RemoveFilter),
#if !__WASM__
        ("filters: changed while other threads log", ChangedWhileLogging),
#endif
        ("filters: one that throws does not hide the event", ThrowingFilter)
    ];

    private static async Task DeclineAsync(TestContext t)
    {
        await t.ExpectCrashReportAsync();
        t.Click(t.Options.CancelButtonText);
        await t.ExpectNoDialogAsync();
    }

    private static async Task Content(TestContext t)
    {
        t.Options.AdditionalInformation = _ => [Section];
        await Task.Run(() => QLog.Error(Thrown(new InvalidOperationException("boom")), "A title", "Hello {Name}", ["World"]));
        await t.ExpectCrashReportAsync();

        var document = LibraryInternals.BuildDocument(t.Options);
        foreach (var text in new[]
                 {
                     "support@example.com", "CURRENT SESSION REPORTS", "Severity: ERROR", "[A title]", "[Hello World]",
                     "System.InvalidOperationException", "boom", nameof(Thrown), "ACTIVE DOCUMENT:", "line two", "END OF DOCUMENT"
                 })
            t.Check(document.Contains(text), $"the document contains '{text}'");
        t.Check(!document.Contains("PREVIOUS SESSION"), "no reports from a previous session");
        await DeclineAsync(t);
        t.CheckEqual(0, LibraryInternals.CurrentReports.Count, "reports left");
    }

#if __WASM__
    private static async Task Copy(TestContext t)
    {
        // Intercepted: does not touch the clipboard, nor need permission to.  Not tested on desktop for that reason.
        global::Uno.Foundation.WebAssemblyRuntime.InvokeJS(
            "navigator.clipboard.writeText = t => { globalThis.copiedText = t; return Promise.resolve(); }; ''");
        t.Options.AdditionalInformation = _ => [Section];
        QLog.Error("copy me");
        await t.ExpectCrashReportAsync();
        t.Click(t.Options.CopyButtonText);
        await t.ExpectNoDialogAsync();
        var copied = global::Uno.Foundation.WebAssemblyRuntime.InvokeJS("globalThis.copiedText || ''");
        t.Check(copied.Contains("copy me") && copied.Contains("ACTIVE DOCUMENT") && copied.Contains("END OF DOCUMENT"),
            "the whole document is copied");
    }
#endif

    private static async Task AdditionalInformationThrows(TestContext t)
    {
        t.Options.AdditionalInformation = _ => throw new InvalidOperationException("delegate broke");
        QLog.Error("an error");
        await t.ExpectCrashReportAsync();
        var document = LibraryInternals.BuildDocument(t.Options);
        t.Check(document.Contains("an error") && document.Contains("FAILED TO GET ADDITIONAL INFORMATION") && document.Contains("delegate broke"),
            "the report includes the delegate's failure");
        await DeclineAsync(t);
    }

    private static async Task AdditionalInformationLogs(TestContext t)
    {
        t.Options.AdditionalInformation = _ =>
        {
            QLog.Error("nested");
            return [Section];
        };
        QLog.Error("an error");
        t.CheckEqual(2, LibraryInternals.CurrentReports.Count, "number of reports");
        await DeclineAsync(t);
    }

    private static async Task ManyErrors(TestContext t)
    {
        for (var i = 0; i < 100; i++)
            QLog.Error("storm");
        t.CheckEqual(50, LibraryInternals.CurrentReports.Count, "number of reports kept");
        await DeclineAsync(t);
    }

#if !__WASM__
    private static async Task ManyThreads(TestContext t)
    {
        t.Options.AdditionalInformation = _ =>
        {
            Thread.Sleep(50);       // so they overlap
            return null;
        };
        var threads = Enumerable.Range(0, 200).Select(_ => new Thread(() => QLog.Error("storm"))).ToList();
        threads.ForEach(thread => thread.Start());
        await Task.Run(() => threads.ForEach(thread => thread.Join()));
        t.CheckEqual(50, LibraryInternals.CurrentReports.Count, "number of reports kept");
        await DeclineAsync(t);
    }

    private static async Task AdditionalInformationLogsElsewhere(TestContext t)
    {
        var calls = 0;
        t.Options.AdditionalInformation = _ =>
        {
            if (Interlocked.Increment(ref calls) < 5)
            {
                var thread = new Thread(() => QLog.Error("nested"));
                thread.Start();
                thread.Join();
            }
            return [Section];
        };
        await Task.Run(() => QLog.Error("an error"));
        t.CheckEqual(1, calls, "number of calls of AdditionalInformation");
        t.CheckEqual(2, LibraryInternals.CurrentReports.Count, "number of reports");
        await DeclineAsync(t);
    }

    private static async Task UnobservedTaskException(TestContext t)
    {
        bool? isPoolThread = null;
        t.Options.AdditionalInformation = _ =>
        {
            isPoolThread = Thread.CurrentThread.IsThreadPoolThread;
            return null;
        };
        AbandonTask();
        await Task.Delay(300);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        await t.ExpectCrashReportAsync();
        t.CheckEqual(true, isPoolThread, "whether it is reported on a pool thread, not the finalizer's");
        await DeclineAsync(t);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]      // so that nothing here keeps the task alive
    private static void AbandonTask() => Task.Run(() => throw new InvalidOperationException("unobserved"));

    private static async Task ConcurrentUpdates(TestContext t)
    {
        // Each update opens and locks the file itself, as another process would
        await Task.WhenAll(Enumerable.Range(0, 4).Select(copy => Task.Run(() =>
        {
            for (var i = 0; i < 10; i++)
                LibraryInternals.UpdateStored([], [$"{copy}-{i}"]);
        })));
        var count = LibraryInternals.StoredReports.Distinct().Count();
        LibraryInternals.StoredReports = [];
        t.CheckEqual(40, count, "number of saved reports");
    }
#endif

    private static async Task DefaultFilters(TestContext t)
    {
        QLog.Error(Thrown(new TaskCanceledException()));
        QLog.Error(Thrown(new HttpRequestException("Connection reset by peer")));
        QLog.Information("not an error");
        await t.ExpectNoDialogAsync();
    }

    private static async Task AddFilter(TestContext t)
    {
        t.Options.IgnoredReports.Add(e => e.Title == "mine");
        QLog.Error("mine", "message");
        await t.ExpectNoDialogAsync();
        QLog.Error("not mine", "message");
        await DeclineAsync(t);
    }

    private static async Task RemoveFilter(TestContext t)
    {
        t.Check(t.Options.IgnoredReports.Remove(EventFilters.IsCancellation), "a default filter can be removed");
        QLog.Error(Thrown(new TaskCanceledException()));
        await DeclineAsync(t);
    }

#if !__WASM__
    private static async Task ChangedWhileLogging(TestContext t)
    {
        t.Options.IgnoredReports.Add(_ => true);        // so an event is only reported if reading the filters fails
        using var stop = new CancellationTokenSource();
        var changing = Task.Run(() =>
        {
            Func<QLogEventArgs, bool> filter = _ => false;
            while (!stop.IsCancellationRequested)
            {
                t.Options.IgnoredReports.Insert(0, filter);
                t.Options.IgnoredReports.Remove(filter);
            }
        });
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 2000; i++)
                QLog.Error("ignored");
        })));
        stop.Cancel();
        await changing;
        t.CheckEqual(5, t.Options.IgnoredReports.Count, "number of filters");
        await t.ExpectNoDialogAsync();

        t.Options.IgnoredReports.Clear();
        QLog.Error("an error");
        await DeclineAsync(t);
    }
#endif

    private static Task LimitedReports(TestContext t)
    {
        for (var session = 1; session <= 60; session++)
            LibraryInternals.UpdateStored([], [$"session {session}"]);
        var reports = LibraryInternals.StoredReports;
        LibraryInternals.StoredReports = [];
        t.CheckEqual(50, reports.Count, "number of saved reports");
        t.CheckEqual("session 1", reports[0], "the oldest report");
        t.CheckEqual("session 60", reports[^1], "the newest report");
        return Task.CompletedTask;
    }

    private static async Task OtherCopy(TestContext t)
    {
        LibraryInternals.UpdateStored([], ["other copy"]);
        try
        {
            QLog.Error("an error");
            await DeclineAsync(t);
            t.CheckEqual("other copy", string.Join(",", LibraryInternals.StoredReports), "the saved reports");
        }
        finally
        {
            LibraryInternals.StoredReports = [];
        }
    }

    private static async Task ThrowingFilter(TestContext t)
    {
        t.Options.IgnoredReports.Add(_ => throw new InvalidOperationException("bad filter"));
        QLog.Error("an error");
        await DeclineAsync(t);
    }
}
