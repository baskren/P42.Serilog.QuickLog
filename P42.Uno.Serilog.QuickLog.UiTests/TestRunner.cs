using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;

namespace QuickLogUiTests;

/// <summary>
/// Runs every test, then starts the application again to test what it reports about its previous session.
/// </summary>
/// <remarks>
/// Results go to the console and the window.  On desktop the exit code is the number of failed tests.
/// </remarks>
public sealed class TestRunner(Window window, TextBlock results)
{
    private const string RelaunchedArgument = "--relaunched";
    private const string ResultsKey = "ResultsBeforeReload";

    private readonly TestContext _context = new(window);
    private int _passed;
    private int _failed;
    private bool _isRelaunched;

    public async Task RunAsync()
    {
        try
        {
            await TestContext.WaitUntilAsync(() => window.Content?.XamlRoot is not null, TimeSpan.FromSeconds(10));
            _isRelaunched = TryResume();
            if (_isRelaunched)
                await RunTestsAsync(RelaunchTests.AfterRelaunch);
            else
            {
                LibraryInternals.StoredReports = [];        // left by an interrupted run
                _context.Initialize();
                await RunTestsAsync([.. CrashReportTests.All, .. PermissionTests.All, .. ProgressTests.All, .. RelaunchTests.BeforeRelaunch]);
                if (await RelaunchAsync())
                    return;     // the page is reloading
            }
        }
        catch (Exception ex)
        {
            _failed++;
            Write("FAIL  test runner: " + ex);
        }

        // On desktop, the first session waits for the second one and writes the total
        if (!_isRelaunched || OperatingSystem.IsBrowser())
            Write($"DONE  {_passed} passed, {_failed} failed");
        if (!OperatingSystem.IsBrowser())
            Environment.Exit(_failed);
    }

    private async Task RunTestsAsync(IEnumerable<(string Name, Func<TestContext, Task> Run)> tests)
    {
        foreach (var (name, run) in tests)
        {
            try
            {
                _context.Initialize();
                await run(_context);
                _passed++;
                Write("PASS  " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Write($"FAIL  {name}: {(ex is TestFailedException ? ex.Message : ex)}");
                await _context.CloseAllDialogsAsync();
            }
        }
    }

    private void Write(string line)
    {
        Console.WriteLine(line);
        results.Text += line + "\n";
    }


    #region Relaunch

    /// <returns>true if this is the second session</returns>
    private bool TryResume()
    {
        if (!OperatingSystem.IsBrowser())
            return Environment.GetCommandLineArgs().Contains(RelaunchedArgument);

        var settings = ApplicationData.Current.LocalSettings.Values;
        if (settings[ResultsKey] is not string state)
            return false;
        settings.Remove(ResultsKey);
        var parts = state.Split('|', 3);
        (_passed, _failed, results.Text) = (int.Parse(parts[0]), int.Parse(parts[1]), parts[2]);
        return true;
    }

    /// <returns>true if this session is ending</returns>
    private async Task<bool> RelaunchAsync()
    {
#if __WASM__
        ApplicationData.Current.LocalSettings.Values[ResultsKey] = $"{_passed}|{_failed}|{results.Text}";
        global::Uno.Foundation.WebAssemblyRuntime.InvokeJS("location.reload()");
        await Task.CompletedTask;
        return true;
#else
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")       // started as: dotnet <name>.dll
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add(RelaunchedArgument);

        Write("----  relaunching");
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw new TimeoutException("The relaunched application did not exit");
        }
        // It writes its own results to the console
        _failed += process.ExitCode;
        _passed += Math.Max(0, RelaunchTests.AfterRelaunch.Count - process.ExitCode);
        return false;
#endif
    }

    #endregion
}
