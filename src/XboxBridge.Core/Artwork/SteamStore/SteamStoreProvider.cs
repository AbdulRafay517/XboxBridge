using System.Text.Json;
using System.Text.Json.Serialization;
using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Artwork.SteamStore;

public class SteamStoreProvider(HttpClient http, TimeProvider? time = null) : IArtProvider
{
    private const string Search = "https://store.steampowered.com/api/storesearch/";
    private const string Items = "https://api.steampowered.com/IStoreBrowseService/GetItems/v1";
    private const string Assets = "https://shared.akamai.steamstatic.com/store_item_assets/";

    public ArtSource Source => ArtSource.Steam;

    public async Task<IReadOnlyList<GameMatch>> SearchAsync(string text, CancellationToken ct)
    {
        SearchReply? reply = await GetAsync<SearchReply>(
            $"{Search}?term={Uri.EscapeDataString(text)}&l=english&cc=US", ct);
        return (reply?.Items ?? [])
            .Where(item => item is { Id: > 0, Name.Length: > 0 })
            .Select(item => new GameMatch(ArtSource.Steam, item!.Id, item.Name!, null))
            .ToArray();
    }

    // The reply names no sizes, so these are the sizes Steam asks publishers to upload.
    public async Task<IReadOnlyList<CoverOption>> CoversAsync(long gameId, CancellationToken ct)
    {
        StoreAssets? assets = await AssetsAsync(gameId, ct);
        return Option(assets, assets?.LibraryCapsule, assets?.LibraryCapsule2x, 600, 900);
    }

    public async Task<IReadOnlyList<CoverOption>> WideArtAsync(long gameId, CancellationToken ct)
    {
        StoreAssets? assets = await AssetsAsync(gameId, ct);
        return Option(assets, assets?.LibraryHero, assets?.LibraryHero2x, 1920, 620);
    }

    public Task<IReadOnlyList<CoverOption>> LogosAsync(long gameId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CoverOption>>([]);

    private static IReadOnlyList<CoverOption> Option(
        StoreAssets? assets, string? small, string? large, int width, int height)
    {
        if (assets?.AssetUrlFormat is not { } format || (large ?? small) is not { } file)
        {
            return [];
        }

        Uri url = Address(format, file);
        int scale = large is null ? 1 : 2;
        return [new CoverOption(url, small is null ? url : Address(format, small), width * scale, height * scale)];
    }

    // Appended to a fixed root, so nothing in the reply can point the download at another host.
    private static Uri Address(string format, string file) =>
        new(Assets + format.Replace("${FILENAME}", file, StringComparison.Ordinal));

    private async Task<StoreAssets?> AssetsAsync(long gameId, CancellationToken ct)
    {
        string input = JsonSerializer.Serialize(new
        {
            ids = new[] { new { appid = gameId } },
            context = new { language = "english", country_code = "US" },
            data_request = new { include_assets = true },
        });
        ItemsReply? reply = await GetAsync<ItemsReply>($"{Items}?input_json={Uri.EscapeDataString(input)}", ct);
        return reply?.Response?.StoreItems is [{ } item, ..] ? item.Assets : null;
    }

    private async Task<T?> GetAsync<T>(string url, CancellationToken ct)
        where T : class
    {
        using HttpResponseMessage response = await ArtReply.SendAsync(
            http, () => new HttpRequestMessage(HttpMethod.Get, url), time ?? TimeProvider.System, ct);
        return await ArtReply.ReadAsync<T>(response, ct);
    }

    private sealed record SearchReply(SearchItem?[]? Items);

    private sealed record SearchItem(long Id, string? Name);

    private sealed record ItemsReply(ItemsResponse? Response);

    private sealed record ItemsResponse(StoreItem?[]? StoreItems);

    private sealed record StoreItem(StoreAssets? Assets);

    // The naming policy would not put the underscore before "2x".
    private sealed record StoreAssets(
        string? AssetUrlFormat,
        string? LibraryCapsule,
        [property: JsonPropertyName("library_capsule_2x")] string? LibraryCapsule2x,
        string? LibraryHero,
        [property: JsonPropertyName("library_hero_2x")] string? LibraryHero2x);
}
