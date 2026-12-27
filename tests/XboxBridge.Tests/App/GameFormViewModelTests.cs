using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using XboxBridge.App.Features.GameForm;
using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Games;
using XboxBridge.Core.Sources.Folders;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using XboxBridge.Tests.Artwork;
using XboxBridge.Tests.Games;
using XboxBridge.Tests.XboxLibrary;

namespace XboxBridge.Tests.App;

// SteamGridDB is played by the real provider over canned replies; Steam by a fake provider.
[TestClass]
public sealed class GameFormViewModelTests
{
    private const string Images = "https://cdn2.steamgriddb.com/";

    private readonly string _root = Directory.CreateTempSubdirectory("xboxbridge-form-").FullName;
    private readonly FakeDownloader _downloads = new();
    private readonly SteamArt _steam = new();
    private readonly StateStore _state;
    private readonly FakeHttp _http;
    private readonly LibraryPaths _paths;
    private readonly string _exe;
    private string? _key = "test-key-123";
    private HttpStatusCode _status = HttpStatusCode.OK;

    public GameFormViewModelTests()
    {
        _paths = new LibraryPaths(
            Path.Combine(_root, "Library", "Custom.manifest"), Path.Combine(_root, "Images"), Path.Combine(_root, "Backups"));
        _state = new StateStore(Path.Combine(_root, "State"));
        _http = new FakeHttp(request => Reply(request.RequestUri!));
        _exe = AddFile(@"Portal Game\portal.exe");
    }

    [TestCleanup]
    public void DeleteTree() => Directory.Delete(_root, true);

    // Game 7 has everything, 8 has nothing, and any other number does not exist.
    private HttpResponseMessage Reply(Uri url)
    {
        string path = url.AbsolutePath;
        string data = path switch
        {
            _ when path.Contains("/search/") => """[{"id":7,"name":"Portal"},{"id":8,"name":"Portal Stories","release_date":1434067200}]""",
            _ when path.EndsWith("/games/id/7") => """{"id":7,"name":"Portal"}""",
            _ when path.EndsWith("/grids/game/7") => $$"""[{"url":"{{Images}}a.png","thumb":"{{Images}}a-small.png"},{"url":"{{Images}}b.png"}]""",
            _ when path.EndsWith("/heroes/game/7") => $$"""[{"url":"{{Images}}wide.png"}]""",
            _ when path.EndsWith("/logos/game/7") => $$"""[{"url":"{{Images}}logo.png"}]""",
            _ when path.Contains("/games/id/") => "null",
            _ => "[]",
        };
        return FakeHttp.Json($$"""{"success":true,"data":{{data}}}""", _status);
    }

    private string AddFile(string name, byte[]? content = null)
    {
        string file = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, content ?? []);
        return file;
    }

    private async Task<GameFormViewModel> Open(GameDraft? existing = null, string? currentImage = null)
    {
        SteamGridDbProvider steamGridDb = new(new HttpClient(_http), () => _key);
        CoverStore covers = new(_paths, _downloads, NullLogger<CoverStore>.Instance);
        GameFormViewModel form = new(
            new ArtFinder([steamGridDb, _steam], steamGridDb, () => _key, NullLogger<ArtFinder>.Instance),
            new FolderGameSource(() => [], _ => null),
            covers,
            new GameLibraryService(
                new LibraryStore(_paths, new FakeXboxApp(), TimeProvider.System, NullLogger<LibraryStore>.Instance),
                _state,
                covers,
                TimeProvider.System,
                NullLogger<GameLibraryService>.Instance),
            NullLogger<GameFormViewModel>.Instance);
        form.Open(existing, [], currentImage);
        await form.LoadAsync();
        return form;
    }

    private GameDraft Existing(long? link = null, CoverChoice? cover = null) =>
        new("My Portal", _exe, "-window", link, cover ?? new CoverChoice.ExecutableIcon());

    private static CoverChoice Remote(string name) => new CoverChoice.Remote(new Uri(Images + name));

    private static GameResult Result(GameFormViewModel form, string title) => form.Results.Single(result => result.Title == title);

    [TestMethod]
    public async Task New_NeedsAnExecutableAndATitle()
    {
        GameFormViewModel form = await Open();
        Assert.IsFalse(form.CanSave);

        await form.ChooseExecutableAsync(_exe);
        Assert.AreEqual("Portal Game", form.Title);
        Assert.IsTrue(form.CanSave);

        form.Title = "  ";
        Assert.IsFalse(form.CanSave);
    }

    [TestMethod]
    public async Task Executable_MissingOrNotAProgram_CannotBeSaved()
    {
        GameFormViewModel form = await Open();
        form.Title = "Portal";

        await form.ChooseExecutableAsync(Path.Combine(_root, "gone.exe"));
        Assert.Contains("not there", form.ExecutableProblem);
        Assert.IsFalse(form.CanSave);

        await form.ChooseExecutableAsync(AddFile("notes.txt"));
        Assert.Contains(".exe", form.ExecutableProblem);
        Assert.IsFalse(form.CanSave);
    }

    [TestMethod]
    public async Task ChoosingAnExecutable_SearchesForItsTitle()
    {
        GameFormViewModel form = await Open();

        await form.ChooseExecutableAsync(_exe);

        Assert.AreEqual("Portal Game", form.SearchText);
        CollectionAssert.AreEqual(
            new[] { "Portal", "Portal Stories", "Not linked" }, form.Results.Select(result => result.Title).ToArray());
        Assert.AreEqual("2015, SteamGridDB", Result(form, "Portal Stories").Detail);
        Assert.AreEqual(new Uri(Images + "a-small.png"), Result(form, "Portal").Image?.Address);
        Assert.IsFalse(form.SelectedResult.IsGame);
    }

    [TestMethod]
    public async Task SuggestedTitle_FollowsTheLink_ButATypedOneStays()
    {
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);
        await form.ChooseResultAsync(Result(form, "Portal"));
        Assert.AreEqual("Portal", form.Title);
        Assert.IsFalse(form.HasOffer);

        form.Title = "Mine";
        await form.ChooseResultAsync(Result(form, "Portal Stories"));
        Assert.AreEqual("Mine", form.Title);
        Assert.AreEqual("Portal Stories", form.OfferedTitle);

        await form.ChooseExecutableAsync(AddFile(@"Other\other.exe"));
        Assert.AreEqual("Mine", form.Title);

        form.UseOfferedTitle();
        Assert.AreEqual("Portal Stories", form.Title);
    }

    [TestMethod]
    public async Task Typing_WaitsAndSearchesOnlyForTheLastText()
    {
        GameFormViewModel form = await Open();

        Task first = form.TypeSearchAsync("por");
        Task second = form.TypeSearchAsync("portal");
        await Task.WhenAll(first, second);

        string search = Assert.ContainsSingle(_http.Requests
            .Select(request => request.RequestUri!.AbsolutePath)
            .Where(path => path.Contains("/search/")));
        Assert.EndsWith("/portal", search);
    }

    [TestMethod]
    [DataRow("https://www.steamgriddb.com/game/7")]
    [DataRow("steamgriddb.com/game/7")]
    public async Task PastedLink_FindsThatGameOnly(string text)
    {
        GameFormViewModel form = await Open();

        await form.TypeSearchAsync(text);

        CollectionAssert.AreEqual(new[] { "Portal", "Not linked" }, form.Results.Select(result => result.Title).ToArray());
    }

    [TestMethod]
    public async Task PastedId_ComesFirst_BecauseItMayAlsoBeATitle()
    {
        GameFormViewModel form = await Open();

        await form.TypeSearchAsync("7");

        CollectionAssert.AreEqual(
            new[] { "Portal", "Portal Stories", "Not linked" }, form.Results.Select(result => result.Title).ToArray());
    }

    [TestMethod]
    public async Task PastedLink_UnknownGameOrNoKey_SaysSo()
    {
        GameFormViewModel form = await Open();
        await form.TypeSearchAsync("https://www.steamgriddb.com/game/99");
        Assert.Contains("no game", form.SearchNote);

        _key = null;
        form = await Open();
        await form.TypeSearchAsync("https://www.steamgriddb.com/game/7");
        Assert.Contains("key", form.SearchNote);
    }

    [TestMethod]
    public async Task ChosenLink_IsSaved_WithTheFirstCover()
    {
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);
        await form.ChooseResultAsync(Result(form, "Portal"));

        GameDraft? draft = await form.SaveAsync();

        Assert.AreEqual(new GameDraft("Portal", _exe, "", 7, Remote("a.png")), draft);
        Assert.AreEqual(7L, _state.Current.Links[GameKey.For(_exe, "")]);
    }

    [TestMethod]
    public async Task SteamResult_GivesACover_ButNoLink()
    {
        _key = null;
        GameFormViewModel form = await Open();
        Assert.Contains("key", form.KeyNote);
        await form.ChooseExecutableAsync(_exe);
        await form.ChooseResultAsync(Result(form, "Steam Portal"));

        GameDraft? draft = await form.SaveAsync();

        Assert.IsNull(draft!.SteamGridDbId);
        Assert.AreEqual(new CoverChoice.Remote(SteamArt.Cover), draft.Cover);
        Assert.IsEmpty(_state.Current.Links);
    }

    [TestMethod]
    public async Task RejectedKey_IsNoted_AndSteamAnswers()
    {
        _status = HttpStatusCode.Unauthorized;
        GameFormViewModel form = await Open();

        await form.TypeSearchAsync("portal");

        Assert.Contains("did not accept", form.KeyNote);
        Assert.AreEqual("Steam Portal", form.Results[0].Title);
        Assert.AreEqual("", form.SearchNote);
    }

    [TestMethod]
    public async Task SteamGridDbDown_SaysWhereResultsComeFrom()
    {
        _status = HttpStatusCode.InternalServerError;
        GameFormViewModel form = await Open();

        await form.TypeSearchAsync("portal");

        Assert.AreEqual("Steam Portal", form.Results[0].Title);
        Assert.Contains("from Steam", form.SearchNote);
    }

    [TestMethod]
    public async Task SearchingAgain_KeepsTheChosenGame()
    {
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);
        GameResult chosen = Result(form, "Portal");
        await form.ChooseResultAsync(chosen);

        await form.TypeSearchAsync("https://www.steamgriddb.com/game/99");

        Assert.AreSame(chosen, form.SelectedResult);
        Assert.AreSame(chosen, form.Results[0]);
    }

    [TestMethod]
    public async Task Edit_KeepsTitleLinkAndCover_UntilTheUserChanges()
    {
        GameFormViewModel form = await Open(Existing(link: 7, cover: Remote("b.png")));

        Assert.AreEqual("My Portal", form.Title);
        Assert.AreEqual("Portal", form.SelectedResult.Title);
        Assert.AreEqual(Remote("b.png"), form.SelectedTile?.Choice);
        Assert.AreEqual(Existing(link: 7, cover: Remote("b.png")), await form.SaveAsync());
    }

    [TestMethod]
    public async Task Edit_NotLinked_ForgetsTheLinkAndKeepsTheCover()
    {
        GameFormViewModel form = await Open(Existing(link: 7, cover: Remote("b.png")));

        await form.ChooseResultAsync(Result(form, "Not linked"));

        Assert.AreEqual(Existing(link: null, cover: Remote("b.png")), await form.SaveAsync());
        Assert.IsEmpty(_state.Current.Links);
    }

    [TestMethod]
    public async Task Edit_CurrentCoverFile_IsShown()
    {
        byte[] image = [1, 2, 3];
        GameFormViewModel form = await Open(Existing(cover: new CoverChoice.KeepCurrent()), AddFile("current.png", image));

        CollectionAssert.AreEqual(image, form.Preview);
        Assert.AreEqual("Current cover", form.SelectedTile?.Name);
    }

    [TestMethod]
    public async Task WideArt_IsOfferedOnlyWhenThereIsSome()
    {
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);
        await form.ChooseResultAsync(Result(form, "Portal"));
        await form.ChooseCoverAsync(Remote("b.png"));
        Assert.IsTrue(form.HasWideArt);

        await form.ChooseStyleAsync(isWide: true);
        Assert.AreEqual(
            new CoverChoice.WideArt(new Uri(Images + "wide.png"), new Uri(Images + "logo.png")), form.Cover);

        await form.ChooseStyleAsync(isWide: false);
        Assert.AreEqual(Remote("b.png"), form.Cover);

        await form.ChooseStyleAsync(isWide: true);
        await form.ChooseResultAsync(Result(form, "Portal Stories"));
        Assert.IsFalse(form.HasWideArt);
        Assert.IsFalse(form.IsWide);
        Assert.AreEqual(new CoverChoice.ExecutableIcon(), form.Cover);
        Assert.Contains("no covers", form.CoverNote);
    }

    [TestMethod]
    public async Task BadOwnImage_ShowsAMessage_AndKeepsThePreviousCover()
    {
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);
        await form.ChooseResultAsync(Result(form, "Portal"));
        byte[]? before = form.Preview;

        await form.ChooseOwnImageAsync(AddFile("broken.png", [1, 2, 3]));

        Assert.AreEqual(NoticeKind.Error, form.Message?.Kind);
        Assert.AreEqual(Remote("a.png"), form.Cover);
        Assert.AreSame(before, form.Preview);
        Assert.IsFalse(form.Tiles.Any(tile => tile.Choice is CoverChoice.LocalFile));
    }

    [TestMethod]
    public async Task OwnImage_StaysWhenAnotherGameIsLinked()
    {
        CoverChoice own = new CoverChoice.LocalFile(AddFile("mine.png", TestImage.Solid(System.Drawing.Color.Blue)));
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);

        await form.ChooseOwnImageAsync(((CoverChoice.LocalFile)own).Path);
        await form.ChooseResultAsync(Result(form, "Portal"));

        Assert.AreEqual(own, form.Cover);
        Assert.AreEqual("Your image", form.SelectedTile?.Name);
    }

    [TestMethod]
    public async Task SavingFails_KeepsTheFormOpenWithAMessage()
    {
        GameFormViewModel form = await Open(Existing(link: 7));
        Directory.CreateDirectory(Path.Combine(_root, "State", "state.json", "blocks the file"));

        Assert.IsNull(await form.SaveAsync());

        Assert.AreEqual(NoticeKind.Error, form.Message?.Kind);
        Assert.IsTrue(form.CanSave);
    }

    private sealed class SteamArt : IArtProvider
    {
        public static Uri Cover { get; } = new("https://example.com/steam.png");

        public ArtSource Source => ArtSource.Steam;

        public Task<IReadOnlyList<GameMatch>> SearchAsync(string text, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<GameMatch>>([new GameMatch(Source, 400, "Steam Portal", null)]);

        public Task<IReadOnlyList<CoverOption>> CoversAsync(long gameId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CoverOption>>([new CoverOption(Cover, Cover, 600, 900)]);

        public Task<IReadOnlyList<CoverOption>> WideArtAsync(long gameId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CoverOption>>([]);

        public Task<IReadOnlyList<CoverOption>> LogosAsync(long gameId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CoverOption>>([]);
    }
}
