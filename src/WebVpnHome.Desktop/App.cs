using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using WebVpnHome.Desktop.Services;
using WebVpnHome.Desktop.Ui;
using WebVpnHome.Desktop.ViewModels;

namespace WebVpnHome.Desktop;

public sealed class App : Application
{
    private static Action? _activationHandler;
    private static bool _activationPending;

    public static SingleInstanceGuard? SingleInstanceGuard { get; set; }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
    }

    /// <summary>Called from the single-instance pipe server thread when a second launch occurs.</summary>
    public static void RequestActivate()
    {
        var handler = _activationHandler;
        if (handler is not null)
        {
            handler();
        }
        else
        {
            _activationPending = true;
        }
    }

    public static void SetActivationHandler(Action handler)
    {
        _activationHandler = handler;
        if (_activationPending)
        {
            _activationPending = false;
            handler();
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var services = DesktopServices.CreateDefault();
            var vm = new DesktopViewModel(services);
            var window = new MainWindow(vm);
            desktop.MainWindow = window;
            SetActivationHandler(() => Dispatcher.UIThread.Post(() => window.ShowFromTray()));
            window.Show();
            _ = InitializeVmAsync(vm);
            desktop.Exit += (_, _) =>
            {
                _activationHandler = null;
                try
                {
                    var task = Task.Run(async () => await vm.DisposeAsync());
                    task.Wait(3000);
                }
                catch
                {
                    // best effort shutdown cleanup
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task InitializeVmAsync(DesktopViewModel vm)
    {
        try
        {
            await vm.InitializeAsync();
        }
        catch (Exception ex)
        {
            vm.ReportError(ex, "初始化失败");
        }
    }
}
