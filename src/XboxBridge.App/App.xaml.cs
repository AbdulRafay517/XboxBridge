using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Serilog;
using XboxBridge.App.Features.AddGames;
using XboxBridge.App.Features.FirstRun;
using XboxBridge.App.Features.GameForm;
using XboxBridge.App.Features.MyGames;
using XboxBridge.App.Features.Settings;
using XboxBridge.App.Shared;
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
        Log.Error("Unhandled exception: {Error}", LogExtensions.Details(exception));
        _window?.Show(new Notice(NoticeKind.Error, ProblemMessages.Unknown));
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
            .AddSingleton<MainWindow>()
            // Looks up the window only when there is something to say, because the window itself needs these services.
            .AddSingleton<Notify>(provider => notice => provider.GetRequiredService<MainWindow>().Show(notice))
            .AddSingleton<LibraryWork>()
            .AddSingleton<ImageLoader>()
            .AddSingleton<FolderList>()
            .AddSingleton<XboxAppState>()
            .AddTransient<SteamGridDbKey>()
            .AddSingleton<AddGamesViewModel>()
            .AddSingleton<MyGamesViewModel>()
            .AddSingleton<SettingsViewModel>()
            .AddSingleton<FirstRunViewModel>()
            .AddTransient<ArtFinder>()
            .AddTransient<GameFormViewModel>();
#if DEBUG
        services.AddTestMode();
#endif
        return services.BuildServiceProvider();
    }
}
