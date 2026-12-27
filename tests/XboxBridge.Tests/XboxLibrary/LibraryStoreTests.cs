using System.Text;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Tests.XboxLibrary;

[TestClass]
public sealed class LibraryStoreTests
{
    private const string Disabled = """{"version":1,"provider":{"version":1,"enabled":false},"gameCache":{"version":1}}""";
    private const string UnknownVersion = """{"version":2,"provider":{"version":1,"enabled":true},"gameCache":{"version":1}}""";
    private const string NotJson = "{\"version\":1,";

    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 27, 10, 15, 30, TimeSpan.Zero).AddTicks(1234567);
    private static readonly LibraryEntry Old = Entry(1, "Old");
    private static readonly LibraryEntry Portal = Entry(2, "Portal");
    private static readonly LibraryEntry Other = Entry(3, "Other");

    private readonly string _root = Directory.CreateTempSubdirectory("xboxbridge-library-").FullName;
    private readonly FakeXboxApp _xbox = new();
    private readonly SettableTime _time = new() { Now = Now };
    private readonly ListLogger _log = new();
    private readonly LibraryPaths _paths;
    private readonly LibraryStore _store;

    public LibraryStoreTests()
    {
        _paths = new LibraryPaths(
            Path.Combine(_root, "Library", "Custom.manifest"),
            Path.Combine(_root, "Images"),
            Path.Combine(_root, "Backups"));
        _store = new LibraryStore(_paths, _xbox, _time, _log);
    }

    [TestCleanup]
    public void DeleteTree() => Directory.Delete(_root, true);

    private static LibraryEntry Entry(int number, string title) =>
        new(new Guid(number, 0, 0, new byte[8]), title, $@"D:\Games\{title}\{title}.exe", "", $@"C:\Covers\{title}.png");

    private static string Json(params LibraryEntry[] entries)
    {
        LibraryDocument document = LibraryDocument.Parse(null);
        foreach (LibraryEntry entry in entries)
        {
            document.Add(entry, Now);
        }

        return document.ToJson();
    }

    private byte[] Write(string text) => Write(Encoding.UTF8.GetBytes(text));

    private byte[] Write(byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.ManifestFile)!);
        File.WriteAllBytes(_paths.ManifestFile, bytes);
        return bytes;
    }

    private LibraryBackup WriteBackup(string text)
    {
        string file = Path.Combine(_root, "chosen.manifest");
        File.WriteAllText(file, text);
        return new LibraryBackup(file, Now);
    }

    private Task Add(LibraryEntry entry, CancellationToken ct = default) =>
        _store.ApplyAsync(document => document.Add(entry, Now), ct);

    private byte[] Manifest() => File.ReadAllBytes(_paths.ManifestFile);

    private void AssertEntries(params LibraryEntry[] expected) =>
        CollectionAssert.AreEquivalent(expected, _store.Read().Entries.ToArray());

    private void AssertOnlyManifestInFolder() =>
        CollectionAssert.AreEqual(
            new[] { _paths.ManifestFile },
            Directory.GetFileSystemEntries(Path.GetDirectoryName(_paths.ManifestFile)!));

    private void RelaunchAfterWriting(int times)
    {
        _xbox.Relaunches = times;
        _xbox.RelaunchWhen = () => File.Exists(_paths.ManifestFile)
            && File.ReadAllText(_paths.ManifestFile).Contains(Portal.Title);
    }

    private void Damage(string? content)
    {
        if (content is null)
        {
            File.Delete(_paths.ManifestFile);
        }
        else
        {
            Write(content);
        }
    }

    private static async Task<LibraryException> AssertFails(LibraryProblem problem, Func<Task> action)
    {
        LibraryException e = await Assert.ThrowsExactlyAsync<LibraryException>(action);
        Assert.AreEqual(problem, e.Problem);
        return e;
    }

    [TestMethod]
    public void DefaultPaths_AreTheOnesTheXboxAppUses()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string state = local + @"\Packages\Microsoft.GamingApp_8wekyb3d8bbwe\LocalState\";

        Assert.AreEqual(
            new LibraryPaths(
                state + @"ThirdPartyLibraries\CustomLibraryManagement\CustomLibraryManagement.manifest",
                state + @"CustomLibraryManagement\Images",
                local + @"\XboxBridge\Backups"),
            LibraryPaths.Default);
    }

    [TestMethod]
    public void Read_MissingFile_IsNewLibrary() => AssertEntries();

    [TestMethod]
    public void Read_ToleratesByteOrderMark()
    {
        Write([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Json(Old))]);

        AssertEntries(Old);
    }

    [TestMethod]
    public void Read_InvalidUtf8_IsDamaged()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Json(Old));
        bytes[Array.IndexOf(bytes, (byte)'O')] = 0xFF;
        Write(bytes);

        Assert.AreEqual(
            LibraryProblem.Damaged,
            Assert.ThrowsExactly<LibraryException>(() => _store.Read()).Problem);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(NotJson)]
    public void Read_WhileTheXboxAppIsSaving_LooksAgain(string halfWritten)
    {
        Write(halfWritten);
        _time.OnDelay = _ => Write(Json(Old));

        AssertEntries(Old);

        Assert.AreEqual(1, _time.DelayCount);
    }

    [TestMethod]
    public void Preview_WhileTheXboxAppIsSaving_LooksAgain()
    {
        Write(NotJson);
        _time.OnDelay = _ => Write(Json(Old));

        Assert.AreEqual(Old, Assert.ContainsSingle(_store.Preview(WriteBackup(Json(Portal))).Disappearing));
    }

    [TestMethod]
    [DataRow(UnknownVersion, LibraryProblem.UnsupportedFormat, 0)]
    [DataRow(NotJson, LibraryProblem.Damaged, 1)]
    public void Read_TellsDamageFromAnUnknownFormat(string content, LibraryProblem problem, int waits)
    {
        Write(content);

        Assert.AreEqual(problem, Assert.ThrowsExactly<LibraryException>(() => _store.Read()).Problem);
        Assert.AreEqual(waits, _time.DelayCount);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \r\n")]
    public async Task Apply_LibraryIsGoneButABackupHoldsGames_OnlyStartsANewOneWhenTold(string? content)
    {
        Write(Json(Old));
        await Add(Portal); // makes the backup
        int closes = _xbox.CloseCount;
        Damage(content);

        await AssertFails(LibraryProblem.Lost, () => Add(Other));
        Assert.AreEqual(LibraryProblem.Lost, Assert.ThrowsExactly<LibraryException>(() => _store.Read(mayBeNew: false)).Problem);
        Assert.AreEqual(closes, _xbox.CloseCount);
        AssertEntries();

        await _store.ApplyAsync(document => document.Add(Other, Now), default, mayStartNew: true);
        AssertEntries(Other);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("no games")]
    public async Task Apply_LibraryIsGoneAndTheNewestBackupIsEmpty_StartsANewOne(string newest)
    {
        Directory.CreateDirectory(_paths.BackupsFolder);
        File.WriteAllText(Path.Combine(_paths.BackupsFolder, "library-20200101T0000000000000Z.manifest"), Json(Old));
        File.WriteAllText(
            Path.Combine(_paths.BackupsFolder, "library-20200102T0000000000000Z.manifest"), newest.Length == 0 ? "" : Json());

        await Add(Portal);

        AssertEntries(Portal);
    }

    [TestMethod]
    public async Task Apply_LibraryLockedAndThenFoundGone_IsRefused()
    {
        Write(Json(Old));
        await Add(Portal);
        FileStream locked = new(_paths.ManifestFile, FileMode.Open, FileAccess.Read, FileShare.None);
        _xbox.OnClose = _ =>
        {
            locked.Dispose();
            Damage("");
        };

        await AssertFails(LibraryProblem.Lost, () => Add(Other));

        Assert.IsEmpty(Manifest());
    }

    [TestMethod]
    public void Read_WorksWhileXboxAppHasFileOpen()
    {
        Write(Json(Old));
        using FileStream open = new(
            _paths.ManifestFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        AssertEntries(Old);
    }

    [TestMethod]
    public async Task Apply_ReadsAfterClosing()
    {
        Write(Json(Old));
        _xbox.OnClose = _ => Write(Json(Old, Other));

        await Add(Portal);

        AssertEntries(Old, Other, Portal);
    }

    [TestMethod]
    public async Task Apply_WritesUtf8WithoutByteOrderMark()
    {
        Write([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Json(Old))]);
        LibraryEntry pokemon = Entry(4, "Pokémon");

        await Add(pokemon);

        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(Json(Old, pokemon)), Manifest());
        AssertOnlyManifestInFolder();
    }

    [TestMethod]
    public async Task Apply_BacksUpFirst()
    {
        byte[] original = Write([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Json(Old))]);

        await Add(Portal);

        LibraryBackup backup = Assert.ContainsSingle(_store.Backups());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(backup.File));
        Assert.AreEqual(Now, backup.TakenAt);
    }

    [TestMethod]
    public async Task Apply_RemovesOldLeftovers_ButNothingElse()
    {
        Write(Json(Old));
        string folder = Path.GetDirectoryName(_paths.ManifestFile)!;
        string old = Path.Combine(folder, "xboxbridge-old.tmp");
        string held = Path.Combine(folder, "xboxbridge-held.tmp");
        string recent = Path.Combine(folder, "xboxbridge-recent.tmp");
        string theirs = Path.Combine(folder, "other.tmp");
        foreach (string file in new[] { old, held, recent, theirs })
        {
            File.WriteAllText(file, "x");
            File.SetLastWriteTimeUtc(file, Now.UtcDateTime.AddHours(file == recent ? -23 : -25));
        }

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Add(Portal);
        }

        CollectionAssert.AreEquivalent(new[] { _paths.ManifestFile, held, recent, theirs }, Directory.GetFiles(folder));
        AssertEntries(Old, Portal);
    }

    [TestMethod]
    public async Task Apply_KeepsTenBackups()
    {
        Directory.CreateDirectory(_paths.BackupsFolder);
        string[] foreign = [.. new[] { "library-mine.manifest", "notes.txt", "library-20200101.manifest" }
            .Select(name => Path.Combine(_paths.BackupsFolder, name))];
        foreach (string file in foreign)
        {
            File.WriteAllText(file, "");
        }

        List<string> originals = [];
        for (int i = 0; i < 13; i++)
        {
            originals.Add(Encoding.UTF8.GetString(Write(Json(Entry(100 + i, "Game" + i)))));
            await Add(Portal);
        }

        IReadOnlyList<LibraryBackup> backups = _store.Backups();
        CollectionAssert.AreEqual(
            Enumerable.Reverse(originals).Take(10).ToArray(),
            backups.Select(backup => File.ReadAllText(backup.File)).ToArray());
        Assert.HasCount(10, backups.Select(backup => backup.TakenAt).Distinct().ToArray());
        Assert.IsTrue(foreign.All(File.Exists));
        Assert.HasCount(13, Directory.GetFiles(_paths.BackupsFolder));
    }

    [TestMethod]
    public async Task Apply_ClockMovedBack_KeepsTheNewBackup()
    {
        for (int i = 0; i < 10; i++)
        {
            Write(Json(Old));
            await Add(Portal);
        }

        _time.Now = Now.AddYears(-1);
        byte[] original = Write(Json(Other));
        await Add(Portal);

        Assert.HasCount(10, _store.Backups());
        LibraryBackup newest = _store.Backups().Single(backup => backup.TakenAt == _time.Now);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(newest.File));
    }

    [TestMethod]
    public async Task Apply_BackupFails_WritesNothing()
    {
        byte[] original = Write(Json(Old));
        File.WriteAllText(_paths.BackupsFolder, "a file where the folder should be");

        LibraryException e = await AssertFails(LibraryProblem.CannotWrite, () => Add(Portal));

        Assert.IsInstanceOfType<IOException>(e.InnerException);
        CollectionAssert.AreEqual(original, Manifest());
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_XboxAppMissing_StopsFirst()
    {
        _xbox.IsInstalled = false;

        await AssertFails(LibraryProblem.XboxAppMissing, () => Add(Portal));
        await AssertFails(
            LibraryProblem.XboxAppMissing,
            () => _store.RestoreAsync(new LibraryBackup(Path.Combine(_root, "none"), Now), default));

        Assert.AreEqual(0, _xbox.CloseCount);
        Assert.AreEqual(0, _xbox.OpenCount);
        Assert.IsEmpty(Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    public async Task Apply_WontClose_ChangesNothing()
    {
        byte[] original = Write(Json(Old));
        _xbox.Closes = false;

        await AssertFails(LibraryProblem.XboxAppWouldNotClose, () => Add(Portal));

        CollectionAssert.AreEqual(original, Manifest());
        Assert.IsEmpty(_store.Backups());
    }

    [TestMethod]
    [DataRow(UnknownVersion, LibraryProblem.UnsupportedFormat)]
    [DataRow(NotJson, LibraryProblem.Damaged)]
    [DataRow(Disabled, LibraryProblem.AddedGamesDisabled)]
    public async Task Apply_UnusableFile_DoesNotCloseXboxApp(string content, LibraryProblem problem)
    {
        byte[] original = Write(content);

        await AssertFails(problem, () => Add(Portal));

        CollectionAssert.AreEqual(original, Manifest());
        Assert.AreEqual(0, _xbox.CloseCount);
        Assert.AreEqual(0, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_UnsupportedFormat_ChangesNothing()
    {
        Write(Json(Old));
        _xbox.OnClose = _ => Write(UnknownVersion);

        await AssertFails(LibraryProblem.UnsupportedFormat, () => Add(Portal));

        Assert.AreEqual(UnknownVersion, Encoding.UTF8.GetString(Manifest()));
        Assert.IsEmpty(_store.Backups());
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    [DataRow(FileShare.None)]
    [DataRow(FileShare.Read)] // readable, so only the final replace fails
    public async Task Apply_WriteFails_LeavesOriginalIntact(FileShare share)
    {
        byte[] original = Write(Json(Old));
        using (new FileStream(_paths.ManifestFile, FileMode.Open, FileAccess.Read, share))
        {
            LibraryException e = await AssertFails(LibraryProblem.CannotWrite, () => Add(Portal));
            Assert.IsNotNull(e.InnerException);
        }

        CollectionAssert.AreEqual(original, Manifest());
        AssertOnlyManifestInFolder();
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_FileLockedUntilXboxAppCloses_Succeeds()
    {
        Write(Json(Old));
        FileStream locked = new(_paths.ManifestFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        _xbox.OnClose = _ => locked.Dispose();

        await Add(Portal);

        AssertEntries(Old, Portal);
    }

    [TestMethod]
    public async Task Apply_XboxOverwritesOnce_RetriesAndSucceeds()
    {
        byte[] original = Write(Json(Old));
        RelaunchAfterWriting(1);
        _xbox.OnClose = count =>
        {
            if (count == 2)
            {
                Write(Json(Old, Other));
            }
        };

        await Add(Portal);

        AssertEntries(Old, Other, Portal);
        Assert.AreEqual(3, _xbox.CloseCount);
        Assert.AreEqual(1, _xbox.OpenCount);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Assert.ContainsSingle(_store.Backups()).File));
    }

    [TestMethod]
    public async Task Apply_XboxAlwaysOverwrites_ThrowsChangesLost()
    {
        byte[] original = Write(Json(Old));
        RelaunchAfterWriting(int.MaxValue);
        _xbox.OnClose = _ => Write(original);

        await AssertFails(LibraryProblem.ChangesLost, () => Add(Portal));

        Assert.AreEqual(4, _xbox.CloseCount);
        Assert.AreEqual(1, _xbox.OpenCount);
        Assert.ContainsSingle(_store.Backups());
    }

    [TestMethod]
    public async Task Apply_XboxLeavesUnknownVersion_ThrowsUnsupportedOnRetry()
    {
        Write(Json(Old));
        RelaunchAfterWriting(1);
        _xbox.OnClose = count =>
        {
            if (count == 2)
            {
                Write(UnknownVersion);
            }
        };

        await AssertFails(LibraryProblem.UnsupportedFormat, () => Add(Portal));

        Assert.AreEqual(3, _xbox.CloseCount);
        Assert.AreEqual(UnknownVersion, Encoding.UTF8.GetString(Manifest()));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Apply_ReopensOnlyIfItWasRunning(bool wasRunning)
    {
        Write(Json(Old));
        _xbox.IsRunning = wasRunning;

        await Add(Portal);

        Assert.AreEqual(wasRunning ? 1 : 0, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_AppStartsBeforeTheFirstClose_Reopens()
    {
        _xbox.IsRunning = false;
        _xbox.OnClose = _ => _xbox.IsRunning = true;

        await Add(Portal);

        AssertEntries(Portal);
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_AppStartsDuringTheWrite_Reopens()
    {
        _xbox.IsRunning = false;
        RelaunchAfterWriting(1);

        await Add(Portal);

        AssertEntries(Portal);
        Assert.AreEqual(2, _xbox.CloseCount);
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_RelaunchedAppWontClose_Fails()
    {
        Write(Json(Old));
        RelaunchAfterWriting(1);
        _xbox.OnClose = count => _xbox.Closes = count < 2;

        await AssertFails(LibraryProblem.XboxAppWouldNotClose, () => Add(Portal));

        Assert.AreEqual(0, _xbox.OpenCount);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" \r\n")]
    [DataRow(null)]
    [DataRow(NotJson)]
    public async Task Apply_DamagedByTheFirstClose_KeepsEarlierGames(string? damage)
    {
        byte[] original = Write(Json(Old, Other));
        _xbox.OnClose = _ => Damage(damage);

        await Add(Portal);

        AssertEntries(Old, Other, Portal);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Assert.ContainsSingle(_store.Backups()).File));
        Assert.IsTrue(_log.Lines.Any(line => line.Level == LogLevel.Warning));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(null)]
    [DataRow(NotJson)]
    public async Task Apply_DamagedByClosingARelaunchedApp_KeepsEarlierGames(string? damage)
    {
        byte[] original = Write(Json(Old, Other));
        RelaunchAfterWriting(1);
        _xbox.OnClose = count =>
        {
            if (count == 2)
            {
                Damage(damage);
            }
        };

        int runs = 0;
        await _store.ApplyAsync(
            document =>
            {
                runs++;
                document.Add(Portal, Now);
            },
            default);

        AssertEntries(Old, Other, Portal);
        Assert.AreEqual(1, runs); // our own write is the last good copy, and it holds the change
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Assert.ContainsSingle(_store.Backups()).File));
    }

    [TestMethod]
    public async Task Apply_DamagedAfterALaterValidRead_UsesTheLaterOne()
    {
        Write(Json(Old));
        _xbox.Relaunches = 1;
        _xbox.OnClose = count => Write(count == 1 ? Json(Old, Other) : "");

        await Add(Portal);

        AssertEntries(Old, Other, Portal);
    }

    [TestMethod]
    public async Task Apply_DamagedAndCancelled_PutsTheGoodBytesBack()
    {
        byte[] original = Write(Json(Old));
        using CancellationTokenSource cancel = new();
        _xbox.OnClose = _ =>
        {
            Write("");
            cancel.Cancel();
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => Add(Portal, cancel.Token));

        CollectionAssert.AreEqual(original, Manifest());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Assert.ContainsSingle(_store.Backups()).File));
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_DamagedAndSecondChangeThrows_PutsTheGoodBytesBack()
    {
        byte[] original = Write(Json(Old));
        InvalidOperationException thrown = new("from the change");
        _xbox.Relaunches = 1;
        _xbox.OnClose = count => Damage(count == 1 ? Json(Old) : "");
        int runs = 0;

        InvalidOperationException caught = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _store.ApplyAsync(
                _ =>
                {
                    if (++runs == 2)
                    {
                        throw thrown;
                    }
                },
                default));

        Assert.AreSame(thrown, caught);
        CollectionAssert.AreEqual(original, Manifest());
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_DamagedAndBackupFails_PutsTheGoodBytesBack()
    {
        byte[] original = Write(Json(Old));
        File.WriteAllText(_paths.BackupsFolder, "a file where the folder should be");
        _xbox.OnClose = _ => Write("");

        await AssertFails(LibraryProblem.CannotWrite, () => Add(Portal));

        CollectionAssert.AreEqual(original, Manifest());
    }

    [TestMethod]
    public async Task Apply_CannotPutBack_KeepsTheErrorAndABackup()
    {
        byte[] original = Write(Json(Old));
        using CancellationTokenSource cancel = new();
        FileStream? locked = null;
        _xbox.OnClose = _ =>
        {
            Write("");
            locked = new FileStream(_paths.ManifestFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            cancel.Cancel();
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => Add(Portal, cancel.Token));
        locked!.Dispose();

        CollectionAssert.AreEqual(original, File.ReadAllBytes(Assert.ContainsSingle(_store.Backups()).File));
        Assert.IsTrue(_log.Lines.Any(line => line.Level == LogLevel.Warning));
    }

    [TestMethod]
    public async Task Apply_DamagedButAppStillRunning_OnlyBacksUp()
    {
        byte[] original = Write(Json(Old));
        _xbox.Closes = false;
        _xbox.OnClose = _ => Write("");

        await AssertFails(LibraryProblem.XboxAppWouldNotClose, () => Add(Portal));

        Assert.IsEmpty(Manifest());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Assert.ContainsSingle(_store.Backups()).File));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Apply_GameAddedBeforeTheMove_SurvivesALaterDamage(bool appIsBack)
    {
        Write(Json(Old));
        _xbox.OnClose = count =>
        {
            if (count == 2)
            {
                Write("");
            }
        };
        int runs = 0;

        await _store.ApplyAsync(
            document =>
            {
                document.Add(Portal, Now);
                if (++runs == 1)
                {
                    Write(Json(Old, Other));
                    _xbox.IsRunning = appIsBack;
                }
            },
            default);

        AssertEntries(Old, Other, Portal);
    }

    [TestMethod]
    public async Task Apply_GameAddedAfterTheWrite_SurvivesALaterDamage()
    {
        Write(Json(Old));
        RelaunchAfterWriting(1);
        _xbox.OnClose = count =>
        {
            if (count > 1)
            {
                Write(count == 2 ? Json(Old, Other) : "");
            }
        };

        await Add(Portal);

        AssertEntries(Old, Other, Portal);
    }

    [TestMethod]
    public async Task Apply_DamagedAfterTheLastWrite_KeepsTheNewestGoodBytes()
    {
        byte[] original = Write(Json(Old));
        _xbox.Relaunches = 2;
        _xbox.RelaunchWhen = () => _xbox.CloseCount == 1 || Encoding.UTF8.GetString(Manifest()).Contains(Portal.Title);
        _xbox.OnClose = count =>
        {
            if (count > 1)
            {
                Write(count == 2 ? Json(Old, Other) : "");
            }
        };

        await AssertFails(LibraryProblem.ChangesLost, () => Add(Portal));

        AssertEntries(Old, Other, Portal);
        Assert.IsTrue(_store.Backups().Any(backup => File.ReadAllBytes(backup.File).SequenceEqual(original)));
    }

    [TestMethod]
    public async Task Restore_DamagedByTheFirstClose_BacksUpTheGoodBytes()
    {
        byte[] original = Write(Json(Portal));
        _xbox.OnClose = _ => Write("");

        await _store.RestoreAsync(WriteBackup(Json(Old)), default);

        AssertEntries(Old);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Assert.ContainsSingle(_store.Backups()).File));
    }

    [TestMethod]
    public async Task Apply_AppBackBeforeTheMove_StartsOver()
    {
        Write(Json(Old));
        _xbox.Relaunches = 1;
        _xbox.OnClose = count =>
        {
            if (count == 2)
            {
                CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(Json(Old)), Manifest());
                Write(Json(Old, Other));
            }
        };

        await Add(Portal);

        AssertEntries(Old, Other, Portal);
        Assert.AreEqual(2, _xbox.CloseCount);
        AssertOnlyManifestInFolder();
    }

    [TestMethod]
    public async Task Apply_AppAlwaysBackBeforeTheMove_ChangesNothing()
    {
        byte[] original = Write(Json(Old));
        _xbox.Relaunches = int.MaxValue;

        await AssertFails(LibraryProblem.ChangesLost, () => Add(Portal));

        CollectionAssert.AreEqual(original, Manifest());
        Assert.AreEqual(2, _xbox.CloseCount);
    }

    [TestMethod]
    public async Task Apply_FileChangesBeforeTheMove_StartsOver()
    {
        Write(Json(Old));
        int runs = 0;

        await _store.ApplyAsync(
            document =>
            {
                document.Add(Portal, Now);
                if (++runs == 1)
                {
                    Write(Json(Old, Other));
                }
            },
            default);

        AssertEntries(Old, Other, Portal);
        Assert.AreEqual(2, runs);
        Assert.AreEqual(2, _xbox.CloseCount);
    }

    [TestMethod]
    public async Task Apply_BriefLock_IsWaitedOut()
    {
        Write(Json(Old));
        using FileStream locked = new(_paths.ManifestFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        _time.OnDelay = count =>
        {
            if (count == 2)
            {
                locked.Dispose();
            }
        };

        await Add(Portal);

        AssertEntries(Old, Portal);
        Assert.AreEqual(2, _time.DelayCount);
        Assert.AreEqual(1, _xbox.CloseCount);
    }

    [TestMethod]
    public async Task Apply_LongLock_GivesUpAfterFiveTries()
    {
        Write(Json(Old));
        using FileStream locked = new(_paths.ManifestFile, FileMode.Open, FileAccess.Read, FileShare.Read);

        await AssertFails(LibraryProblem.CannotWrite, () => Add(Portal));

        Assert.AreEqual(4, _time.DelayCount);
    }

    [TestMethod]
    public void Reads_ThatFail_SayCannotRead()
    {
        Write(Json(Old));
        LibraryBackup backup = WriteBackup(Json(Old));
        using FileStream locked = new(_paths.ManifestFile, FileMode.Open, FileAccess.Read, FileShare.None);

        foreach (Action read in (Action[])[
            () => _store.Read(),
            () => _store.Preview(backup),
            () => _store.Preview(new LibraryBackup(Path.Combine(_root, "none"), Now))])
        {
            Assert.AreEqual(LibraryProblem.CannotRead, Assert.ThrowsExactly<LibraryException>(read).Problem);
        }
    }

    [TestMethod]
    public async Task Apply_ReopenFails_IsStillSuccess()
    {
        _xbox.OpenFailure = new InvalidOperationException("explorer is missing");

        await Add(Portal);

        AssertEntries(Portal);
        Assert.IsTrue(_log.Lines.Any(line => line.Level == LogLevel.Warning));
    }

    [TestMethod]
    public async Task Apply_ReopenFails_KeepsTheRealError()
    {
        _xbox.OpenFailure = new InvalidOperationException("explorer is missing");
        _xbox.Closes = false;

        await AssertFails(LibraryProblem.XboxAppWouldNotClose, () => Add(Portal));
    }

    [TestMethod]
    public async Task Apply_NoLibraryFolderYet_CreatesIt()
    {
        await Add(Portal);

        AssertEntries(Portal);
        Assert.IsEmpty(_store.Backups());
    }

    [TestMethod]
    public async Task Apply_EntriesReorderedByXboxApp_IsSuccess()
    {
        Write(Json(Old));
        RelaunchAfterWriting(1);
        _xbox.OnClose = count =>
        {
            if (count == 2)
            {
                Write(Json(Portal, Old));
            }
        };

        await Add(Portal);

        Assert.AreEqual(2, _xbox.CloseCount);
        AssertEntries(Old, Portal);
    }

    [TestMethod]
    public async Task Apply_ChangeThrows_PropagatesUnchanged()
    {
        byte[] original = Write(Json(Old));
        IOException thrown = new("from the change");

        IOException caught = await Assert.ThrowsExactlyAsync<IOException>(
            () => _store.ApplyAsync(_ => throw thrown, default));

        Assert.AreSame(thrown, caught);
        CollectionAssert.AreEqual(original, Manifest());
        Assert.IsEmpty(_store.Backups());
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_CancelledWhileClosing_WritesNothingAndReopens()
    {
        byte[] original = Write(Json(Old));
        using CancellationTokenSource cancel = new();
        _xbox.OnClose = _ => cancel.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Add(Portal, cancel.Token));

        CollectionAssert.AreEqual(original, Manifest());
        Assert.IsEmpty(_store.Backups());
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Apply_CancelledAfterWriting_StillFinishes()
    {
        byte[] original = Write(Json(Old));
        using CancellationTokenSource cancel = new();
        RelaunchAfterWriting(1);
        _xbox.OnClose = count =>
        {
            if (count == 2)
            {
                cancel.Cancel();
                Write(original);
            }
        };

        await Add(Portal, cancel.Token);

        AssertEntries(Old, Portal);
    }

    [TestMethod]
    public async Task Apply_TwoAtOnce_KeepsBothChanges()
    {
        TaskCompletionSource gate = new();
        _xbox.CloseGate = gate.Task;

        Task first = Add(Portal);
        Task second = Add(Other);
        Assert.AreEqual(1, _xbox.CloseCount);
        gate.SetResult();
        await Task.WhenAll(first, second);

        AssertEntries(Portal, Other);
    }

    [TestMethod]
    public async Task Apply_LogsNoTitlesOrPaths()
    {
        byte[] original = Write(Json(Old));
        _xbox.OpenFailure = new IOException(_root);
        RelaunchAfterWriting(int.MaxValue);
        _xbox.OnClose = count => Write(count == 2 ? Encoding.UTF8.GetBytes(NotJson) : original);

        await AssertFails(LibraryProblem.ChangesLost, () => Add(Portal));

        (LogLevel, string Text)[] visible = [.. _log.Lines.Where(line => line.Level > LogLevel.Debug)];
        Assert.IsNotEmpty(visible);
        Assert.IsFalse(visible.Any(line => line.Text.Contains("Portal") || line.Text.Contains(_root)));
    }

    [TestMethod]
    public void Preview_ListsBothDirections()
    {
        Write(Json(Old, Portal));

        RestorePreview preview = _store.Preview(WriteBackup(Json(Old, Other)));

        Assert.AreEqual(Other, Assert.ContainsSingle(preview.ComingBack));
        Assert.AreEqual(Portal, Assert.ContainsSingle(preview.Disappearing));
    }

    [TestMethod]
    public void ReadEntries_ListsTheBackup_OrSaysItCannot()
    {
        Assert.AreEqual(Old, Assert.ContainsSingle(_store.ReadEntries(WriteBackup(Json(Old)))));
        Assert.ThrowsExactly<LibraryException>(() => _store.ReadEntries(WriteBackup(NotJson)));
    }

    [TestMethod]
    public async Task Restore_BacksUpCurrentFirst()
    {
        byte[] current = Write(Json(Portal));
        string content = "\uFEFF " + Json(Old);
        LibraryBackup backup = WriteBackup(content);

        await _store.RestoreAsync(backup, default);

        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(content), Manifest());
        CollectionAssert.AreEqual(current, File.ReadAllBytes(Assert.ContainsSingle(_store.Backups()).File));
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Restore_OldestOfTen_SurvivesPruning()
    {
        for (int i = 0; i < 10; i++)
        {
            Write(Json(Entry(100 + i, "Game" + i)));
            await Add(Portal);
        }

        LibraryBackup oldest = _store.Backups()[^1];
        await _store.RestoreAsync(oldest, default);

        AssertEntries(Entry(100, "Game0"));
        Assert.IsFalse(File.Exists(oldest.File));
        Assert.HasCount(10, _store.Backups());
    }

    [TestMethod]
    [DataRow(UnknownVersion, LibraryProblem.UnsupportedFormat)]
    [DataRow(NotJson, LibraryProblem.Damaged)]
    public async Task Restore_UnusableBackup_ChangesNothing(string content, LibraryProblem problem)
    {
        byte[] original = Write(Json(Old));

        await AssertFails(problem, () => _store.RestoreAsync(WriteBackup(content), default));

        CollectionAssert.AreEqual(original, Manifest());
        Assert.IsEmpty(_store.Backups());
        Assert.AreEqual(0, _xbox.CloseCount);
    }

    [TestMethod]
    [DataRow(new byte[] { 0, 0, 0, 0 })]
    [DataRow(new byte[] { 0x7B, 0xFF, 0x7D })]
    [DataRow(new byte[] { 0x7B, 0x22 })]
    public async Task Restore_CurrentFileIsNotJson_ReplacesIt(byte[] damaged)
    {
        Write(damaged);
        LibraryBackup backup = WriteBackup(Json(Old));

        RestorePreview preview = _store.Preview(backup);
        await _store.RestoreAsync(backup, default);

        Assert.AreEqual(Old, Assert.ContainsSingle(preview.ComingBack));
        Assert.IsEmpty(preview.Disappearing);
        AssertEntries(Old);
        CollectionAssert.AreEqual(damaged, File.ReadAllBytes(Assert.ContainsSingle(_store.Backups()).File));
    }

    [TestMethod]
    [DataRow(UnknownVersion, LibraryProblem.UnsupportedFormat)]
    [DataRow("[]", LibraryProblem.UnsupportedFormat)]
    [DataRow("""{"version":1,"version":1}""", LibraryProblem.UnsupportedFormat)]
    [DataRow(Disabled, LibraryProblem.AddedGamesDisabled)]
    public async Task Restore_CurrentFileIsUnknownOrDisabled_IsRefused(string content, LibraryProblem problem)
    {
        byte[] original = Write(content);
        LibraryBackup backup = WriteBackup(Json(Old));

        await AssertFails(problem, () => _store.RestoreAsync(backup, default));

        Assert.AreEqual(problem, Assert.ThrowsExactly<LibraryException>(() => _store.Preview(backup)).Problem);
        CollectionAssert.AreEqual(original, Manifest());
        Assert.AreEqual(0, _xbox.CloseCount);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Restart_ClosesAndOpens_EvenIfItWasNotRunning(bool isRunning)
    {
        _xbox.IsRunning = isRunning;

        await _store.RestartXboxAppAsync(CancellationToken.None);

        Assert.AreEqual(1, _xbox.CloseCount);
        Assert.AreEqual(1, _xbox.OpenCount);
    }

    [TestMethod]
    public async Task Restart_WontClose_IsReported()
    {
        _xbox.Closes = false;

        LibraryException error = await Assert.ThrowsExactlyAsync<LibraryException>(
            () => _store.RestartXboxAppAsync(CancellationToken.None));

        Assert.AreEqual(LibraryProblem.XboxAppWouldNotClose, error.Problem);
        Assert.AreEqual(0, _xbox.OpenCount);
    }

    private sealed class SettableTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public Action<int>? OnDelay { get; set; }

        public int DelayCount { get; private set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            DelayCount++;
            OnDelay?.Invoke(DelayCount);
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }

    private sealed class ListLogger : ILogger<LibraryStore>
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Lines.Add((logLevel, formatter(state, exception) + exception));
    }
}
