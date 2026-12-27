using System.Drawing;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Games;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using XboxBridge.Tests.Artwork;
using XboxBridge.Tests.XboxLibrary;

namespace XboxBridge.Tests.Games;

[TestClass]
public sealed class GameLibraryServiceTests
{
    private readonly string _root = Directory.CreateTempSubdirectory("xboxbridge-games-").FullName;
    private readonly FakeXboxApp _xbox = new();
    private readonly FakeDownloader _downloads = new();
    private readonly LibraryPaths _paths;
    private readonly LibraryStore _library;
    private readonly StateStore _state;
    private readonly GameLibraryService _service;

    public GameLibraryServiceTests()
    {
        _paths = new LibraryPaths(
            Path.Combine(_root, "Library", "Custom.manifest"),
            Path.Combine(_root, "Images"),
            Path.Combine(_root, "Backups"));
        _library = new LibraryStore(_paths, _xbox, TimeProvider.System, NullLogger<LibraryStore>.Instance);
        _state = new StateStore(StateFolder);
        _service = CreateService(_state);
    }

    private string StateFolder => Path.Combine(_root, "State");

    [TestCleanup]
    public void DeleteTree() => Directory.Delete(_root, true);

    private GameLibraryService CreateService(StateStore state) => TestGames.Service(_paths, _library, state, _downloads);

    private static Uri Url(string name) => new($"https://example.com/{name}.png");

    private GameDraft Draft(string name, CoverChoice? cover = null, long? link = null) =>
        new(name, Path.Combine(_root, "Games", name, name + ".exe"), "", link, cover ?? new CoverChoice.Remote(Url(name)));

    private Task<AddResult> Add(params GameDraft[] drafts) => _service.AddAsync(drafts, null, CancellationToken.None);

    private Task Edit(Guid id, GameDraft draft) => _service.EditAsync(id, draft, CancellationToken.None);

    private Task Remove(Guid id) => _service.RemoveAsync(id, CancellationToken.None);

    private LibraryEntry Entry(string title) => _library.Read().Entries.Single(entry => entry.Title == title);

    private string[] Images() => Directory.Exists(_paths.ImagesFolder) ? Directory.GetFiles(_paths.ImagesFolder) : [];

    private async Task<LibraryEntry> AddByUser(string title)
    {
        LibraryEntry entry = new(Guid.NewGuid(), title, $@"D:\{title}\{title}.exe", "", $@"C:\{title}.png");
        await _library.ApplyAsync(document => document.Add(entry, DateTimeOffset.UnixEpoch), CancellationToken.None);
        return entry;
    }

    // After a restart, with every artwork site out of reach.
    private Task<ReviewItem> Rescan(params string[] executables)
    {
        FakeHttp offline = new(_ => throw new HttpRequestException("offline"));
        ReviewService review = new(
            [], new SteamGridDbProvider(new HttpClient(offline), () => "test-key-123"), new StateStore(StateFolder), NullLogger<ReviewService>.Instance);
        ScannedGame game = new(
            Path.GetDirectoryName(executables[0])!,
            "Portal",
            executables.Select((path, index) => new ExecutableCandidate(path, 90 - index)).ToArray(),
            false);
        return review.ReviewAsync(game, _library.Read().Entries, new ArtSites(), CancellationToken.None);
    }

    // The app comes back after the edit is written, and then does not close.
    private void FailToCloseOnceSaved(string title)
    {
        int closes = _xbox.CloseCount;
        _xbox.Relaunches = 1;
        _xbox.RelaunchWhen = () => File.ReadAllText(_paths.ManifestFile).Contains(title);
        _xbox.OnClose = count => _xbox.Closes = count == closes + 1;
    }

    // Reading still works; replacing the file does not.
    private FileStream LockManifest() => new(_paths.ManifestFile, FileMode.Open, FileAccess.Read, FileShare.Read);

    [TestMethod]
    public async Task Add_WritesCoversAndEntries()
    {
        string[] imagesAtClose = [];
        int ownedAtClose = 0;
        _xbox.OnClose = _ =>
        {
            imagesAtClose = Images();
            ownedAtClose = new StateStore(StateFolder).Current.Owned.Count;
        };
        List<AddProgress> progress = [];

        AddResult result = await _service.AddAsync(
            [Draft("Portal", link: 7), Draft("Doom")], new SyncProgress(progress), CancellationToken.None);

        Assert.AreEqual(2, result.Added);
        Assert.IsEmpty(result.UsedIconInstead);
        Assert.IsEmpty(result.Skipped);
        LibraryEntry portal = Entry("Portal");
        Assert.AreEqual(Draft("Portal").ExecutablePath, portal.ExecutablePath);
        Assert.MatchesRegex(new Regex($"^xboxbridge-{portal.Id:D}-[0-9a-f]+\\.png$"), Path.GetFileName(portal.ImagePath));
        Assert.Contains(portal.ImagePath, imagesAtClose);
        Assert.HasCount(2, imagesAtClose);
        Assert.AreEqual(2, ownedAtClose);
        Assert.AreEqual(7, _state.Current.Links[GameKey.For(portal.ExecutablePath, "")]);
        CollectionAssert.AreEquivalent(new[] { new AddProgress(1, 2), new AddProgress(2, 2) }, progress);
    }

    [TestMethod]
    public async Task Add_OneDownloadFails_AddsAllWithIcon()
    {
        _downloads.Failures[Url("Doom")] = new HttpRequestException("gone");

        AddResult result = await Add(Draft("Portal"), Draft("Doom"), Draft("Quake"));

        Assert.AreEqual(3, result.Added);
        CollectionAssert.AreEqual(new[] { "Doom" }, result.UsedIconInstead.ToArray());
        Assert.IsTrue(File.Exists(Entry("Doom").ImagePath));
    }

    [TestMethod]
    public async Task Add_BadImages_UseTheIcon()
    {
        string notImage = Path.Combine(_root, "notes.png");
        File.WriteAllText(notImage, "text");
        string huge = Path.Combine(_root, "huge.png");
        using (FileStream stream = File.Create(huge))
        {
            stream.SetLength(20 * 1024 * 1024 + 1);
        }

        _downloads.Failures[Url("Slow")] = new TaskCanceledException("slow", new TimeoutException());

        AddResult result = await Add(
            Draft("Bad", new CoverChoice.LocalFile(notImage)),
            Draft("Huge", new CoverChoice.LocalFile(huge)),
            Draft("Gone", new CoverChoice.LocalFile(Path.Combine(_root, "missing.png"))),
            Draft("Slow"),
            Draft("Chosen", new CoverChoice.ExecutableIcon()));

        Assert.AreEqual(5, result.Added);
        CollectionAssert.AreEquivalent(new[] { "Bad", "Huge", "Gone", "Slow" }, result.UsedIconInstead.ToArray());
    }

    [TestMethod]
    public async Task Add_HomePicture_SurvivesABadLogo()
    {
        _downloads.Failures[Url("logo")] = new HttpRequestException("gone");
        _downloads.Images[Url("text")] = "text"u8.ToArray();

        AddResult result = await Add(
            Draft("Portal") with { Home = new HomeChoice.Remote(Url("art"), Url("logo")) },
            Draft("Doom") with { Home = new HomeChoice.Remote(Url("art"), Url("text")) });

        Assert.IsEmpty(result.UsedIconInstead);
        Assert.IsTrue(CoverStore.HasTwoPictures(Entry("Portal").ImagePath));
        Assert.IsTrue(CoverStore.HasTwoPictures(Entry("Doom").ImagePath));
    }

    [TestMethod]
    public async Task Add_FetchesAtMostFourAtATime()
    {
        _downloads.Delay = TimeSpan.FromMilliseconds(30);

        await Add(Enumerable.Range(1, 9).Select(number => Draft($"Game{number}")).ToArray());

        Assert.IsInRange(2, 4, _downloads.MostAtOnce);
    }

    [TestMethod]
    public async Task Add_SameExecutableTwice_AddsOnce()
    {
        GameDraft again = Draft("Portal") with { Title = "Again", ExecutablePath = Draft("Portal").ExecutablePath.ToUpperInvariant() };

        AddResult result = await Add(Draft("Portal"), again);

        Assert.AreEqual(1, result.Added);
        CollectionAssert.AreEqual(new[] { "Again" }, result.Skipped.ToArray());
        Assert.HasCount(1, _library.Read().Entries);
    }

    [TestMethod]
    public async Task Add_ClickedTwice_AddsOnce()
    {
        AddResult[] results = await Task.WhenAll(Add(Draft("Portal")), Add(Draft("Portal")));

        Assert.AreEqual(1, results.Sum(result => result.Added));
        Assert.HasCount(1, _library.Read().Entries);
        Assert.HasCount(1, Images());
    }

    [TestMethod]
    public async Task Add_AlreadyInLibrary_IsSkipped()
    {
        await Add(Draft("Portal"));
        int closes = _xbox.CloseCount;

        AddResult result = await Add(Draft("Portal"));

        Assert.AreEqual(0, result.Added);
        CollectionAssert.AreEqual(new[] { "Portal" }, result.Skipped.ToArray());
        Assert.AreEqual(closes, _xbox.CloseCount);
        Assert.HasCount(1, _state.Current.Owned);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    public async Task Add_LibraryIsGoneButABackupHoldsGames_AsksBeforeStartingANewOne(string? content)
    {
        await Add(Draft("Portal"));
        await Add(Draft("Doom")); // the backup from before this one holds Portal
        File.Delete(_paths.ManifestFile);
        if (content is not null)
        {
            File.WriteAllText(_paths.ManifestFile, content);
        }

        int downloads = _downloads.Count;
        int closes = _xbox.CloseCount;

        LibraryException error = await Assert.ThrowsExactlyAsync<LibraryException>(() => Add(Draft("Quake")));

        Assert.AreEqual(LibraryProblem.Lost, error.Problem);
        Assert.AreEqual((downloads, closes), (_downloads.Count, _xbox.CloseCount));
        Assert.HasCount(2, _state.Current.Owned);

        await _service.AddAsync([Draft("Quake")], null, CancellationToken.None, mayStartNew: true);
        Assert.AreEqual("Quake", Assert.ContainsSingle(_library.Read().Entries).Title);
    }

    [TestMethod]
    public async Task Add_LibraryIsDamaged_SaysSo_AndChangesNothing()
    {
        await Add(Draft("Portal"));
        File.WriteAllText(_paths.ManifestFile, "{");

        LibraryException error = await Assert.ThrowsExactlyAsync<LibraryException>(() => Add(Draft("Quake")));

        Assert.AreEqual(LibraryProblem.Damaged, error.Problem);
        Assert.AreEqual("{", File.ReadAllText(_paths.ManifestFile));
    }

    [TestMethod]
    public async Task Add_XboxAppSavesTheSameGameOnClosing_IsSkipped()
    {
        LibraryEntry theirs = new(Guid.NewGuid(), "Theirs", Draft("Portal").ExecutablePath, "", "");
        _xbox.OnClose = _ =>
        {
            LibraryDocument document = LibraryDocument.Parse(null);
            document.Add(theirs, DateTimeOffset.UnixEpoch);
            Directory.CreateDirectory(Path.GetDirectoryName(_paths.ManifestFile)!);
            File.WriteAllText(_paths.ManifestFile, document.ToJson());
        };

        AddResult result = await Add(Draft("Portal"), Draft("Doom"));

        Assert.AreEqual(1, result.Added);
        CollectionAssert.AreEqual(new[] { "Portal" }, result.Skipped.ToArray());
        Assert.HasCount(1, Images());
        Assert.HasCount(1, _state.Current.Owned);
        Assert.HasCount(2, _library.Read().Entries);
    }

    [TestMethod]
    public async Task Add_LibraryWriteFails_RemovesNewCovers()
    {
        await Add(Draft("Portal"));
        string kept = Entry("Portal").ImagePath;
        using (LockManifest())
        {
            LibraryException error = await Assert.ThrowsExactlyAsync<LibraryException>(() => Add(Draft("Doom")));
            Assert.AreEqual(LibraryProblem.CannotWrite, error.Problem);
        }

        CollectionAssert.AreEqual(new[] { kept }, Images());
        Assert.HasCount(1, _state.Current.Owned);
    }

    [TestMethod]
    public async Task Add_FailsAfterSaving_KeepsCoversAndOwnership()
    {
        _xbox.Relaunches = 1;
        _xbox.RelaunchWhen = () => File.Exists(_paths.ManifestFile);
        _xbox.OnClose = count => _xbox.Closes = count == 1;

        LibraryException error = await Assert.ThrowsExactlyAsync<LibraryException>(() => Add(Draft("Portal")));

        Assert.AreEqual(LibraryProblem.XboxAppWouldNotClose, error.Problem);
        Assert.IsTrue(File.Exists(Entry("Portal").ImagePath));
        Assert.IsTrue(_service.List().Single().IsOurs);
    }

    [TestMethod]
    public async Task Add_LibraryUnreadableAfterFailure_KeepsNewCovers()
    {
        await Add(Draft("Portal"));
        _xbox.OnClose = _ =>
        {
            File.WriteAllText(_paths.ManifestFile, """{"version":99}""");
        };

        await Assert.ThrowsExactlyAsync<LibraryException>(() => Add(Draft("Doom")));

        Assert.HasCount(2, Images());
        Assert.HasCount(2, _state.Current.Owned);
    }

    [TestMethod]
    public async Task Add_WithoutXboxApp_CreatesNothing()
    {
        _xbox.IsInstalled = false;

        LibraryException error = await Assert.ThrowsExactlyAsync<LibraryException>(() => Add(Draft("Portal")));

        Assert.AreEqual(LibraryProblem.XboxAppMissing, error.Problem);
        Assert.IsEmpty(Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    public async Task Add_StateFromANewerVersion_IsRefused()
    {
        Directory.CreateDirectory(StateFolder);
        File.WriteAllText(Path.Combine(StateFolder, "state.json"), """{"version":2}""");

        await Assert.ThrowsExactlyAsync<StateReadOnlyException>(() => Add(Draft("Portal")));

        Assert.IsFalse(File.Exists(_paths.ManifestFile));
    }

    [TestMethod]
    public async Task Add_Cancelled_LeavesNothing()
    {
        using CancellationTokenSource stop = new();
        _downloads.Delay = TimeSpan.FromSeconds(30);
        Task<AddResult> add = _service.AddAsync([Draft("Portal")], null, stop.Token);
        stop.CancelAfter(50);

        await Assert.ThrowsAsync<OperationCanceledException>(() => add);

        Assert.IsEmpty(Images());
        Assert.IsEmpty(_state.Current.Owned);
        Assert.AreEqual(0, _xbox.CloseCount);
    }

    [TestMethod]
    public async Task Add_CancelledWithOneCoverSaved_LeavesNothing()
    {
        using CancellationTokenSource stop = new();
        _downloads.Endless.Add(Url("Doom"));
        int imagesAtCancel = 0;
        CallbackProgress progress = new(() =>
        {
            imagesAtCancel = Images().Length;
            stop.Cancel();
        });

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => _service.AddAsync([Draft("Portal"), Draft("Doom")], progress, stop.Token));

        Assert.AreEqual(1, imagesAtCancel);
        Assert.IsEmpty(Images());
        Assert.IsEmpty(_state.Current.Owned);
        Assert.IsEmpty(_library.Read().Entries);
    }

    [TestMethod]
    public async Task Add_SameExecutableWithOtherArguments_IsAdded()
    {
        await Add(Draft("Portal"));

        AddResult result = await Add(Draft("Portal") with { Title = "Portal windowed", Arguments = "-window" });

        Assert.AreEqual(1, result.Added);
        Assert.HasCount(2, _library.Read().Entries);
    }

    [TestMethod]
    public async Task Rescan_AfterEditingArguments_IsAlreadyAdded()
    {
        GameDraft draft = Draft("Portal", link: 7);
        await Add(draft);
        await Edit(Entry("Portal").Id, draft with { Arguments = "-fast", SteamGridDbId = 8 });

        ReviewItem item = await Rescan(draft.ExecutablePath);

        Assert.AreEqual(ReviewStatus.AlreadyAdded, item.Status);
        Assert.AreEqual(8, item.Draft.SteamGridDbId);
    }

    [TestMethod]
    public async Task Rescan_AfterChoosingALowerRankedExecutable_IsAlreadyAdded()
    {
        GameDraft draft = Draft("Portal");
        await Add(draft);

        ReviewItem item = await Rescan(Path.Combine(_root, "Games", "Portal", "first.exe"), draft.ExecutablePath);

        Assert.AreEqual(ReviewStatus.AlreadyAdded, item.Status);
        Assert.AreEqual(draft.ExecutablePath, item.Draft.ExecutablePath);
    }

    [TestMethod]
    public async Task Rescan_EntryAddedByHandWithArguments_IsAlreadyAdded()
    {
        LibraryEntry theirs = new(Guid.NewGuid(), "Theirs", Draft("Portal").ExecutablePath, "-window", "");
        await _library.ApplyAsync(document => document.Add(theirs, DateTimeOffset.UnixEpoch), CancellationToken.None);

        Assert.AreEqual(ReviewStatus.AlreadyAdded, (await Rescan(theirs.ExecutablePath)).Status);
    }

    [TestMethod]
    public async Task Add_CrashAfterWrite_StillOwned()
    {
        // The state file as it was when the library was about to be written.
        string copy = Path.Combine(_root, "StateAtCrash");
        _xbox.OnClose = _ =>
        {
            Directory.CreateDirectory(copy);
            File.Copy(Path.Combine(StateFolder, "state.json"), Path.Combine(copy, "state.json"), true);
        };
        await Add(Draft("Portal"));

        ListedGame game = CreateService(new StateStore(copy)).List().Single();

        Assert.IsTrue(game.IsOurs);
    }

    [TestMethod]
    public async Task Edit_ChangesTheGame()
    {
        await Add(Draft("Portal", link: 7));
        LibraryEntry before = Entry("Portal");
        GameDraft draft = Draft("Moved", link: 8) with { Arguments = "-fast" };
        _downloads.Images[Url("Moved")] = TestImage.Solid(Color.Blue);

        await Edit(before.Id, draft);

        LibraryEntry after = Entry("Moved");
        Assert.AreEqual((before.Id, draft.ExecutablePath, "-fast"), (after.Id, after.ExecutablePath, after.Arguments));
        Assert.AreNotEqual(before.ImagePath, after.ImagePath);
        Assert.IsTrue(File.Exists(after.ImagePath));
        Assert.AreEqual(8, _service.List().Single().SteamGridDbId);
        Assert.AreEqual(8, _state.Current.Links.Single().Value);
        Assert.AreEqual(GameKey.For(draft.ExecutablePath, "-fast"), _state.Current.Links.Single().Key);
    }

    [TestMethod]
    public async Task Edit_WithoutALink_RemovesIt()
    {
        await Add(Draft("Portal", link: 7));

        await Edit(Entry("Portal").Id, Draft("Portal", new CoverChoice.KeepCurrent()));

        Assert.IsEmpty(_state.Current.Links);
        Assert.IsNull(_service.List().Single().SteamGridDbId);
    }

    [TestMethod]
    public async Task Edit_KeepCurrent_KeepsImagePath()
    {
        await Add(Draft("Portal"));
        LibraryEntry before = Entry("Portal");

        await Edit(before.Id, Draft("Portal", new CoverChoice.KeepCurrent()) with { Title = "Renamed" });

        Assert.AreEqual(before with { Title = "Renamed" }, Entry("Renamed"));
        Assert.AreEqual(1, _downloads.Count);
    }

    [TestMethod]
    public async Task Edit_BadImage_KeepsOldCover()
    {
        await Add(Draft("Portal", link: 7));
        byte[] before = File.ReadAllBytes(_paths.ManifestFile);
        string cover = Entry("Portal").ImagePath;
        string bad = Path.Combine(_root, "bad.png");
        File.WriteAllText(bad, "text");

        await Assert.ThrowsExactlyAsync<InvalidImageException>(
            () => Edit(Entry("Portal").Id, Draft("Portal", new CoverChoice.LocalFile(bad), 8)));

        CollectionAssert.AreEqual(before, File.ReadAllBytes(_paths.ManifestFile));
        CollectionAssert.AreEqual(new[] { cover }, Images());
        Assert.AreEqual(7, _state.Current.Links.Single().Value);
        Assert.AreEqual(1, _xbox.CloseCount);
    }

    [TestMethod]
    public async Task Edit_LibraryWriteFails_KeepsOldCoverOnly()
    {
        await Add(Draft("Portal"));
        string cover = Entry("Portal").ImagePath;
        _downloads.Images[Url("New")] = TestImage.Solid(Color.Blue);
        using (LockManifest())
        {
            await Assert.ThrowsExactlyAsync<LibraryException>(
                () => Edit(Entry("Portal").Id, Draft("Portal", new CoverChoice.Remote(Url("New")))));
        }

        CollectionAssert.AreEqual(new[] { cover }, Images());
    }

    [TestMethod]
    public async Task Edit_ToAnotherGamesExecutableAndArguments_IsRefused()
    {
        await Add(Draft("Portal", link: 7), Draft("Doom"));
        byte[] before = File.ReadAllBytes(_paths.ManifestFile);
        string[] images = Images();
        AppState state = _state.Current;
        GameDraft draft = Draft("Doom", new CoverChoice.ExecutableIcon(), 8) with { Title = "Portal" };

        DuplicateGameException error =
            await Assert.ThrowsExactlyAsync<DuplicateGameException>(() => Edit(Entry("Portal").Id, draft));

        Assert.AreEqual("Doom", error.ExistingTitle);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(_paths.ManifestFile));
        CollectionAssert.AreEqual(images, Images());
        Assert.AreSame(state, _state.Current);
        Assert.AreEqual(1, _xbox.CloseCount);
    }

    [TestMethod]
    public async Task Edit_EntryThatAlreadyHasADuplicate_ChangesTitleAndCover()
    {
        await Add(Draft("Portal"));
        LibraryEntry ours = Entry("Portal");
        await _library.ApplyAsync(
            document => document.Add(ours with { Id = Guid.NewGuid(), Title = "Twin" }, DateTimeOffset.UnixEpoch),
            CancellationToken.None);

        await Edit(ours.Id, Draft("Portal", new CoverChoice.ExecutableIcon()) with
        {
            Title = "Renamed",
            ExecutablePath = ours.ExecutablePath.ToUpperInvariant(),
        });

        Assert.AreNotEqual(ours.ImagePath, Entry("Renamed").ImagePath);
        Assert.IsNotNull(Entry("Twin"));
    }

    [TestMethod]
    public async Task Edit_XboxAppSavesTheSameGameOnClosing_IsRefused()
    {
        await Add(Draft("Portal"));
        Guid id = Entry("Portal").Id;
        LibraryEntry theirs = new(Guid.NewGuid(), "Theirs", Draft("Doom").ExecutablePath, "", "");
        _xbox.OnClose = _ =>
        {
            LibraryDocument document = _library.Read();
            document.Add(theirs, DateTimeOffset.UnixEpoch);
            File.WriteAllText(_paths.ManifestFile, document.ToJson());
        };

        await Assert.ThrowsExactlyAsync<DuplicateGameException>(
            () => Edit(id, Draft("Doom", new CoverChoice.ExecutableIcon())));

        Assert.HasCount(2, _library.Read().Entries);
        Assert.IsNotNull(Entry("Portal"));
        Assert.HasCount(1, Images());
    }

    [TestMethod]
    public async Task Edit_FailsAfterSaving_RecordsTheLink()
    {
        await Add(Draft("Portal", link: 7));
        FailToCloseOnceSaved("Renamed");
        GameDraft draft = Draft("Portal", new CoverChoice.KeepCurrent(), 8) with { Title = "Renamed", Arguments = "-fast" };

        LibraryException error = await Assert.ThrowsExactlyAsync<LibraryException>(() => Edit(Entry("Portal").Id, draft));

        Assert.AreEqual(LibraryProblem.XboxAppWouldNotClose, error.Problem);
        Assert.AreEqual(8, _service.List().Single(game => game.Entry.Title == "Renamed").SteamGridDbId);
        Assert.AreEqual(GameKey.For(draft.ExecutablePath, "-fast"), _state.Current.Links.Single().Key);
    }

    [TestMethod]
    public async Task Edit_FailsBeforeSaving_KeepsTheOldLink()
    {
        await Add(Draft("Portal", link: 7));
        _xbox.Closes = false;

        await Assert.ThrowsExactlyAsync<LibraryException>(
            () => Edit(Entry("Portal").Id, Draft("Portal", new CoverChoice.KeepCurrent(), 8) with { Title = "Renamed" }));

        Assert.AreEqual(7, _service.List().Single().SteamGridDbId);
        Assert.AreEqual(7, _state.Current.Links.Single().Value);
    }

    [TestMethod]
    public async Task Edit_OnlySavingStateFails_CountsAsDone()
    {
        await Add(Draft("Portal", link: 7));
        using (new FileStream(Path.Combine(StateFolder, "state.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Edit(Entry("Portal").Id, Draft("Portal", new CoverChoice.KeepCurrent(), 8) with { Title = "Renamed" });
        }

        Assert.IsNotNull(Entry("Renamed"));
        Assert.AreEqual(7, _service.List().Single().SteamGridDbId);
    }

    [TestMethod]
    public async Task Edit_NotOurs_Throws()
    {
        LibraryEntry theirs = await AddByUser("Theirs");
        byte[] before = File.ReadAllBytes(_paths.ManifestFile);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Edit(theirs.Id, Draft("Portal")));

        CollectionAssert.AreEqual(before, File.ReadAllBytes(_paths.ManifestFile));
    }

    [TestMethod]
    public async Task Remove_NotOurs_Throws()
    {
        LibraryEntry theirs = await AddByUser("Theirs");
        byte[] before = File.ReadAllBytes(_paths.ManifestFile);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Remove(theirs.Id));

        CollectionAssert.AreEqual(before, File.ReadAllBytes(_paths.ManifestFile));
    }

    [TestMethod]
    public async Task Remove_NeverTouchesGameFiles()
    {
        GameDraft draft = Draft("Portal");
        Directory.CreateDirectory(Path.GetDirectoryName(draft.ExecutablePath)!);
        File.WriteAllText(draft.ExecutablePath, "game");
        await Add(draft);

        await Remove(Entry("Portal").Id);

        Assert.IsEmpty(_library.Read().Entries);
        Assert.AreEqual("game", File.ReadAllText(draft.ExecutablePath));
    }

    [TestMethod]
    public async Task Remove_KeepsCoverWhileABackupUsesIt()
    {
        await Add(Draft("Portal"));
        LibraryEntry portal = Entry("Portal");
        string users = Path.Combine(_paths.ImagesFolder, "1669482259826328913.png");
        string notCover = Path.Combine(_paths.ImagesFolder, "xboxbridge-notes.txt");
        File.WriteAllText(users, "theirs");
        File.WriteAllText(notCover, "notes");

        await Remove(portal.Id);
        Assert.IsTrue(File.Exists(portal.ImagePath));

        // Each change adds a backup; ten more push out the last one that lists the game.
        for (int change = 0; change < 10; change++)
        {
            await Add(Draft($"Game{change}", new CoverChoice.ExecutableIcon()));
        }

        Assert.IsFalse(_library.Backups().Any(backup => File.ReadAllText(backup.File).Contains("Portal")));
        Assert.IsFalse(File.Exists(portal.ImagePath));
        Assert.IsTrue(File.Exists(users));
        Assert.IsTrue(File.Exists(notCover));
        Assert.HasCount(12, Images());
    }

    [TestMethod]
    public async Task Cleanup_WithAnUnreadableBackup_DeletesNothing()
    {
        await Add(Draft("Portal"));
        string orphan = Path.Combine(_paths.ImagesFolder, "xboxbridge-orphan.png");
        File.WriteAllText(orphan, "old");
        string bad = Path.Combine(_paths.BackupsFolder, "library-20200101T0000000000000Z.manifest");
        Directory.CreateDirectory(_paths.BackupsFolder);
        File.WriteAllText(bad, "{");

        await Add(Draft("Doom"));
        Assert.IsTrue(File.Exists(orphan));

        File.Delete(bad);
        await Add(Draft("Quake"));
        Assert.IsFalse(File.Exists(orphan));
    }

    [TestMethod]
    public async Task Cleanup_CannotDelete_DoesNotFail()
    {
        await Add(Draft("Portal"));
        string orphan = Path.Combine(_paths.ImagesFolder, "xboxbridge-orphan.png");
        File.WriteAllText(orphan, "old");
        using FileStream held = new(orphan, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.AreEqual(1, (await Add(Draft("Doom"))).Added);
    }

    [TestMethod]
    public async Task List_DeletedInXboxApp_IsNotListedOrReadded()
    {
        await Add(Draft("Portal"), Draft("Doom"));
        Guid portal = Entry("Portal").Id;
        await _library.ApplyAsync(document => document.Remove(portal), CancellationToken.None);

        Assert.AreEqual("Doom", _service.List().Single().Entry.Title);
        await Add(Draft("Quake"));
        Assert.HasCount(2, _service.List());

        await Remove(portal);
        await Assert.ThrowsExactlyAsync<GameGoneException>(() => Edit(portal, Draft("Portal")));
    }

    [TestMethod]
    public async Task List_MissingExecutable_IsFlagged()
    {
        GameDraft present = Draft("Portal");
        Directory.CreateDirectory(Path.GetDirectoryName(present.ExecutablePath)!);
        File.WriteAllText(present.ExecutablePath, "game");
        await Add(present, Draft("Doom"));
        await AddByUser("Theirs");

        Dictionary<string, ListedGame> games = _service.List().ToDictionary(game => game.Entry.Title);

        Assert.IsFalse(games["Portal"].IsMissing);
        Assert.IsTrue(games["Doom"].IsMissing);
        Assert.IsTrue(games["Doom"].IsOurs);
        Assert.IsFalse(games["Theirs"].IsOurs);
    }

    [TestMethod]
    public async Task List_RestoredGame_IsStillOurs()
    {
        await Add(Draft("Portal", link: 7));
        await Remove(Entry("Portal").Id);
        Assert.IsEmpty(_service.List());

        await _library.RestoreAsync(_library.Backups()[0], CancellationToken.None);

        ListedGame game = _service.List().Single();
        Assert.IsTrue(game.IsOurs);
        Assert.AreEqual(7, game.SteamGridDbId);
        Assert.IsTrue(File.Exists(game.Entry.ImagePath));
    }

    public static IEnumerable<object?[]> Pictures =>
    [
        [new CoverChoice.Remote(Url("Chosen")), null],
        [new CoverChoice.Remote(Url("Chosen")), new HomeChoice.Remote(Url("art"), Url("logo"))],
        [new CoverChoice.ExecutableIcon(), new HomeChoice.Remote(Url("art"), null)],
        [new CoverChoice.LocalFile(@"D:\none.png"), new HomeChoice.LocalFile(@"D:\none-wide.png")],
        [new CoverChoice.ExecutableIcon(), new HomeChoice.None()],
        [new CoverChoice.ExecutableIcon(), null],
    ];

    [TestMethod]
    [DynamicData(nameof(Pictures))]
    public async Task Rescan_AfterRemoving_KeepsTheDetails_AndSaysSo(CoverChoice cover, HomeChoice? home)
    {
        GameDraft draft = Draft("Portal", cover, 7) with { Title = "My Portal", Arguments = "-fast", Home = home };
        await Add(draft);
        await Remove(Entry("My Portal").Id);

        ReviewItem item = await Rescan(draft.ExecutablePath);

        Assert.AreEqual(ReviewStatus.Removed, item.Status);
        Assert.AreEqual(draft, item.Draft);
    }

    [TestMethod]
    public async Task Rescan_AfterDeletingInTheXboxApp_KeepsTheEditedDetails()
    {
        await Add(Draft("Portal", new CoverChoice.LocalFile(@"D:\none.png"), 7));
        GameDraft edited = Draft("Portal", new CoverChoice.KeepCurrent(), 8) with { Title = "Edited" };
        await Edit(Entry("Portal").Id, edited);
        await _library.ApplyAsync(document => document.Remove(document.Entries[0].Id), CancellationToken.None);

        ReviewItem item = await Rescan(Path.Combine(_root, "Games", "Portal", "first.exe"), edited.ExecutablePath);

        Assert.AreEqual(ReviewStatus.Removed, item.Status);
        Assert.AreEqual(edited with { Cover = new CoverChoice.LocalFile(@"D:\none.png") }, item.Draft);
    }

    [TestMethod]
    public async Task Rescan_RemovedGameWithANewerLink_KeepsThatLink()
    {
        GameDraft draft = Draft("Portal", link: 7);
        await Add(draft);
        await Remove(Entry("Portal").Id);
        _service.SaveLink(draft with { SteamGridDbId = 8 });

        ReviewItem item = await Rescan(draft.ExecutablePath);

        Assert.AreEqual(ReviewStatus.Removed, item.Status);
        Assert.AreEqual(8, item.Draft.SteamGridDbId);
    }

    [TestMethod]
    public async Task Add_RemovedGameAgain_IsTheSameGameAsBefore()
    {
        await Add(Draft("Portal", link: 7));
        Guid first = Entry("Portal").Id;
        await Remove(first);

        AddResult result = await Add(Draft("Portal", link: 8));

        Assert.AreEqual(1, result.Added);
        Assert.AreEqual(first, Entry("Portal").Id); // so a restored backup cannot bring a second one back
        Assert.AreEqual(8, Assert.ContainsSingle(_state.Current.Owned).SteamGridDbId);
        Assert.AreEqual(ReviewStatus.AlreadyAdded, (await Rescan(Entry("Portal").ExecutablePath)).Status);
        await Remove(first);
        Assert.AreEqual(8, (await Rescan(Draft("Portal").ExecutablePath)).Draft.SteamGridDbId);
    }

    [TestMethod]
    public async Task Add_RemovedGameAgain_ButItFails_StillKnowsItWasRemoved()
    {
        await Add(Draft("Portal"));
        await Remove(Entry("Portal").Id);
        using (LockManifest())
        {
            await Assert.ThrowsExactlyAsync<LibraryException>(() => Add(Draft("Portal")));
        }

        // Even once no backup knows the game any more.
        Directory.Delete(_paths.BackupsFolder, true);
        using (LockManifest())
        {
            await Assert.ThrowsExactlyAsync<LibraryException>(() => Add(Draft("Portal")));
        }

        Assert.AreEqual(ReviewStatus.Removed, (await Rescan(Draft("Portal").ExecutablePath)).Status);
    }

    [TestMethod]
    public async Task Add_WhereAMovedGameUsedToBe_LeavesOneRecordPerKey()
    {
        await Add(Draft("Portal"));
        LibraryEntry moved = Entry("Portal") with { ExecutablePath = Draft("Elsewhere").ExecutablePath };
        await _library.ApplyAsync(document => document.Update(moved), CancellationToken.None); // in the Xbox app

        await Add(Draft("Portal") with { Title = "New" });

        Assert.HasCount(2, _library.Read().Entries);
        Assert.IsTrue(_service.List().All(game => game.IsOurs));
        string key = GameKey.For(Draft("Portal").ExecutablePath, "");
        Assert.AreEqual(Entry("New").Id, _state.Current.Owned.Single(game => game.Key == key).Id);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("{")]
    public async Task List_AfterLosingTheState_RecoversOurGames(string? damaged)
    {
        await Add(Draft("Portal", link: 7));
        LibraryEntry portal = Entry("Portal");
        await AddByUser("Theirs");
        LibraryEntry copy = portal with { Id = Guid.NewGuid(), Title = "Copy", ExecutablePath = @"D:\copy.exe" }; // has another game's cover
        await _library.ApplyAsync(document => document.Add(copy, DateTimeOffset.UnixEpoch), CancellationToken.None);
        string file = Path.Combine(StateFolder, "state.json");
        File.Delete(file);
        if (damaged is not null)
        {
            File.WriteAllText(file, damaged);
        }

        GameLibraryService service = CreateService(new StateStore(StateFolder));

        Assert.AreEqual("Portal", service.List().Single(game => game.IsOurs).Entry.Title);
        await service.RemoveAsync(portal.Id, CancellationToken.None);
        Assert.AreEqual(ReviewStatus.Removed, (await Rescan(portal.ExecutablePath)).Status);
    }

    [TestMethod]
    public async Task List_StateFromANewerVersion_RecoversNothing()
    {
        await Add(Draft("Portal"));
        File.WriteAllText(Path.Combine(StateFolder, "state.json"), """{"version":2}""");

        Assert.IsFalse(CreateService(new StateStore(StateFolder)).List().Single().IsOurs);
    }

    private sealed class CallbackProgress(Action onReport) : IProgress<AddProgress>
    {
        public void Report(AddProgress value) => onReport();
    }

    private sealed class SyncProgress(List<AddProgress> reports) : IProgress<AddProgress>
    {
        public void Report(AddProgress value)
        {
            lock (reports)
            {
                reports.Add(value);
            }
        }
    }
}
