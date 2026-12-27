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
    public void Read_InvalidUtf8_IsUnsupported()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Json(Old));
        bytes[Array.IndexOf(bytes, (byte)'O')] = 0xFF;
        Write(bytes);

        Assert.AreEqual(
            LibraryProblem.UnsupportedFormat,
            Assert.ThrowsExactly<LibraryException>(() => _store.Read()).Problem);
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
    [DataRow(NotJson, LibraryProblem.UnsupportedFormat)]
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
        _xbox.Relaunches = 1;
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
        _xbox.Relaunches = int.MaxValue;
        _xbox.OnClose = _ => Write(original);

        await AssertFails(LibraryProblem.ChangesLost, () => Add(Portal));

        Assert.AreEqual(4, _xbox.CloseCount);
        Assert.AreEqual(1, _xbox.OpenCount);
        Assert.ContainsSingle(_store.Backups());
    }

    [TestMethod]
    public async Task Apply_XboxLeavesUnreadableFile_ThrowsUnsupportedOnRetry()
    {
        Write(Json(Old));
        _xbox.Relaunches = 1;
        _xbox.OnClose = count =>
        {
            if (count == 2)
            {
                Write(NotJson);
            }
        };

        await AssertFails(LibraryProblem.UnsupportedFormat, () => Add(Portal));

        Assert.AreEqual(3, _xbox.CloseCount);
        Assert.AreEqual(NotJson, Encoding.UTF8.GetString(Manifest()));
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    [DataRow(false, true)]
    public async Task Apply_ReopensOnlyIfItWasRunning(bool wasRunning, bool fails)
    {
        Write(Json(Old));
        _xbox.IsRunning = wasRunning;
        _xbox.Closes = !fails;

        if (fails)
        {
            await AssertFails(LibraryProblem.XboxAppWouldNotClose, () => Add(Portal));
        }
        else
        {
            await Add(Portal);
        }

        Assert.AreEqual(wasRunning ? 1 : 0, _xbox.OpenCount);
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
        _xbox.Relaunches = 1;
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
        _xbox.Relaunches = 1;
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
        _xbox.Relaunches = int.MaxValue;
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
    [DataRow(UnknownVersion)]
    [DataRow(NotJson)]
    public async Task Restore_UnsupportedBackup_ChangesNothing(string content)
    {
        byte[] original = Write(Json(Old));

        await AssertFails(
            LibraryProblem.UnsupportedFormat, () => _store.RestoreAsync(WriteBackup(content), default));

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

    private sealed class SettableTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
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
