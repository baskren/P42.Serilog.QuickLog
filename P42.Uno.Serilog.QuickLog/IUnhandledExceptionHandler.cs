using Microsoft.UI.Xaml;

namespace P42.Uno.Serilog.QuickLog;

public interface IUnhandledExceptionHandler
{
    UnhandledExceptionEventHandler UnhandledExceptionHandler { get; }
}