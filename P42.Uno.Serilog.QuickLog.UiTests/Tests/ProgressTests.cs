using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using P42.Serilog.QuickLog;

namespace QuickLogUiTests;

public static class ProgressTests
{
    public static IReadOnlyList<(string, Func<TestContext, Task>)> All =>
    [
        ("progress: bar follows the value", FollowsValue),
        ("progress: completion closes the dialog", Completes),
        ("progress: Cancel", Cancel),
        ("progress: CanCancelProgress = false", NotCancelable),
        ("progress: gives way to permission requests and crash reports", GivesWay),
        ("progress: completed before or while opening", CompletedWhileOpening)
    ];

    // Values from 2 do not complete it: they show an indeterminate bar
    private static ProgressLogger Create() => new("Progress", 0, value => value is >= 1 and < 2, "Downloading {File}", ["a.zip"]);

    private static async Task CompleteAsync(TestContext t, ProgressLogger progress, Task<double> shown)
    {
        await Task.Run(() => progress.Value = 1);
        t.CheckEqual(1.0, await shown, "the result");
        await t.ExpectNoDialogAsync();
    }

    private static async Task FollowsValue(TestContext t)
    {
        var progress = Create();
        var shown = progress.ShowAsync();
        await t.ExpectDialogAsync("Progress");
        var bar = t.Find<ProgressBar>();

        await Task.Run(() =>
        {
            for (var i = 0; i <= 40; i++)
                progress.Value = i / 100.0;
        });
        await Task.Delay(200);
        t.Check(!bar.IsIndeterminate && Math.Abs(bar.Value - 0.4) < 1e-6, $"the bar shows 0.4, got {bar.Value}");

        progress.Value = 5;
        await Task.Delay(100);
        t.Check(bar.IsIndeterminate, "the bar is indeterminate for 5");

        progress.Value = 0.5;
        await Task.Delay(100);
        t.Check(!bar.IsIndeterminate, "the bar is determinate again for 0.5");
        await CompleteAsync(t, progress, shown);
    }

    private static async Task Completes(TestContext t)
    {
        var progress = Create();
        var shown = progress.ShowAsync();
        await t.ExpectDialogAsync("Progress");
        await CompleteAsync(t, progress, shown);
    }

    private static async Task Cancel(TestContext t)
    {
        var progress = Create();
        var shown = progress.ShowAsync();
        await t.ExpectDialogAsync("Progress");
        t.Click(t.Options.CancelButtonText);
        await shown;
        t.CheckEqual(ValueLoggerStatus.Cancelled, progress.Status, "the logger's status");
        await t.ExpectNoDialogAsync();
    }

    private static async Task NotCancelable(TestContext t)
    {
        t.Options.CanCancelProgress = false;
        var progress = Create();
        var shown = progress.ShowAsync();
        await t.ExpectDialogAsync("Progress");
        t.Dialog.Hide();        // like the Escape key
        await Task.Delay(400);
        await t.ExpectDialogAsync("Progress");
        t.CheckEqual(ValueLoggerStatus.Pending, progress.Status, "the logger's status");
        await CompleteAsync(t, progress, shown);
    }

    private static async Task GivesWay(TestContext t)
    {
        var progress = Create();
        var shown = progress.ShowAsync();
        progress.Value = 0.5;
        await t.ExpectDialogAsync("Progress");

        var permission = new PermissionLogger("Permission", "May I?").ShowAsync();
        await t.ExpectDialogAsync("Permission");
        t.Click(t.Options.AllowButtonText);
        t.CheckEqual(PermissionState.Granted, await permission, "the answer");
        await t.ExpectDialogAsync("Progress");

        QLog.Error("an error");
        await t.ExpectCrashReportAsync();
        t.Click(t.Options.CancelButtonText);
        await t.ExpectDialogAsync("Progress");

        t.CheckEqual(ValueLoggerStatus.Pending, progress.Status, "the logger's status");
        t.CheckEqual(0.5, t.Find<ProgressBar>().Value, "the bar's value");
        await CompleteAsync(t, progress, shown);
    }

    private static async Task CompletedWhileOpening(TestContext t)
    {
        for (var delay = 0; delay <= 105; delay += 15)
        {
            var progress = Create();
            var shown = progress.ShowAsync();
            if (delay > 0)
                await Task.Delay(delay);
            progress.Value = 1;
            await shown;
        }
        await t.ExpectNoDialogAsync();
    }
}
