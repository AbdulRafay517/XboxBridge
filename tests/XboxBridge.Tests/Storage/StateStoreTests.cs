using System.Text.Json.Nodes;
using XboxBridge.Core.Storage;

namespace XboxBridge.Tests.Storage;

[TestClass]
public sealed class StateStoreTests
{
    private const string Key = "test-key-123";

    private readonly string _root = Directory.CreateTempSubdirectory("xboxbridge-state-").FullName;
    private readonly string _folder;
    private readonly string _file;

    public StateStoreTests()
    {
        _folder = Path.Combine(_root, "XboxBridge");
        _file = Path.Combine(_folder, "state.json");
    }

    [TestCleanup]
    public void DeleteTree() => Directory.Delete(_root, true);

    private void Write(string text)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(_file, text);
    }

    [TestMethod]
    public void NewStore_HasDefaults_AndWritesNothing()
    {
        StateStore store = new(_folder);

        Assert.AreEqual(1, store.Current.Version);
        Assert.IsEmpty(store.Current.Folders);
        Assert.IsEmpty(store.Current.Owned);
        Assert.IsEmpty(store.Current.Links);
        Assert.IsNull(store.ApiKey);
        Assert.IsFalse(store.IsReadOnly);
        Assert.IsFalse(Directory.Exists(_folder));
    }

    [TestMethod]
    public void Update_RoundTrips()
    {
        OwnedGame linked = new(Guid.NewGuid(), 7);
        OwnedGame unlinked = new(Guid.NewGuid(), null);
        new StateStore(_folder).Update(state => state with
        {
            Folders = [@"D:\Jeux é 日本"],
            Owned = [linked, unlinked],
            Links = new Dictionary<string, long> { [@"d:\jeux\É.exe|-Fast"] = 42 },
        });

        AppState read = new StateStore(_folder).Current;

        CollectionAssert.AreEqual(new[] { @"D:\Jeux é 日本" }, read.Folders.ToArray());
        CollectionAssert.AreEqual(new[] { linked, unlinked }, read.Owned.ToArray());
        Assert.AreEqual(42, read.Links[@"d:\jeux\É.exe|-Fast"]);
        CollectionAssert.AreEqual(new[] { _file }, Directory.GetFileSystemEntries(_folder));
    }

    [TestMethod]
    public void ApiKey_IsTrimmed_AndNotReadableInTheFile()
    {
        StateStore store = new(_folder) { ApiKey = $"  {Key}\n" };

        Assert.AreEqual(Key, store.ApiKey);
        Assert.AreEqual(Key, new StateStore(_folder).ApiKey);
        string file = File.ReadAllText(_file);
        Assert.DoesNotContain(Key, file);
        Assert.DoesNotContain(Convert.ToBase64String("test-key-123"u8), file);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("  ")]
    public void ApiKey_Empty_RemovesIt(string? value)
    {
        StateStore store = new(_folder) { ApiKey = Key };

        store.ApiKey = value;

        Assert.IsNull(store.ApiKey);
        Assert.IsNull(new StateStore(_folder).Current.ProtectedApiKey);
    }

    [TestMethod]
    [DataRow("AQIDBA==")] // what another Windows user's key looks like to us
    [DataRow("not base64!")]
    public void ApiKey_ThatCannotBeDecrypted_IsNull(string value)
    {
        StateStore store = new(_folder);
        store.Update(state => state with { ProtectedApiKey = value });

        Assert.IsNull(store.ApiKey);
    }

    [TestMethod]
    public void NewerVersion_IsReported_AndNeverOverwritten()
    {
        const string Newer = """{"version":2,"folders":{"shape":"unknown"}}""";
        Write(Newer);
        StateStore store = new(_folder);

        Assert.IsTrue(store.IsReadOnly);
        Assert.IsEmpty(store.Current.Folders);
        store.Update(state => state with { Folders = [@"D:\Games"] });
        store.ApiKey = Key;

        Assert.AreEqual(Newer, File.ReadAllText(_file));
        CollectionAssert.AreEqual(new[] { _file }, Directory.GetFileSystemEntries(_folder));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("{\"version\":1,")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("""{"version":1,"owned":"text"}""")]
    public void CorruptFile_IsSetAside(string content)
    {
        Write(content);
        StateStore store = new(_folder);

        Assert.IsEmpty(store.Current.Owned);
        Assert.IsFalse(store.IsReadOnly);
        Assert.IsFalse(File.Exists(_file));
        Assert.AreEqual(content, File.ReadAllText(_file + ".bad"));

        store.Update(state => state with { Folders = [@"D:\Games"] });
        Assert.HasCount(1, new StateStore(_folder).Current.Folders);
    }

    [TestMethod]
    public void MissingFields_GetDefaults()
    {
        Write("""{"version":1}""");

        AppState state = new StateStore(_folder).Current;

        Assert.IsEmpty(state.Folders);
        Assert.IsEmpty(state.Owned);
        Assert.IsEmpty(state.Links);
    }

    [TestMethod]
    public void UnreadableFile_IsNotReplacedByDefaults()
    {
        new StateStore(_folder).Update(state => state with { Folders = [@"D:\Games"] });
        StateStore store = new(_folder);
        using (new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsExactly<IOException>(() => store.Update(state => state with { Folders = [] }));
        }

        Assert.HasCount(1, store.Current.Folders);
    }

    [TestMethod]
    public void FailedSave_KeepsTheOldState()
    {
        int waits = 0;
        StateStore store = new(_folder, _ => waits++);
        store.Update(state => state with { Folders = [@"D:\Games"] });
        using (new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception? error = null;
            try
            {
                store.Update(state => state with { Folders = [] });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error = e;
            }

            Assert.IsNotNull(error);
            Assert.AreEqual(4, waits);
        }

        Assert.HasCount(1, store.Current.Folders);
        CollectionAssert.AreEqual(new[] { _file }, Directory.GetFileSystemEntries(_folder));
    }

    [TestMethod]
    [DataRow(FileShare.Read)] // access denied
    [DataRow(FileShare.None)]
    public void BrieflyLockedFile_IsSavedOnceItIsFree(FileShare share)
    {
        FileStream? locked = null;
        int waits = 0;
        StateStore store = new(_folder, _ =>
        {
            waits++;
            locked?.Dispose();
        });
        store.Update(state => state with { Folders = [@"D:\Old"] });
        locked = new FileStream(_file, FileMode.Open, FileAccess.Read, share);

        store.Update(state => state with { Folders = [@"D:\New"] });

        Assert.AreEqual(1, waits);
        CollectionAssert.AreEqual(new[] { @"D:\New" }, new StateStore(_folder).Current.Folders.ToArray());
        CollectionAssert.AreEqual(new[] { _file }, Directory.GetFileSystemEntries(_folder));
    }

    [TestMethod]
    public void Update_FromManyThreads_LosesNothing()
    {
        StateStore store = new(_folder);

        Parallel.For(0, 40, number =>
            store.Update(state => state with { Folders = [.. state.Folders, $@"D:\{number}"] }));

        Assert.HasCount(40, new StateStore(_folder).Current.Folders);
        Assert.AreEqual(40, (JsonNode.Parse(File.ReadAllText(_file))!["folders"] as JsonArray)!.Count);
    }

    [TestMethod]
    public void FirstRun_IsNotDone_InAFileFromBefore_AndIsRemembered()
    {
        Write("""{"version":1,"folders":["D:\\Games"],"protectedApiKey":null,"owned":[],"links":{}}""");
        StateStore store = new(_folder);
        Assert.IsFalse(store.Current.IsFirstRunDone);
        Assert.HasCount(1, store.Current.Folders);

        store.Update(state => state with { IsFirstRunDone = true });

        AppState read = new StateStore(_folder).Current;
        Assert.IsTrue(read.IsFirstRunDone);
        Assert.AreEqual(1, read.Version);
        Assert.HasCount(1, read.Folders);
    }
}
