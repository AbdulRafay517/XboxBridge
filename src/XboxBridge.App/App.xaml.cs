using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using XboxBridge.App.Shell;
using XboxBridge.Core;

namespace XboxBridge.App;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        UnhandledException += (_, e) => e.Handled = TryReport(e.Exception);
        InitializeComponent();
    }

    public static IServiceProvider Services { get; } = BuildServices();

    // Called from another thread when the user starts XboxBridge again.
    public void BringToFront() => _window?.BringToFront();

    // Without a window there is nothing to keep running, so a failed start ends the app.
    public bool TryReport(Exception exception)
    {
        Log.Error(exception, "Unhandled exception");
        _window?.ShowMessage(
            InfoBarSeverity.Error,
            "Something went wrong, and the last action may not have finished. If it keeps happening, restart XboxBridge.");
        return _window is not null;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = Services.GetRequiredService<MainWindow>();
        _window.Activate();
    }

    private static ServiceProvider BuildServices()
    {
        IServiceCollection services = new ServiceCollection()
            .AddLogging(logging => logging.AddSerilog())
            .AddXboxBridgeCore()
            .AddSingleton<MainWindow>();
#if DEBUG
        services.AddTestMode();
#endif
        return services.BuildServiceProvider();
    }
}
