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
    private string _failing = "nothing";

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
        return FakeHttp.Json($$"""{"success":true,"data":{{data}}}""", url.AbsolutePath.EndsWith(_failing) ? HttpStatusCode.InternalServerError : _status);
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
        GameFormViewModel form = Create();
        form.Open(existing, [], currentImage);
        await form.LoadAsync();
        return form;
    }

    private GameFormViewModel Create()
    {
        SteamGridDbProvider steamGridDb = new(new HttpClient(_http), () => _key);
        CoverStore covers = new(_paths, _downloads, NullLogger<CoverStore>.Instance);
        return new GameFormViewModel(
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
    }

    private async Task<GameFormViewModel> OpenLinkedToPortal()
    {
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);
        await form.ChooseResultAsync(Result(form, "Portal"));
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
        Assert.AreEqual(Remote("b.png"), form.Covers.SelectedTile?.Choice);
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
    public async Task Edit_IconTile_ShowsThisProgramsIcon()
    {
        GameFormViewModel form = await Open(Existing());

        Assert.AreEqual(_exe, form.Covers.SelectedTile?.Image?.ExecutablePath);
    }

    [TestMethod]
    public async Task Edit_CurrentCoverFile_IsShown()
    {
        byte[] image = [1, 2, 3];
        GameFormViewModel form = await Open(Existing(cover: new CoverChoice.KeepCurrent()), AddFile("current.png", image));

        CollectionAssert.AreEqual(image, form.Covers.Preview);
        Assert.AreEqual("Current cover", form.Covers.SelectedTile?.Name);
    }

    [TestMethod]
    public async Task WideArt_IsOfferedOnlyWhenThereIsSome()
    {
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);
        await form.ChooseResultAsync(Result(form, "Portal"));
        await form.Covers.ChooseAsync(Remote("b.png"));
        Assert.IsTrue(form.Covers.HasWideArt);

        await form.Covers.ChooseStyleAsync(isWide: true);
        Assert.AreEqual(
            new CoverChoice.WideArt(new Uri(Images + "wide.png"), new Uri(Images + "logo.png")), form.Covers.Cover);

        await form.Covers.ChooseStyleAsync(isWide: false);
        Assert.AreEqual(Remote("b.png"), form.Covers.Cover);

        await form.Covers.ChooseStyleAsync(isWide: true);
        await form.ChooseResultAsync(Result(form, "Portal Stories"));
        Assert.IsFalse(form.Covers.HasWideArt);
        Assert.IsFalse(form.Covers.IsWide);
        Assert.AreEqual(new CoverChoice.ExecutableIcon(), form.Covers.Cover);
        Assert.Contains("no covers", form.Covers.Note);
    }

    [TestMethod]
    public async Task BadOwnImage_ShowsAMessage_AndKeepsThePreviousCover()
    {
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);
        await form.ChooseResultAsync(Result(form, "Portal"));
        byte[]? before = form.Covers.Preview;

        await form.Covers.ChooseOwnImageAsync(AddFile("broken.png", [1, 2, 3]));

        Assert.AreEqual(NoticeKind.Error, form.Message?.Kind);
        Assert.AreEqual(Remote("a.png"), form.Covers.Cover);
        CollectionAssert.AreEqual(before, form.Covers.Preview);
        Assert.IsFalse(form.Covers.Tiles.Any(tile => tile.Choice is CoverChoice.LocalFile));
    }

    [TestMethod]
    public async Task Saving_WaitsForThePreview()
    {
        GameFormViewModel form = await OpenLinkedToPortal();
        _downloads.Endless.Add(new Uri(Images + "b.png"));

        Task choosing = form.Covers.ChooseAsync(Remote("b.png"));

        Assert.IsTrue(form.Covers.IsPreviewLoading);
        Assert.IsFalse(form.CanSave);
        Assert.IsNull(await form.SaveAsync());

        await form.Covers.ChooseAsync(Remote("a.png"));
        await choosing;
        Assert.IsTrue(form.CanSave);
    }

    [TestMethod]
    public async Task BadOwnImage_ReturnsToTheChoiceBeforeIt_EvenIfThatWasStillLoading()
    {
        GameFormViewModel form = await OpenLinkedToPortal();
        Uri slow = new(Images + "b.png");
        _downloads.Endless.Add(slow);
        Task choosing = form.Covers.ChooseAsync(Remote("b.png"));
        _downloads.Endless.Remove(slow);

        await form.Covers.ChooseOwnImageAsync(AddFile("broken.png", [1, 2, 3]));
        await choosing;

        Assert.AreEqual(Remote("b.png"), form.Covers.Cover);
        Assert.AreEqual(Remote("b.png"), form.Covers.SelectedTile?.Choice);
        Assert.AreEqual(NoticeKind.Error, form.Message?.Kind);
        Assert.IsTrue(form.CanSave);
    }

    [TestMethod]
    public async Task SeveralBadChoices_ReturnToTheLastGoodOne()
    {
        GameFormViewModel form = await OpenLinkedToPortal();
        Uri broken = new(Images + "b.png");
        _downloads.Endless.Add(broken);
        Task choosing = form.Covers.ChooseAsync(Remote("b.png"));
        _downloads.Endless.Remove(broken);
        _downloads.Failures[broken] = new HttpRequestException("404");

        await form.Covers.ChooseOwnImageAsync(AddFile("broken.png", [1, 2, 3]));
        await choosing;

        Assert.AreEqual(Remote("a.png"), form.Covers.Cover);
        Assert.IsTrue(form.CanSave);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NewLink_WhoseCoversFail_DropsThePreviousGamesCover(bool isWide)
    {
        _failing = "/grids/game/8";
        GameFormViewModel form = await OpenLinkedToPortal();
        await form.Covers.ChooseStyleAsync(isWide);

        await form.ChooseResultAsync(Result(form, "Portal Stories"));

        Assert.AreEqual(new CoverChoice.ExecutableIcon(), form.Covers.Cover);
        Assert.IsFalse(form.Covers.HasWideArt);
        Assert.AreNotEqual("", form.Covers.Note);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Edit_NewLinkWhoseCoversFail_NeverReturnsToTheOldGamesCover(bool isWide)
    {
        _failing = "/grids/game/8";
        CoverChoice original = isWide ? new CoverChoice.WideArt(new Uri(Images + "wide.png"), null) : Remote("b.png");
        GameFormViewModel form = await Open(Existing(link: 7, cover: original));
        await form.Covers.ChooseAsync(Remote("a.png"));

        await form.ChooseResultAsync(Result(form, "Portal Stories"));

        Assert.AreEqual(new CoverChoice.ExecutableIcon(), form.Covers.Cover);
    }

    [TestMethod]
    [DataRow("file")]
    [DataRow("icon")]
    [DataRow("current")]
    public async Task Edit_NewLinkWhoseCoversFail_GoesBackToACoverThatIsNotFromTheOldLink(string kind)
    {
        _failing = "/grids/game/8";
        string image = AddFile("mine.png", TestImage.Solid(System.Drawing.Color.Blue));
        CoverChoice original = kind switch
        {
            "file" => new CoverChoice.LocalFile(image),
            "icon" => new CoverChoice.ExecutableIcon(),
            _ => new CoverChoice.KeepCurrent(),
        };
        GameFormViewModel form = await Open(Existing(link: 7, cover: original), kind == "current" ? image : null);
        await form.Covers.ChooseAsync(Remote("a.png"));

        await form.ChooseResultAsync(Result(form, "Portal Stories"));

        Assert.AreEqual(original, form.Covers.Cover);
    }

    [TestMethod]
    public async Task NewLink_WhoseFirstCoverIsBroken_DoesNotReturnToThePreviousGame()
    {
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);
        await form.TypeSearchAsync("x");
        await form.ChooseResultAsync(Result(form, "Portal"));
        await form.Covers.ChooseAsync(Remote("b.png"));
        await form.ChooseResultAsync(Result(form, "Portal Stories"));
        _downloads.Failures[new Uri(Images + "a.png")] = new HttpRequestException("404");

        await form.ChooseResultAsync(Result(form, "Portal"));

        Assert.AreEqual(new CoverChoice.ExecutableIcon(), form.Covers.Cover);
        Assert.AreEqual(NoticeKind.Error, form.Message?.Kind);
    }

    [TestMethod]
    public async Task WideArt_FromAnUnlinkedGame_CannotBeChosenAgain()
    {
        GameFormViewModel form = await OpenLinkedToPortal();
        await form.Covers.ChooseStyleAsync(isWide: true);
        await form.ChooseResultAsync(Result(form, "Not linked"));
        Assert.IsTrue(form.Covers.IsWide);

        await form.Covers.ChooseStyleAsync(isWide: false);
        await form.Covers.ChooseStyleAsync(isWide: true);

        Assert.IsFalse(form.Covers.HasWideArt);
        Assert.IsFalse(form.Covers.IsWide);
    }

    [TestMethod]
    public async Task ClosedForm_LooksNothingUp()
    {
        GameFormViewModel form = Create();
        form.Open(Existing(link: 7, cover: Remote("b.png")), [], null);
        form.Close();

        await form.LoadAsync();
        await form.TypeSearchAsync("portal");

        Assert.IsEmpty(_http.Requests);
        Assert.AreEqual(0, _downloads.Count);
    }

    [TestMethod]
    public async Task OwnImage_StaysWhenAnotherGameIsLinked()
    {
        CoverChoice own = new CoverChoice.LocalFile(AddFile("mine.png", TestImage.Solid(System.Drawing.Color.Blue)));
        GameFormViewModel form = await Open();
        await form.ChooseExecutableAsync(_exe);

        await form.Covers.ChooseOwnImageAsync(((CoverChoice.LocalFile)own).Path);
        await form.ChooseResultAsync(Result(form, "Portal"));

        Assert.AreEqual(own, form.Covers.Cover);
        Assert.AreEqual("Your image", form.Covers.SelectedTile?.Name);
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

    // It is recorded once the library has the edit, so a cancelled edit must leave no trace.
    [TestMethod]
    public async Task Edit_InTheLibrary_DoesNotSaveTheLinkItself()
    {
        GameFormViewModel form = await Open(Existing(cover: new CoverChoice.KeepCurrent()), "");
        await form.ChooseResultAsync(Result(form, "Portal"));

        Assert.AreEqual(7L, (await form.SaveAsync())?.SteamGridDbId);
        Assert.IsEmpty(_state.Current.Links);
    }

    [TestMethod]
    public async Task ReopenedAfterAFailedEdit_ShowsWhy_AndStillOffersTheCurrentCover()
    {
        string current = AddFile("current.png", TestImage.Solid(System.Drawing.Color.Blue));
        Notice problem = new(NoticeKind.Error, "It failed.");
        GameFormViewModel form = Create();

        form.Open(Existing(link: 7, cover: Remote("b.png")), [], current, problem);
        await form.LoadAsync();

        Assert.AreEqual(problem, form.Message);
        Assert.AreEqual(Remote("b.png"), form.Covers.Cover);
        Assert.AreEqual(
            new CoverChoice.KeepCurrent(), form.Covers.Tiles.Single(tile => tile.Name == "Current cover").Choice);
    }
}
