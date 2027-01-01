using System.Threading.Tasks;
using Uno.UI.Hosting;

namespace QuickLogUiTests;

public static class Program
{
    public static async Task Main()
        => await UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseWebAssembly()
            .Build()
            .RunAsync();
}
