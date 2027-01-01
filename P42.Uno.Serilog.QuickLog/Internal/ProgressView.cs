using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using P42.Serilog.QuickLog;

namespace P42.Uno.Serilog.QuickLog.Internal;

/// <summary>
/// A progress bar that follows a ProgressLogger.  The logger holds it weakly: keep a reference while it is shown.
/// </summary>
internal sealed class ProgressView
{
    private readonly ProgressLogger _logger;
    private readonly DispatcherQueue _dispatcher;
    private int _isUpdateQueued;

    public ProgressBar Bar { get; } = new() { Minimum = 0, Maximum = 1 };

    public ProgressView(ProgressLogger logger, DispatcherQueue dispatcher)
    {
        _logger = logger;
        _dispatcher = dispatcher;
        _logger.ValueChanged += OnValueChanged;
        Update();
    }

    public void Detach() => _logger.ValueChanged -= OnValueChanged;

    private void OnValueChanged(object? sender, double value)
    {
        // Any thread.  At most one update is queued, and it shows the latest value: a fast loop cannot flood the UI thread.
        if (Interlocked.Exchange(ref _isUpdateQueued, 1) == 0 && !_dispatcher.TryEnqueue(Update))
            Volatile.Write(ref _isUpdateQueued, 0);
    }

    private void Update()
    {
        Interlocked.Exchange(ref _isUpdateQueued, 0);     // before reading Value, so a later change queues again
        var value = _logger.Value;
        var isFraction = value is >= 0 and <= 1;          // false for NaN
        Bar.IsIndeterminate = !isFraction;
        if (isFraction)
            Bar.Value = value;
    }
}
