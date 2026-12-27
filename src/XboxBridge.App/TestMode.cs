#if DEBUG
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App;

// Set XBOXBRIDGE_TEST_ROOT to a folder to try the app without touching the real library or Xbox app.
internal static class TestMode
{
    public static string? Root { get; } =
        Environment.GetEnvironmentVariable("XBOXBRIDGE_TEST_ROOT") is { Length: > 0 } root ? Path.GetFullPath(root) : null;

    // Set XBOXBRIDGE_TEST_NO_XBOX_APP as well, to anything, to start without the Xbox app. Creating the folder XboxApp
    // in the test root installs it.
    private static readonly bool IsXboxAppMissing =
        Environment.GetEnvironmentVariable("XBOXBRIDGE_TEST_NO_XBOX_APP") is { Length: > 0 };

    public static void AddTestMode(this IServiceCollection services)
    {
        if (Root is null)
        {
            return;
        }

        services
            .AddSingleton(provider => new StateStore(Root, log: provider.GetService<ILogger<StateStore>>()))
            .AddSingleton(new LibraryPaths(
                Path.Combine(Root, "XboxApp", "CustomLibraryManagement.manifest"),
                Path.Combine(Root, "XboxApp", "Images"),
                Path.Combine(Root, "Backups")))
            .AddSingleton<IXboxApp, NoXboxApp>();
    }

    private sealed class NoXboxApp : IXboxApp
    {
        public bool IsInstalled => !IsXboxAppMissing || Directory.Exists(Path.Combine(Root!, "XboxApp"));

        public bool IsRunning => false;

        public Task<CloseResult> CloseAsync(CancellationToken ct) => Task.FromResult(CloseResult.WasNotRunning);

        public void Open()
        {
        }
    }
}
#endif
