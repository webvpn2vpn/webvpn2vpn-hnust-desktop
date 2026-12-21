using Avalonia;
using WebVpnHome.Desktop.Services;

namespace WebVpnHome.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!SingleInstanceGuard.TryBecomePrimary("Main", App.RequestActivate, out var guard))
        {
            SingleInstanceGuard.SignalExisting("Main");
            return 0;
        }

        App.SingleInstanceGuard = guard;
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            guard?.Dispose();
            App.SingleInstanceGuard = null;
        }

        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
    }
}
