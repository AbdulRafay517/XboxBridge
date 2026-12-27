using System.Collections;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Games;

// Asks the artwork sites during one scan or update, and stops asking one that keeps failing. Each scan starts with a
// new one, so it asks every site again.
public sealed class ArtSites
{
    private const int FailuresBeforeStopping = 3;

    private readonly Lock _gate = new();
    private readonly Dictionary<(ArtSource Source, bool IsForHome), int> _failuresInARow = [];
    private readonly SortedSet<ArtSource> _unanswered = [];
    private bool _isKeyRejected;
    private bool _hasFoundAnything;
    private bool _hasOtherFailure;

    public bool IsApiKeyRejected
    {
        get
        {
            lock (_gate)
            {
                return _isKeyRejected;
            }
        }
    }

    // The sites that let us down at least once.
    public IReadOnlyList<ArtSource> Unanswered
    {
        get
        {
            lock (_gate)
            {
                return [.. _unanswered];
            }
        }
    }

    // Not even the address of a site could be found, and nothing else came through either.
    public bool IsOffline
    {
        get
        {
            lock (_gate)
            {
                return _unanswered.Count > 0 && !_hasFoundAnything && !_hasOtherFailure;
            }
        }
    }

    // Null when the site is not asked any more or lets us down. Pictures for Home are extra: their failures never stop
    // the questions that a game's title and cover depend on.
    internal async Task<T?> AskAsync<T>(
        ArtSource source, Func<Task<T>> ask, ILogger log, CancellationToken ct, bool isForHome = false)
        where T : class?
    {
        if (!MayAsk(source, false) || !MayAsk(source, isForHome))
        {
            return null;
        }

        try
        {
            T? answer = await ask().ConfigureAwait(false);
            Answered(source, isForHome, answer is not (null or ICollection { Count: 0 }));
            return answer;
        }
        catch (Exception e) when (ExpectedFailure.Is(e, ct))
        {
            Failed(source, isForHome, e);
            log.LogWarning("{Source} did not answer: {ErrorType}", source, e.GetType().Name);
            log.LogDebug(e, "Asking {Source} failed", source);
            return null;
        }
    }

    // The first wide art with the first logo. A logo that cannot be had is left out.
    internal async Task<(HomeChoice.Remote? Home, bool HasFailed)> FindHomeAsync(
        IArtProvider provider, long gameId, ILogger log, CancellationToken ct)
    {
        IReadOnlyList<CoverOption>? wide = await AskAsync(
            provider.Source, () => provider.WideArtAsync(gameId, ct), log, ct, isForHome: true).ConfigureAwait(false);
        if (wide is not [var art, ..])
        {
            return (null, wide is null);
        }

        IReadOnlyList<CoverOption>? logos = await AskAsync(
            provider.Source, () => provider.LogosAsync(gameId, ct), log, ct, isForHome: true).ConfigureAwait(false);
        return (new HomeChoice.Remote(art.Url, logos is [var logo, ..] ? logo.Url : null), false);
    }

    private bool MayAsk(ArtSource source, bool isForHome)
    {
        lock (_gate)
        {
            return _failuresInARow.GetValueOrDefault((source, isForHome)) < FailuresBeforeStopping;
        }
    }

    // Finding nothing is an answer too, but without a key SteamGridDB gives it without being asked.
    private void Answered(ArtSource source, bool isForHome, bool hasFoundSomething)
    {
        lock (_gate)
        {
            _failuresInARow[(source, isForHome)] = 0;
            _hasFoundAnything |= hasFoundSomething;
        }
    }

    private void Failed(ArtSource source, bool isForHome, Exception e)
    {
        lock (_gate)
        {
            if (e is InvalidApiKeyException)
            {
                _isKeyRejected = true;
                _failuresInARow[(source, isForHome)] = 0;
                return;
            }

            _failuresInARow[(source, isForHome)] = _failuresInARow.GetValueOrDefault((source, isForHome)) + 1;
            _unanswered.Add(source);
            _hasOtherFailure |= e is not HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError };
        }
    }
}
