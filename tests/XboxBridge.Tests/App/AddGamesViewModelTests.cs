using Microsoft.Extensions.Logging.Abstractions;
using XboxBridge.App.Features.AddGames;
using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Games;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using XboxBridge.Tests.Artwork;
using XboxBridge.Tests.Games;
using XboxBridge.Tests.XboxLibrary;

namespace XboxBridge.Tests.App;

[TestClass]
public sealed class AddGamesViewModelTests
{
    private static readonly Uri CoverUrl = new("https://example.com/cover.png");

    private readonly string _root = Directory.CreateTempSubdirectory("xboxbridge-add-").FullName;
    private readonly FakeXboxApp _xbox = new();
    private readonly FakeDownloader _downloads = new();
    private readonly FakeSource _source = new();
    private readonly TitleArt _art = new();
    private readonly FakeArtProvider _steam = new(ArtSource.Steam);
    private readonly List<Notice?> _notices = [];
    private readonly LibraryWork _work = new();
    private readonly LibraryPaths _paths;
    private readonly StateStore _state;
    private readonly LibraryStore _library;
    private readonly FolderList _folders;
    private readonly XboxAppState _xboxApp;
    private readonly AddGamesViewModel _view;

    public AddGamesViewModelTests()
    {
        _paths = new LibraryPaths(
            Path.Combine(_root, "Library", "Custom.manifest"), Path.Combine(_root, "Images"), Path.Combine(_root, "Backups"));
        _library = new LibraryStore(_paths, _xbox, TimeProvider.System, NullLogger<LibraryStore>.Instance);
        _state = new StateStore(Path.Combine(_root, "State"));
        SteamGridDbProvider links = new(new HttpClient(new FakeHttp(_ => throw new HttpRequestException("offline"))), () => null);
        _folders = new FolderList(_state, Tell, NullLogger<FolderList>.Instance);
        _xboxApp = new XboxAppState(_xbox, _library, _work, Tell, NullLogger<XboxAppState>.Instance);
        _view = new AddGamesViewModel(
            [_source],
            new ReviewService([_art, _steam], links, _state, NullLogger<ReviewService>.Instance),
            new GameLibraryService(
                _library,
                _state,
                new CoverStore(_paths, _downloads, NullLogger<CoverStore>.Instance),
                TimeProvider.System,
                NullLogger<GameLibraryService>.Instance),
            _library,
            _folders,
            _xboxApp,
            _work,
            Tell,
            NullLogger<AddGamesViewModel>.Instance);
    }

    private Notice? LastNotice => _notices.LastOrDefault();

    private void Tell(Notice? notice)
    {
        lock (_notices)
        {
            _notices.Add(notice);
        }
    }

    [TestCleanup]
    public void DeleteTree() => Directory.Delete(_root, true);

    private ScannedGame Game(string name, bool isAmbiguous = false, params string[] executables) => new(
        Path.Combine(_root, name),
        name,
        (executables.Length > 0 ? executables : [name + ".exe"])
            .Select(file => new ExecutableCandidate(Path.Combine(_root, name, file), 90)).ToArray(),
        isAmbiguous);

    private GameDraft Draft(string name, string arguments = "") =>
        new(name, Path.Combine(_root, name, name + ".exe"), arguments, null, new CoverChoice.Remote(CoverUrl));

    private GameRow Row(string title) => _view.Rows.Single(row => row.Title == title);

    private string[] Titles() => _view.Rows.Select(row => row.Title).ToArray();

    [TestMethod]
    public async Task Scan_TicksOnlyReadyGames_InScanOrder()
    {
        _source.Games = [Game("Portal"), Game("Braid", isAmbiguous: true), Game("Unknown")];
        _art.WithoutCover.Add("Unknown");

        await _view.ScanAsync();

        CollectionAssert.AreEqual(new[] { "Portal", "Braid", "Unknown" }, Titles());
        CollectionAssert.AreEqual(
            new[] { ReviewStatus.Ready, ReviewStatus.CheckMatch, ReviewStatus.NoCover },
            _view.Rows.Select(row => row.Status).ToArray());
        CollectionAssert.AreEqual(new[] { true, false, false }, _view.Rows.Select(row => row.IsSelected).ToArray());
        Assert.AreEqual("1 of 3 selected", _view.SelectedText);
        Assert.IsTrue(_view.CanAdd);
    }

    [TestMethod]
    public async Task AlreadyAdded_CannotBeTicked()
    {
        _source.Games = [Game("Portal")];
        await _library.ApplyAsync(
            document => document.Add(
                new LibraryEntry(Guid.NewGuid(), "Portal", Draft("Portal").ExecutablePath, "-old", @"C:\a.png"), DateTimeOffset.UnixEpoch),
            CancellationToken.None);
        await _view.ScanAsync();
        GameRow row = Row("Portal");

        row.IsSelected = true;

        Assert.AreEqual(ReviewStatus.AlreadyAdded, row.Status);
        Assert.IsFalse(row.IsSelected);
        Assert.IsFalse(_view.CanAdd);
    }

    [TestMethod]
    public async Task Rescan_KeepsEditedAndHandMadeRows_AndDropsWhatIsGone()
    {
        _source.Games = [Game("Portal"), Game("Braid"), Game("Gone")];
        await _view.ScanAsync();
        await _view.EditAsync(Row("Braid"), Draft("Braid") with { Title = "My Braid" });
        await _view.AddByHandAsync(Draft("Doom"));

        _source.Games = [Game("Braid"), Game("New"), Game("Portal")];
        await _view.ScanAsync();

        CollectionAssert.AreEqual(new[] { "My Braid", "New", "Portal", "Doom" }, Titles());
        Assert.IsTrue(Row("My Braid").IsSelected);
        Assert.AreEqual(ReviewStatus.Ready, Row("My Braid").Status);
    }

    [TestMethod]
    public async Task Rescan_FindsAGameAddedByHand_ShowsItOnce()
    {
        await _view.AddByHandAsync(Draft("Portal") with { Title = "Mine" });
        _source.Games = [Game("Portal")];

        await _view.ScanAsync();

        CollectionAssert.AreEqual(new[] { "Mine" }, Titles());
    }

    [TestMethod]
    public async Task Rescan_KeepsTheUsersTicks()
    {
        _source.Games = [Game("Portal"), Game("Braid", isAmbiguous: true)];
        await _view.ScanAsync();
        Row("Portal").IsSelected = false;
        Row("Braid").IsSelected = true;

        await _view.ScanAsync();

        Assert.IsFalse(Row("Portal").IsSelected);
        Assert.IsTrue(Row("Braid").IsSelected);
    }

    [TestMethod]
    public async Task Edit_MakesTheRowReadyAndTicked()
    {
        _source.Games = [Game("Braid", isAmbiguous: true)];
        await _view.ScanAsync();

        await _view.EditAsync(Row("Braid"), Draft("Braid"));

        Assert.AreEqual(ReviewStatus.Ready, Row("Braid").Status);
        Assert.IsTrue(Row("Braid").IsSelected);
        Assert.AreEqual("Braid, Ready, Braid.exe, selected", Row("Braid").Summary);
    }

    [TestMethod]
    public async Task AddByHand_SameProgramAndArguments_UpdatesTheRow()
    {
        await _view.AddByHandAsync(Draft("Portal"));
        await _view.AddByHandAsync(Draft("Portal") with { Title = "Better" });
        await _view.AddByHandAsync(Draft("Portal", "-other"));

        CollectionAssert.AreEqual(new[] { "Better", "Portal" }, Titles());
    }

    [TestMethod]
    public async Task Scan_ReviewsFourAtOnce_AndShowsRowsAtOnce()
    {
        _source.Games = Enumerable.Range(1, 9).Select(number => Game($"Game {number}")).ToArray();
        _art.Gate = new TaskCompletionSource();
        Task scan = _view.ScanAsync();
        await Until(() => _art.Running == 4);

        Assert.HasCount(9, _view.Rows);
        Assert.IsTrue(_view.Rows.All(row => row is { IsLookingUp: true, CanSelect: false }));
        Assert.AreEqual("Looking up...", _view.Rows[0].StatusText);

        _art.Gate.SetResult();
        await scan;
        Assert.AreEqual(4, _art.MostAtOnce);
        Assert.IsTrue(_view.Rows.All(row => row.Status is ReviewStatus.Ready));
    }

    [TestMethod]
    public async Task Scan_Cancelled_StopsAndLeavesNoUnfinishedRows()
    {
        _source.Games = [Game("Portal")];
        await _view.ScanAsync();
        _source.Games = [Game("Portal"), Game("Braid")];
        _art.Gate = new TaskCompletionSource();
        Task scan = _view.ScanAsync();
        await Until(() => _art.Running == 2);

        _view.Cancel();
        await scan.WaitAsync(TimeSpan.FromSeconds(5));

        CollectionAssert.AreEqual(new[] { "Portal" }, Titles());
        Assert.IsFalse(Row("Portal").IsLookingUp);
        Assert.IsTrue(Row("Portal").IsSelected);
        Assert.IsTrue(_view.IsIdle);
    }

    [TestMethod]
    public async Task Scan_RejectedKey_IsToldOncePerScan()
    {
        _source.Games = [Game("Portal"), Game("Braid")];
        _art.Failure = new InvalidApiKeyException();

        await _view.ScanAsync();
        Assert.AreEqual(NoticeAction.OpenSettings, Assert.ContainsSingle(_notices.OfType<Notice>()).Action);

        await _view.ScanAsync();
        Assert.HasCount(2, _notices.OfType<Notice>());
    }

    [TestMethod]
    public async Task Scan_SiteThatDoesNotAnswer_IsToldOnce()
    {
        _source.Games = Enumerable.Range(1, 9).Select(number => Game($"Game {number}")).ToArray();
        _art.Failure = new TaskCanceledException("slow", new TimeoutException());

        await _view.ScanAsync();

        Assert.AreEqual(
            new Notice(
                NoticeKind.Warning, "SteamGridDB did not answer, so some covers or matches may be missing. Scan again later."),
            Assert.ContainsSingle(_notices.OfType<Notice>()));

        _art.Failure = null;
        await _view.ScanAsync();
        Assert.IsTrue(_view.Rows.All(row => row.Status is ReviewStatus.Ready));
        Assert.HasCount(1, _notices.OfType<Notice>());
    }

    [TestMethod]
    public async Task Scan_Offline_SaysSo()
    {
        _source.Games = [Game("Portal")];
        _art.Failure = new HttpRequestException(HttpRequestError.NameResolutionError);
        _steam.SearchFailure = _art.Failure;

        await _view.ScanAsync();

        Assert.AreEqual(
            "You seem to be offline, so covers and matches could not be looked up. "
            + "Check your internet connection, then scan again later.",
            Assert.ContainsSingle(_notices.OfType<Notice>()).Text);
    }

    [TestMethod]
    public async Task Scan_SeveralProblems_AreOneMessage()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.ManifestFile)!);
        File.WriteAllText(_paths.ManifestFile, """{"version":99}""");
        _source.Games = [Game("Portal")];
        _source.Skipped = [@"D:\One", @"D:\Two"];
        _art.Failure = new InvalidApiKeyException();
        _steam.SearchFailure = new HttpRequestException("down");

        await _view.ScanAsync();

        Notice notice = Assert.ContainsSingle(_notices.OfType<Notice>());
        Assert.AreEqual((NoticeKind.Warning, NoticeAction.OpenSettings), (notice.Kind, notice.Action));
        Assert.Contains(ProblemMessages.Describe(new LibraryException(LibraryProblem.UnsupportedFormat)), notice.Text);
        Assert.Contains(@"These folders could not be read and were skipped: D:\One, D:\Two.", notice.Text);
        Assert.Contains("did not accept your API key", notice.Text);
        Assert.Contains("Steam did not answer", notice.Text);
    }

    [TestMethod]
    public async Task Scan_NothingFoundBecauseOfASkippedFolder_SaysBoth()
    {
        _source.Skipped = [@"D:\One"];

        await _view.ScanAsync();

        Notice notice = Assert.ContainsSingle(_notices.OfType<Notice>());
        Assert.AreEqual(NoticeKind.Warning, notice.Kind);
        Assert.StartsWith(@"This folder could not be read and was skipped: D:\One. No games were found", notice.Text);
    }

    [TestMethod]
    public async Task Scan_AlreadyAddedGame_ShowsItsOwnTitleAndImage()
    {
        const string Image = @"C:\Covers\mine.png";
        _source.Games = [Game("Portal")];
        await _library.ApplyAsync(
            document => document.Add(
                new LibraryEntry(Guid.NewGuid(), "My Portal", Draft("Portal").ExecutablePath, "", Image), DateTimeOffset.UnixEpoch),
            CancellationToken.None);

        await _view.ScanAsync();

        Assert.AreEqual(new ImageRequest(new Uri(Image)), Row("My Portal").Image);
        Assert.AreEqual(0, _art.MostAtOnce);
    }

    [TestMethod]
    public async Task Scan_SourceFails_IsReported()
    {
        _source.Failure = new IOException("disk");

        await _view.ScanAsync();

        Assert.AreEqual(NoticeKind.Error, LastNotice?.Kind);
        Assert.IsTrue(_view.IsIdle);
    }

    [TestMethod]
    public async Task Add_NamesIconCoversAndSkippedGames_AndMarksRows()
    {
        Uri broken = new("https://example.com/broken.png");
        _downloads.Failures[broken] = new HttpRequestException("404");
        await _view.AddByHandAsync(Draft("Portal"));
        await _view.AddByHandAsync(Draft("Braid") with { Cover = new CoverChoice.Remote(broken) });
        await _view.AddByHandAsync(Draft("Fez") with { Cover = new CoverChoice.ExecutableIcon() });
        await _view.AddByHandAsync(Draft("Doom"));
        await _library.ApplyAsync(
            document => document.Add(
                new LibraryEntry(Guid.NewGuid(), "Doom", Draft("Doom").ExecutablePath, "", @"C:\a.png"), DateTimeOffset.UnixEpoch),
            CancellationToken.None);

        await _view.AddAsync();

        Assert.AreEqual(NoticeKind.Success, LastNotice!.Kind);
        Assert.AreEqual(NoticeAction.RestartXboxApp, LastNotice.Action);
        Assert.AreEqual(
            "Added 3 games to the Xbox app. These got the program's icon as their cover: Fez, Braid. "
            + "These were skipped, because they are already there: Doom. "
            + "If your Library looks empty, restart the Xbox app. Your games are safe.",
            LastNotice.Text);
        Assert.IsTrue(_view.Rows.All(row => row is { Status: ReviewStatus.AlreadyAdded, IsSelected: false }));
    }

    [TestMethod]
    public async Task Add_XboxAppWouldNotCloseAfterSaving_ShowsTheProblemAndTheRealStatus()
    {
        await _view.AddByHandAsync(Draft("Portal"));
        _xbox.Relaunches = 1;
        _xbox.RelaunchWhen = () => File.Exists(_paths.ManifestFile);
        _xbox.OnClose = count => _xbox.Closes = count == 1;

        await _view.AddAsync();

        Assert.AreEqual(
            new Notice(NoticeKind.Error, ProblemMessages.Describe(new LibraryException(LibraryProblem.XboxAppWouldNotClose))),
            LastNotice);
        Assert.AreEqual(ReviewStatus.AlreadyAdded, Row("Portal").Status);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Add_LibraryIsGoneButABackupHoldsGames_AsksFirst(bool mayStartNew)
    {
        await _view.AddByHandAsync(Draft("Portal"));
        await _view.AddAsync();
        await _view.AddByHandAsync(Draft("Braid"));
        await _view.AddAsync();
        File.Delete(_paths.ManifestFile);
        await _view.AddByHandAsync(Draft("Doom"));
        _notices.Clear();
        int questions = 0;

        await _view.AddAsync(() =>
        {
            questions++;
            Assert.IsFalse(_work.IsRunning, "Closing the window would wait for the answer.");
            Assert.IsTrue(_view.IsIdle);
            return Task.FromResult(mayStartNew);
        });

        Assert.AreEqual(1, questions);
        Assert.AreEqual(mayStartNew, File.Exists(_paths.ManifestFile));
        Assert.AreEqual(mayStartNew ? NoticeKind.Success : null, LastNotice?.Kind);
        Assert.AreEqual(mayStartNew ? ReviewStatus.AlreadyAdded : ReviewStatus.Ready, Row("Doom").Status);
        Assert.AreEqual(!mayStartNew, Row("Doom").IsSelected);
    }

    [TestMethod]
    public async Task Add_WithARepeatedGame_CannotBeCancelledOnceItWrites()
    {
        await _view.AddByHandAsync(Draft("Portal"));
        await _view.AddByHandAsync(Draft("Braid"));
        await _view.EditAsync(Row("Braid"), Draft("Portal") with { Title = "Twin" });
        bool isLocked = false;
        _xbox.OnClose = _ => isLocked = SpinWait.SpinUntil(() => !_view.CanCancel, TimeSpan.FromSeconds(3));

        await _view.AddAsync();

        Assert.IsTrue(isLocked);
        Assert.Contains("Added 1 game ", LastNotice!.Text);
    }

    [TestMethod]
    public async Task Closing_WhilePreparingCovers_StopsAndAddsNothing()
    {
        await _view.AddByHandAsync(Draft("Portal"));
        _downloads.Endless.Add(CoverUrl);
        Task add = _view.AddAsync();
        await Until(() => _downloads.Count == 1);

        await _work.FinishAsync().WaitAsync(TimeSpan.FromSeconds(5));

        await add;
        Assert.IsFalse(File.Exists(_paths.ManifestFile));
    }

    [TestMethod]
    public async Task Closing_WhileWriting_WaitsForTheGameToBeAdded()
    {
        await _view.AddByHandAsync(Draft("Portal"));
        TaskCompletionSource closed = new();
        _xbox.CloseGate = closed.Task;
        Task add = _view.AddAsync();
        await Until(() => _xbox.CloseCount == 1 && !_view.CanCancel);

        Task finish = _work.FinishAsync();
        Assert.IsFalse(finish.IsCompleted);
        closed.SetResult();
        await finish.WaitAsync(TimeSpan.FromSeconds(5));

        await add;
        Assert.AreEqual("Portal", Assert.ContainsSingle(_library.Read().Entries).Title);
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public void Ticking_AnnouncesTheRowAgain()
    {
        GameRow row = new(Draft("Portal"));
        List<string?> changed = [];
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        row.IsSelected = false;

        CollectionAssert.Contains(changed, nameof(GameRow.Summary));
        Assert.EndsWith("not selected", row.Summary);
    }

    [TestMethod]
    public async Task Add_Cancelled_AddsNothing()
    {
        await _view.AddByHandAsync(Draft("Portal"));
        _downloads.Endless.Add(CoverUrl);
        Task add = _view.AddAsync();
        await Until(() => _downloads.Count == 1);
        Assert.IsTrue(_view.CanCancel);

        _view.Cancel();
        await add.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(NoticeKind.Info, LastNotice?.Kind);
        Assert.IsFalse(File.Exists(_paths.ManifestFile));
        Assert.IsTrue(Row("Portal").IsSelected);
    }

    [TestMethod]
    public async Task ComingBack_FollowsTheLibrary()
    {
        _source.Games = [Game("Portal", isAmbiguous: true)];
        await _view.ScanAsync();
        Row("Portal").IsSelected = true;
        await _view.AddAsync();
        Assert.AreEqual(ReviewStatus.AlreadyAdded, Row("Portal").Status);

        await _library.ApplyAsync(document => document.Remove(document.Entries[0].Id), CancellationToken.None);
        await _view.LoadAsync();

        Assert.AreEqual(ReviewStatus.Removed, Row("Portal").Status);
        Assert.IsFalse(Row("Portal").IsSelected);
    }

    [TestMethod]
    public async Task RemovedGame_IsNotTicked_UntilTheUserTicksIt()
    {
        _source.Games = [Game("Portal")];
        await _view.ScanAsync();
        await _view.AddAsync();
        await _library.ApplyAsync(document => document.Remove(document.Entries[0].Id), CancellationToken.None);

        await _view.ScanAsync();

        GameRow row = Row("Portal");
        Assert.IsFalse(row.IsSelected);
        Assert.AreEqual("Portal, Removed earlier (Tick it to add it again.), Portal.exe, not selected", row.Summary);

        row.IsSelected = true;
        await _view.AddAsync();
        Assert.AreEqual(ReviewStatus.AlreadyAdded, row.Status);
        Assert.HasCount(1, _library.Read().Entries);
    }

    [TestMethod]
    public async Task Scan_LibraryCannotBeRead_DoesNotCallOurGamesRemoved()
    {
        _source.Games = [Game("Portal")];
        await _view.ScanAsync();
        await _view.AddAsync();
        string good = File.ReadAllText(_paths.ManifestFile);
        File.WriteAllText(_paths.ManifestFile, """{"version":99}""");

        await _view.ScanAsync();
        Assert.AreEqual(ReviewStatus.AlreadyAdded, Row("Portal").Status);

        File.WriteAllText(_paths.ManifestFile, good);
        await _view.LoadAsync();
        Assert.AreEqual(ReviewStatus.AlreadyAdded, Row("Portal").Status);
    }

    [TestMethod]
    public async Task XboxAppMissing_CanScanButNotAdd_UntilItIsThere()
    {
        _source.Games = [Game("Portal")];
        await _folders.AddAsync(_root);
        _xbox.IsInstalled = false;
        await _xboxApp.RefreshAsync();
        Assert.IsTrue(_view.CanScan);
        await _view.ScanAsync();
        Assert.IsFalse(_view.CanAdd);
        List<string?> changed = [];
        _view.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _xbox.IsInstalled = true;
        await _xboxApp.RefreshAsync();

        Assert.IsTrue(_view.CanAdd);
        CollectionAssert.Contains(changed, nameof(_view.CanAdd));
    }

    [TestMethod]
    public async Task Executable_CountsTheOthers()
    {
        _source.Games = [Game("Portal", false, @"bin\portal.exe", "a.exe", "b.exe"), Game("Braid", false, "braid.exe", "c.exe")];

        await _view.ScanAsync();

        Assert.AreEqual(@"bin\portal.exe (2 others)", Row("Portal").Executable);
        Assert.AreEqual("braid.exe (1 other)", Row("Braid").Executable);
    }

    private static async Task Until(Func<bool> isTrue)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        while (!isTrue())
        {
            await Task.Delay(10, limit.Token);
        }
    }

    private sealed class FakeSource : IGameSource
    {
        public IReadOnlyList<ScannedGame> Games { get; set; } = [];

        public IReadOnlyList<string> Skipped { get; set; } = [];

        public Exception? Failure { get; set; }

        public Task<FoundGames> FindAsync(CancellationToken ct) =>
            Failure is null ? Task.FromResult(new FoundGames(Games, Skipped)) : Task.FromException<FoundGames>(Failure);
    }

    // Knows every game by its exact title.
    private sealed class TitleArt : IArtProvider
    {
        private readonly Lock _gate = new();

        public ArtSource Source => ArtSource.SteamGridDb;

        public HashSet<string> WithoutCover { get; } = [];

        public Exception? Failure { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        public int Running { get; private set; }

        public int MostAtOnce { get; private set; }

        public async Task<IReadOnlyList<GameMatch>> SearchAsync(string text, CancellationToken ct)
        {
            lock (_gate)
            {
                MostAtOnce = Math.Max(MostAtOnce, ++Running);
            }

            try
            {
                await (Gate?.Task ?? Task.CompletedTask).WaitAsync(ct);
                return Failure is null
                    ? [new GameMatch(Source, WithoutCover.Contains(text) ? 1 : 2, text, null)]
                    : throw Failure;
            }
            finally
            {
                lock (_gate)
                {
                    Running--;
                }
            }
        }

        public Task<IReadOnlyList<CoverOption>> CoversAsync(long gameId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CoverOption>>(gameId == 1 ? [] : [new CoverOption(CoverUrl, CoverUrl, 512, 512)]);

        public Task<IReadOnlyList<CoverOption>> WideArtAsync(long gameId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<CoverOption>> LogosAsync(long gameId, CancellationToken ct) => throw new NotSupportedException();
    }
}
