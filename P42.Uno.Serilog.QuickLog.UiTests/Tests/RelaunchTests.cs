using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using P42.Serilog.QuickLog;
using P42.Uno.Serilog.QuickLog;
using static QuickLogUiTests.TestContext;

namespace QuickLogUiTests;

/// <summary>
/// A Fatal event is saved by one session, and reported by the next
/// </summary>
public static class RelaunchTests
{
    /// <summary>Run last: after a Fatal event, crash reports are not shown until the next session</summary>
    public static IReadOnlyList<(string, Func<TestContext, Task>)> BeforeRelaunch =>
    [
        ("fatal: saved with the waiting reports, not shown", FatalIsSaved),
#if !__WASM__
        ("fatal: saved without waiting for AdditionalInformation", FatalDoesNotWaitForApplication),
        ("fatal: saved without waiting for a slow Serilog sink", FatalDoesNotWaitForSink),
#endif
        ("fatal: many, the oldest and newest are kept", ManyFatals)
    ];

    public static IReadOnlyList<(string, Func<TestContext, Task>)> AfterRelaunch =>
    [
        ("fatal: reported after relaunch", FatalIsReported)
    ];

    private static async Task FatalIsSaved(TestContext t)
    {
        QLog.Error("before fatal");
        QLog.Fatal(Thrown(new InvalidOperationException("fatal boom")), "dying");
        t.CheckEqual(2, LibraryInternals.StoredReports.Count, "number of saved reports");
        await t.ExpectNoDialogAsync();
    }

    private static Task ManyFatals(TestContext t)
    {
        for (var i = 1; i <= 100; i++)
            QLog.Fatal($"fatal number {i}.");
        foreach (var (reports, what) in new[] { (LibraryInternals.CurrentReports, "in memory"), (LibraryInternals.StoredReports, "saved") })
        {
            t.CheckEqual(50, reports.Count, "number of reports " + what);
            t.Check(reports[0].Contains("before fatal"), "the oldest report is kept " + what);
            t.Check(reports[^1].Contains("fatal number 100."), "the newest report is kept " + what);
        }
        return Task.CompletedTask;
    }

#if !__WASM__
    private static bool IsStored(string text) => LibraryInternals.StoredReports.Any(report => report.Contains(text));

    private static async Task FatalDoesNotWaitForApplication(TestContext t)
    {
        using var release = new ManualResetEventSlim();
        t.Options.AdditionalInformation = _ =>
        {
            release.Wait();
            return [new CrashReportSection("SLOW SECTION", "slow content")];
        };
        var logging = Task.Run(() => QLog.Fatal("slow application"));
        var isSaved = await WaitUntilAsync(() => IsStored("slow application"), TimeSpan.FromSeconds(2));
        release.Set();
        await logging;
        t.Check(isSaved, "the report is saved while AdditionalInformation runs");
        t.CheckEqual(1, LibraryInternals.StoredReports.Count(r => r.Contains("slow application") && r.Contains("slow content")),
            "number of reports saved with the additional information");
        t.CheckEqual(1, LibraryInternals.StoredReports.Count(r => r.Contains("slow application")), "number of reports saved");
    }

    private sealed class BlockedSink(ManualResetEventSlim release) : global::Serilog.Core.ILogEventSink
    {
        public void Emit(global::Serilog.Events.LogEvent logEvent) => release.Wait();
    }

    private static async Task FatalDoesNotWaitForSink(TestContext t)
    {
        using var release = new ManualResetEventSlim();
        var serilog = global::Serilog.Log.Logger;
        global::Serilog.Log.Logger = new global::Serilog.LoggerConfiguration().WriteTo.Sink(new BlockedSink(release)).CreateLogger();
        try
        {
            var logging = Task.Run(() => QLog.Fatal("slow sink"));
            var isSaved = await WaitUntilAsync(() => IsStored("slow sink"), TimeSpan.FromSeconds(2));
            var hasReturned = logging.IsCompleted;
            release.Set();
            await logging;
            t.Check(isSaved, "the report is saved while the sink is busy");
            t.Check(!hasReturned, "QLog.Fatal still waits for the sink");
        }
        finally
        {
            global::Serilog.Log.Logger = serilog;
        }
    }
#endif

    private static async Task FatalIsReported(TestContext t)
    {
        await t.ExpectCrashReportAsync();
        var document = LibraryInternals.BuildDocument(t.Options);
        t.Check(document.Contains("PREVIOUS SESSION REPORTS") && document.Contains("before fatal") && document.Contains("fatal boom"),
            "the document contains the reports of the previous session");
        t.Check(!document.Contains("CURRENT SESSION REPORTS"), "no reports from this session");
        t.Click(t.Options.CancelButtonText);
        await t.ExpectNoDialogAsync();
        t.CheckEqual(0, LibraryInternals.StoredReports.Count, "number of saved reports");
    }
}
