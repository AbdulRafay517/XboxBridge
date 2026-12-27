using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Serilog;
using Serilog.Formatting.Compact;
using XboxBridge.App.Shared;

namespace XboxBridge.App;

internal static class Program
{
    private const int KeptLogFiles = 7;
    private static readonly TimeSpan RedirectTimeout = TimeSpan.FromSeconds(10);

    public static string LogFolder { get; private set; } = "";

    [STAThread]
    private static void Main()
    {
        // The installer and uninstaller look for this name (AppMutex) before replacing files.
        using var running = new Mutex(false, "XboxBridge.Running");
        string instanceKey = "XboxBridge";
        string dataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XboxBridge");
#if DEBUG
        if (TestMode.Root is { } testRoot)
        {
            instanceKey = "XboxBridge-test";
            dataFolder = testRoot;
        }
#endif
        LogFolder = Path.Combine(dataFolder, "logs");
        // The file is only created by the first message, so a second launch does not touch it.
        Log.Logger = new LoggerConfiguration()
            .WriteTo.File(
                new CompactJsonFormatter(),
                Path.Combine(LogFolder, "xboxbridge-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: KeptLogFiles)
            .CreateLogger();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Fatal("XboxBridge stopped unexpectedly: {Error}", LogExtensions.Details((Exception)e.ExceptionObject));
            Log.CloseAndFlush();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Log.Error("Unobserved task exception: {Error}", LogExtensions.Details(e.Exception));

        WinRT.ComWrappersSupport.InitializeComWrappers();
        AppInstance first = AppInstance.FindOrRegisterForKey(instanceKey);
        if (first.IsCurrent)
        {
            Run(first);
        }
        else
        {
            RedirectTo(first);
        }

        Log.CloseAndFlush();
    }

    private static void Run(AppInstance instance)
    {
        Log.Information("XboxBridge started");
        App? app = null;
        instance.Activated += (_, _) => app?.BringToFront();
        Application.Start(_ =>
        {
            app = new App();
            SynchronizationContext.SetSynchronizationContext(
                new ReportingSynchronizationContext(DispatcherQueue.GetForCurrentThread(), app.TryReport));
        });
    }

    private static void RedirectTo(AppInstance first)
    {
        // Windows only lets the first instance come forward if this one, which the user just started, allows it.
        AllowSetForegroundWindow(first.ProcessId);
        AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        // Off the UI thread, because waiting for it here would block its completion.
        Task redirect = Task.Run(() => first.RedirectActivationToAsync(activation).AsTask());
        if (!redirect.Wait(RedirectTimeout))
        {
            Log.Warning("The running XboxBridge did not respond");
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
