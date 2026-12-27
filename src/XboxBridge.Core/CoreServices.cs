using Microsoft.Extensions.DependencyInjection;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Artwork.SteamStore;
using XboxBridge.Core.Sources.Folders;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Core;

public static class CoreServices
{
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);

    public static IServiceCollection AddXboxBridgeCore(this IServiceCollection services) => services
        // The chosen folders are saved state, which Sources may not read; whoever owns that state registers the Func.
        .AddSingleton(provider => new FolderGameSource(
            provider.GetRequiredService<Func<IReadOnlyList<string>>>(),
            FolderGameSource.ReadFileProductName))
        .AddSingleton<IGameSource>(provider => provider.GetRequiredService<FolderGameSource>())
        .AddSingleton(LibraryPaths.Default)
        .AddSingleton<IXboxApp, XboxApp>()
        .AddSingleton(TimeProvider.System)
        .AddSingleton<LibraryStore>()
        .AddSingleton(_ => new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = HttpTimeout,
        })
        .AddSingleton<IImageDownloader>(provider =>
            new ImageDownloader(provider.GetRequiredService<HttpClient>(), HttpTimeout))
        // The key is saved state too: whoever owns it registers the Func.
        .AddSingleton(provider => new SteamGridDbProvider(
            provider.GetRequiredService<HttpClient>(),
            provider.GetRequiredService<Func<string?>>()))
        // The order sets the priority.
        .AddSingleton<IArtProvider>(provider => provider.GetRequiredService<SteamGridDbProvider>())
        .AddSingleton<IArtProvider, SteamStoreProvider>();
}
