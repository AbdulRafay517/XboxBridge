using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Artwork.SteamStore;
using XboxBridge.Core.Games;
using XboxBridge.Core.Sources.Folders;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Core;

public static class CoreServices
{
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);

    public static IServiceCollection AddXboxBridgeCore(this IServiceCollection services) => services
        .AddSingleton(provider => new StateStore(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XboxBridge"),
            log: provider.GetService<ILogger<StateStore>>()))
        // Sources and Artwork may not use Storage, so they get the folders and the key through these.
        .AddSingleton<Func<IReadOnlyList<string>>>(provider =>
            () => provider.GetRequiredService<StateStore>().Current.Folders)
        .AddSingleton<Func<string?>>(provider => () => provider.GetRequiredService<StateStore>().ApiKey)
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
            // SteamGridDB skips the key check for requests without one, so a wrong key would look right.
            DefaultRequestHeaders =
            {
                UserAgent = { new ProductInfoHeaderValue("XboxBridge", typeof(CoreServices).Assembly.GetName().Version!.ToString()) },
            },
        })
        .AddSingleton<IImageDownloader>(provider =>
            new ImageDownloader(provider.GetRequiredService<HttpClient>(), HttpTimeout))
        .AddSingleton(provider => new SteamGridDbProvider(
            provider.GetRequiredService<HttpClient>(),
            provider.GetRequiredService<Func<string?>>(),
            provider.GetRequiredService<TimeProvider>()))
        // The order sets the priority.
        .AddSingleton<IArtProvider>(provider => provider.GetRequiredService<SteamGridDbProvider>())
        .AddSingleton<IArtProvider, SteamStoreProvider>()
        .AddSingleton<CoverStore>()
        .AddSingleton<CoverMaker>()
        .AddSingleton<PictureUpdater>()
        .AddSingleton<ReviewService>()
        .AddSingleton<GameLibraryService>();
}
