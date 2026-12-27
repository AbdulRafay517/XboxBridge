using System.Net;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Games;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using XboxBridge.Tests.Artwork;

namespace XboxBridge.Tests.Games;

[TestClass]
public sealed class ReviewServiceTests
{
    private const string Key = "test-key-123";
    private const string Exe = @"D:\Games\Portal\Portal.exe";

    private static readonly GameMatch Portal = new(ArtSource.SteamGridDb, 7, "Portal!", null);
    private static readonly GameMatch SteamPortal = new(ArtSource.Steam, 400, "Portal", null);
    private static readonly CoverOption Cover = Option("https://example.com/first.png");

    private readonly string _root = Directory.CreateTempSubdirectory("xboxbridge-review-").FullName;
    private readonly FakeArtProvider _grid = new(ArtSource.SteamGridDb) { Matches = [Portal], Covers = [Cover, Option("https://example.com/second.png")] };
    private readonly FakeArtProvider _steam = new(ArtSource.Steam) { Matches = [SteamPortal], Covers = [Option("https://example.com/steam.png")] };
    private readonly TextLogger _log = new();
    private readonly ArtSites _sites = new();
    private readonly StateStore _state;
    private readonly FakeHttp _http;
    private readonly ReviewService _service;
    private Func<HttpRequestMessage, HttpResponseMessage> _reply = _ => throw new HttpRequestException("offline");

    public ReviewServiceTests()
    {
        _state = new StateStore(_root);
        _http = new FakeHttp(request => _reply(request));
        SteamGridDbProvider links = new(new HttpClient(_http), () => Key);
        _service = new ReviewService([_grid, _steam], links, _state, _log);
    }

    [TestCleanup]
    public void DeleteTree() => Directory.Delete(_root, true);

    private static CoverOption Option(string url) => new(new Uri(url), new Uri(url), 512, 512);

    private static ScannedGame Game(string folder = "Portal", string? name = null, bool isAmbiguous = false) =>
        new($@"D:\Games\{folder}", name ?? folder, [new ExecutableCandidate(Exe, 90)], isAmbiguous);

    private Task<ReviewItem> Review(ScannedGame game, params LibraryEntry[] existing) =>
        _service.ReviewAsync(game, existing, _sites, CancellationToken.None);

    private void Link(string exe, long id) =>
        _state.Update(state => state with { Links = new Dictionary<string, long> { [GameKey.For(exe, "")] = id } });

    [TestMethod]
    public async Task ConfidentMatchWithCover_IsReady()
    {
        ScannedGame game = Game();

        ReviewItem item = await Review(game);

        Assert.AreEqual(ReviewStatus.Ready, item.Status);
        Assert.AreEqual(new GameDraft("Portal!", Exe, "", 7, new CoverChoice.Remote(Cover.Url)), item.Draft);
        Assert.AreEqual(Portal, item.Match.Best);
        Assert.AreSame(game, item.Source);
        Assert.IsFalse(_sites.IsApiKeyRejected);
        Assert.IsEmpty(_sites.Unanswered);
        Assert.IsEmpty(_steam.Searches);
    }

    [TestMethod]
    public async Task AmbiguousExecutable_IsCheckMatch() =>
        Assert.AreEqual(ReviewStatus.CheckMatch, (await Review(Game(isAmbiguous: true))).Status);

    [TestMethod]
    public async Task UncertainMatch_IsCheckMatch_AndKeepsTheFolderTitle()
    {
        ReviewItem item = await Review(Game("Portal Remastered (2007)"));

        Assert.AreEqual(ReviewStatus.CheckMatch, item.Status);
        Assert.AreEqual("Portal", item.Draft.Title);
    }

    [TestMethod]
    public async Task NoCover_IsNoCover_WithTheIcon()
    {
        _grid.Covers = [];

        ReviewItem item = await Review(Game());

        Assert.AreEqual(ReviewStatus.NoCover, item.Status);
        Assert.AreEqual(new CoverChoice.ExecutableIcon(), item.Draft.Cover);
    }

    [TestMethod]
    public async Task NoCoverAndAmbiguous_IsCheckMatch()
    {
        _grid.Covers = [];

        Assert.AreEqual(ReviewStatus.CheckMatch, (await Review(Game(isAmbiguous: true))).Status);
    }

    [TestMethod]
    public async Task SamePathIgnoringCase_IsAlreadyAdded_BeforeAnythingElse()
    {
        LibraryEntry existing = new(Guid.NewGuid(), "Mine", Exe.ToUpperInvariant(), "", "");

        Assert.AreEqual(ReviewStatus.AlreadyAdded, (await Review(Game(isAmbiguous: true), existing)).Status);
    }

    [TestMethod]
    public async Task ScannedGameWithArguments_IsAlreadyAddedOnlyWithTheSameOnes()
    {
        LibraryEntry existing = new(Guid.NewGuid(), "Mine", Exe, "-other", "");
        ScannedGame game = Game() with { Arguments = "-this" };

        Assert.AreEqual(ReviewStatus.Ready, (await Review(game, existing)).Status);
        Assert.AreEqual(ReviewStatus.AlreadyAdded, (await Review(game, existing with { Arguments = "-this" })).Status);
    }

    [TestMethod]
    [DataRow("Portal (2007)", "Portal™", "Portal™")]
    [DataRow("Portal 2", "Portal", "Portal 2")]
    public async Task SearchText_IsTheProductNameOnlyWhenItAgreesWithTheFolder(string folder, string name, string expected)
    {
        await Review(Game(folder, name));

        Assert.AreEqual(expected, _grid.Searches.Single());
    }

    [TestMethod]
    public async Task GameInADriveRoot_IsSearchedByItsSuggestedName()
    {
        await Review(Game() with { Folder = @"D:\" });

        Assert.AreEqual("Portal", _grid.Searches.Single());
    }

    [TestMethod]
    public async Task YearInTheFolder_IsNotLostToTheProductName() =>
        Assert.IsFalse((await Review(Game("Portal (2007)", "Portal"))).Match.IsConfident);

    [TestMethod]
    public async Task Review_UserLinkWins()
    {
        Link(Exe, 1234);
        _reply = request => FakeHttp.Json(request.RequestUri!.AbsolutePath.Contains("/games/id/1234")
            ? """{"success":true,"data":{"id":1234,"name":"My Choice"}}"""
            : """{"success":true,"data":[{"url":"https://example.com/linked.png","width":512,"height":512}]}""");

        ReviewItem item = await Review(Game());

        Assert.AreEqual(ReviewStatus.Ready, item.Status);
        Assert.AreEqual(
            new GameDraft("My Choice", Exe, "", 1234, new CoverChoice.Remote(new Uri("https://example.com/linked.png")))
            {
                Home = new HomeChoice.Remote(new Uri("https://example.com/linked.png"), new Uri("https://example.com/linked.png")),
            },
            item.Draft);
        Assert.IsEmpty(_grid.Searches);
        Assert.IsEmpty(_steam.Searches);
    }

    [TestMethod]
    public async Task Review_LinkedSiteDown_KeepsTheLink()
    {
        Link(Exe, 1234);

        ReviewItem item = await Review(Game());

        Assert.AreEqual(ReviewStatus.NoCover, item.Status);
        Assert.AreEqual(new GameDraft("Portal", Exe, "", 1234, new CoverChoice.ExecutableIcon()), item.Draft);
        Assert.IsEmpty(_steam.Searches);
    }

    [TestMethod]
    public async Task Review_LinkOnAnotherExecutable_UsesThatExecutable()
    {
        const string Other = @"D:\Games\Portal\other.exe";
        Link(Other, 1234);
        ScannedGame game = Game() with { Executables = [new(Exe, 90), new(Other, 40)] };

        ReviewItem item = await Review(game);

        Assert.AreEqual(Other, item.Draft.ExecutablePath);
        Assert.AreEqual(1234, item.Draft.SteamGridDbId);
    }

    public static IEnumerable<object[]> Outages =>
    [
        [new HttpRequestException("down", null, HttpStatusCode.BadGateway)],
        [new IOException("cut off")],
        [new TaskCanceledException("slow", new TimeoutException())],
    ];

    [TestMethod]
    [DynamicData(nameof(Outages))]
    public async Task Review_SteamGridDbDown_FallsBackToSteam(Exception outage)
    {
        _grid.SearchFailure = outage;

        ReviewItem item = await Review(Game());

        Assert.AreEqual(SteamPortal, item.Match.Best);
        Assert.AreEqual(ReviewStatus.CheckMatch, item.Status);
        Assert.IsNull(item.Draft.SteamGridDbId);
        Assert.AreEqual(new CoverChoice.Remote(new Uri("https://example.com/steam.png")), item.Draft.Cover);
        Assert.IsFalse(_sites.IsApiKeyRejected);
        CollectionAssert.AreEqual(new[] { ArtSource.SteamGridDb }, _sites.Unanswered.ToArray());
        Assert.IsFalse(_sites.IsOffline);
    }

    [TestMethod]
    [DynamicData(nameof(Outages))]
    public async Task Review_SiteFailsThreeTimesInARow_IsNotAskedAgainInThisScan(Exception outage)
    {
        _grid.SearchFailure = outage;
        for (int game = 0; game < 5; game++)
        {
            Assert.AreEqual(SteamPortal, (await Review(Game())).Match.Best);
        }

        Assert.HasCount(3, _grid.Searches);
        Assert.HasCount(5, _steam.Searches);

        await _service.ReviewAsync(Game(), [], new ArtSites(), CancellationToken.None);
        Assert.HasCount(4, _grid.Searches);
    }

    [TestMethod]
    public async Task Review_AnAnswerInBetween_StartsTheCountAgain()
    {
        foreach (bool isDown in new[] { true, true, false, true, true, false })
        {
            _grid.SearchFailure = isDown ? new HttpRequestException("down") : null;
            await Review(Game());
        }

        Assert.HasCount(6, _grid.Searches);
        CollectionAssert.AreEqual(new[] { ArtSource.SteamGridDb }, _sites.Unanswered.ToArray());
    }

    [TestMethod]
    public async Task Review_NoSiteCanBeFound_MeansOffline()
    {
        HttpRequestException noAddress = new(HttpRequestError.NameResolutionError, "no such host");
        _grid.SearchFailure = noAddress;
        await Review(Game());
        Assert.IsFalse(_sites.IsOffline, "Steam still answered");

        _steam.SearchFailure = noAddress;
        ArtSites sites = new();
        await _service.ReviewAsync(Game(), [], sites, CancellationToken.None);

        Assert.IsTrue(sites.IsOffline);
    }

    [TestMethod]
    public async Task Review_AlreadyAdded_AsksNobody_AndShowsTheEntry()
    {
        Link(Exe, 1234);
        LibraryEntry existing = new(Guid.NewGuid(), "My title", Exe, "-fast", @"C:\Covers\mine.png");

        ReviewItem item = await Review(Game(), existing);

        Assert.AreEqual(ReviewStatus.AlreadyAdded, item.Status);
        Assert.AreEqual("My title", item.Draft.Title);
        Assert.AreEqual("-fast", item.Draft.Arguments);
        Assert.AreEqual(existing, item.Added);
        Assert.IsEmpty(_grid.Searches);
        Assert.IsEmpty(_steam.Searches);
        Assert.IsEmpty(_http.Requests);
    }

    [TestMethod]
    public async Task Review_InvalidKey_FallsBackToSteam()
    {
        _grid.SearchFailure = new InvalidApiKeyException();

        ReviewItem item = await Review(Game());

        Assert.AreEqual(SteamPortal, item.Match.Best);
        Assert.IsTrue(_sites.IsApiKeyRejected);
        Assert.IsEmpty(_sites.Unanswered);
        Assert.IsNotEmpty(_log.Text);
        Assert.DoesNotContain(Key, _log.Text);
    }

    [TestMethod]
    public async Task Review_AllSourcesDown_GivesNoCover()
    {
        _grid.SearchFailure = new HttpRequestException("down");
        _steam.SearchFailure = new HttpRequestException("down");

        ReviewItem item = await Review(Game());

        Assert.AreEqual(ReviewStatus.NoCover, item.Status);
        Assert.IsNull(item.Match.Best);
        Assert.AreEqual(new GameDraft("Portal", Exe, "", null, new CoverChoice.ExecutableIcon()), item.Draft);
    }

    [TestMethod]
    public async Task Review_CoversDown_KeepsTheMatch()
    {
        _grid.CoversFailure = new HttpRequestException("down");

        ReviewItem item = await Review(Game());

        Assert.AreEqual(Portal, item.Match.Best);
        Assert.AreEqual(ReviewStatus.NoCover, item.Status);
    }

    [TestMethod]
    [DataRow(false, ReviewStatus.Ready)]
    [DataRow(true, ReviewStatus.CheckMatch)]
    public async Task WideArt_ComesWithTheFirstLogo_ForOneRequestEach(bool isAmbiguous, ReviewStatus status)
    {
        _grid.Wide = [Option("https://example.com/wide.png"), Option("https://example.com/wide2.png")];
        _grid.Logos = [Option("https://example.com/logo.png")];

        ReviewItem item = await Review(Game(isAmbiguous: isAmbiguous));

        Assert.AreEqual(status, item.Status);
        Assert.AreEqual(new CoverChoice.Remote(Cover.Url), item.Draft.Cover);
        Assert.AreEqual(new HomeChoice.Remote(_grid.Wide[0].Url, _grid.Logos[0].Url), item.Draft.Home);
        Assert.AreEqual((1, 1), (_grid.WideRequests, _grid.LogoRequests));
    }

    [TestMethod]
    public async Task WithoutWideArt_NoLogoIsLookedUp()
    {
        ReviewItem item = await Review(Game());

        Assert.AreEqual(ReviewStatus.Ready, item.Status);
        Assert.IsNull(item.Draft.Home);
        Assert.AreEqual((1, 0), (_grid.WideRequests, _grid.LogoRequests));
    }

    [TestMethod]
    public async Task WithoutACover_NoWideArtIsLookedUp()
    {
        _grid.Covers = [];

        Assert.AreEqual(ReviewStatus.NoCover, (await Review(Game())).Status);

        Assert.AreEqual(0, _grid.WideRequests);
    }

    [TestMethod]
    [DynamicData(nameof(Outages))]
    public async Task WideArtFails_ChangesNothingElse_AndIsSoonNotAskedForAgain(Exception outage)
    {
        _grid.WideFailure = outage;
        for (int game = 0; game < 6; game++)
        {
            ReviewItem item = await Review(Game());

            Assert.AreEqual(ReviewStatus.Ready, item.Status);
            Assert.AreEqual(new CoverChoice.Remote(Cover.Url), item.Draft.Cover);
            Assert.IsNull(item.Draft.Home);
        }

        Assert.AreEqual(3, _grid.WideRequests);
        Assert.HasCount(6, _grid.Searches);
    }

    [TestMethod]
    public async Task LogoFails_KeepsTheWideArt()
    {
        _grid.Wide = [Option("https://example.com/wide.png")];
        _grid.LogosFailure = new HttpRequestException("down");

        Assert.AreEqual(new HomeChoice.Remote(_grid.Wide[0].Url, null), (await Review(Game())).Draft.Home);
    }

    [TestMethod]
    public async Task Review_Cancelled_Throws()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => _service.ReviewAsync(Game(), [], _sites, new CancellationToken(true)));
    }

    private sealed class TextLogger : ILogger<ReviewService>
    {
        public string Text { get; private set; } = "";

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Text += formatter(state, exception) + exception;
    }
}
