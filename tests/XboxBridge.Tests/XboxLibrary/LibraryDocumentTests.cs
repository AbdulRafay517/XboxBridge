using System.Text.Json;
using System.Text.Json.Nodes;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Tests.XboxLibrary;

[TestClass]
public sealed class LibraryDocumentTests
{
    private const string Id = "581b3349-3e15-48e5-a681-a56b1681ad47";
    private const string NewLibrary = """{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1}}""";

    private const string Fixture = """{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1,"581b3349-3e15-48e5-a681-a56b1681ad47":{"id":"581b3349-3e15-48e5-a681-a56b1681ad47","addedDate":"1798365052595","imagePath":"C:\\Users\\Alex\\AppData\\Local\\Images\\1669482259826328913.png","title":"WATCH_DOGS","installLocation":"C:\\Users\\Alex\\Games\\WATCH_DOGS\\bin\\","executableName":"watch_dogs.exe","executableCommandArgs":""}}}""";

    // Unknown data of every JSON type, plus the characters .NET encoders like to escape.
    private const string Awkward = """{"future":[null,true,false,0,-1.50,1E+5,12345678901234567890123,"",[],{}],"version":1,"provider":{"version":1,"enabled":true,"note":null},"gameCache":{"581b3349-3e15-48e5-a681-a56b1681ad47":{"lastPlayedDate":"1798365999999","id":"581b3349-3e15-48e5-a681-a56b1681ad47","title":"Tom & Jerry <1> 'A+B' 🎮 👨‍👩‍👧 ペルソナ5 é""" + "\u3000\u00a0\u200b\u2028\u007f\ue000\"" + ""","nested":{"a":[1.0,{"b":false}]},"quote":"\" \\ / \n \t \u0001","literal":"\\uD83C\\u3000 \\\\u00A0"},"version":1}}""";

    private static readonly Guid SampleId = Guid.Parse(Id);
    private static readonly Guid NewId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly DateTimeOffset AddedAt = DateTimeOffset.FromUnixTimeMilliseconds(1798365052595);

    private static LibraryEntry NewEntry(Guid id, string title = "Portal") =>
        new(id, title, @"D:\Games\Portal\bin\portal.exe", "-novid", @"C:\Covers\portal.png");

    private static JsonObject Cache(LibraryDocument document) =>
        JsonNode.Parse(document.ToJson())!["gameCache"]!.AsObject();

    private static string WithEntry(string entry, string key = Id) =>
        $$$"""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1,"{{{key}}}":{{{entry}}}}}""";

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \r\n ")]
    public void Parse_NullOrEmpty_IsNewLibrary(string? json)
    {
        LibraryDocument document = LibraryDocument.Parse(json);

        Assert.AreEqual(NewLibrary, document.ToJson());
        Assert.IsEmpty(document.Entries);
    }

    [TestMethod]
    [DataRow(Fixture)]
    [DataRow(Awkward)]
    public void Parse_ThenToJson_IsUnchanged(string json) =>
        Assert.AreEqual(json, LibraryDocument.Parse(json).ToJson());

    [TestMethod]
    public void Entries_RecombineThePath()
    {
        LibraryEntry entry = Assert.ContainsSingle(LibraryDocument.Parse(Fixture).Entries);

        Assert.AreEqual(
            new LibraryEntry(
                SampleId,
                "WATCH_DOGS",
                @"C:\Users\Alex\Games\WATCH_DOGS\bin\watch_dogs.exe",
                "",
                @"C:\Users\Alex\AppData\Local\Images\1669482259826328913.png"),
            entry);
    }

    [TestMethod]
    public void Entries_TolerateMissingBackslashAndAbsentFields()
    {
        string json = WithEntry("""{"installLocation":"C:\\Games","executableName":"a.exe"}""");

        LibraryEntry entry = Assert.ContainsSingle(LibraryDocument.Parse(json).Entries);

        Assert.AreEqual(new LibraryEntry(SampleId, "", @"C:\Games\a.exe", "", ""), entry);
    }

    [TestMethod]
    public void Add_WritesExpectedFields()
    {
        LibraryDocument document = LibraryDocument.Parse(null);

        document.Add(NewEntry(NewId), AddedAt);

        JsonObject added = Cache(document)["0f8fad5b-d9cb-469f-a165-70867728950e"]!.AsObject();
        Assert.AreEqual(
            """{"id":"0f8fad5b-d9cb-469f-a165-70867728950e","addedDate":"1798365052595","imagePath":"C:\\Covers\\portal.png","title":"Portal","installLocation":"D:\\Games\\Portal\\bin\\","executableName":"portal.exe","executableCommandArgs":"-novid"}""",
            added.ToJsonString());
        Assert.AreEqual(NewEntry(NewId), Assert.ContainsSingle(document.Entries));
    }

    [TestMethod]
    public void Add_KeepsOtherEntriesAndUnknownTopLevelFields()
    {
        LibraryDocument document = LibraryDocument.Parse(Awkward);

        document.Add(NewEntry(NewId), AddedAt);
        document.Remove(NewId);

        // Adding also gives the old entry the imagePath it lacked; nothing else may differ.
        string expected = Awkward.Replace("},\"version\":1}}", ",\"imagePath\":\"\"},\"version\":1}}", StringComparison.Ordinal);
        Assert.AreEqual(expected, document.ToJson());
    }

    [TestMethod]
    public void Add_FillsMissingImagePathOnOtherEntries()
    {
        LibraryDocument document = LibraryDocument.Parse(WithEntry("""{"title":"Old"}"""));

        document.Add(NewEntry(NewId), AddedAt);

        Assert.AreEqual("""{"title":"Old","imagePath":""}""", Cache(document)[Id]!.ToJsonString());
    }

    [TestMethod]
    public void Add_NonLatinTitle_IsNotEscaped()
    {
        LibraryDocument document = LibraryDocument.Parse(null);

        document.Add(NewEntry(NewId, "ペルソナ5 🎮 & Friends"), AddedAt);

        Assert.Contains("\"title\":\"ペルソナ5 🎮 & Friends\"", document.ToJson());
    }

    [TestMethod]
    public void Update_KeepsUnknownFieldsAndLastPlayedDate()
    {
        LibraryDocument document = LibraryDocument.Parse(WithEntry(
            """{"id":"581b3349-3e15-48e5-a681-a56b1681ad47","lastPlayedDate":"1798365999999","addedDate":"1","extra":{"a":[1]},"title":"Old"}"""));

        document.Update(NewEntry(SampleId));

        Assert.AreEqual(
            """{"id":"581b3349-3e15-48e5-a681-a56b1681ad47","lastPlayedDate":"1798365999999","addedDate":"1","extra":{"a":[1]},"title":"Portal","installLocation":"D:\\Games\\Portal\\bin\\","executableName":"portal.exe","executableCommandArgs":"-novid","imagePath":"C:\\Covers\\portal.png"}""",
            Cache(document)[Id]!.ToJsonString());
    }

    [TestMethod]
    public void Update_UnchangedPath_KeepsHowTheFileSplitIt()
    {
        LibraryDocument document = LibraryDocument.Parse(
            WithEntry("""{"installLocation":"C:\\Games","executableName":"bin\\a.exe"}"""));

        document.Update(Assert.ContainsSingle(document.Entries) with { Title = "New" });

        JsonNode entry = Cache(document)[Id]!;
        Assert.AreEqual(@"C:\Games", (string?)entry["installLocation"]);
        Assert.AreEqual(@"bin\a.exe", (string?)entry["executableName"]);
        Assert.AreEqual("New", (string?)entry["title"]);
    }

    [TestMethod]
    public void BracedIds_AreReadAndKeepTheirKey()
    {
        const string braced = "{581B3349-3E15-48E5-A681-A56B1681AD47}";
        LibraryDocument document = LibraryDocument.Parse(WithEntry($$"""{"id":"{{braced}}","title":"Old"}""", braced));

        Assert.AreEqual(SampleId, Assert.ContainsSingle(document.Entries).Id);
        Assert.ThrowsExactly<InvalidOperationException>(() => document.Add(NewEntry(SampleId), AddedAt));
        document.Update(NewEntry(SampleId));

        Assert.AreEqual(braced, (string?)Cache(document)[braced]!["id"]);
        Assert.AreEqual("Portal", (string?)Cache(document)[braced]!["title"]);
        document.Remove(SampleId);
        Assert.AreEqual(NewLibrary, document.ToJson());
    }

    [TestMethod]
    public void UnknownOrExistingId_IsAProgrammingError()
    {
        LibraryDocument document = LibraryDocument.Parse(Fixture);

        Assert.ThrowsExactly<InvalidOperationException>(() => document.Add(NewEntry(SampleId), AddedAt));
        Assert.ThrowsExactly<InvalidOperationException>(() => document.Update(NewEntry(NewId)));
        Assert.ThrowsExactly<InvalidOperationException>(() => document.Remove(NewId));
        Assert.AreEqual(Fixture, document.ToJson());
    }

    [TestMethod]
    [DataRow("update")]
    [DataRow("remove")]
    public void UpdateAndRemove_FillMissingImagePathOnOtherEntries(string change)
    {
        LibraryDocument document = LibraryDocument.Parse(WithEntry(
            """{"title":"Old"},"0f8fad5b-d9cb-469f-a165-70867728950e":{"title":"Target"}"""));

        if (change == "update")
        {
            document.Update(NewEntry(NewId));
        }
        else
        {
            document.Remove(NewId);
        }

        Assert.AreEqual("""{"title":"Old","imagePath":""}""", Cache(document)[Id]!.ToJsonString());
    }

    [TestMethod]
    public void ForwardSlashes_AreWrittenAsBackslashes()
    {
        LibraryDocument document = LibraryDocument.Parse(null);
        document.Add(NewEntry(NewId) with { ExecutablePath = "D:/Games/Portal/portal.exe" }, AddedAt);

        JsonNode added = Cache(document)[NewId.ToString()]!;
        Assert.AreEqual(@"D:\Games\Portal\", (string?)added["installLocation"]);
        Assert.AreEqual("portal.exe", (string?)added["executableName"]);

        document.Update(NewEntry(NewId) with { ExecutablePath = @"E:\New/bin/p2.exe" });

        JsonNode updated = Cache(document)[NewId.ToString()]!;
        Assert.AreEqual(@"E:\New\bin\", (string?)updated["installLocation"]);
        Assert.AreEqual("p2.exe", (string?)updated["executableName"]);
    }

    [TestMethod]
    [DataRow("portal.exe")]
    [DataRow("")]
    public void PathWithoutFolder_IsRejectedAndNothingChanges(string path)
    {
        // The second entry lacks imagePath, so a half-done change would show.
        string json = WithEntry("""{"title":"Old","installLocation":"C:\\\\Old\\\\","executableName":"a.exe"}""");
        LibraryDocument document = LibraryDocument.Parse(json);

        Assert.ThrowsExactly<ArgumentException>(() => document.Add(NewEntry(NewId) with { ExecutablePath = path }, AddedAt));
        Assert.ThrowsExactly<ArgumentException>(() => document.Update(NewEntry(SampleId) with { ExecutablePath = path }));
        Assert.AreEqual(json, document.ToJson());
    }

    // Not data rows: attributes store strings as UTF-8, which cannot hold half a surrogate pair.
    [TestMethod]
    public void Parse_RawHalfSurrogate_Throws()
    {
        LibraryException exception = Assert.ThrowsExactly<LibraryException>(() =>
            LibraryDocument.Parse(Fixture.Replace("WATCH_DOGS\"", "\ud800\"", StringComparison.Ordinal)));

        Assert.AreEqual(LibraryProblem.UnsupportedFormat, exception.Problem);
    }

    [TestMethod]
    public void NewTextWithHalfSurrogate_IsRejectedAndNothingChanges()
    {
        LibraryDocument document = LibraryDocument.Parse(Fixture);
        LibraryEntry[] bad =
        [
            NewEntry(SampleId) with { Title = "a\ud800" },
            NewEntry(SampleId) with { ExecutablePath = "C:\\a\udc00\\b.exe" },
            NewEntry(SampleId) with { Arguments = "\ud800" },
            NewEntry(SampleId) with { ImagePath = "\udc00" },
        ];

        foreach (LibraryEntry entry in bad)
        {
            Assert.Throws<ArgumentException>(() => document.Add(entry with { Id = NewId }, AddedAt));
            Assert.Throws<ArgumentException>(() => document.Update(entry));
        }

        Assert.AreEqual(Fixture, document.ToJson());
    }

    [TestMethod]
    [DataRow("""{"version":2,"provider":{"version":1,"enabled":true},"gameCache":{"version":1}}""")]
    [DataRow("""{"version":1,"provider":{"version":2,"enabled":true},"gameCache":{"version":1}}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":2}}""")]
    [DataRow("""{"version":"1","provider":{"version":1,"enabled":true},"gameCache":{"version":1}}""")]
    [DataRow("""{"version":1,"provider":{"version":1},"gameCache":{"version":1}}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":"true"},"gameCache":{"version":1}}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":[]}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true}}""")]
    [DataRow("""[]""")]
    [DataRow("""null""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1,"581b3349-3e15-48e5-a681-a56b1681ad47":"x"}}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1,"581b3349-3e15-48e5-a681-a56b1681ad47":{"title":5}}}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1,"581b3349-3e15-48e5-a681-a56b1681ad47":{"imagePath":null}}}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1,"not-a-guid":{}}}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1,"581b3349-3e15-48e5-a681-a56b1681ad47":{},"{581b3349-3e15-48e5-a681-a56b1681ad47}":{}}}""")]
    [DataRow("""{"version":1,"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1}}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1},"x":[{"a":1,"a":2}]}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1},"x":"\uD800"}""")]
    [DataRow("""{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1,"581b3349-3e15-48e5-a681-a56b1681ad47":{"title":"\uDC00"}}}""")]
    [DataRow("""{"version":1,""")]
    public void Parse_Unsupported_Throws(string json)
    {
        LibraryException exception = Assert.ThrowsExactly<LibraryException>(() => LibraryDocument.Parse(json));

        Assert.AreEqual(LibraryProblem.UnsupportedFormat, exception.Problem);
    }

    [TestMethod]
    public void Parse_InvalidJson_KeepsTheCause()
    {
        LibraryException exception = Assert.ThrowsExactly<LibraryException>(() => LibraryDocument.Parse("{"));

        Assert.IsInstanceOfType<JsonException>(exception.InnerException);
    }

    [TestMethod]
    public void Parse_ProviderDisabled_Throws()
    {
        LibraryException exception = Assert.ThrowsExactly<LibraryException>(() =>
            LibraryDocument.Parse(Fixture.Replace("true", "false", StringComparison.Ordinal)));

        Assert.AreEqual(LibraryProblem.AddedGamesDisabled, exception.Problem);
    }
}
