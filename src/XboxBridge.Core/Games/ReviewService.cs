using System.Collections;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Matching;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;
using static XboxBridge.Core.Games.GameLinks;

namespace XboxBridge.Core.Games;

public enum ReviewStatus
{
    Ready,
    CheckMatch,
    NoCover,
    AlreadyAdded,

    // Added by us before, but no longer in the library.
    Removed,
}

// Added is the game's entry when it is already in the library.
public sealed record ReviewItem(
    GameDraft Draft, ReviewStatus Status, MatchResult Match, ScannedGame Source, LibraryEntry? Added = null);

public sealed class ReviewService(
    IEnumerable<IArtProvider> providers, SteamGridDbProvider steamGridDb, StateStore state, ILogger<ReviewService> log)
{
    private static readonly MatchResult NoMatch = new(null, false, []);

    private sealed record Found(MatchResult Match, IReadOnlyList<CoverOption> Covers);

    // Without the existing entries, because the library could not be read, our own games count as still there.
    public async Task<ReviewItem> ReviewAsync(
        ScannedGame game, IReadOnlyList<LibraryEntry>? existing, ArtSites sites, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        AppState saved = state.Current;
        (LibraryEntry? added, OwnedGame? ours) = FindAdded(game, existing ?? [], saved.Owned);
        OwnedGame? gone = added is null ? FindGone(game, existing ?? [], saved.Owned) : null;
        (string? knownPath, string arguments) = gone?.Key is { } key ? GameKey.Split(key) : (added?.ExecutablePath, game.Arguments);
        string executable = ChooseExecutable(game, knownPath, saved.Links);
        if (added is not null)
        {
            // Nothing to look up: the game has its title and cover.
            GameDraft known = new(
                added.Title, executable, added.Arguments, ours?.SteamGridDbId, ChoiceOf(ours?.Cover));
            return new ReviewItem(known, ReviewStatus.AlreadyAdded, NoMatch, game, added);
        }

        ReviewStatus goneStatus = existing is null ? ReviewStatus.AlreadyAdded : ReviewStatus.Removed;
        long? link = saved.Links.TryGetValue(GameKey.For(executable, arguments), out long linked) ? linked : null;
        if (gone is { Title: { } title, Cover: { } cover } && gone.SteamGridDbId == link)
        {
            GameDraft before = new(title, executable, arguments, link, ChoiceOf(cover));
            return new ReviewItem(before, goneStatus, NoMatch, game);
        }

        SearchTerm term = TermFor(game);
        Found found = link is { } id
            ? await FindLinkedAsync(id, term, sites, ct).ConfigureAwait(false)
            : await SearchAsync(term, sites, ct).ConfigureAwait(false);

        GameMatch? best = found.Match.Best;
        GameDraft draft = new(
            best is not null && found.Match.IsConfident ? best.Name : term.Text,
            executable,
            arguments,
            best is { Source: ArtSource.SteamGridDb } ? best.Id : null,
            found.Covers.Count > 0 ? new CoverChoice.Remote(found.Covers[0].Url) : new CoverChoice.ExecutableIcon());

        ReviewStatus status = gone is null ? StatusOf(game, found.Match, draft.Cover) : goneStatus;
        return new ReviewItem(draft, status, found.Match, game);
    }

    // Lets the list follow the library without asking the artwork sites again.
    public static bool IsAdded(ScannedGame game, IReadOnlyList<LibraryEntry> existing) =>
        FindAdded(game, existing, []).Entry is not null;

    // With no match at all there is nothing to check, only a cover to choose.
    private static ReviewStatus StatusOf(ScannedGame game, MatchResult match, CoverChoice cover) =>
        game.IsAmbiguous || (match.Best is not null && !match.IsConfident) ? ReviewStatus.CheckMatch
        : cover is CoverChoice.ExecutableIcon ? ReviewStatus.NoCover
        : ReviewStatus.Ready;

    // A plain folder scan cannot know which executable or arguments the user settled on, so any entry that starts
    // one of the game's executables counts. Our own entry comes first, because it knows its link.
    private static (LibraryEntry? Entry, OwnedGame? Ours) FindAdded(
        ScannedGame game, IReadOnlyList<LibraryEntry> existing, IReadOnlyList<OwnedGame> owned)
    {
        HashSet<string> keys = game.Executables
            .Select(candidate => GameKey.For(candidate.Path, game.Arguments))
            .ToHashSet();
        return existing
            .Where(entry => keys.Contains(GameKey.For(entry.ExecutablePath, game.Arguments.Length == 0 ? "" : entry.Arguments)))
            .Select(entry => ((LibraryEntry?)entry, owned.FirstOrDefault(ours => ours.Id == entry.Id)))
            .OrderByDescending(match => match.Item2 is not null)
            .FirstOrDefault();
    }

    // Our newest record of one of the game's executables, unless its entry is still there under another path.
    private static OwnedGame? FindGone(
        ScannedGame game, IReadOnlyList<LibraryEntry> existing, IReadOnlyList<OwnedGame> owned)
    {
        HashSet<string> paths = game.Executables.Select(candidate => GameKey.For(candidate.Path, "")).ToHashSet();
        return owned.LastOrDefault(ours => ours.Key is { } key
            && GameKey.Split(key) is var (path, arguments)
            && paths.Contains(GameKey.For(path, ""))
            && (game.Arguments.Length == 0 || game.Arguments == arguments)
            && existing.All(entry => entry.Id != ours.Id));
    }

    // The one we know from the library or our own record, else one the user linked, else the best guess.
    private static string ChooseExecutable(
        ScannedGame game, string? knownPath, IReadOnlyDictionary<string, long> links)
    {
        string? knownKey = knownPath is null ? null : GameKey.For(knownPath, "");
        string[] paths = game.Executables.Select(candidate => candidate.Path).ToArray();
        return paths.FirstOrDefault(path => GameKey.For(path, "") == knownKey)
            ?? paths.FirstOrDefault(path => links.ContainsKey(GameKey.For(path, game.Arguments)))
            ?? paths[0];
    }

    // The year and edition come from the folder: product names rarely mention them.
    private static SearchTerm TermFor(ScannedGame game)
    {
        SearchTerm product = TitleCleaner.Clean(game.SuggestedName);
        string folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(game.Folder));
        if (folder.Length == 0)
        {
            return product;
        }

        SearchTerm term = TitleCleaner.Clean(folder);
        return TitleCleaner.Normalise(product.Text) == TitleCleaner.Normalise(term.Text)
            ? term with { Text = product.Text }
            : term;
    }

    // The user chose this game, so when the site is down the link stays and nothing else is searched.
    private async Task<Found> FindLinkedAsync(long id, SearchTerm term, ArtSites sites, CancellationToken ct)
    {
        GameMatch? game = await TryAsync(steamGridDb, () => steamGridDb.GetGameAsync(id, ct), sites, ct)
            .ConfigureAwait(false);
        IReadOnlyList<CoverOption>? covers = game is null
            ? null
            : await TryAsync(steamGridDb, () => steamGridDb.CoversAsync(id, ct), sites, ct).ConfigureAwait(false);
        game ??= new GameMatch(ArtSource.SteamGridDb, id, term.Text, null);
        return new Found(new MatchResult(game, true, [game]), covers ?? []);
    }

    private async Task<Found> SearchAsync(SearchTerm term, ArtSites sites, CancellationToken ct)
    {
        foreach (IArtProvider provider in providers)
        {
            IReadOnlyList<GameMatch>? results =
                await TryAsync(provider, () => provider.SearchAsync(term.Text, ct), sites, ct).ConfigureAwait(false);
            if (results is not { Count: > 0 })
            {
                continue;
            }

            MatchResult match = GameMatcher.Decide(term, results);
            IReadOnlyList<CoverOption>? covers =
                await TryAsync(provider, () => provider.CoversAsync(match.Best!.Id, ct), sites, ct).ConfigureAwait(false);
            return new Found(match, covers ?? []);
        }

        return new Found(NoMatch, []);
    }

    private async Task<T?> TryAsync<T>(
        IArtProvider provider, Func<Task<T>> ask, ArtSites sites, CancellationToken ct)
        where T : class?
    {
        if (!sites.MayAsk(provider.Source))
        {
            return null;
        }

        try
        {
            T? answer = await ask().ConfigureAwait(false);
            sites.Answered(provider.Source, answer is not (null or ICollection { Count: 0 }));
            return answer;
        }
        catch (Exception e) when (ExpectedFailure.Is(e, ct))
        {
            sites.Failed(provider.Source, e);
            log.LogWarning("{Source} did not answer: {ErrorType}", provider.Source, e.GetType().Name);
            log.LogDebug(e, "Asking {Source} failed", provider.Source);
            return null;
        }
    }
}
