using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace QuickLogUiTests;

public partial class App : Application
{
    private Window? _window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var results = new TextBlock { Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap };
        _window = new Window { Content = new ScrollViewer { Content = results } };
        _window.Activate();
        _ = new TestRunner(_window, results).RunAsync();
    }
}
