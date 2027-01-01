using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using P42.Uno.Serilog.QuickLog;

namespace QuickLogUiTests;

public sealed class TestFailedException(string message) : Exception(message);

/// <summary>
/// What a test needs to see and use the dialogs, as a user would.  UI thread only.
/// </summary>
public sealed class TestContext(Window window)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Animation = TimeSpan.FromMilliseconds(350);

    public XamlRoot XamlRoot => window.Content?.XamlRoot ?? throw new InvalidOperationException("The window has no content");

    /// <summary>The options passed to QLogUno.Init: new ones for each test</summary>
    public QLogUnoOptions Options { get; private set; } = new();

    public void Initialize()
    {
        Options = new QLogUnoOptions { SupportEmail = "support@example.com" };
        ApplyOptions();
    }

    /// <summary>Needed after changing Options.IgnoredReports</summary>
    public void ApplyOptions() => QLogUno.Init(window, Options);

    public IReadOnlyList<ContentDialog> Dialogs =>
    [
        .. VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot)
            .Where(popup => popup.Child is not null)
            .SelectMany(popup => Descendants(popup.Child))
            .OfType<ContentDialog>()
    ];

    public ContentDialog Dialog => Dialogs.FirstOrDefault() ?? throw new TestFailedException("no dialog is open");

    private string? Title => Dialogs.FirstOrDefault()?.Title as string;

    public void Check(bool condition, string expectation)
    {
        if (!condition)
            throw new TestFailedException("expected: " + expectation);
    }

    public void CheckEqual<T>(T expected, T actual, string what)
        => Check(Equals(expected, actual), $"{what} is {expected}, got {actual}");

    public static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > end)
                return false;
            await Task.Delay(25);
        }
        return true;
    }

    /// <summary>Wait for the dialog with this title, and until it has finished opening</summary>
    public async Task ExpectDialogAsync(string title)
    {
        await WaitUntilAsync(() => Title == title, Timeout);
        await Task.Delay(Animation);
        CheckEqual(title, Title, "the open dialog");
    }

    public Task ExpectCrashReportAsync() => ExpectDialogAsync(Options.CrashReportTitle);

    /// <summary>Wait for the dialogs to close, and check that no other one opens</summary>
    public async Task ExpectNoDialogAsync()
    {
        await WaitUntilAsync(() => Dialogs.Count == 0, Timeout);
        await Task.Delay(500);
        CheckEqual(null, Title, "the open dialog");
    }

    public void Click(string buttonText)
    {
        var button = Descendants(Dialog).OfType<Button>().FirstOrDefault(b => b.Content as string == buttonText)
                     ?? throw new TestFailedException($"the dialog has no '{buttonText}' button");
        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
    }

    public T Find<T>() where T : DependencyObject
        => Descendants(Dialog).OfType<T>().FirstOrDefault()
           ?? throw new TestFailedException($"the dialog has no {typeof(T).Name}");

    /// <summary>After a failed test: close what it left open, so the next one is not affected</summary>
    public async Task CloseAllDialogsAsync()
    {
        for (var i = 0; i < 20 && Dialogs.Count > 0; i++)
        {
            foreach (var dialog in Dialogs)
                dialog.Hide();
            await Task.Delay(Animation);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject element)
    {
        yield return element;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            foreach (var descendant in Descendants(VisualTreeHelper.GetChild(element, i)))
                yield return descendant;
    }

    /// <summary>The exception, thrown and caught so it has a stack trace</summary>
    public static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}
