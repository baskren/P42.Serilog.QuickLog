# P42.Serilog.QuickLog

Two goals:
- Make it easy to log very common events by having event pre-populated with the following information:
  - Caller class (required parameter)
  - Caller method name (automatically generated)
  - Exception Message and Inner Messages, with StackTrace (optional parameter)
  - Message (optional parameter)
  - Caller line number (optional and automatic)

- Fire events just for these quick logged events that can be subscribed to by your code for handling.

## Usage

### MyClass.cs

```cSharp
using P42.Serilog.QuickLog;

namespace MyApp
{
    public class MyClass
    {

        public void MyMethod()
        {
            try
            {
                throw new InvalidTimeZoneException("Bonkers!");
            }
            catch (Exception ex)
            {
                QLog.Error(this, ex);
            }

        }
    }
}
```

### Program.cs

```csharp
using P42.Serilog.QuickLog;
using System;

namespace MyApp // Note: actual namespace depends on the project name.
{
    internal class Program
    {
        static void Main(string[] args)
        {
            QLog.Logged += OnLogged;

            var x = new MyClass();
            x.MyMethod();

        }

        private static void OnLogged(object? sender, QLogEventArgs e)
        {
            Console.WriteLine(e);
        }

    }
}
```


Resulting log message:
```
ERROR: MyApp.MyClass.MyMethod[16] :

EXCEPTION: System.InvalidTimeZoneException Bonkers! :
   at MyApp.MyClass.MyMethod() in C:\Users\ben\Development\SeriLogExtensions\P42.Serilog.QuickLog.Demo\MyClass.cs:line 12
```

## Options

### Serialize exceptions to JSON

Set which log levels will serialize exceptions as JSON (instead of pretty print) by setting `P42.Serilog.QuickLog.QLog.SerializeExceptionsToJson` to the `P42.Serilog.QuickLog.LogLevel`(s) desired.  Example:
```csharp
using P42.Serilog.QuickLog;
...
QLog.SerializeExceptionsToJson = LogLevel.Fatal | LogLevel.Error;
```

### Add Line Number

Sometime iOS and Android release builds don't do the best job capturing line numbers.  This doesn't fix that but at least it allows you to add line numbers. Set `P42.Serilog.QuickLog.AddLineNumber` to the `P42.Serilog.QuickLog.LogLevel`(s) desired.  Example:
```csharp
using P42.Serilog.QuickLog;
...
QLog.AddLineNumber = LogLevel.Fatal | LogLevel.Error;
```

### Silent Logging

To control which `LogLevels` (Verbose, Debug, Information, Warning, Error, Fatal) will **NOT** be passed along to the `QLog.Logged` event.  By default this is `LogLevels.Verbose | LogLevels.Debug`.

### Background writes

Log entries are written to Serilog on a background thread, so a slow sink does not block your code. At shutdown, call `QLog.CloseAndFlush()` **instead of** Serilog's `Log.CloseAndFlush()`, which loses entries that are still queued:
```csharp
using P42.Serilog.QuickLog;
...
QLog.CloseAndFlush();
```

- `QLog.Flush()` waits (5 seconds by default) until everything logged so far is written. Call it when a mobile app is suspended: entries still queued when the OS kills the process are lost.
- `QLog.Fatal(...)` returns only after its entry is written (or after 5 seconds). `QLog.Logged` is raised before that wait.
- If sinks stay slower than logging and 10,000 entries are waiting, new entries are dropped (never `Fatal` ones). `QLog.DroppedEntries` counts them, and Serilog's `SelfLog` reports them.
- `LogContext` properties are preserved, but thread ID enrichers report the background thread.
- Message parameters and attached properties are still captured on the calling thread, so logging large objects still takes time there.
- To write on the calling thread instead (e.g. for `AuditTo` sinks, whose exceptions must reach the caller), set `QLog.BackgroundWrites = false`. It first waits (up to 5 seconds) until nothing is queued, so entries stay in order.

## Dialogs for Uno Platform and WinUI: P42.Uno.Serilog.QuickLog

The `P42.Uno.Serilog.QuickLog` library shows crash reports to the user, and the dialogs for `PermissionLogger` and `ProgressLogger`. Initialize it on the UI thread, early in `OnLaunched`:
```csharp
using P42.Uno.Serilog.QuickLog;
...
QLogUno.Init(MainWindow, new QLogUnoOptions
{
    SupportEmail = "support@example.com",
    AdditionalInformation = e =>
    [
        new CrashReportSection("ACTIVE DOCUMENT", MyDocument.Current?.ToString() ?? "none")
    ]
});
```

### Crash reports

Warning, Error, Fatal and NotImplemented events (see `ReportLevels`) open a dialog that offers to copy or share a report. Events that match any of the `IgnoredReports` are not reported (except `Fatal` ones).

- `AdditionalInformation` adds your application's own sections to the report. It is called when the event is logged, on the thread that logged it, so it must not wait for the UI thread.
- `IgnoredReports` starts with the filters in `EventFilters` (cancellations, dropped connections and two framework issues). Change it at any time, from any thread; changes apply to events logged after them:
  ```csharp
  options.IgnoredReports.Add(e => e.Title == "Service Error");
  options.IgnoredReports.Remove(EventFilters.IsInvokeHandlerInvalidCast);
  ```
- A `Fatal` event is saved, and reported the next time the application starts. It is saved before `AdditionalInformation` is called, then again with what that adds. At most 50 reports are kept: if there are more, the 10 oldest and the 40 newest.
- Unhandled exceptions are logged as `Fatal`, and unobserved task exceptions as `Error`, so both are reported. If your application already passes them to `QLog`, set `CaptureUnhandledExceptions = false` before calling `Init`, or they will be reported twice.
- If several copies of the application (or browser tabs) run at once, each keeps the others' saved reports. A copy that starts shows every saved report, so two may offer the same one.
- `Init` removes `ReportLevels` from `QLog.SilentLevels`. Change `SilentLevels` only while starting, on one thread.
- `Init` can be called again to change the window or the options, but only on the same UI thread.

### Permission and progress

Creating a logger does not show anything: `ShowAsync()` does.
```csharp
var permission = new PermissionLogger("Camera", "May {App} use the camera?", ["MyApp"]);
if (await permission.ShowAsync() == PermissionState.Granted)
    ...

var progress = new ProgressLogger("Download", 0, value => value >= 1, "Downloading {File}", ["data.zip"]);
var shown = progress.ShowAsync();
progress.Value = 0.5;       // from any thread
progress.Value = 1;         // completes the logger, which closes the dialog
await shown;
```

- Progress from 0 to 1 fills the bar. Any other value (e.g. `double.NaN`) shows an indeterminate one.
- The Cancel button only cancels the logger: check its `Status`, or subscribe to `StatusChanged`, to stop the work. Set `CanCancelProgress = false` to remove the button.
- One dialog is shown at a time: permission requests first, then crash reports, then progress.
- Never block the UI thread on `ShowAsync()` (e.g. with `.Wait()`): the dialog could not open. The same applies to any thread that is in a handler of the same logger's events, or of `QLog.Logged` for that logger: its events are raised one at a time, so `ShowAsync()` cannot be seen until the handler returns. Start it there without waiting.
- Properties of objects attached to a logger are read while that logger is locked, so their getters must not wait for the UI thread.

To support another UI framework, subscribe to `QLog.VisibilityChanged`.
