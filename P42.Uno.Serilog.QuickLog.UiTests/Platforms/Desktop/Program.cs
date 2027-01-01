using System;
using Uno.UI.Hosting;

namespace QuickLogUiTests;

public static class Program
{
    [STAThread]
    public static void Main()
        => UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseX11()
            .UseLinuxFrameBuffer()
            .UseMacOS()
            .UseWin32()
            .Build()
            .Run();
}
