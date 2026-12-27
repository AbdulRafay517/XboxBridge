using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Games;

// How the artwork sites behave during one scan. Each scan starts with a new one, so it asks every site again.
public sealed class ArtSites
{
    private const int FailuresBeforeStopping = 3;

    private readonly Lock _gate = new();
    private readonly Dictionary<ArtSource, int> _failuresInARow = [];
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

    internal bool MayAsk(ArtSource source)
    {
        lock (_gate)
        {
            return _failuresInARow.GetValueOrDefault(source) < FailuresBeforeStopping;
        }
    }

    // Finding nothing is an answer too, but without a key SteamGridDB gives it without being asked.
    internal void Answered(ArtSource source, bool hasFoundSomething)
    {
        lock (_gate)
        {
            _failuresInARow[source] = 0;
            _hasFoundAnything |= hasFoundSomething;
        }
    }

    internal void Failed(ArtSource source, Exception e)
    {
        lock (_gate)
        {
            if (e is InvalidApiKeyException)
            {
                _isKeyRejected = true;
                _failuresInARow[source] = 0;
                return;
            }

            _failuresInARow[source] = _failuresInARow.GetValueOrDefault(source) + 1;
            _unanswered.Add(source);
            _hasOtherFailure |= e is not HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError };
        }
    }
}
