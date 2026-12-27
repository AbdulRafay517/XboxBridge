#if DEBUG
using Microsoft.Extensions.DependencyInjection;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App;

// Set XBOXBRIDGE_TEST_ROOT to a folder to try the app without touching the real library or Xbox app.
internal static class TestMode
{
    public static string? Root { get; } =
        Environment.GetEnvironmentVariable("XBOXBRIDGE_TEST_ROOT") is { Length: > 0 } root ? Path.GetFullPath(root) : null;

    public static void AddTestMode(this IServiceCollection services)
    {
        if (Root is null)
        {
            return;
        }

        services
            .AddSingleton(new StateStore(Root))
            .AddSingleton(new LibraryPaths(
                Path.Combine(Root, "XboxApp", "CustomLibraryManagement.manifest"),
                Path.Combine(Root, "XboxApp", "Images"),
                Path.Combine(Root, "Backups")))
            .AddSingleton<IXboxApp, NoXboxApp>();
    }

    private sealed class NoXboxApp : IXboxApp
    {
        public bool IsInstalled => true;

        public bool IsRunning => false;

        public Task<CloseResult> CloseAsync(CancellationToken ct) => Task.FromResult(CloseResult.WasNotRunning);

        public void Open()
        {
        }
    }
}
#endif
