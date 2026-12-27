using System.Drawing;
using Microsoft.Extensions.Logging.Abstractions;
using XboxBridge.App.Features.GameForm;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Games;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using XboxBridge.Tests.Artwork;
using XboxBridge.Tests.XboxLibrary;

namespace XboxBridge.Tests.Games;

// Games with a picture of their own for Home: adding, editing, updating and keeping the files.
[TestClass]
public sealed class HomePictureTests
{
    private const string Art = "https://example.com/art.png";
    private const string Logo = "https://example.com/logo.png";

    private static readonly HomeChoice Wide = new HomeChoice.Remote(new Uri(Art), null);
    private static readonly CoverChoice KeepCover = new CoverChoice.KeepCurrent();
    private static readonly HomeChoice KeepHome = new HomeChoice.KeepCurrent();

    private readonly string _root = Directory.CreateTempSubdirectory("xboxbridge-home-").FullName;
    private readonly FakeXboxApp _xbox = new();
    private readonly FakeDownloader _downloads = new();
    private readonly List<string> _asked = [];
    private readonly LibraryPaths _paths;
    private readonly LibraryStore _library;
    private readonly StateStore _state;
    private readonly GameLibraryService _service;
    private Func<string, HttpResponseMessage> _site = path => Reply(path.Contains("/heroes/") ? Art : Logo);

    public HomePictureTests()
    {
        _paths = new LibraryPaths(
            Path.Combine(_root, "Library", "Custom.manifest"), Path.Combine(_root, "Images"), Path.Combine(_root, "Backups"));
        _library = new LibraryStore(_paths, _xbox, TimeProvider.System, NullLogger<LibraryStore>.Instance);
        _state = new StateStore(StateFolder) { ApiKey = "test-key-123" };
        _service = CreateService(_state);
        _downloads.Images[new Uri(Art)] = TestImage.Solid(Color.Blue);
        _downloads.Images[new Uri(Logo)] = TestImage.Solid(Color.Lime);
    }

    private string StateFolder => Path.Combine(_root, "State");

    [TestCleanup]
    public void DeleteTree() => Directory.Delete(_root, true);

    private static HttpResponseMessage Reply(params string[] images) => FakeHttp.Json(
        $$"""{"success":true,"data":[{{string.Join(",", images.Select(url => $$"""{"url":"{{url}}"}"""))}}]}""");

    private GameLibraryService CreateService(StateStore state) => TestGames.Service(
        _paths,
        _library,
        state,
        _downloads,
        steamGridDb: new SteamGridDbProvider(
            new HttpClient(new FakeHttp(request =>
            {
                lock (_asked)
                {
                    _asked.Add(request.RequestUri!.AbsolutePath);
                }

                return _site(request.RequestUri!.AbsolutePath);
            })),
            () => state.ApiKey));

    private static Uri Url(string name) => new($"https://example.com/{name}.png");

    private GameDraft Draft(string name, HomeChoice? home = null, long? link = null) => new(
        name, Path.Combine(_root, "Games", name, name + ".exe"), "", link, new CoverChoice.Remote(Url(name)), home);

    private Task<AddResult> Add(params GameDraft[] drafts) => _service.AddAsync(drafts, null, CancellationToken.None);

    private Task Edit(string title, GameDraft draft) => _service.EditAsync(Entry(title).Id, draft, CancellationToken.None);

    private Task<UpdateResult> Update(IProgress<AddProgress>? progress = null, CancellationToken ct = default) =>
        _service.UpdatePicturesAsync(progress, ct);

    private void UseTwoPictures(bool isOn) => _state.Update(state => state with { UsesTwoPictures = isOn });

    private LibraryEntry Entry(string title) => _library.Read().Entries.Single(entry => entry.Title == title);

    private OwnedCover? SavedFor(string title) => _state.Current.Owned.Single(game => game.Id == Entry(title).Id).Cover;

    private string[] Images() => Directory.GetFiles(_paths.ImagesFolder).Select(file => Path.GetFileName(file)).Order().ToArray();

    private SavedPictures Pictures(string title) =>
        CoverStore.ReadAsync(Entry(title).ImagePath, CancellationToken.None).GetAwaiter().GetResult()!;

    private static void AssertMiddle(Color expected, byte[]? picture)
    {
        using MemoryStream stream = new(picture!);
        using Bitmap bitmap = new(stream);
        Assert.AreEqual(new Size(1920, 1080), bitmap.Size);
        Color actual = bitmap.GetPixel(960, 540);
        int apart = Math.Abs(expected.R - actual.R) + Math.Abs(expected.G - actual.G) + Math.Abs(expected.B - actual.B);
        Assert.IsLessThan(12, apart, $"expected {expected}, got {actual}");
    }

    [TestMethod]
    public async Task Add_WithWideArt_SavesBothPictures_AndWithoutItAPng()
    {
        await Add(Draft("Portal", new HomeChoice.Remote(new Uri(Art), new Uri(Logo))), Draft("Doom"), Draft("Quake", new HomeChoice.None()));

        Assert.MatchesRegex($@"^xboxbridge-{Entry("Portal").Id:D}-[0-9a-f]{{8}}\.svg$", Path.GetFileName(Entry("Portal").ImagePath));
        AssertMiddle(Color.Red, Pictures("Portal").Small);
        AssertMiddle(Color.Lime, Pictures("Portal").Large); // the logo is in the middle
        Assert.EndsWith(".png", Entry("Doom").ImagePath);
        Assert.EndsWith(".png", Entry("Quake").ImagePath);
        Assert.IsTrue(_service.List().All(game => game.IsOurs));
    }

    [TestMethod]
    public async Task Add_WideArtCannotBeLoaded_StillAddsTheGameWithItsCover()
    {
        _downloads.Failures[new Uri(Art)] = new HttpRequestException("gone");

        AddResult result = await Add(Draft("Portal", Wide));

        Assert.AreEqual(1, result.Added);
        Assert.IsEmpty(result.UsedIconInstead);
        Assert.EndsWith(".png", Entry("Portal").ImagePath);
        Assert.AreEqual(Wide, _service.List().Single().Home); // for the next Update pictures
    }

    [TestMethod]
    public async Task Add_SettingOff_SavesAPng_ButRemembersTheChoice()
    {
        UseTwoPictures(false);

        await Add(Draft("Portal", Wide));

        Assert.EndsWith(".png", Entry("Portal").ImagePath);
        Assert.AreEqual(1, _downloads.Count);
        Assert.AreEqual(Wide, _service.List().Single().Home);
    }

    [TestMethod]
    public async Task Edit_CoverOnly_KeepsTheHomePictureByteForByte()
    {
        await Add(Draft("Portal", Wide));
        byte[] large = Pictures("Portal").Large!;
        _downloads.Images[Url("New")] = TestImage.Solid(Color.White);
        _downloads.Failures[new Uri(Art)] = new HttpRequestException("gone");

        await Edit("Portal", Draft("Portal", KeepHome) with { Cover = new CoverChoice.Remote(Url("New")) });

        AssertMiddle(Color.White, Pictures("Portal").Small);
        CollectionAssert.AreEqual(large, Pictures("Portal").Large);
        Assert.AreEqual(new OwnedCover(Cover: Url("New"), WideArt: new Uri(Art)), SavedFor("Portal"));
    }

    [TestMethod]
    public async Task Edit_HomePictureOnly_KeepsTheCoverByteForByte()
    {
        await Add(Draft("Portal", Wide));
        byte[] small = Pictures("Portal").Small;
        string mine = Path.Combine(_root, "mine.png");
        File.WriteAllBytes(mine, TestImage.Solid(Color.White));

        await Edit("Portal", Draft("Portal", new HomeChoice.LocalFile(mine)) with { Cover = KeepCover });

        CollectionAssert.AreEqual(small, Pictures("Portal").Small);
        AssertMiddle(Color.White, Pictures("Portal").Large);
        Assert.AreEqual(new OwnedCover(Cover: Url("Portal"), HomeFile: mine), SavedFor("Portal"));
    }

    [TestMethod]
    public async Task Edit_AddsAHomePictureToAPng_AndTakesItAwayAgain()
    {
        await Add(Draft("Portal"));

        await Edit("Portal", Draft("Portal", Wide) with { Cover = KeepCover });
        AssertMiddle(Color.Red, Pictures("Portal").Small);
        AssertMiddle(Color.Blue, Pictures("Portal").Large);

        await Edit("Portal", Draft("Portal", new HomeChoice.None()) with { Cover = KeepCover });
        Assert.EndsWith(".png", Entry("Portal").ImagePath);
        AssertMiddle(Color.Red, Pictures("Portal").Small);
        Assert.AreEqual(new HomeChoice.None(), _service.List().Single().Home);
    }

    [TestMethod]
    public async Task Edit_KeepingBoth_TouchesNoPicture()
    {
        await Add(Draft("Portal", Wide));
        LibraryEntry before = Entry("Portal");
        int downloads = _downloads.Count;

        await Edit("Portal", Draft("Portal", KeepHome) with { Title = "Renamed", Cover = KeepCover });

        Assert.AreEqual(before with { Title = "Renamed" }, Entry("Renamed"));
        Assert.AreEqual(downloads, _downloads.Count);
        Assert.AreEqual(new OwnedCover(Cover: Url("Portal"), WideArt: new Uri(Art)), SavedFor("Renamed"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Edit_TitleOnly_NeverTouchesTheFile_EvenAfterTheSettingChanged(bool wasOn)
    {
        UseTwoPictures(wasOn);
        await Add(Draft("Portal", Wide));
        UseTwoPictures(!wasOn);
        string image = Entry("Portal").ImagePath;

        await Edit("Portal", Draft("Portal", wasOn ? KeepHome : Wide) with { Title = "Renamed", Cover = KeepCover });

        Assert.AreEqual(image, Entry("Renamed").ImagePath);
    }

    [TestMethod]
    public async Task Edit_CoverAfterTheSettingChanged_SavesTheKindItAsksFor()
    {
        await Add(Draft("Portal", Wide));
        UseTwoPictures(false);
        await Edit("Portal", Draft("Portal", KeepHome));
        Assert.EndsWith(".png", Entry("Portal").ImagePath);

        UseTwoPictures(true);
        await Edit("Portal", Draft("Portal", Wide));
        AssertMiddle(Color.Blue, Pictures("Portal").Large);
    }

    private async Task<string> SetInTheXboxApp(string title, byte[] image)
    {
        string file = Path.Combine(_paths.ImagesFolder, "1669482259826328913.png");
        File.WriteAllBytes(file, image);
        LibraryEntry changed = Entry(title) with { ImagePath = file };
        await _library.ApplyAsync(document => document.Update(changed), CancellationToken.None);
        return file;
    }

    [TestMethod]
    public async Task Edit_TitleOnly_KeepsAPictureSetInTheXboxApp()
    {
        UseTwoPictures(false);
        await Add(Draft("Portal", Wide));
        UseTwoPictures(true);
        string theirs = await SetInTheXboxApp("Portal", TestImage.Solid(Color.White));

        await Edit("Portal", Draft("Portal", Wide) with { Title = "Renamed", Cover = KeepCover });

        Assert.AreEqual(theirs, Entry("Renamed").ImagePath);
    }

    [TestMethod]
    public async Task Edit_NoHomePicture_KeepsAPictureSetInTheXboxApp()
    {
        await Add(Draft("Portal"));
        string theirs = await SetInTheXboxApp("Portal", TestImage.Solid(Color.White));

        await Edit("Portal", Draft("Portal", new HomeChoice.None()) with { Cover = KeepCover });

        Assert.AreEqual(theirs, Entry("Portal").ImagePath);
        Assert.AreEqual(new HomeChoice.None(), _service.List().Single().Home);
    }

    [TestMethod]
    public async Task Edit_HomePictureOnly_TakesThePictureSetInTheXboxAppAsTheCover()
    {
        await Add(Draft("Portal"));
        byte[] theirs = TestImage.Solid(Color.White);
        await SetInTheXboxApp("Portal", theirs);

        await Edit("Portal", Draft("Portal", Wide) with { Cover = KeepCover });

        CollectionAssert.AreEqual(CoverComposer.ToJpeg(CoverComposer.FromCover(theirs)), Pictures("Portal").Small);
        AssertMiddle(Color.Blue, Pictures("Portal").Large);
    }

    [TestMethod]
    public async Task Edit_CoverOnly_WithADamagedFile_MakesTheHomePictureAgain()
    {
        await Add(Draft("Portal", Wide));
        File.WriteAllText(Entry("Portal").ImagePath, "<svg");

        await Edit("Portal", Draft("Portal", KeepHome) with { Cover = new CoverChoice.Remote(Url("New")) });

        AssertMiddle(Color.Blue, Pictures("Portal").Large);
    }

    [TestMethod]
    public async Task PickingNone_WhereNothingWasChosen_StopsUpdatePictures()
    {
        await Add(Draft("Portal", link: 7));
        SteamGridDbProvider site = new(new HttpClient(new FakeHttp(_ => Reply())), () => null);
        HomePicker picker = new(
            TestGames.Maker(_paths, _state, _downloads),
            new ArtFinder([site], site, () => null, NullLogger<ArtFinder>.Instance),
            _ => { });
        picker.Open(_service.List().Single().Home, Entry("Portal").ImagePath);

        await picker.PickAsync(picker.Tiles.Single(tile => tile.Choice is HomeChoice.None));
        await Edit("Portal", Draft("Portal", picker.Home, 7) with { Cover = KeepCover });

        Assert.AreEqual(0, (await Update()).Updated);
        Assert.EndsWith(".png", Entry("Portal").ImagePath);
    }

    private GameLibraryService LoseTheState()
    {
        File.Delete(Path.Combine(StateFolder, "state.json"));
        GameLibraryService service = CreateService(new StateStore(StateFolder));
        service.List();
        return service;
    }

    private Task<ReviewItem> Rescan(GameDraft draft)
    {
        FakeArtProvider site = new(ArtSource.SteamGridDb)
        {
            Matches = [new GameMatch(ArtSource.SteamGridDb, 7, "Portal", null)],
            Covers = [new CoverOption(Url("found"), Url("found"), 512, 512)],
        };
        SteamGridDbProvider links = new(new HttpClient(new FakeHttp(_ => throw new HttpRequestException("offline"))), () => null);
        ReviewService review = new([site], links, new StateStore(StateFolder), NullLogger<ReviewService>.Instance);
        ScannedGame game = new(Path.GetDirectoryName(draft.ExecutablePath)!, "Portal", [new(draft.ExecutablePath, 90)], false);
        return review.ReviewAsync(game, _library.Read().Entries, new ArtSites(), CancellationToken.None);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RecoveredGame_RenamedAndRemoved_HasItsCoverLookedUpAgain(bool isNone)
    {
        await Add(Draft("Portal"));
        Guid id = Entry("Portal").Id;
        GameLibraryService service = LoseTheState();
        HomeChoice? home = isNone ? new HomeChoice.None() : null;

        await service.EditAsync(id, Draft("Portal", home) with { Title = "Renamed", Cover = KeepCover }, CancellationToken.None);
        await service.RemoveAsync(id, CancellationToken.None);
        ReviewItem item = await Rescan(Draft("Portal"));

        Assert.AreEqual(ReviewStatus.Removed, item.Status);
        Assert.AreEqual(new CoverChoice.Remote(Url("found")), item.Draft.Cover);
        Assert.AreEqual(home, item.Draft.Home);
    }

    [TestMethod]
    public async Task RecoveredGame_GivenAHomePicture_RemembersItButNoCover()
    {
        await Add(Draft("Portal"));
        Guid id = Entry("Portal").Id;
        GameLibraryService service = LoseTheState();

        await service.EditAsync(id, Draft("Portal", Wide) with { Cover = KeepCover }, CancellationToken.None);

        Assert.AreEqual(Wide, CreateService(new StateStore(StateFolder)).List().Single().Home);
        AssertMiddle(Color.Red, Pictures("Portal").Small);
        await service.RemoveAsync(id, CancellationToken.None);
        ReviewItem item = await Rescan(Draft("Portal"));
        Assert.AreEqual(new CoverChoice.Remote(Url("found")), item.Draft.Cover);
        Assert.AreEqual(Wide, item.Draft.Home);
    }

    [TestMethod]
    public async Task Update_CountsOnlyGamesThatAreStillThere()
    {
        await Add(Draft("Portal", link: 7), Draft("Doom", link: 8));
        _xbox.OnClose = _ =>
        {
            LibraryDocument document = _library.Read();
            document.Remove(Entry("Doom").Id);
            File.WriteAllText(_paths.ManifestFile, document.ToJson());
            _xbox.OnClose = null;
        };

        Assert.AreEqual(1, (await Update()).Updated);
    }

    [TestMethod]
    [DataRow("cut")]
    [DataRow("empty")]
    [DataRow("zeros")]
    public async Task Update_DamagedPng_IsMadeAgain_OrNamedWhenItsCoverIsNotKnown(string damage)
    {
        await Add(Draft("Portal"));
        string file = Entry("Portal").ImagePath;
        byte[] whole = File.ReadAllBytes(file);
        byte[] damaged = damage switch { "cut" => whole[..(whole.Length / 2)], "empty" => [], _ => new byte[whole.Length] };
        File.WriteAllBytes(file, damaged);

        Assert.AreEqual(1, (await Update()).Updated);
        AssertMiddle(Color.Red, Pictures("Portal").Small);

        File.WriteAllBytes(Entry("Portal").ImagePath, damaged);
        UpdateResult result = await LoseTheState().UpdatePicturesAsync(null, CancellationToken.None);
        Assert.AreEqual(0, result.Updated);
        Assert.AreEqual("Portal", Assert.ContainsSingle(result.Failed));
    }

    [TestMethod]
    public async Task Edit_TitleOnly_NeedsNoDownload()
    {
        UseTwoPictures(false);
        await Add(Draft("Portal", Wide));
        UseTwoPictures(true);
        _downloads.Failures[new Uri(Art)] = new HttpRequestException("gone");
        string image = Entry("Portal").ImagePath;

        await Edit("Portal", Draft("Portal", Wide) with { Title = "Renamed", Cover = KeepCover });

        Assert.AreEqual(image, Entry("Renamed").ImagePath);
    }

    [TestMethod]
    public async Task Edit_ChosenHomePictureFails_ChangesNothing()
    {
        await Add(Draft("Portal"));
        LibraryEntry before = Entry("Portal");
        _downloads.Failures[new Uri(Art)] = new HttpRequestException("gone");

        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => Edit("Portal", Draft("Portal", Wide) with { Title = "Renamed", Cover = KeepCover }));

        Assert.AreEqual(before, Entry("Portal"));
        Assert.HasCount(1, Images());
    }

    [TestMethod]
    public async Task Cleanup_KeepsBothKindsWhileABackupUsesThem_AndLeavesOtherFilesAlone()
    {
        await Add(Draft("Portal", Wide), Draft("Doom"));
        string[] ours = Images();
        string[] others = ["123.svg", "xboxbridge-notes.txt", "xboxbridge-photo.jpg"];
        foreach (string name in others)
        {
            File.WriteAllText(Path.Combine(_paths.ImagesFolder, name), "x");
        }

        File.WriteAllText(Path.Combine(_paths.ImagesFolder, "xboxbridge-old.svg"), "x");
        File.WriteAllText(Path.Combine(_paths.ImagesFolder, "xboxbridge-old.png"), "x");
        await _service.RemoveAsync(Entry("Portal").Id, CancellationToken.None);
        await _service.RemoveAsync(Entry("Doom").Id, CancellationToken.None);
        CollectionAssert.AreEquivalent(ours.Concat(others).ToArray(), Images());

        for (int change = 0; change < 11; change++) // pushes out every backup that lists them
        {
            await Add(Draft($"Game{change}") with { Cover = new CoverChoice.ExecutableIcon() });
        }

        Assert.IsEmpty(Images().Intersect(ours).ToArray());
        Assert.IsEmpty(others.Except(Images()).ToArray());
    }

    [TestMethod]
    public async Task Restore_BringsBackAGameWithBothPictures()
    {
        await Add(Draft("Portal", Wide));
        await _service.RemoveAsync(Entry("Portal").Id, CancellationToken.None);

        await _library.RestoreAsync(_library.Backups()[0], CancellationToken.None);

        Assert.IsTrue(_service.List().Single().IsOurs);
        AssertMiddle(Color.Blue, Pictures("Portal").Large);
    }

    [TestMethod]
    public async Task LostState_RecognisesAGameByItsSvg_AndNeverReplacesItsPictures()
    {
        await Add(Draft("Portal", Wide, 7), Draft("Doom", link: 8));
        string portal = Entry("Portal").ImagePath;
        File.Delete(Path.Combine(StateFolder, "state.json"));
        StateStore state = new(StateFolder);
        GameLibraryService service = CreateService(state);

        Assert.IsTrue(service.List().All(game => game.IsOurs));

        UpdateResult result = await service.UpdatePicturesAsync(null, CancellationToken.None);
        Assert.AreEqual(0, result.Updated);
        Assert.AreEqual(portal, Entry("Portal").ImagePath);

        state.Update(current => current with { UsesTwoPictures = false });
        await service.UpdatePicturesAsync(null, CancellationToken.None);
        AssertMiddle(Color.Red, Pictures("Portal").Small); // not the program's icon
    }

    [TestMethod]
    public async Task Update_MixedGames_InOneLibraryChange()
    {
        UseTwoPictures(false);
        await Add(
            Draft("Saved", Wide),
            Draft("Linked", link: 7),
            Draft("Unwanted", new HomeChoice.None(), 7),
            Draft("Unlinked"));
        await Add(Draft("Removed", Wide));
        await _service.RemoveAsync(Entry("Removed").Id, CancellationToken.None);
        UseTwoPictures(true);
        await Add(Draft("Current", Wide));
        LibraryEntry theirs = new(Guid.NewGuid(), "Theirs", @"D:\t.exe", "", @"C:\t.png");
        await _library.ApplyAsync(document => document.Add(theirs, DateTimeOffset.UnixEpoch), CancellationToken.None);
        Dictionary<string, string> before = _library.Read().Entries.ToDictionary(entry => entry.Title, entry => entry.ImagePath);
        int backups = _library.Backups().Count;
        int closes = _xbox.CloseCount;

        UpdateResult result = await Update();

        Assert.AreEqual((2, 0, false), (result.Updated, result.Failed.Count, result.NeedsApiKey));
        Assert.AreEqual(1, _xbox.CloseCount - closes);
        Assert.AreEqual(1, _library.Backups().Count - backups);
        foreach (string changed in new[] { "Saved", "Linked" })
        {
            AssertMiddle(Color.Red, Pictures(changed).Small);
        }

        AssertMiddle(Color.Blue, Pictures("Saved").Large);
        AssertMiddle(Color.Lime, Pictures("Linked").Large);
        foreach (string same in new[] { "Unwanted", "Unlinked", "Current", "Theirs" })
        {
            Assert.AreEqual(before[same], Entry(same).ImagePath, same);
        }

        Assert.AreEqual(
            new OwnedCover(Cover: Url("Linked"), WideArt: new Uri(Art), Logo: new Uri(Logo)), SavedFor("Linked"));
        CollectionAssert.AreEquivalent(
            new[] { "/api/v2/heroes/game/7", "/api/v2/logos/game/7" }, _asked);
    }

    [TestMethod]
    public async Task Update_Twice_HasNothingToDoTheSecondTime()
    {
        await Add(Draft("Portal", link: 7));
        await Update();
        int closes = _xbox.CloseCount;
        byte[] library = File.ReadAllBytes(_paths.ManifestFile);

        UpdateResult result = await Update();

        Assert.AreEqual((0, 0), (result.Updated, result.Failed.Count));
        Assert.AreEqual(closes, _xbox.CloseCount);
        CollectionAssert.AreEqual(library, File.ReadAllBytes(_paths.ManifestFile));
    }

    [TestMethod]
    public async Task Update_OneDownloadFails_NamesIt_AndItKeepsItsPicture()
    {
        await Add(Draft("Portal"), Draft("Doom"));
        Uri broken = Url("broken");
        _downloads.Failures[broken] = new HttpRequestException("gone");
        UseTwoPictures(false);
        await Edit("Portal", Draft("Portal", Wide) with { Cover = KeepCover });
        await Edit("Doom", Draft("Doom", new HomeChoice.Remote(broken, null)) with { Cover = KeepCover });
        UseTwoPictures(true);
        string doom = Entry("Doom").ImagePath;

        UpdateResult result = await Update();

        Assert.AreEqual(1, result.Updated);
        Assert.AreEqual("Doom", Assert.ContainsSingle(result.Failed));
        Assert.AreEqual(doom, Entry("Doom").ImagePath);
        Assert.IsTrue(File.Exists(doom));
        AssertMiddle(Color.Blue, Pictures("Portal").Large);
    }

    [TestMethod]
    public async Task Update_SiteDown_StopsAsking_AndNamesEveryGame()
    {
        await Add(Enumerable.Range(1, 12).Select(number => Draft($"Game{number}", link: number)).ToArray());
        _site = _ => throw new HttpRequestException("down");

        UpdateResult result = await Update();

        Assert.AreEqual(0, result.Updated);
        Assert.HasCount(12, result.Failed);
        Assert.IsLessThan(8, _asked.Count); // up to four are asked at the same time
    }

    [TestMethod]
    public async Task Update_WithoutAKey_SaysThatOneIsNeeded()
    {
        await Add(Draft("Portal", link: 7));
        _state.ApiKey = null;

        UpdateResult result = await Update();

        Assert.IsTrue(result.NeedsApiKey);
        Assert.AreEqual("Portal", Assert.ContainsSingle(result.Failed));
    }

    [TestMethod]
    public async Task Update_NoWideArtOnTheSite_IsNoFailure()
    {
        await Add(Draft("Portal", link: 7));
        _site = _ => Reply();

        UpdateResult result = await Update();

        Assert.AreEqual((0, 0), (result.Updated, result.Failed.Count));
        Assert.EndsWith(".png", Entry("Portal").ImagePath);
    }

    [TestMethod]
    public async Task Update_Cancelled_ChangesNothing()
    {
        await Add(Draft("Portal", link: 7), Draft("Doom", link: 8));
        string[] images = Images();
        byte[] library = File.ReadAllBytes(_paths.ManifestFile);
        AppState state = _state.Current;
        int closes = _xbox.CloseCount;
        using CancellationTokenSource stop = new();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Update(new StopAtFirst(stop), stop.Token));

        CollectionAssert.AreEqual(library, File.ReadAllBytes(_paths.ManifestFile));
        CollectionAssert.AreEqual(images, Images());
        Assert.AreSame(state, _state.Current);
        Assert.AreEqual(closes, _xbox.CloseCount);
    }

    [TestMethod]
    public async Task Update_SettingOff_GoesBackToPngs_WithoutAnyDownload_AndComesBack()
    {
        await Add(Draft("Portal", Wide), Draft("Doom"));
        string doom = Entry("Doom").ImagePath;
        int downloads = _downloads.Count;
        UseTwoPictures(false);

        Assert.AreEqual(1, (await Update()).Updated);

        Assert.EndsWith(".png", Entry("Portal").ImagePath);
        AssertMiddle(Color.Red, Pictures("Portal").Small);
        Assert.AreEqual(doom, Entry("Doom").ImagePath);
        Assert.AreEqual(downloads, _downloads.Count);

        UseTwoPictures(true);
        Assert.AreEqual(1, (await Update()).Updated);
        AssertMiddle(Color.Blue, Pictures("Portal").Large);
    }

    [TestMethod]
    public async Task Update_LibraryCannotBeWritten_LeavesNoNewFileOrRecord()
    {
        await Add(Draft("Portal", link: 7));
        string[] images = Images();
        using (new FileStream(_paths.ManifestFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsExactlyAsync<LibraryException>(() => Update());
        }

        CollectionAssert.AreEqual(images, Images());
        Assert.IsNull(_service.List().Single().Home);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("<svg")]
    public async Task Update_FileIsGoneOrDamaged_IsMadeAgainFromTheSavedChoices(string? left)
    {
        await Add(Draft("Portal", Wide));
        string file = Entry("Portal").ImagePath;
        File.Delete(file);
        if (left is not null)
        {
            File.WriteAllText(file, left);
        }

        Assert.AreEqual(1, (await Update()).Updated);

        AssertMiddle(Color.Red, Pictures("Portal").Small);
        AssertMiddle(Color.Blue, Pictures("Portal").Large);
    }

    [TestMethod]
    public async Task Update_PictureGivenInTheXboxApp_IsLeftAlone()
    {
        await Add(Draft("Portal", Wide));
        LibraryEntry changed = Entry("Portal") with { ImagePath = @"C:\Users\me\166948.png" };
        await _library.ApplyAsync(document => document.Update(changed), CancellationToken.None);

        Assert.AreEqual(0, (await Update()).Updated);

        Assert.AreEqual(changed, Entry("Portal"));
    }

    // The owner's own records, from before there were two pictures.
    [TestMethod]
    [DataRow("""{"cover":"https://example.com/Old.png","wideArt":null,"logo":null,"file":null}""", "https://example.com/Old.png", null)]
    [DataRow("""{"cover":null,"wideArt":"https://example.com/art.png","logo":"https://example.com/logo.png","file":null}""", Art, Art)]
    [DataRow("""{"cover":null,"wideArt":null,"logo":null,"file":null}""", null, null)]
    public async Task OldRecord_Loads_AndCanBeUpdated(string saved, string? cover, string? home)
    {
        await Add(Draft("Portal", link: 7));
        LibraryEntry entry = Entry("Portal");
        string key = System.Text.Json.JsonSerializer.Serialize(_state.Current.Owned.Single().Key);
        File.WriteAllText(
            Path.Combine(StateFolder, "state.json"),
            $$"""{"version":1,"folders":[],"protectedApiKey":"{{_state.Current.ProtectedApiKey}}","owned":[{"id":"{{entry.Id}}","steamGridDbId":7,"title":"Portal","key":{{key}},"cover":{{saved}}}],"links":{},"isFirstRunDone":true}""");
        StateStore state = new(StateFolder);
        GameLibraryService service = CreateService(state);

        ListedGame game = service.List().Single();
        Assert.IsTrue(state.Current.UsesTwoPictures);
        Assert.AreEqual(home, (game.Home as HomeChoice.Remote)?.Art.ToString());
        Assert.IsTrue(PictureUpdater.CouldShowHomePicture(game));

        Assert.AreEqual(1, (await service.UpdatePicturesAsync(null, CancellationToken.None)).Updated);

        AssertMiddle(Color.Red, Pictures("Portal").Small); // the cover as it was
        OwnedCover now = new StateStore(StateFolder).Current.Owned.Single().Cover!;
        Assert.AreEqual(1, new StateStore(StateFolder).Current.Version);
        Assert.AreEqual(new Uri(Art), now.WideArt);
        Assert.AreEqual(home is null ? cover : null, now.Cover?.ToString());
    }

    [TestMethod]
    public async Task OnePictureFile_IsReadAsItIs_AndAForeignSvgIsNot()
    {
        byte[] png = TestImage.Solid(Color.Red);
        byte[] ours = TwoPictureFile.Create(CoverComposer.ToJpeg(png), CoverComposer.ToJpeg(png));
        string huge = Path.Combine(_root, "huge.svg");
        using (FileStream stream = File.Create(huge))
        {
            stream.Write(ours);
            stream.SetLength(20 * 1024 * 1024 + 1);
        }

        async Task<SavedPictures?> Read(string name, byte[] content)
        {
            string file = Path.Combine(_root, name);
            File.WriteAllBytes(file, content);
            return await CoverStore.ReadAsync(file, CancellationToken.None);
        }

        CollectionAssert.AreEqual(png, (await Read("a.png", png))!.Small);
        Assert.IsNull((await Read("a.png", png))!.Large);
        Assert.IsNotNull((await Read("ours.SVG", ours))?.Large);
        Assert.IsNull(await Read("foreign.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray()));
        Assert.IsNull(await Read("cut.svg", ours[..^20]));
        Assert.IsNull(await CoverStore.ReadAsync(huge, CancellationToken.None));
        Assert.IsNull(await CoverStore.ReadAsync(Path.Combine(_root, "none.svg"), CancellationToken.None));
    }

    private sealed class StopAtFirst(CancellationTokenSource stop) : IProgress<AddProgress>
    {
        public void Report(AddProgress value) => stop.Cancel();
    }
}
