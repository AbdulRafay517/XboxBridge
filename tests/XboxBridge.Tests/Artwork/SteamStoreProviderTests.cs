using System.Net;
using System.Text.Json;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamStore;

namespace XboxBridge.Tests.Artwork;

[TestClass]
public sealed class SteamStoreProviderTests
{
    // Trimmed from real GetItems replies.
    private const string WatchDogs =
        """{"response":{"store_items":[{"id":243470,"success":1,"appid":243470,"assets":{"asset_url_format":"steam/apps/243470/${FILENAME}?t=1739177057","header":"header.jpg","library_capsule":"portrait.png"}}]}}""";

    private const string MostWanted =
        """{"response":{"store_items":[{"id":1262560,"success":1,"appid":1262560,"assets":{"asset_url_format":"steam/apps/1262560/${FILENAME}?t=1777484382","library_capsule":"library_600x900.jpg","library_capsule_2x":"library_600x900_2x.jpg","library_hero":"library_hero.jpg","library_hero_2x":"library_hero_2x.jpg"}}]}}""";

    private const string Root = "https://shared.akamai.steamstatic.com/store_item_assets/";

    private static (SteamStoreProvider Provider, FakeHttp Http) Create(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        FakeHttp http = new(_ => FakeHttp.Json(body, status));
        return (new SteamStoreProvider(new HttpClient(http)), http);
    }

    [TestMethod]
    public async Task Search_ReadsIdsAndNames()
    {
        (SteamStoreProvider provider, FakeHttp http) = Create(
            """{"total":1,"items":[{"type":"app","id":1262560,"name":"Need for Speed™ Most Wanted"}]}""");

        IReadOnlyList<GameMatch> found = await provider.SearchAsync("need for speed & more", CancellationToken.None);

        Uri url = http.Requests.Single().RequestUri!;
        Assert.AreEqual("https://store.steampowered.com/api/storesearch/", url.GetLeftPart(UriPartial.Path));
        Assert.AreEqual("?term=need for speed %26 more&l=english&cc=US", url.Query.Replace("%20", " "));
        Assert.IsNull(http.Requests[0].Headers.Authorization);
        Assert.AreEqual(new GameMatch(ArtSource.Steam, 1262560, "Need for Speed™ Most Wanted", null), found.Single());
    }

    [TestMethod]
    [DataRow("<html>")]
    [DataRow("")]
    [DataRow("null")]
    [DataRow("[]")]
    [DataRow("""{"items":{}}""")]
    [DataRow("""{"items":[null,{"id":"x","name":1}]}""")]
    [DataRow("""{"items":[null,{"id":3}]}""")]
    public async Task UnexpectedReply_GivesEmpty(string body)
    {
        (SteamStoreProvider provider, _) = Create(body);

        Assert.IsEmpty(await provider.SearchAsync("Portal", CancellationToken.None));
        Assert.IsEmpty(await provider.CoversAsync(5, CancellationToken.None));
    }

    [TestMethod]
    public async Task NetworkFailure_Propagates()
    {
        (SteamStoreProvider provider, _) = Create("", HttpStatusCode.ServiceUnavailable);

        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => provider.SearchAsync("Portal", CancellationToken.None));
    }

    [TestMethod]
    public async Task Art_UsesTheFileNamesInTheReply()
    {
        (SteamStoreProvider provider, FakeHttp http) = Create(WatchDogs);

        CoverOption cover = (await provider.CoversAsync(243470, CancellationToken.None)).Single();

        Uri url = http.Requests.Single().RequestUri!;
        Assert.AreEqual(
            "https://api.steampowered.com/IStoreBrowseService/GetItems/v1", url.GetLeftPart(UriPartial.Path));
        using JsonDocument input = JsonDocument.Parse(Uri.UnescapeDataString(url.Query["?input_json=".Length..]));
        Assert.AreEqual(243470, input.RootElement.GetProperty("ids")[0].GetProperty("appid").GetInt64());
        Assert.AreEqual("US", input.RootElement.GetProperty("context").GetProperty("country_code").GetString());
        Assert.IsTrue(input.RootElement.GetProperty("data_request").GetProperty("include_assets").GetBoolean());
        Assert.AreEqual(Root + "steam/apps/243470/portrait.png?t=1739177057", cover.Url.AbsoluteUri);
        Assert.AreEqual(cover.Url, cover.Thumbnail);
        Assert.IsEmpty(await provider.WideArtAsync(243470, CancellationToken.None));
    }

    [TestMethod]
    public async Task Art_PrefersTheLargeFiles()
    {
        (SteamStoreProvider provider, _) = Create(MostWanted);

        CoverOption cover = (await provider.CoversAsync(1262560, CancellationToken.None)).Single();
        CoverOption wide = (await provider.WideArtAsync(1262560, CancellationToken.None)).Single();

        Assert.AreEqual(Root + "steam/apps/1262560/library_600x900_2x.jpg?t=1777484382", cover.Url.AbsoluteUri);
        Assert.AreEqual(Root + "steam/apps/1262560/library_600x900.jpg?t=1777484382", cover.Thumbnail.AbsoluteUri);
        Assert.AreEqual(Root + "steam/apps/1262560/library_hero_2x.jpg?t=1777484382", wide.Url.AbsoluteUri);
        Assert.AreEqual(Root + "steam/apps/1262560/library_hero.jpg?t=1777484382", wide.Thumbnail.AbsoluteUri);
        Assert.IsEmpty(await provider.LogosAsync(1262560, CancellationToken.None));
    }
}
