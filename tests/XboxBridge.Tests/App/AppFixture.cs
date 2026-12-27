using Microsoft.Extensions.Logging.Abstractions;
using XboxBridge.App.Shared;
using XboxBridge.Core.Games;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using XboxBridge.Tests.Games;
using XboxBridge.Tests.XboxLibrary;

namespace XboxBridge.Tests.App;

// The real services on a temporary folder, with a fake Xbox app and clock.
internal sealed class AppFixture : IDisposable
{
    public AppFixture()
    {
        Paths = new LibraryPaths(
            Path.Combine(Root, "Library", "Custom.manifest"), Path.Combine(Root, "Images"), Path.Combine(Root, "Backups"));
        Library = new LibraryStore(Paths, Xbox, Time, NullLogger<LibraryStore>.Instance);
        State = new StateStore(StateFolder);
        Games = new GameLibraryService(
            Library,
            State,
            new CoverStore(Paths, Downloads, NullLogger<CoverStore>.Instance),
            Time,
            NullLogger<GameLibraryService>.Instance);
        Folders = new FolderList(State, Tell, NullLogger<FolderList>.Instance);
        XboxApp = new XboxAppState(Xbox, Library, Work, Tell, NullLogger<XboxAppState>.Instance);
    }

    public string Root { get; } = Directory.CreateTempSubdirectory("xboxbridge-app-").FullName;

    public string StateFolder => Path.Combine(Root, "State");

    public LibraryPaths Paths { get; }

    public FakeXboxApp Xbox { get; } = new();

    public FakeDownloader Downloads { get; } = new();

    public FakeTime Time { get; } = new();

    public LibraryWork Work { get; } = new();

    public LibraryStore Library { get; }

    public StateStore State { get; }

    public GameLibraryService Games { get; }

    public FolderList Folders { get; }

    public XboxAppState XboxApp { get; }

    public List<Notice?> Notices { get; } = [];

    public Notice? LastNotice => Notices.LastOrDefault();

    public void Tell(Notice? notice) => Notices.Add(notice);

    public GameDraft Draft(string name) =>
        new(name, Path.Combine(Root, name, name + ".exe"), "", null, new CoverChoice.ExecutableIcon());

    public Task AddOursAsync(params string[] names) =>
        Games.AddAsync(names.Select(Draft).ToArray(), null, CancellationToken.None);

    public Task AddTheirsAsync(string name) => Library.ApplyAsync(
        document => document.Add(
            new LibraryEntry(Guid.NewGuid(), name, Draft(name).ExecutablePath, "", ""), DateTimeOffset.UnixEpoch),
        CancellationToken.None);

    public void WriteLibrary(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.ManifestFile)!);
        File.WriteAllText(Paths.ManifestFile, content);
    }

    public void Dispose() => Directory.Delete(Root, true);
}

internal sealed class FakeTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 27, 10, 15, 30, TimeSpan.Zero);

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(5), "test", "test");

    public override DateTimeOffset GetUtcNow() => Now;
}
