using Microsoft.Extensions.Logging.Abstractions;
using XboxBridge.App.Features.MyGames;
using XboxBridge.App.Shared;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Games;
using XboxBridge.Core.XboxLibrary;
using XboxBridge.Tests.Artwork;
using XboxBridge.Tests.Games;

namespace XboxBridge.Tests.App;

[TestClass]
public sealed class MyGamesViewModelTests
{
    private const string Restart = "If your Library looks empty, restart the Xbox app. Your games are safe.";

    private readonly AppFixture _app = new();
    private readonly MyGamesViewModel _view;

    public MyGamesViewModelTests() => _view = new MyGamesViewModel(
        _app.Games, _app.State, _app.XboxApp, _app.Work, _app.Time, _app.Tell, NullLogger<MyGamesViewModel>.Instance);

    [TestCleanup]
    public void DeleteTree() => _app.Dispose();

    private MyGameRow Row(string title) => _view.Rows.Single(row => row.Title == title);

    private string[] Titles() => _view.Rows.Select(row => row.Title).ToArray();

    [TestMethod]
    public async Task Load_SortsByTitle_AndOnlyOursCanChange()
    {
        await _app.AddOursAsync("portal", "Braid");
        await _app.AddTheirsAsync("Doom");
        string exe = _app.Draft("Doom").ExecutablePath;
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "");

        await _view.LoadAsync();

        CollectionAssert.AreEqual(new[] { "Braid", "Doom", "portal" }, Titles());
        Assert.IsTrue(Row("Braid") is { IsOurs: true, CanChange: true, IsMissing: true });
        Assert.IsTrue(Row("Doom") is { IsOurs: false, CanChange: false, IsMissing: false });
        Assert.AreEqual($"Doom, Added in the Xbox app, {exe}", Row("Doom").Summary);
        Assert.StartsWith("Braid, Missing, ", Row("Braid").Summary);
        Assert.IsFalse(_view.IsEmpty);
        Assert.IsFalse(_view.HasFilter);
    }

    [TestMethod]
    public async Task Filter_AppearsForALongList_AndMatchesPartOfTheTitle()
    {
        await _app.AddOursAsync(Enumerable.Range(1, 11).Select(number => $"Game {number}").ToArray());
        await _view.LoadAsync();
        Assert.IsTrue(_view.HasFilter);

        _view.Filter = " game 1 ";
        CollectionAssert.AreEquivalent(new[] { "Game 1", "Game 10", "Game 11" }, Titles());
        Assert.IsFalse(_view.HasNoMatches);

        _view.Filter = "zelda";
        Assert.IsTrue(_view.HasNoMatches);
        Assert.IsFalse(_view.IsEmpty);
    }

    [TestMethod]
    public async Task Refresh_KeepsUnchangedRows_AndWaitsAFewSeconds()
    {
        await _app.AddOursAsync("Braid", "Portal");
        await _view.LoadAsync();
        MyGameRow braid = Row("Braid");
        await _app.AddTheirsAsync("Doom");

        await _view.RefreshIfOldAsync();
        Assert.HasCount(2, _view.Rows);

        _app.Time.Now += TimeSpan.FromSeconds(10);
        await _view.RefreshIfOldAsync();
        CollectionAssert.AreEqual(new[] { "Braid", "Doom", "Portal" }, Titles());
        Assert.AreSame(braid, Row("Braid"));
    }

    [TestMethod]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":false},"gameCache":{"version":1}}""", false)]
    [DataRow("""{"version":2}""", true)]
    [DataRow("{", false)] // damaged: a newer version would not help
    public async Task LibraryProblem_IsShown_InsteadOfAnEmptyList(string library, bool needsUpdate)
    {
        await _app.AddOursAsync("Braid");
        await _view.LoadAsync();
        string good = File.ReadAllText(_app.Paths.ManifestFile);
        _app.WriteLibrary(library);

        await _view.LoadAsync();

        Assert.IsTrue(_view.HasProblem);
        Assert.AreNotEqual("", _view.ProblemText);
        Assert.AreEqual(needsUpdate, _view.NeedsUpdate);
        Assert.IsFalse(_view.IsEmpty);
        Assert.IsEmpty(_view.Rows);

        _app.WriteLibrary(good);
        await _view.LoadAsync();
        Assert.IsFalse(_view.HasProblem);
        Assert.HasCount(1, _view.Rows);
    }

    [TestMethod]
    public async Task LockedLibrary_IsShownAsAProblem()
    {
        _app.WriteLibrary("");
        using FileStream locked = new(_app.Paths.ManifestFile, FileMode.Open, FileAccess.Read, FileShare.None);

        await _view.LoadAsync();

        Assert.AreEqual(ProblemMessages.Describe(new LibraryException(LibraryProblem.CannotRead)), _view.ProblemText);
    }

    [TestMethod]
    public async Task NoGames_IsEmpty_UnlessTheXboxAppIsMissing()
    {
        Assert.IsFalse(_view.IsEmpty); // not known yet
        await _view.LoadAsync();
        Assert.IsTrue(_view.IsEmpty);

        _app.Xbox.IsInstalled = false;
        await _app.XboxApp.RefreshAsync();
        Assert.IsFalse(_view.IsEmpty);
    }

    [TestMethod]
    public async Task XboxAppMissing_NothingCanChange()
    {
        await _app.AddOursAsync("Braid");
        await _view.LoadAsync();

        _app.Xbox.IsInstalled = false;
        await _app.XboxApp.RefreshAsync();

        Assert.IsFalse(Row("Braid").CanChange);
    }

    [TestMethod]
    public async Task Edit_StartsFromTheEntry_KeepsTheCover_AndShowsTheChange()
    {
        await _app.AddOursAsync("Braid");
        await _view.LoadAsync();
        MyGameRow row = Row("Braid");
        GameDraft draft = row.ToDraft();
        Assert.AreEqual(_app.Draft("Braid") with { Cover = new CoverChoice.KeepCurrent() }, draft);
        Assert.IsTrue(File.Exists(row.CoverFile));

        Notice? problem = await _view.EditAsync(row, draft with { Title = "My Braid", SteamGridDbId = 7 });

        Assert.IsNull(problem);
        Assert.AreEqual(new Notice(NoticeKind.Success, $"Saved \u201CMy Braid\u201D. {Restart}", NoticeAction.RestartXboxApp), _app.LastNotice);
        Assert.AreEqual(7L, Row("My Braid").ToDraft().SteamGridDbId);
        Assert.AreEqual(row.CoverFile, Row("My Braid").CoverFile);
        Assert.IsTrue(_view.IsIdle);
    }

    [TestMethod]
    public async Task Edit_Fails_ReturnsWhy_SoTheFormCanReopen()
    {
        await _app.AddOursAsync("Braid", "Portal");
        await _view.LoadAsync();
        MyGameRow row = Row("Braid");
        GameDraft draft = row.ToDraft();

        Notice? duplicate = await _view.EditAsync(row, draft with { ExecutablePath = _app.Draft("Portal").ExecutablePath });
        Assert.Contains("Portal", duplicate!.Text);

        string broken = Path.Combine(_app.Root, "broken.png");
        File.WriteAllText(broken, "no image");
        Notice? image = await _view.EditAsync(row, draft with { Cover = new CoverChoice.LocalFile(broken) });
        Assert.AreEqual(ProblemMessages.Describe(new Core.Abstractions.InvalidImageException()), image!.Text);

        _app.Xbox.IsRunning = true;
        _app.Xbox.Closes = false;
        Notice? open = await _view.EditAsync(row, draft with { Title = "Other" });
        Assert.AreEqual(ProblemMessages.Describe(new LibraryException(LibraryProblem.XboxAppWouldNotClose)), open!.Text);

        CollectionAssert.AreEqual(new[] { "Braid", "Portal" }, Titles());
        Assert.IsTrue(Row("Braid").CanChange);
    }

    [TestMethod]
    public async Task Edit_GameIsGone_SaysSo_AndLeavesNothingToRetry()
    {
        await _app.AddOursAsync("Braid");
        await _view.LoadAsync();
        MyGameRow row = Row("Braid");
        await _app.Library.ApplyAsync(document => document.Remove(row.Id), CancellationToken.None);

        Notice? problem = await _view.EditAsync(row, row.ToDraft());

        Assert.IsNull(problem);
        Assert.AreEqual(new Notice(NoticeKind.Error, ProblemMessages.Describe(new GameGoneException())), _app.LastNotice);
        Assert.IsTrue(_view.IsEmpty);
        Assert.IsNull(_view.Find(row.Id));
    }

    [TestMethod]
    public async Task Remove_TakesTheGameOut_AndRunsAsLibraryWork()
    {
        await _app.AddOursAsync("Braid", "Portal");
        await _view.LoadAsync();
        TaskCompletionSource closed = new();
        _app.Xbox.CloseGate = closed.Task;

        Task removing = _view.RemoveAsync(Row("Braid"));

        Assert.IsTrue(_app.Work.IsRunning);
        Assert.IsFalse(_view.IsIdle);
        Assert.IsTrue(_view.Rows.All(row => !row.CanChange));
        closed.SetResult();
        await removing;
        CollectionAssert.AreEqual(new[] { "Portal" }, Titles());
        Assert.AreEqual(NoticeAction.RestartXboxApp, _app.LastNotice?.Action);
        Assert.Contains("Removed \u201CBraid\u201D", _app.LastNotice!.Text);
        Assert.IsTrue(Row("Portal").CanChange);
    }

    [TestMethod]
    public async Task Remove_Fails_IsReported_AndTheGameStays()
    {
        await _app.AddOursAsync("Braid");
        await _view.LoadAsync();
        _app.Xbox.IsRunning = true;
        _app.Xbox.Closes = false;

        await _view.RemoveAsync(Row("Braid"));

        Assert.AreEqual(NoticeKind.Error, _app.LastNotice?.Kind);
        CollectionAssert.AreEqual(new[] { "Braid" }, Titles());
    }

    [TestMethod]
    public async Task NewerState_IsExplained()
    {
        await _view.LoadAsync();
        Assert.IsFalse(_view.IsStateReadOnly);
        Directory.CreateDirectory(_app.StateFolder);
        File.WriteAllText(Path.Combine(_app.StateFolder, "state.json"), """{"version":2}""");
        MyGamesViewModel view = new(
            TestGames.Service(
                _app.Paths, _app.Library, new Core.Storage.StateStore(_app.StateFolder), new FakeDownloader(), _app.Time),
            new Core.Storage.StateStore(_app.StateFolder),
            _app.XboxApp,
            _app.Work,
            _app.Time,
            _app.Tell,
            NullLogger<MyGamesViewModel>.Instance);

        await view.LoadAsync();

        Assert.IsTrue(view.IsStateReadOnly);
    }

    [TestMethod]
    public async Task EditInForm_FailsWhileAnotherDialogIsOpen_ReopensAfterItWithTheProblemAndTheDraft()
    {
        await _app.AddOursAsync("Braid");
        await _view.LoadAsync();
        DialogTurns turns = new();
        TaskCompletionSource<string?> picker = new();
        TaskCompletionSource closing = new();
        List<EditForm> shown = [];
        _app.Xbox.IsRunning = true;
        _app.Xbox.Closes = false;
        _app.Xbox.CloseGate = closing.Task;

        Task editing = _view.EditInFormAsync(
            Row("Braid"),
            form => turns.AskInTurnAsync(() =>
            {
                shown.Add(form);
                return Task.FromResult(shown.Count == 1 ? form.Draft with { Title = "Typed" } : null);
            }),
            _ => Task.FromResult(true));
        Task<string?> other = turns.AskAsync(() => picker.Task);
        closing.SetResult();
        await Until(() => _view.IsIdle);
        Assert.HasCount(1, shown);

        picker.SetResult(null);
        await other;
        await editing.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.HasCount(2, shown);
        Assert.AreEqual("Typed", shown[1].Draft.Title);
        Assert.AreEqual(
            ProblemMessages.Describe(new LibraryException(LibraryProblem.XboxAppWouldNotClose)), shown[1].Problem?.Text);
    }

    [TestMethod]
    public async Task EditInForm_CannotReopen_ShowsTheProblemInTheWindow()
    {
        await _app.AddOursAsync("Braid", "Portal");
        await _view.LoadAsync();
        int opened = 0;

        await _view.EditInFormAsync(
            Row("Braid"),
            form => ++opened == 1
                ? Task.FromResult<GameDraft?>(form.Draft with { ExecutablePath = _app.Draft("Portal").ExecutablePath })
                : throw new InvalidOperationException("the window is gone"),
            _ => Task.FromResult(true));

        Assert.AreEqual(NoticeKind.Error, _app.LastNotice?.Kind);
        Assert.Contains("Portal", _app.LastNotice!.Text);
    }

    [TestMethod]
    public async Task EditInForm_NotConfirmed_GoesBackToTheForm_AndCancelEndsIt()
    {
        await _app.AddOursAsync("Braid");
        await _view.LoadAsync();
        List<EditForm> shown = [];

        await _view.EditInFormAsync(
            Row("Braid"),
            form =>
            {
                shown.Add(form);
                return Task.FromResult(shown.Count == 1 ? form.Draft with { Title = "Typed" } : null);
            },
            _ => Task.FromResult(false));

        Assert.HasCount(2, shown);
        Assert.AreEqual("Typed", shown[1].Draft.Title);
        Assert.IsNull(shown[1].Problem);
        CollectionAssert.AreEqual(new[] { "Braid" }, Titles());
    }

    private GameDraft WithHome(string name) => _app.Draft(name) with
    {
        Home = new HomeChoice.Remote(new Uri($"https://example.com/{name}.png"), null),
    };

    // Added while the setting was off, so Update pictures has something to do.
    private async Task AddOldAsync(params string[] names)
    {
        _app.State.Update(state => state with { UsesTwoPictures = false });
        await _app.Games.AddAsync(names.Select(WithHome).ToArray(), null, CancellationToken.None);
        _app.State.Update(state => state with { UsesTwoPictures = true });
        await _view.LoadAsync();
    }

    [TestMethod]
    public async Task UpdatePictures_ReportsBothOutcomes_AndEndsTheHint()
    {
        await AddOldAsync("Braid", "Portal");
        _app.Downloads.Failures[new Uri("https://example.com/Portal.png")] = new HttpRequestException("gone");
        Assert.IsTrue(_view.HasPictureHint);
        Assert.IsTrue(_view.CanUpdatePictures);

        await _view.UpdatePicturesAsync();

        Assert.AreEqual(
            new Notice(
                NoticeKind.Success,
                $"Updated the pictures of 1 game. These could not be updated and keep their old picture: Portal. {Restart}",
                NoticeAction.RestartXboxApp),
            _app.LastNotice);
        Assert.EndsWith(".svg", Row("Braid").CoverFile);
        Assert.EndsWith(".png", Row("Portal").CoverFile);
        Assert.IsFalse(_view.HasPictureHint);
        Assert.IsTrue(_view.IsIdle);
        Assert.IsTrue(new Core.Storage.StateStore(_app.StateFolder).Current.IsPictureHintDone);
    }

    [TestMethod]
    public async Task UpdatePictures_EveryGameFails_KeepsTheHint()
    {
        await AddOldAsync("Braid");
        _app.Downloads.Failures[new Uri("https://example.com/Braid.png")] = new HttpRequestException("gone");

        await _view.UpdatePicturesAsync();

        Assert.AreEqual(NoticeKind.Warning, _app.LastNotice?.Kind);
        Assert.IsTrue(_view.HasPictureHint);
    }

    [TestMethod]
    public async Task UpdatePictures_FoundWideArt_AsksToCheckTheLogo()
    {
        FakeHttp site = new(_ => FakeHttp.Json("{\"success\":true,\"data\":[{\"url\":\"https://example.com/wide.png\"}]}"));
        _app.State.ApiKey = "test-key-123";
        GameLibraryService games = TestGames.Service(
            _app.Paths, _app.Library, _app.State, _app.Downloads, _app.Time, new SteamGridDbProvider(new HttpClient(site), () => "test-key-123"));
        MyGamesViewModel view = new(
            games, _app.State, _app.XboxApp, _app.Work, _app.Time, _app.Tell, NullLogger<MyGamesViewModel>.Instance);
        await games.AddAsync([_app.Draft("Braid") with { SteamGridDbId = 7 }], null, CancellationToken.None);
        await view.LoadAsync();

        await view.UpdatePicturesAsync();

        Assert.AreEqual(
            "Updated the pictures of 1 game. Have a look at Home. If a logo is hard to read, open Edit and turn off "
            + $"Show the logo. {Restart}",
            _app.LastNotice?.Text);
    }

    [TestMethod]
    public async Task Filter_ShowsForALongList_WithoutAnyGameOfOurs()
    {
        foreach (int number in Enumerable.Range(1, 11))
        {
            await _app.AddTheirsAsync($"Game {number}");
        }

        await _view.LoadAsync();

        Assert.IsTrue(_view.HasFilter);
        Assert.IsTrue(_view.HasTools);
        Assert.IsFalse(_view.HasOurs);
    }

    [TestMethod]
    public async Task UpdatePictures_NothingToDo_SaysSo_AndLeavesTheXboxAppAlone()
    {
        await _app.AddOursAsync("Braid");
        await _view.LoadAsync();
        int closes = _app.Xbox.CloseCount;
        Assert.IsFalse(_view.HasPictureHint); // no wide art to use

        await _view.UpdatePicturesAsync();

        Assert.AreEqual(NoticeKind.Info, _app.LastNotice?.Kind);
        Assert.Contains("nothing was changed", _app.LastNotice!.Text);
        Assert.AreEqual(closes, _app.Xbox.CloseCount);
    }

    [TestMethod]
    public async Task UpdatePictures_CanBeStopped_AlsoByClosingTheWindow()
    {
        await AddOldAsync("Braid");
        _app.Downloads.Endless.Add(new Uri("https://example.com/Braid.png"));

        Task updating = _view.UpdatePicturesAsync();
        Assert.IsTrue(_view.Pictures.CanCancel);
        Assert.IsTrue(_view.IsBusy);
        Assert.IsFalse(Row("Braid").CanChange);
        await _app.Work.FinishAsync(); // what the window does when it closes
        await updating;

        Assert.AreEqual(new Notice(NoticeKind.Info, "Stopped. No pictures were changed."), _app.LastNotice);
        Assert.EndsWith(".png", Row("Braid").CoverFile);
        Assert.IsTrue(_view.HasPictureHint);
        Assert.IsTrue(Row("Braid").CanChange);
    }

    [TestMethod]
    public async Task PictureHint_OnceClosed_NeverComesBack()
    {
        await AddOldAsync("Braid");

        await _view.CloseHintAsync();
        await _view.LoadAsync();

        Assert.IsFalse(_view.HasPictureHint);
        Assert.IsTrue(_view.CanUpdatePictures);
    }

    [TestMethod]
    public async Task PictureHint_NotWithTheSettingOff_OrForOthersGames()
    {
        await _app.AddTheirsAsync("Doom");
        await _view.LoadAsync();
        Assert.IsFalse(_view.HasOurs || _view.HasPictureHint || _view.CanUpdatePictures);

        await AddOldAsync("Braid");
        _app.State.Update(state => state with { UsesTwoPictures = false });
        await _view.LoadAsync();
        Assert.IsFalse(_view.HasPictureHint);
        Assert.IsFalse(_view.UsesTwoPictures);
    }

    [TestMethod]
    public async Task Edit_StartsWithTheHomePictureTheFileHas_OrElseTheSavedOne()
    {
        HomeChoice home = WithHome("Braid").Home!;
        await AddOldAsync("Braid");
        Assert.AreEqual(home, Row("Braid").ToDraft().Home);

        await _view.UpdatePicturesAsync();

        Assert.AreEqual(new HomeChoice.KeepCurrent(home), Row("Braid").ToDraft().Home);
    }

    private static async Task Until(Func<bool> isTrue)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        while (!isTrue())
        {
            await Task.Delay(10, limit.Token);
        }
    }
}
