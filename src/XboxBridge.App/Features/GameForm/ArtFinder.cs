using Microsoft.Extensions.Logging;
using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.GameForm;

public sealed record Found(IReadOnlyList<GameMatch> Matches, string Note);

// Null covers or wide art could not be loaded; none at all is an empty list.
public sealed record Art(
    IReadOnlyList<CoverOption>? Covers, IReadOnlyList<CoverOption>? Wide, Uri? Logo, string? Problem, string? WideProblem)
{
    public static Art None { get; } = new([], [], null, null, null);
}

// Asks the artwork sites for one form, and turns their failures into messages.
public sealed class ArtFinder(
    IEnumerable<IArtProvider> providers, SteamGridDbProvider steamGridDb, Func<string?> apiKey, ILogger<ArtFinder> log)
{
    private const int MaxResults = 12;

    private readonly IReadOnlyList<IArtProvider> _providers = providers.ToArray();
    private bool _hasKey = true;
    private bool _isKeyRejected;

    public string KeyNote =>
        _isKeyRejected ? "SteamGridDB did not accept your API key. Check it in Settings."
        : _hasKey ? ""
        : "Linking a game needs a free SteamGridDB key. Steam covers work without one.";

    public async Task CheckKeyAsync()
    {
        (string? key, _) = await TryAsync(() => Task.FromResult(apiKey()), CancellationToken.None);
        _hasKey = !string.IsNullOrWhiteSpace(key);
    }

    public async Task<Found> SearchAsync(string text, CancellationToken ct)
    {
        if (text.Length == 0)
        {
            return new Found([], "");
        }

        List<GameMatch> matches = [];
        string? problem = null;
        if (SteamGridDbProvider.ParseGameReference(text) is { } id)
        {
            (GameMatch? game, problem) = await GetGameAsync(id, ct);
            if (game is not null)
            {
                matches.Add(game);
            }

            // A plain number may also be a title, such as 1942.
            if (!long.TryParse(text, out _))
            {
                return new Found(matches, matches.Count > 0 ? ""
                    : problem ?? (_isKeyRejected ? ""
                        : _hasKey ? "SteamGridDB has no game at that link."
                        : "Opening that link needs a SteamGridDB key."));
            }
        }

        foreach (IArtProvider provider in _providers)
        {
            (IReadOnlyList<GameMatch>? found, string? failure) = await TryAsync(() => provider.SearchAsync(text, ct), ct);
            problem ??= failure;
            if (found is { Count: > 0 })
            {
                string note = problem is null ? "" : $"{problem} These results are from {NameOf(provider.Source)}.";
                return new Found(matches.Union(found).Take(MaxResults).ToArray(), note);
            }
        }

        return new Found(matches, matches.Count > 0 ? "" : problem ?? "No games found. Try a shorter or different title.");
    }

    public Task<(GameMatch? Value, string? Problem)> GetGameAsync(long id, CancellationToken ct) =>
        TryAsync(() => steamGridDb.GetGameAsync(id, ct), ct);

    public Task<(IReadOnlyList<CoverOption>? Value, string? Problem)> CoversAsync(GameMatch match, CancellationToken ct) =>
        TryAsync(() => ProviderOf(match).CoversAsync(match.Id, ct), ct);

    public async Task<Art> ArtAsync(GameMatch match, IReadOnlyList<CoverOption>? knownCovers, CancellationToken ct)
    {
        IArtProvider provider = ProviderOf(match);
        Task<(IReadOnlyList<CoverOption>?, string?)> coverLoad = knownCovers is not null
            ? Task.FromResult<(IReadOnlyList<CoverOption>?, string?)>((knownCovers, null))
            : CoversAsync(match, ct);
        (IReadOnlyList<CoverOption>? wide, string? wideProblem) = await TryAsync(() => provider.WideArtAsync(match.Id, ct), ct);
        IReadOnlyList<CoverOption>? logos = null;
        if (wide is { Count: > 0 })
        {
            (logos, _) = await TryAsync(() => provider.LogosAsync(match.Id, ct), ct);
        }

        (IReadOnlyList<CoverOption>? covers, string? coverProblem) = await coverLoad;
        return new Art(covers, wide, logos is [var logo, ..] ? logo.Url : null, coverProblem, wideProblem);
    }

    // A site that lets us down gives a message instead of a value.
    public async Task<(T? Value, string? Problem)> TryAsync<T>(Func<Task<T>> ask, CancellationToken ct)
        where T : class?
    {
        try
        {
            return (await Task.Run(ask, ct), null); // asking starts by reading the key, which may take a moment
        }
        catch (Exception e) when (ExpectedFailure.Is(e, ct))
        {
            log.LogWarning("Getting artwork failed: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Getting artwork failed");
            if (e is InvalidApiKeyException)
            {
                _isKeyRejected = true;
                return (null, null); // the note about the key says it, once
            }

            return (null, ProblemMessages.Describe(e));
        }
    }

    private IArtProvider ProviderOf(GameMatch match) => _providers.First(provider => provider.Source == match.Source);

    public static string NameOf(ArtSource source) => source is ArtSource.Steam ? "Steam" : "SteamGridDB";
}
