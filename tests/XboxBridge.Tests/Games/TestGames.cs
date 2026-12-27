using Microsoft.Extensions.Logging.Abstractions;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Games;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using XboxBridge.Tests.Artwork;

namespace XboxBridge.Tests.Games;

// Puts the real services together, as CoreServices does.
internal static class TestGames
{
    public static CoverMaker Maker(LibraryPaths paths, StateStore state, IImageDownloader downloads) =>
        new(Covers(paths), state, downloads, NullLogger<CoverMaker>.Instance);

    // Without SteamGridDB, asking it fails.
    public static GameLibraryService Service(
        LibraryPaths paths,
        LibraryStore library,
        StateStore state,
        IImageDownloader downloads,
        TimeProvider? time = null,
        SteamGridDbProvider? steamGridDb = null)
    {
        CoverMaker maker = Maker(paths, state, downloads);
        steamGridDb ??= new SteamGridDbProvider(
            new HttpClient(new FakeHttp(_ => throw new HttpRequestException("offline"))), () => "test-key-123");
        return new GameLibraryService(
            library,
            state,
            Covers(paths),
            maker,
            new PictureUpdater(library, state, Covers(paths), maker, steamGridDb, NullLogger<PictureUpdater>.Instance),
            time ?? TimeProvider.System,
            NullLogger<GameLibraryService>.Instance);
    }

    private static CoverStore Covers(LibraryPaths paths) => new(paths, NullLogger<CoverStore>.Instance);
}
