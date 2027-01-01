# Unresolved issues (2027-01-01)

State of branch `Uno.QuickLog` at commit `05bb967`, after the concurrency and memory leak reviews. Line numbers refer to that commit.

"Measured" means reproduced in a test application; "by reading" means found in the code only.

## Memory

### 1. A slow event handler lets a logger's queue grow without limit
- **Where:** `P42.Serilog.QuickLog/QLogEventArgs.cs:323` (`EnqueueAction`)
- **Problem:** events wait in an unbounded queue while a handler runs. It drains only as fast as the handlers run.
- **Measured:** 4 threads setting 100,000 values on one `ProgressLogger`, with a `ValueChanged` handler that takes 1 ms, left about 200,000 events waiting (71 MB).
- **Not affected:** the library's own progress bar, whose handler only schedules an update.
- **Possible fix:** drop waiting `ValueChanged` events when a newer value arrives. **Needs a decision:** handlers would miss intermediate values.

### 2. A failed share keeps the report in memory
- **Where:** `P42.Uno.Serilog.QuickLog/Internal/ReportSharing.cs:56`
- **Problem:** if the share sheet fails to open, or never asks for the data, the `DataRequested` handler stays attached and keeps the report text. By reading.
- **Possible fix:** detach it in the `catch`, and detach the previous handler before attaching a new one.

### 3. The last unhandled exception is never released
- **Where:** `P42.Uno.Serilog.QuickLog/QLogUno.cs:18` (`_lastUnhandled`)
- **Problem:** it keeps one exception, and everything it references, for the life of the application. By reading.
- **Possible fix:** hold it with a weak reference.

### 4. Abandoned loggers: `ShowAsync(token)` is not documented
- **Where:** `P42.Serilog.QuickLog/BaseValueStateLogger.cs:24` (the "Lifetime" remarks) and `:434`
- **Problem:** a logger left pending stays in memory as long as its cancellation token. The remarks only mention the constructor's token, but the one passed to `ShowAsync` does the same. Measured.
- **Possible fix:** extend the remarks. Calling `Dispose` on the logger avoids it.

## Concurrency

### 5. With `BackgroundWrites = false`, a slow sink delays saving a Fatal report
- **Where:** `QLogEventArgs.Log()`
- **Problem:** Serilog is written to on the calling thread before `Logged` is raised, and raising `Logged` is what saves the report. By reading.

### 6. Limits that applications must work around (documented in the README)
- `ShowAsync().Wait()` inside a handler for the same logger hangs. Measured.
- A getter of an object attached to a logger must not wait for the UI thread: the UI thread may be waiting for that logger (`DialogPresenter.cs:247`).
- `QLog.SilentLevels` must only be changed during startup, on one thread: `|=` and `&=` on several threads can undo each other.
- If two copies of an application start after a crash, both may offer the same saved report.

## Other

### 7. Connection failures in unobserved tasks are reported
- **Where:** `P42.Uno.Serilog.QuickLog/EventFilters.cs:24` (`IsConnectionFailure`)
- **Problem:** unobserved task exceptions arrive as an `AggregateException`, and the filter does not look at the exceptions inside it. So dropped connections that it should ignore open a crash report. This matters more now that `CaptureUnhandledExceptions` is on by default. By reading.

### 8. Missing XML comments
- **Where:** `P42.Uno.Serilog.QuickLog/IUnhandledExceptionHandler.cs`
- **Problem:** compiler warning CS1591 on the interface and its property. Nothing in the solution uses the interface.

## Not tested

- **Windows:** never built. Its dialogs, sharing and file locking behave differently, so build and test it before a release.
- **iOS and Android:** built, never run.
- **Sharing:** the Share button has never been pressed on any platform. The Copy button is only tested in the browser.
- **Memory:** dialogs were only measured on macOS desktop.
- **By reading only:** `Init` throwing when called again on another UI thread, the atomic `_lastUnhandled` check, and the separate lock for saving reports.
- **Core library:** it has no test project. Entry order after turning `BackgroundWrites` off, the removal of dead event subscribers, and `VisibilityChanged` were only checked with throwaway applications.

## When ConnectionCalc adopts this library

Set `CaptureUnhandledExceptions = false`: it already calls `QLog.Fatal` from its own handlers, so each crash would be reported twice.
