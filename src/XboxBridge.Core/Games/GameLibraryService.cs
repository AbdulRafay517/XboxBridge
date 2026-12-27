using Microsoft.Extensions.Logging;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using static XboxBridge.Core.Games.GameLinks;
using static XboxBridge.Core.Games.LibraryChanges;

namespace XboxBridge.Core.Games;

public sealed class GameLibraryService(
    LibraryStore library, StateStore state, CoverStore covers, TimeProvider time, ILogger<GameLibraryService> log)
{
    private readonly SemaphoreSlim _gate = new(1);

    public IReadOnlyList<ListedGame> List()
    {
        Dictionary<Guid, OwnedGame> owned = state.Current.Owned.ToDictionary(game => game.Id);
        return library.Read().Entries
            .Select(entry => new ListedGame(
                entry,
                owned.ContainsKey(entry.Id),
                !File.Exists(entry.ExecutablePath),
                owned.GetValueOrDefault(entry.Id)?.SteamGridDbId))
            .ToArray();
    }

    // Remembers the SteamGridDB game the user chose, for the next scan. A draft without one forgets the saved link,
    // so the next scan matches the game automatically again.
    public void SaveLink(GameDraft draft) => state.Update(current => WithLink(current, draft));

    public async Task<AddResult> AddAsync(
        IReadOnlyList<GameDraft> drafts, IProgress<int>? progress, CancellationToken ct)
    {
        foreach (GameDraft draft in drafts)
        {
            Validate(draft);
            if (draft.Cover is CoverChoice.KeepCurrent)
            {
                throw new ArgumentException("A new game has no current cover to keep.", nameof(drafts));
            }
        }

        GameDraft[] chosen = [.. drafts]; // the caller's list may change while we work
        AddResult result = new(0, [], []);
        await RunAsync(async () => result = await AddNewAsync(chosen, progress, ct).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
        return result;
    }

    public Task EditAsync(Guid id, GameDraft draft, CancellationToken ct)
    {
        Validate(draft);
        return RunAsync(() => EditOursAsync(id, draft, ct), ct);
    }

    public Task RemoveAsync(Guid id, CancellationToken ct) => RunAsync(() => RemoveOursAsync(id, ct), ct);

    private async Task<AddResult> AddNewAsync(
        GameDraft[] drafts, IProgress<int>? progress, CancellationToken ct)
    {
        if (state.IsReadOnly)
        {
            throw new InvalidOperationException(
                "A newer version of XboxBridge saved the settings, so new games could not be remembered.");
        }

        // Before saving covers: creating their folder would make the Xbox app look installed.
        library.RequireXboxApp();

        HashSet<string> known = (ReadEntries() ?? []).Select(KeyOf).ToHashSet();
        ILookup<bool, GameDraft> isNew = drafts.ToLookup(draft => known.Add(KeyOf(draft)));
        GameDraft[] accepted = isNew[true].ToArray();
        IEnumerable<string> skipped = isNew[false].Select(draft => draft.Title);
        if (accepted.Length == 0)
        {
            return new AddResult(0, [], skipped.ToArray());
        }

        Guid[] ids = accepted.Select(_ => Guid.NewGuid()).ToArray();
        try
        {
            IReadOnlyList<SavedCover> images =
                await covers.SaveAllAsync(accepted, ids, progress, ct).ConfigureAwait(false);
            LibraryEntry[] games = accepted
                .Select((draft, index) => EntryFor(ids[index], draft, images[index].File))
                .ToArray();

            // Saved before the library, so a game in the library is always known to be ours.
            state.Update(current => accepted.Aggregate(current, WithLink) with
            {
                Owned = [.. current.Owned, .. accepted.Zip(ids, (draft, id) => new OwnedGame(id, draft.SteamGridDbId))],
            });

            HashSet<Guid> late = [];
            DateTimeOffset now = time.GetUtcNow();
            await library.ApplyAsync(document => late = AddMissing(document, games, now), ct).ConfigureAwait(false);

            return new AddResult(
                games.Length - late.Count,
                games.Where((game, index) => images[index].IsIconInstead && !late.Contains(game.Id))
                    .Select(game => game.Title)
                    .ToArray(),
                [.. skipped, .. games.Where(game => late.Contains(game.Id)).Select(game => game.Title)]);
        }
        finally
        {
            await CleanUpAsync(ids).ConfigureAwait(false);
        }
    }

    private async Task EditOursAsync(Guid id, GameDraft draft, CancellationToken ct)
    {
        RequireOurs(id);
        library.RequireXboxApp();
        if (ReadEntries() is { } entries)
        {
            FindEditable(entries, id, draft);
        }

        byte[]? cover = draft.Cover is CoverChoice.KeepCurrent
            ? null
            : await covers.ComposeAsync(draft.Cover, draft.ExecutablePath, ct).ConfigureAwait(false);
        try
        {
            string oldKey = KeyOf(draft);
            string? image = cover is null ? null : covers.Save(id, cover);
            try
            {
                await library.ApplyAsync(
                    document =>
                    {
                        LibraryEntry current = FindEditable(document.Entries, id, draft);
                        if (KeyOf(current) != KeyOf(draft))
                        {
                            oldKey = KeyOf(current); // a second run may see the edit itself
                        }

                        document.Update(EntryFor(id, draft, image ?? current.ImagePath));
                    },
                    ct).ConfigureAwait(false);
            }
            catch (LibraryException e) when (
                e.Problem is LibraryProblem.ChangesLost or LibraryProblem.XboxAppWouldNotClose)
            {
                if (IsEditSaved(id, draft, image))
                {
                    RecordEdit(id, oldKey, draft);
                }

                throw;
            }

            RecordEdit(id, oldKey, draft);
        }
        finally
        {
            await CleanUpAsync([]).ConfigureAwait(false);
        }
    }

    private bool IsEditSaved(Guid id, GameDraft draft, string? image)
    {
        try
        {
            return library.Read().Entries.Any(entry => entry.Id == id
                && entry.Title == draft.Title
                && KeyOf(entry) == KeyOf(draft)
                && (image is null || entry.ImagePath == image));
        }
        catch (LibraryException e)
        {
            // Must not hide the error that brought us here.
            log.LogDebug(e, "Could not check whether the edit was saved");
            return false;
        }
    }

    // The library already has the edit, so failing to record its link must not make it look undone.
    private void RecordEdit(Guid id, string oldKey, GameDraft draft)
    {
        try
        {
            state.Update(current => WithEdit(current, id, oldKey, draft));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Could not save the link of an edited game: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Saving the link of an edited game failed");
        }
    }

    // Our record of the game stays: restoring a backup may bring it back.
    private async Task RemoveOursAsync(Guid id, CancellationToken ct)
    {
        RequireOurs(id);
        if (ReadEntries() is { } entries && entries.All(entry => entry.Id != id))
        {
            return;
        }

        await library.ApplyAsync(
            document =>
            {
                if (document.Entries.Any(entry => entry.Id == id))
                {
                    document.Remove(id);
                }
            },
            ct).ConfigureAwait(false);
        await CleanUpAsync([]).ConfigureAwait(false);
    }

    // Goes by what is really in the library and its backups, since a failed change may still have been saved.
    private async Task CleanUpAsync(IReadOnlyCollection<Guid> newIds)
    {
        try
        {
            if (await library.FindKeptEntriesAsync().ConfigureAwait(false) is not { } kept)
            {
                return;
            }

            covers.DeleteUnused(kept);
            HashSet<Guid> unused = newIds.Except(kept.Select(entry => entry.Id)).ToHashSet();
            if (state.Current.Owned.Any(game => unused.Contains(game.Id)))
            {
                state.Update(current => current with
                {
                    Owned = current.Owned.Where(game => !unused.Contains(game.Id)).ToArray(),
                });
            }
        }
        catch (Exception e)
        {
            // Must not hide the real outcome.
            log.LogWarning("Could not clean up: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Cleaning up failed");
        }
    }

    // One change at a time, so a second click on Add sees the first one's games. Off the UI thread: drawing covers is slow.
    private Task RunAsync(Func<Task> change, CancellationToken ct) => Task.Run(
        async () =>
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await change().ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        },
        ct);

    // Null when the Xbox app holds the file; the read after closing it decides.
    private IReadOnlyList<LibraryEntry>? ReadEntries()
    {
        try
        {
            return library.Read().Entries;
        }
        catch (LibraryException e) when (e.Problem is LibraryProblem.CannotRead)
        {
            log.LogDebug(e, "Could not read the Xbox library before the change");
            return null;
        }
    }

    private void RequireOurs(Guid id)
    {
        if (state.Current.Owned.All(game => game.Id != id))
        {
            throw new InvalidOperationException("Only games added by XboxBridge can be changed.");
        }
    }

    private static void Validate(GameDraft draft)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Title);
        if (!Path.IsPathFullyQualified(draft.ExecutablePath))
        {
            throw new ArgumentException("The executable needs a full path.", nameof(draft));
        }
    }
}
