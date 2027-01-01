using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using P42.Serilog.QuickLog;

namespace QuickLogUiTests;

public static class PermissionTests
{
    public static IReadOnlyList<(string, Func<TestContext, Task>)> All =>
    [
        ("permission: not shown until ShowAsync", NotShownWhenCreated),
        ("permission: Allow", t => AnswerAsync(t, t.Options.AllowButtonText, PermissionState.Granted)),
        ("permission: Deny", t => AnswerAsync(t, t.Options.DenyButtonText, PermissionState.Denied)),
        ("permission: dismissed", Dismissed),
        ("permission: answered by code closes the dialog", AnsweredByCode),
        ("permission: canceled wait closes the dialog", CanceledWait),
        ("permission: two requests, one at a time", TwoRequests),
        ("permission: waits for the application's own dialog", WaitsForOwnDialog),
#if !__WASM__
        ("permission: an attached object's getter logs an error", GetterLogs)
#endif
    ];

    private static PermissionLogger Create(string title) => new(title, "May I use {What}?", ["the camera"]);

    private static async Task NotShownWhenCreated(TestContext t)
    {
        using var permission = Create("Not shown");
        await t.ExpectNoDialogAsync();
    }

    private static async Task AnswerAsync(TestContext t, string button, PermissionState expected)
    {
        var shown = Create("Permission").ShowAsync();
        await t.ExpectDialogAsync("Permission");
        t.Click(button);
        t.CheckEqual(expected, await shown, "the answer");
        await t.ExpectNoDialogAsync();
    }

    private static async Task Dismissed(TestContext t)
    {
        var shown = Create("Permission").ShowAsync();
        await t.ExpectDialogAsync("Permission");
        t.Dialog.Hide();        // like the Escape key
        t.CheckEqual(PermissionState.Cancelled, await shown, "the answer");
        await t.ExpectNoDialogAsync();
    }

    private static async Task AnsweredByCode(TestContext t)
    {
        var permission = Create("Permission");
        var shown = permission.ShowAsync();
        await t.ExpectDialogAsync("Permission");
        await Task.Run(() => permission.Value = PermissionState.Granted);
        t.CheckEqual(PermissionState.Granted, await shown, "the answer");
        await t.ExpectNoDialogAsync();
    }

    private static async Task CanceledWait(TestContext t)
    {
        using var source = new CancellationTokenSource();
        using var permission = Create("Permission");
        var shown = permission.ShowAsync(source.Token);
        await t.ExpectDialogAsync("Permission");
        source.Cancel();
        await t.ExpectNoDialogAsync();
        t.Check(shown.IsCanceled, "ShowAsync is canceled");
        t.CheckEqual(ValueLoggerStatus.Pending, permission.Status, "the logger's status");
    }

    private static async Task TwoRequests(TestContext t)
    {
        var first = Create("First").ShowAsync();
        var second = Create("Second").ShowAsync();
        await t.ExpectDialogAsync("First");
        t.CheckEqual(1, t.Dialogs.Count, "number of dialogs");
        t.Click(t.Options.AllowButtonText);
        await t.ExpectDialogAsync("Second");
        t.Click(t.Options.DenyButtonText);
        t.CheckEqual(PermissionState.Granted, await first, "the first answer");
        t.CheckEqual(PermissionState.Denied, await second, "the second answer");
        await t.ExpectNoDialogAsync();
    }

    private static async Task WaitsForOwnDialog(TestContext t)
    {
        var own = new ContentDialog { XamlRoot = t.XamlRoot, Title = "Own", CloseButtonText = "Close" };
        var ownShown = own.ShowAsync().AsTask();
        await t.ExpectDialogAsync("Own");

        var shown = Create("Permission").ShowAsync();
        await Task.Delay(700);
        t.Check(t.Dialogs.Count == 1 && t.Dialogs.Single() == own, "only the application's own dialog is open");

        own.Hide();
        await ownShown;
        await t.ExpectDialogAsync("Permission");
        t.Click(t.Options.AllowButtonText);
        t.CheckEqual(PermissionState.Granted, await shown, "the answer");
        await t.ExpectNoDialogAsync();
    }

#if !__WASM__
    private sealed class Attached
    {
        public Action? OnRead;

        public string Name
        {
            get
            {
                Interlocked.Exchange(ref OnRead, null)?.Invoke();
                return "name";
            }
        }
    }

    /// <summary>
    /// The getter runs while its logger is locked.  The library must not wait for that logger while it holds a lock
    /// that logging an error needs: both threads would wait forever.
    /// </summary>
    private static async Task GetterLogs(TestContext t)
    {
        var serilog = global::Serilog.Log.Logger;
        global::Serilog.Log.Logger = new global::Serilog.LoggerConfiguration().CreateLogger();     // or getters are not read
        try
        {
            var attached = new Attached();
            var permission = new PermissionLogger("Permission", "May I?", null, new Dictionary<string, object?> { ["Attached"] = attached });
            var shown = permission.ShowAsync();
            await t.ExpectDialogAsync("Permission");

            bool? hasLogged = null;
            attached.OnRead = () =>
            {
                new Thread(() => QLog.Error("makes the UI thread check the logger")).Start();
                Thread.Sleep(300);
                // On another thread, with a timeout, so that a deadlock fails this test instead of hanging it
                var logging = new Thread(() => QLog.Error("logged by a getter")) { IsBackground = true };
                logging.Start();
                hasLogged = logging.Join(3000);
            };
            await Task.Run(() => permission.Value = PermissionState.Granted);

            t.CheckEqual(true, hasLogged, "whether the getter could log");
            t.CheckEqual(PermissionState.Granted, await shown, "the answer");
            await t.ExpectCrashReportAsync();
            t.CheckEqual(2, LibraryInternals.CurrentReports.Count, "number of reports");
            t.Click(t.Options.CancelButtonText);
            await t.ExpectNoDialogAsync();
        }
        finally
        {
            global::Serilog.Log.Logger = serilog;
        }
    }
#endif
}
