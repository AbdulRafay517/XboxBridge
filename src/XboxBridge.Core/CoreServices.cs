using Microsoft.Extensions.DependencyInjection;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Sources.Folders;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Core;

public static class CoreServices
{
    public static IServiceCollection AddXboxBridgeCore(this IServiceCollection services) => services
        // The chosen folders are saved state, which Sources may not read; whoever owns that state registers the Func.
        .AddSingleton(provider => new FolderGameSource(
            provider.GetRequiredService<Func<IReadOnlyList<string>>>(),
            FolderGameSource.ReadFileProductName))
        .AddSingleton<IGameSource>(provider => provider.GetRequiredService<FolderGameSource>())
        .AddSingleton(LibraryPaths.Default)
        .AddSingleton<IXboxApp, XboxApp>()
        .AddSingleton(TimeProvider.System)
        .AddSingleton<LibraryStore>();
}
