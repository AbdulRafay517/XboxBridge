using System.Net;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;

namespace XboxBridge.Tests.Artwork;

[TestClass]
public sealed class SteamGridDbProviderTests
{
    private const string Key = "test-key-123";
    private const string Empty = """{"success":true,"data":[]}""";
    private const string OneImage =
        """{"success":true,"data":[{"id":1,"url":"https://cdn2.steamgriddb.com/grid/a.png","thumb":"https://cdn2.steamgriddb.com/thumb/a.png","width":600,"height":900}]}""";

    private static (SteamGridDbProvider Provider, FakeHttp Http) Create(
        Func<HttpRequestMessage, HttpResponseMessage> reply, string? key = Key)
    {
        FakeHttp http = new(reply);
        return (new SteamGridDbProvider(new HttpClient(http), () => key), http);
    }

    [TestMethod]
    public async Task Search_SendsEscapedTermWithBearerKey_AndReadsTheYear()
    {
        (SteamGridDbProvider provider, FakeHttp http) = Create(_ => FakeHttp.Json(
            """{"success":true,"data":[{"id":7,"name":"No Date"},{"id":8,"name":"Dated","release_date":1131580800}]}"""));

        IReadOnlyList<GameMatch> found = await provider.SearchAsync("Half/Life #2?", CancellationToken.None);

        HttpRequestMessage request = http.Requests.Single();
        Assert.AreEqual(HttpMethod.Get, request.Method);
        Assert.AreEqual("www.steamgriddb.com", request.RequestUri!.Host);
        Assert.AreEqual("/api/v2/search/autocomplete/Half%2FLife%20%232%3F", request.RequestUri.AbsolutePath);
        Assert.AreEqual("Bearer", request.Headers.Authorization!.Scheme);
        Assert.AreEqual(Key, request.Headers.Authorization.Parameter);
        CollectionAssert.AreEqual(
            new[]
            {
                new GameMatch(ArtSource.SteamGridDb, 7, "No Date", null),
                new GameMatch(ArtSource.SteamGridDb, 8, "Dated", 2005),
            },
            found.ToArray());
    }

    [TestMethod]
    public async Task Covers_AsksForSquares()
    {
        (SteamGridDbProvider provider, FakeHttp http) = Create(_ => FakeHttp.Json(OneImage));

        CoverOption cover = (await provider.CoversAsync(5, CancellationToken.None)).Single();

        Uri url = http.Requests.Single().RequestUri!;
        Assert.AreEqual("/api/v2/grids/game/5", url.AbsolutePath);
        Assert.AreEqual(
            "?dimensions=1024x1024,512x512&types=static&nsfw=false&mimes=image/png,image/jpeg",
            Uri.UnescapeDataString(url.Query));
        Assert.AreEqual(
            new CoverOption(
                new Uri("https://cdn2.steamgriddb.com/grid/a.png"),
                new Uri("https://cdn2.steamgriddb.com/thumb/a.png"),
                600,
                900),
            cover);
    }

    [TestMethod]
    public async Task Covers_WithNoSquare_AsksForPortraits()
    {
        (SteamGridDbProvider provider, FakeHttp http) = Create(request =>
            FakeHttp.Json(request.RequestUri!.Query.Contains("600x900") ? OneImage : Empty));

        Assert.HasCount(1, await provider.CoversAsync(5, CancellationToken.None));

        Assert.HasCount(2, http.Requests);
        Assert.AreEqual(
            "?dimensions=600x900&types=static&nsfw=false&mimes=image/png,image/jpeg",
            Uri.UnescapeDataString(http.Requests[1].RequestUri!.Query));
    }

    [TestMethod]
    public async Task Art_SkipsAddressesThatAreNotHttps()
    {
        (SteamGridDbProvider provider, _) = Create(_ => FakeHttp.Json(
            """{"success":true,"data":[null,{"url":"/relative.png"},{"url":"http://example.com/a.png"},{"url":"https://example.com/b.png","thumb":"/relative.png"}]}"""));

        CoverOption cover = (await provider.WideArtAsync(5, CancellationToken.None)).Single();

        Assert.AreEqual(new Uri("https://example.com/b.png"), cover.Url);
        Assert.AreEqual(cover.Url, cover.Thumbnail);
    }

    [TestMethod]
    public async Task Art_WithoutSizes_IsKept()
    {
        (SteamGridDbProvider provider, _) = Create(_ => FakeHttp.Json(
            """{"success":true,"data":[{"url":"https://example.com/a.png","width":null,"height":null}]}"""));

        CoverOption cover = (await provider.WideArtAsync(5, CancellationToken.None)).Single();

        Assert.AreEqual((0, 0), (cover.Width, cover.Height));
    }

    [TestMethod]
    public async Task WideArtAndLogos_UseTheirOwnPathsAndTheSameFilters()
    {
        (SteamGridDbProvider provider, FakeHttp http) = Create(_ => FakeHttp.Json(OneImage));

        await provider.WideArtAsync(5, CancellationToken.None);
        await provider.LogosAsync(5, CancellationToken.None);

        Assert.AreEqual("/api/v2/heroes/game/5", http.Requests[0].RequestUri!.AbsolutePath);
        Assert.AreEqual(
            "?types=static&nsfw=false&mimes=image/png,image/jpeg",
            Uri.UnescapeDataString(http.Requests[0].RequestUri!.Query));
        Assert.AreEqual("/api/v2/logos/game/5", http.Requests[1].RequestUri!.AbsolutePath);
        // The API offers logos only as PNG or WebP.
        Assert.AreEqual(
            "?types=static&nsfw=false&mimes=image/png",
            Uri.UnescapeDataString(http.Requests[1].RequestUri!.Query));
    }

    [TestMethod]
    public async Task RejectedKey_Throws_WithoutNamingIt()
    {
        (SteamGridDbProvider provider, _) = Create(_ => FakeHttp.Json("""{"success":false}""", HttpStatusCode.Unauthorized));

        InvalidApiKeyException error = await Assert.ThrowsExactlyAsync<InvalidApiKeyException>(
            () => provider.SearchAsync("Portal", CancellationToken.None));

        Assert.DoesNotContain(Key, error.ToString());
    }

    [TestMethod]
    public async Task KeyThatCannotBeSent_Throws_WithoutNamingIt()
    {
        (SteamGridDbProvider provider, FakeHttp http) = Create(_ => FakeHttp.Json(Empty), "secret\r\nvalue");

        InvalidApiKeyException error = await Assert.ThrowsExactlyAsync<InvalidApiKeyException>(
            () => provider.SearchAsync("Portal", CancellationToken.None));

        Assert.DoesNotContain("secret", error.ToString());
        Assert.IsEmpty(http.Requests);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("  ")]
    public async Task NoKey_ReturnsNothing_AndSendsNothing(string? key)
    {
        (SteamGridDbProvider provider, FakeHttp http) = Create(_ => FakeHttp.Json(Empty), key);

        Assert.IsEmpty(await provider.SearchAsync("Portal", CancellationToken.None));
        Assert.IsEmpty(await provider.CoversAsync(5, CancellationToken.None));
        Assert.IsNull(await provider.GetGameAsync(5, CancellationToken.None));
        Assert.IsEmpty(http.Requests);
    }

    [TestMethod]
    [DataRow("""{"success":false,"errors":["Game not found"]}""", HttpStatusCode.NotFound)]
    [DataRow("""{"success":false,"data":[{"id":1,"name":"x"}]}""", HttpStatusCode.OK)]
    [DataRow("<html>sign in to the hotel wifi</html>", HttpStatusCode.OK)]
    public async Task NothingUsableInTheReply_GivesEmpty(string body, HttpStatusCode status)
    {
        (SteamGridDbProvider provider, _) = Create(_ => FakeHttp.Json(body, status));

        Assert.IsEmpty(await provider.SearchAsync("Portal", CancellationToken.None));
        Assert.IsEmpty(await provider.CoversAsync(5, CancellationToken.None));
        Assert.IsNull(await provider.GetGameAsync(5, CancellationToken.None));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.BadGateway)]
    [DataRow(HttpStatusCode.Forbidden)] // refused, for example by a firewall: the key may be fine
    public async Task RefusalOrServerError_IsNotAboutTheKey(HttpStatusCode status)
    {
        (SteamGridDbProvider provider, _) = Create(_ => FakeHttp.Json("", status));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => provider.SearchAsync("Portal", CancellationToken.None));
    }

    [TestMethod]
    public async Task GetGame_ReadsOneGame()
    {
        (SteamGridDbProvider provider, FakeHttp http) = Create(_ => FakeHttp.Json(
            """{"success":true,"data":{"id":1234,"name":"Portal","release_date":1191974400}}"""));

        GameMatch? game = await provider.GetGameAsync(1234, CancellationToken.None);

        Assert.AreEqual("/api/v2/games/id/1234", http.Requests.Single().RequestUri!.AbsolutePath);
        Assert.AreEqual(new GameMatch(ArtSource.SteamGridDb, 1234, "Portal", 2007), game);
    }

    [TestMethod]
    [DataRow("1234", 1234L)]
    [DataRow(" 1234 ", 1234L)]
    [DataRow("https://www.steamgriddb.com/game/1234", 1234L)]
    [DataRow("https://www.steamgriddb.com/game/1234/grids?x=1", 1234L)]
    [DataRow("www.steamgriddb.com/game/1234", 1234L)]
    [DataRow("steamgriddb.com/game/1234/grids", 1234L)]
    [DataRow("https://example.com/game/1234", null)]
    [DataRow("https://steamgriddb.com.evil.com/game/1234", null)]
    [DataRow("steamgriddb.com.evil.com/game/1234", null)]
    [DataRow("https://www.steamgriddb.com/grid/1234", null)]
    [DataRow("abc", null)]
    [DataRow("-5", null)]
    [DataRow("0", null)]
    public void ParseGameReference_AcceptsIdsAndGamePages(string text, long? expected) =>
        Assert.AreEqual(expected, SteamGridDbProvider.ParseGameReference(text));
}
