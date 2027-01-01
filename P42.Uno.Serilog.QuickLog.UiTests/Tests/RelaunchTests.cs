using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using P42.Serilog.QuickLog;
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
        ("fatal: saved with the waiting reports, not shown", FatalIsSaved)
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
