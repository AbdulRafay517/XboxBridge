using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using static XboxBridge.Core.Games.GameLinks;

namespace XboxBridge.Core.Games;

// Gives the games that are in the library already the kind of picture the setting asks for.
public sealed class PictureUpdater(
    LibraryStore library,
    StateStore state,
    CoverStore covers,
    CoverMaker maker,
    SteamGridDbProvider steamGridDb,
    ILogger<PictureUpdater> log)
{
    // Found is a home picture looked up just now, which the game's record does not have yet.
    private sealed record Change(LibraryEntry Before, string File, HomeChoice? Found);

    // Has only one picture, although there is or may be one for Home.
    public static bool CouldShowHomePicture(ListedGame game) => game.IsOurs
        && CoverStore.IsCoverOf(game.Entry)
        && !CoverStore.HasTwoPictures(game.Entry.ImagePath)
        && (game.Home is null ? game.SteamGridDbId is not null : game.Home is not HomeChoice.None);

    // One change to the library for all games together, or none at all when every picture is right already.
    // Only one at a time, and not beside any other change: GameLibraryService sees to that.
    internal async Task<UpdateResult> UpdateAsync(IProgress<AddProgress>? progress, CancellationToken ct)
    {
        if (state.IsReadOnly)
        {
            throw new StateReadOnlyException();
        }

        library.RequireXboxApp();
        Dictionary<Guid, OwnedGame> owned = state.Current.Owned.ToDictionary(game => game.Id);

        // A picture the user gave a game in the Xbox app is not ours to replace.
        LibraryEntry[] games = library.Read().Entries
            .Where(entry => owned.ContainsKey(entry.Id) && CoverStore.IsCoverOf(entry))
            .ToArray();
        ArtSites sites = new();
        Change?[] prepared = new Change?[games.Length];
        bool[] hasFailed = new bool[games.Length];
        bool needsKey = false;
        await CoverMaker.ForAllAsync(
            games.Length,
            async (index, token) =>
            {
                try
                {
                    prepared[index] = await PrepareAsync(games[index], owned[games[index].Id], sites, token).ConfigureAwait(false);
                }
                catch (Exception e) when (ExpectedFailure.Is(e, token))
                {
                    log.LogWarning("Could not update a picture: {ErrorType}", e.GetType().Name);
                    log.LogDebug(e, "Updating a picture failed");
                    hasFailed[index] = true;
                    needsKey |= e is InvalidApiKeyException;
                }
            },
            progress,
            ct).ConfigureAwait(false);

        Change[] changes = prepared.OfType<Change>().ToArray();
        IReadOnlyList<Change> shown = changes.Length > 0 ? await SaveAsync(changes, ct).ConfigureAwait(false) : [];
        return new UpdateResult(
            shown.Count,
            shown.Count(change => change.Found is not null),
            games.Where((_, index) => hasFailed[index]).Select(entry => entry.Title).ToArray(),
            needsKey);
    }

    private async Task<Change?> PrepareAsync(LibraryEntry entry, OwnedGame game, ArtSites sites, CancellationToken ct)
    {
        HomeChoice? home = HomeOf(game.Cover);
        HomeChoice? found = null;
        if (home is null
            && game.SteamGridDbId is { } link
            && state.Current.UsesTwoPictures
            && !CoverStore.HasTwoPictures(entry.ImagePath))
        {
            found = await LookUpAsync(link, sites, ct).ConfigureAwait(false);
        }

        byte[]? file = await maker.UpdateAsync(game.Cover, home ?? found, entry.ExecutablePath, entry.ImagePath, ct)
            .ConfigureAwait(false);
        return file is null ? null : new Change(entry, covers.Save(entry.Id, file), found);
    }

    private async Task<HomeChoice?> LookUpAsync(long id, ArtSites sites, CancellationToken ct)
    {
        // Without a key the site seems to have nothing, because it is not even asked.
        if (string.IsNullOrWhiteSpace(state.ApiKey))
        {
            throw new InvalidApiKeyException();
        }

        (HomeChoice? home, bool hasFailed) = await sites.FindHomeAsync(steamGridDb, id, log, ct).ConfigureAwait(false);
        return !hasFailed ? home
            : sites.IsApiKeyRejected ? throw new InvalidApiKeyException()
            : throw new HttpRequestException("SteamGridDB did not answer.");
    }

    // Returns the changes that reached the library.
    private async Task<IReadOnlyList<Change>> SaveAsync(Change[] changes, CancellationToken ct)
    {
        IReadOnlyList<Change> shown = [];
        try
        {
            await library.ApplyAsync(document => shown = Show(document, changes), ct).ConfigureAwait(false);
            return shown;
        }
        finally
        {
            RecordFound(changes); // some failures come after the library was saved
        }
    }

    // May run twice and see its own earlier result. A game that is gone, or got another picture meanwhile, is left alone.
    private static List<Change> Show(LibraryDocument document, Change[] changes)
    {
        List<Change> shown = [];
        Dictionary<Guid, LibraryEntry> entries = document.Entries.ToDictionary(entry => entry.Id);
        foreach (Change change in changes)
        {
            if (entries.TryGetValue(change.Before.Id, out LibraryEntry? entry)
                && (entry.ImagePath == change.Before.ImagePath || entry.ImagePath == change.File))
            {
                document.Update(entry with { ImagePath = change.File });
                shown.Add(change);
            }
        }

        return shown;
    }

    private void RecordFound(Change[] changes)
    {
        try
        {
            HashSet<string> shown = library.Read().Entries.Select(entry => entry.ImagePath).ToHashSet();
            Dictionary<Guid, HomeChoice> found = changes
                .Where(change => change.Found is not null && shown.Contains(change.File))
                .ToDictionary(change => change.Before.Id, change => change.Found!);
            if (found.Count > 0)
            {
                state.Update(current => current with
                {
                    Owned = current.Owned
                        .Select(game => found.TryGetValue(game.Id, out HomeChoice? home)
                            ? game with { Cover = Saved(new CoverChoice.KeepCurrent(), home, game.Cover) }
                            : game)
                        .ToArray(),
                });
            }
        }
        catch (Exception e) when (e is LibraryException or IOException or UnauthorizedAccessException)
        {
            // Must not hide the real outcome; the pictures themselves are saved.
            log.LogWarning("Could not remember the new home pictures: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Saving the new home pictures failed");
        }
    }
}
