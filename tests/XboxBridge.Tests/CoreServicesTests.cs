using Microsoft.Extensions.DependencyInjection;
using XboxBridge.Core;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Artwork.SteamStore;

namespace XboxBridge.Tests;

[TestClass]
public sealed class CoreServicesTests
{
    // Only builds the services: their constructors must not read or write files.
    [TestMethod]
    public void EveryService_CanBeBuilt()
    {
        ServiceCollection services = new();
        services.AddXboxBridgeCore();
        Type[] ours = services.Select(service => service.ServiceType).Distinct().ToArray();
        services.AddLogging();
        using ServiceProvider provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        foreach (Type type in ours)
        {
            Assert.IsNotNull(provider.GetRequiredService(type), type.Name);
        }

        CollectionAssert.AreEqual(
            new[] { typeof(SteamGridDbProvider), typeof(SteamStoreProvider) },
            provider.GetServices<IArtProvider>().Select(art => art.GetType()).ToArray());
    }

    // Without one, SteamGridDB skips the key check and accepts any key.
    [TestMethod]
    public void HttpClient_SaysItIsXboxBridge()
    {
        using ServiceProvider provider = new ServiceCollection().AddXboxBridgeCore().BuildServiceProvider();

        string agent = provider.GetRequiredService<HttpClient>().DefaultRequestHeaders.UserAgent.ToString();

        Assert.AreEqual($"XboxBridge/{typeof(CoreServices).Assembly.GetName().Version}", agent);
    }
}
