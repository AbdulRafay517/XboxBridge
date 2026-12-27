using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Matching;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Core.Games;

public enum ReviewStatus
{
    Ready,
    CheckMatch,
    NoCover,
    AlreadyAdded,
}

public sealed record ReviewItem(
    GameDraft Draft, ReviewStatus Status, MatchResult Match, ScannedGame Source, bool IsApiKeyRejected = false);

public sealed class ReviewService(
    IEnumerable<IArtProvider> providers, SteamGridDbProvider steamGridDb, StateStore state, ILogger<ReviewService> log)
{
    private static readonly MatchResult NoMatch = new(null, false, []);

    private sealed record Found(MatchResult Match, IReadOnlyList<CoverOption> Covers);

    private sealed class Outcome
    {
        public bool IsApiKeyRejected { get; set; }
    }

    public async Task<ReviewItem> ReviewAsync(
        ScannedGame game, IReadOnlyList<LibraryEntry> existing, CancellationToken ct)
    {
        AppState saved = state.Current;
        (LibraryEntry? added, OwnedGame? ours) = FindAdded(game, existing, saved.Owned);
        string executable = ChooseExecutable(game, added, saved.Links);
        SearchTerm term = TermFor(game);
        long? link = ours is not null ? ours.SteamGridDbId
            : saved.Links.TryGetValue(GameKey.For(executable, game.Arguments), out long linked) ? linked
            : null;

        Outcome outcome = new();
        Found found = link is { } id
            ? await FindLinkedAsync(id, term, outcome, ct).ConfigureAwait(false)
            : await SearchAsync(term, outcome, ct).ConfigureAwait(false);

        GameMatch? best = found.Match.Best;
        GameDraft draft = new(
            best is not null && found.Match.IsConfident ? best.Name : term.Text,
            executable,
            game.Arguments,
            best is { Source: ArtSource.SteamGridDb } ? best.Id : null,
            found.Covers.Count > 0 ? new CoverChoice.Remote(found.Covers[0].Url) : new CoverChoice.ExecutableIcon());

        return new ReviewItem(
            draft, StatusOf(added is not null, game, found.Match, draft.Cover), found.Match, game, outcome.IsApiKeyRejected);
    }

    // Lets the list follow the library without asking the artwork sites again.
    public static bool IsAdded(ScannedGame game, IReadOnlyList<LibraryEntry> existing) =>
        FindAdded(game, existing, []).Entry is not null;

    // With no match at all there is nothing to check, only a cover to choose.
    public static ReviewStatus StatusOf(bool isAdded, ScannedGame game, MatchResult match, CoverChoice cover) =>
        isAdded ? ReviewStatus.AlreadyAdded
        : game.IsAmbiguous || (match.Best is not null && !match.IsConfident) ? ReviewStatus.CheckMatch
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

    // The one in the library, else one the user linked, else the best guess.
    private static string ChooseExecutable(
        ScannedGame game, LibraryEntry? added, IReadOnlyDictionary<string, long> links)
    {
        string? addedKey = added is null ? null : GameKey.For(added.ExecutablePath, "");
        string[] paths = game.Executables.Select(candidate => candidate.Path).ToArray();
        return paths.FirstOrDefault(path => GameKey.For(path, "") == addedKey)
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
    private async Task<Found> FindLinkedAsync(long id, SearchTerm term, Outcome outcome, CancellationToken ct)
    {
        GameMatch? game = await TryAsync(steamGridDb, () => steamGridDb.GetGameAsync(id, ct), outcome, ct)
            .ConfigureAwait(false);
        IReadOnlyList<CoverOption>? covers = game is null
            ? null
            : await TryAsync(steamGridDb, () => steamGridDb.CoversAsync(id, ct), outcome, ct).ConfigureAwait(false);
        game ??= new GameMatch(ArtSource.SteamGridDb, id, term.Text, null);
        return new Found(new MatchResult(game, true, [game]), covers ?? []);
    }

    private async Task<Found> SearchAsync(SearchTerm term, Outcome outcome, CancellationToken ct)
    {
        foreach (IArtProvider provider in providers)
        {
            IReadOnlyList<GameMatch>? results =
                await TryAsync(provider, () => provider.SearchAsync(term.Text, ct), outcome, ct).ConfigureAwait(false);
            if (results is not { Count: > 0 })
            {
                continue;
            }

            MatchResult match = GameMatcher.Decide(term, results);
            IReadOnlyList<CoverOption>? covers =
                await TryAsync(provider, () => provider.CoversAsync(match.Best!.Id, ct), outcome, ct).ConfigureAwait(false);
            return new Found(match, covers ?? []);
        }

        return new Found(NoMatch, []);
    }

    private async Task<T?> TryAsync<T>(
        IArtProvider provider, Func<Task<T>> ask, Outcome outcome, CancellationToken ct)
        where T : class?
    {
        try
        {
            return await ask().ConfigureAwait(false);
        }
        catch (Exception e) when (ExpectedFailure.Is(e, ct))
        {
            outcome.IsApiKeyRejected |= e is InvalidApiKeyException;
            log.LogWarning("{Source} did not answer: {ErrorType}", provider.Source, e.GetType().Name);
            log.LogDebug(e, "Asking {Source} failed", provider.Source);
            return null;
        }
    }
}
